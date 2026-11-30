using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed partial class ConfigBackupStore
{
    private readonly string _dbPath;
    private readonly Lock _lock = new();

    public ConfigBackupStore(string dbPath)
    {
        _dbPath = dbPath;
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS config_backups (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    device_id TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    config_type TEXT NOT NULL DEFAULT 'os',
                    sha256 TEXT NOT NULL,
                    content TEXT NOT NULL,
                    triggered_by TEXT NOT NULL,
                    captured_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_backups_device_time ON config_backups(device_id, captured_at DESC);
                """;
            cmd.ExecuteNonQuery();

            // Migrate existing databases that predate config_type
            using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA table_info(config_backups);";
            var hasConfigType = false;
            using (var r = pragma.ExecuteReader())
            {
                while (r.Read())
                {
                    if (string.Equals(r.GetString(1), "config_type", StringComparison.OrdinalIgnoreCase))
                    {
                        hasConfigType = true;
                        break;
                    }
                }
            }

            if (!hasConfigType)
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = "ALTER TABLE config_backups ADD COLUMN config_type TEXT NOT NULL DEFAULT 'os';";
                alter.ExecuteNonQuery();
            }
        }
    }

    public (ConfigSnapshot Snapshot, bool Changed) SaveBackupIfChanged(
        string deviceId,
        string deviceName,
        string content,
        string triggeredBy,
        string configType = "os")
    {
        var normalized = (content ?? string.Empty).Replace("\r\n", "\n");
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new InvalidOperationException("Exported configuration is empty.");
        }

        var normalizedType = string.IsNullOrWhiteSpace(configType) ? "os" : configType.Trim().ToLowerInvariant();
        var canonicalForHash = NormalizeForHash(normalized);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalForHash))).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);

            using (var check = conn.CreateCommand())
            {
                check.CommandText = """
                    SELECT id, device_id, device_name, config_type, sha256, content, triggered_by, captured_at
                    FROM config_backups
                    WHERE device_id = $deviceId AND config_type = $configType
                    ORDER BY id DESC LIMIT 1;
                    """;
                check.Parameters.AddWithValue("$deviceId", deviceId);
                check.Parameters.AddWithValue("$configType", normalizedType);
                using var reader = check.ExecuteReader();
                if (reader.Read())
                {
                    var latest = ReadSnapshot(reader);
                    if (string.Equals(latest.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                    {
                        return (latest, false);
                    }
                }
            }

            using var insert = conn.CreateCommand();
            insert.CommandText = """
                INSERT INTO config_backups (device_id, device_name, config_type, sha256, content, triggered_by, captured_at)
                VALUES ($deviceId, $deviceName, $configType, $sha256, $content, $triggeredBy, $capturedAt);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$deviceId", deviceId);
            insert.Parameters.AddWithValue("$deviceName", deviceName);
            insert.Parameters.AddWithValue("$configType", normalizedType);
            insert.Parameters.AddWithValue("$sha256", hash);
            insert.Parameters.AddWithValue("$content", normalized);
            insert.Parameters.AddWithValue("$triggeredBy", triggeredBy);
            insert.Parameters.AddWithValue("$capturedAt", now.ToString("O"));

            var id = (long)(insert.ExecuteScalar() ?? 0L);
            return (new ConfigSnapshot
            {
                Id = id,
                DeviceId = deviceId,
                DeviceName = deviceName,
                ConfigType = normalizedType,
                Sha256 = hash,
                Content = normalized,
                TriggeredBy = triggeredBy,
                CapturedAt = now
            }, true);
        }
    }

    public IReadOnlyList<ConfigSnapshot> GetBackups(string? deviceId = null, int limit = 100, bool includeContent = false, string? configType = null)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            var cols = includeContent
                ? "id, device_id, device_name, config_type, sha256, content, triggered_by, captured_at"
                : "id, device_id, device_name, config_type, sha256, '', triggered_by, captured_at";
            var where = new List<string>();
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                where.Add("device_id = $deviceId");
                cmd.Parameters.AddWithValue("$deviceId", deviceId);
            }

            if (!string.IsNullOrWhiteSpace(configType))
            {
                where.Add("config_type = $configType");
                cmd.Parameters.AddWithValue("$configType", configType.Trim().ToLowerInvariant());
            }

            var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;
            cmd.CommandText = $"SELECT {cols} FROM config_backups {whereSql} ORDER BY id DESC LIMIT $limit;";

            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            using var reader = cmd.ExecuteReader();
            var list = new List<ConfigSnapshot>();
            while (reader.Read())
            {
                list.Add(ReadSnapshot(reader));
            }

            return list;
        }
    }

    public ConfigSnapshot? GetBackup(long id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, device_id, device_name, config_type, sha256, content, triggered_by, captured_at FROM config_backups WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadSnapshot(reader) : null;
        }
    }

    public int GetTotalCount()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM config_backups;";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    public static IReadOnlyList<ConfigDiffLine> ComputeDiff(string leftContent, string rightContent)
    {
        var left = leftContent.Replace("\r\n", "\n").Split('\n');
        var right = rightContent.Replace("\r\n", "\n").Split('\n');
        var m = left.Length;
        var n = right.Length;

        var dp = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(left[i], right[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var result = new List<ConfigDiffLine>();
        int x = 0, y = 0;
        while (x < m && y < n)
        {
            if (string.Equals(left[x], right[y], StringComparison.Ordinal))
            {
                result.Add(new ConfigDiffLine
                {
                    Kind = "unchanged",
                    LeftLineNumber = x + 1,
                    RightLineNumber = y + 1,
                    LeftText = left[x],
                    RightText = right[y]
                });
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                result.Add(new ConfigDiffLine
                {
                    Kind = "removed",
                    LeftLineNumber = x + 1,
                    LeftText = left[x]
                });
                x++;
            }
            else
            {
                result.Add(new ConfigDiffLine
                {
                    Kind = "added",
                    RightLineNumber = y + 1,
                    RightText = right[y]
                });
                y++;
            }
        }

        while (x < m)
        {
            result.Add(new ConfigDiffLine { Kind = "removed", LeftLineNumber = x + 1, LeftText = left[x] });
            x++;
        }

        while (y < n)
        {
            result.Add(new ConfigDiffLine { Kind = "added", RightLineNumber = y + 1, RightText = right[y] });
            y++;
        }

        return result;
    }

    public static string NormalizeForHash(string content)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder(content.Length);
        foreach (var line in lines)
        {
            if (VolatileRouterOsHeaderRegex().IsMatch(line))
            {
                continue;
            }

            sb.Append(line).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    [GeneratedRegex(@"^#\s+(?:\d{4}-\d{2}-\d{2}|[a-z]{3}/\d{2}/\d{4})\s+\d{2}:\d{2}:\d{2}\s+by\s+RouterOS\b", RegexOptions.IgnoreCase)]
    private static partial Regex VolatileRouterOsHeaderRegex();

    private static ConfigSnapshot ReadSnapshot(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        DeviceId = reader.GetString(1),
        DeviceName = reader.GetString(2),
        ConfigType = reader.GetString(3),
        Sha256 = reader.GetString(4),
        Content = reader.GetString(5),
        TriggeredBy = reader.GetString(6),
        CapturedAt = DateTimeOffset.Parse(reader.GetString(7))
    };
}
