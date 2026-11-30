using Microsoft.Data.Sqlite;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class TestStore
{
    private readonly string _dbPath;
    private readonly Lock _lock = new();

    public TestStore(string dbPath)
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
                CREATE TABLE IF NOT EXISTS network_tests (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    test_type TEXT NOT NULL,
                    source TEXT NOT NULL,
                    target TEXT NOT NULL,
                    port INTEGER NULL,
                    interval_seconds INTEGER NOT NULL,
                    timeout_ms INTEGER NOT NULL,
                    max_latency_ms REAL NULL,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS network_test_results (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    test_id TEXT NULL,
                    test_name TEXT NOT NULL,
                    test_type TEXT NOT NULL,
                    source TEXT NOT NULL,
                    target TEXT NOT NULL,
                    success INTEGER NOT NULL,
                    latency_ms REAL NOT NULL,
                    packet_loss_percent REAL NOT NULL,
                    summary TEXT NOT NULL,
                    raw_output TEXT NULL,
                    executed_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_test_results_time ON network_test_results(executed_at DESC);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<NetworkTestDefinition> GetDefinitions()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, test_type, source, target, port, interval_seconds, timeout_ms, max_latency_ms, enabled, created_at FROM network_tests ORDER BY name;";
            using var reader = cmd.ExecuteReader();
            var list = new List<NetworkTestDefinition>();
            while (reader.Read())
            {
                list.Add(ReadDefinition(reader));
            }

            return list;
        }
    }

    public NetworkTestDefinition? GetDefinition(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, test_type, source, target, port, interval_seconds, timeout_ms, max_latency_ms, enabled, created_at FROM network_tests WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadDefinition(reader) : null;
        }
    }

    public NetworkTestDefinition UpsertDefinition(NetworkTestDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (string.IsNullOrWhiteSpace(def.Id))
        {
            def.Id = Guid.NewGuid().ToString("N")[..12];
        }

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO network_tests (id, name, test_type, source, target, port, interval_seconds, timeout_ms, max_latency_ms, enabled, created_at)
                VALUES ($id, $name, $type, $source, $target, $port, $interval, $timeout, $maxLatency, $enabled, $createdAt)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    test_type = excluded.test_type,
                    source = excluded.source,
                    target = excluded.target,
                    port = excluded.port,
                    interval_seconds = excluded.interval_seconds,
                    timeout_ms = excluded.timeout_ms,
                    max_latency_ms = excluded.max_latency_ms,
                    enabled = excluded.enabled;
                """;
            cmd.Parameters.AddWithValue("$id", def.Id);
            cmd.Parameters.AddWithValue("$name", def.Name);
            cmd.Parameters.AddWithValue("$type", def.TestType);
            cmd.Parameters.AddWithValue("$source", def.Source);
            cmd.Parameters.AddWithValue("$target", def.Target);
            cmd.Parameters.AddWithValue("$port", (object?)def.Port ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$interval", Math.Max(10, def.IntervalSeconds));
            cmd.Parameters.AddWithValue("$timeout", Math.Max(500, def.TimeoutMs));
            cmd.Parameters.AddWithValue("$maxLatency", (object?)def.MaxLatencyMs ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$enabled", def.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$createdAt", def.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }

        return def;
    }

    public bool DeleteDefinition(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM network_tests WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public NetworkTestResult SaveResult(NetworkTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO network_test_results (test_id, test_name, test_type, source, target, success, latency_ms, packet_loss_percent, summary, raw_output, executed_at)
                VALUES ($testId, $testName, $testType, $source, $target, $success, $latency, $loss, $summary, $raw, $executedAt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$testId", (object?)result.TestId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$testName", result.TestName);
            cmd.Parameters.AddWithValue("$testType", result.TestType);
            cmd.Parameters.AddWithValue("$source", result.Source);
            cmd.Parameters.AddWithValue("$target", result.Target);
            cmd.Parameters.AddWithValue("$success", result.Success ? 1 : 0);
            cmd.Parameters.AddWithValue("$latency", result.LatencyMs);
            cmd.Parameters.AddWithValue("$loss", result.PacketLossPercent);
            cmd.Parameters.AddWithValue("$summary", result.Summary);
            cmd.Parameters.AddWithValue("$raw", (object?)result.RawOutput ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$executedAt", result.ExecutedAt.ToString("O"));
            result.Id = (long)(cmd.ExecuteScalar() ?? 0L);

            using var prune = conn.CreateCommand();
            prune.CommandText = "DELETE FROM network_test_results WHERE id NOT IN (SELECT id FROM network_test_results ORDER BY id DESC LIMIT 1000);";
            prune.ExecuteNonQuery();
        }

        return result;
    }

    public IReadOnlyList<NetworkTestResult> GetRecentResults(string? testId = null, int limit = 100)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = string.IsNullOrWhiteSpace(testId)
                ? "SELECT id, test_id, test_name, test_type, source, target, success, latency_ms, packet_loss_percent, summary, raw_output, executed_at FROM network_test_results ORDER BY id DESC LIMIT $limit;"
                : "SELECT id, test_id, test_name, test_type, source, target, success, latency_ms, packet_loss_percent, summary, raw_output, executed_at FROM network_test_results WHERE test_id = $testId ORDER BY id DESC LIMIT $limit;";
            if (!string.IsNullOrWhiteSpace(testId))
            {
                cmd.Parameters.AddWithValue("$testId", testId);
            }

            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            using var reader = cmd.ExecuteReader();
            var list = new List<NetworkTestResult>();
            while (reader.Read())
            {
                list.Add(new NetworkTestResult
                {
                    Id = reader.GetInt64(0),
                    TestId = reader.IsDBNull(1) ? null : reader.GetString(1),
                    TestName = reader.GetString(2),
                    TestType = reader.GetString(3),
                    Source = reader.GetString(4),
                    Target = reader.GetString(5),
                    Success = reader.GetInt32(6) != 0,
                    LatencyMs = reader.GetDouble(7),
                    PacketLossPercent = reader.GetDouble(8),
                    Summary = reader.GetString(9),
                    RawOutput = reader.IsDBNull(10) ? null : reader.GetString(10),
                    ExecutedAt = DateTimeOffset.Parse(reader.GetString(11))
                });
            }

            return list;
        }
    }

    private static NetworkTestDefinition ReadDefinition(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Name = reader.GetString(1),
        TestType = reader.GetString(2),
        Source = reader.GetString(3),
        Target = reader.GetString(4),
        Port = reader.IsDBNull(5) ? null : reader.GetInt32(5),
        IntervalSeconds = reader.GetInt32(6),
        TimeoutMs = reader.GetInt32(7),
        MaxLatencyMs = reader.IsDBNull(8) ? null : reader.GetDouble(8),
        Enabled = reader.GetInt32(9) != 0,
        CreatedAt = DateTimeOffset.Parse(reader.GetString(10))
    };
}
