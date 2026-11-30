using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class AuditLogStore
{
    private readonly string _dbPath;
    private readonly Lock _lock = new();

    public AuditLogStore(string dbPath)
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
                CREATE TABLE IF NOT EXISTS audit_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp TEXT NOT NULL,
                    actor TEXT NOT NULL,
                    action TEXT NOT NULL,
                    target TEXT NOT NULL,
                    details TEXT NOT NULL,
                    success INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_audit_time ON audit_logs(timestamp DESC);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public void Record(string actor, string action, string target, string details, bool success = true)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO audit_logs (timestamp, actor, action, target, details, success)
                VALUES ($ts, $actor, $action, $target, $details, $success);
                """;
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$actor", string.IsNullOrWhiteSpace(actor) ? "system" : actor);
            cmd.Parameters.AddWithValue("$action", action);
            cmd.Parameters.AddWithValue("$target", target);
            cmd.Parameters.AddWithValue("$details", details);
            cmd.Parameters.AddWithValue("$success", success ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<AuditLogEntry> GetRecent(int limit = 100)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, timestamp, actor, action, target, details, success FROM audit_logs ORDER BY id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            using var reader = cmd.ExecuteReader();
            var list = new List<AuditLogEntry>();
            while (reader.Read())
            {
                list.Add(new AuditLogEntry
                {
                    Id = reader.GetInt64(0),
                    Timestamp = DateTimeOffset.Parse(reader.GetString(1)),
                    Actor = reader.GetString(2),
                    Action = reader.GetString(3),
                    Target = reader.GetString(4),
                    Details = reader.GetString(5),
                    Success = reader.GetInt32(6) != 0
                });
            }

            return list;
        }
    }
}
