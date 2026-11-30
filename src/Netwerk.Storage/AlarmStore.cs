using Microsoft.Data.Sqlite;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class AlarmStore
{
    private readonly string _dbPath;
    private readonly Lock _lock = new();

    public AlarmStore(string dbPath)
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
                CREATE TABLE IF NOT EXISTS alarms (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    originator TEXT NOT NULL,
                    type TEXT NOT NULL,
                    severity TEXT NOT NULL,
                    state TEXT NOT NULL,
                    message TEXT NOT NULL,
                    acknowledged_by TEXT NULL,
                    first_seen_at TEXT NOT NULL,
                    last_seen_at TEXT NOT NULL,
                    acknowledged_at TEXT NULL,
                    cleared_at TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_alarms_orig_type_state ON alarms(originator, type, state);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public AlarmRecord Raise(string originator, string type, string severity, string message)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);

            using (var check = conn.CreateCommand())
            {
                check.CommandText = """
                    SELECT id, originator, type, severity, state, message, acknowledged_by, first_seen_at, last_seen_at, acknowledged_at, cleared_at
                    FROM alarms
                    WHERE originator = $orig AND type = $type AND state != $cleared
                    ORDER BY id DESC LIMIT 1;
                    """;
                check.Parameters.AddWithValue("$orig", originator);
                check.Parameters.AddWithValue("$type", type);
                check.Parameters.AddWithValue("$cleared", AlarmStates.Cleared);

                using var reader = check.ExecuteReader();
                if (reader.Read())
                {
                    var existing = ReadAlarm(reader);
                    reader.Close();

                    using var update = conn.CreateCommand();
                    update.CommandText = """
                        UPDATE alarms
                        SET severity = $severity, message = $message, last_seen_at = $lastSeen
                        WHERE id = $id;
                        """;
                    update.Parameters.AddWithValue("$severity", severity);
                    update.Parameters.AddWithValue("$message", message);
                    update.Parameters.AddWithValue("$lastSeen", now.ToString("O"));
                    update.Parameters.AddWithValue("$id", existing.Id);
                    update.ExecuteNonQuery();

                    existing.Severity = severity;
                    existing.Message = message;
                    existing.LastSeenAt = now;
                    return existing;
                }
            }

            using var insert = conn.CreateCommand();
            insert.CommandText = """
                INSERT INTO alarms (originator, type, severity, state, message, first_seen_at, last_seen_at)
                VALUES ($orig, $type, $severity, $state, $message, $firstSeen, $lastSeen);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$orig", originator);
            insert.Parameters.AddWithValue("$type", type);
            insert.Parameters.AddWithValue("$severity", severity);
            insert.Parameters.AddWithValue("$state", AlarmStates.ActiveUnack);
            insert.Parameters.AddWithValue("$message", message);
            insert.Parameters.AddWithValue("$firstSeen", now.ToString("O"));
            insert.Parameters.AddWithValue("$lastSeen", now.ToString("O"));

            var id = (long)(insert.ExecuteScalar() ?? 0L);
            return new AlarmRecord
            {
                Id = id,
                Originator = originator,
                Type = type,
                Severity = severity,
                State = AlarmStates.ActiveUnack,
                Message = message,
                FirstSeenAt = now,
                LastSeenAt = now
            };
        }
    }

    public bool Acknowledge(long id, string actor)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE alarms
                SET state = $ack, acknowledged_by = $actor, acknowledged_at = $now
                WHERE id = $id AND state = $unack;
                """;
            cmd.Parameters.AddWithValue("$ack", AlarmStates.ActiveAck);
            cmd.Parameters.AddWithValue("$actor", actor);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$unack", AlarmStates.ActiveUnack);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public int Clear(string originator, string type)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE alarms
                SET state = $cleared, cleared_at = $now, last_seen_at = $now
                WHERE originator = $orig AND type = $type AND state != $cleared;
                """;
            cmd.Parameters.AddWithValue("$cleared", AlarmStates.Cleared);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            cmd.Parameters.AddWithValue("$orig", originator);
            cmd.Parameters.AddWithValue("$type", type);
            return cmd.ExecuteNonQuery();
        }
    }

    public bool ClearById(long id)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE alarms
                SET state = $cleared, cleared_at = $now, last_seen_at = $now
                WHERE id = $id AND state != $cleared;
                """;
            cmd.Parameters.AddWithValue("$cleared", AlarmStates.Cleared);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<AlarmRecord> GetAlarms(bool includeCleared = true, int limit = 200)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = includeCleared
                ? "SELECT id, originator, type, severity, state, message, acknowledged_by, first_seen_at, last_seen_at, acknowledged_at, cleared_at FROM alarms ORDER BY last_seen_at DESC LIMIT $limit;"
                : "SELECT id, originator, type, severity, state, message, acknowledged_by, first_seen_at, last_seen_at, acknowledged_at, cleared_at FROM alarms WHERE state != $cleared ORDER BY last_seen_at DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            if (!includeCleared)
            {
                cmd.Parameters.AddWithValue("$cleared", AlarmStates.Cleared);
            }

            using var reader = cmd.ExecuteReader();
            var list = new List<AlarmRecord>();
            while (reader.Read())
            {
                list.Add(ReadAlarm(reader));
            }

            return list;
        }
    }

    public int GetActiveCount()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM alarms WHERE state != $cleared;";
            cmd.Parameters.AddWithValue("$cleared", AlarmStates.Cleared);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    private static AlarmRecord ReadAlarm(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Originator = reader.GetString(1),
        Type = reader.GetString(2),
        Severity = reader.GetString(3),
        State = reader.GetString(4),
        Message = reader.GetString(5),
        AcknowledgedBy = reader.IsDBNull(6) ? null : reader.GetString(6),
        FirstSeenAt = DateTimeOffset.Parse(reader.GetString(7)),
        LastSeenAt = DateTimeOffset.Parse(reader.GetString(8)),
        AcknowledgedAt = reader.IsDBNull(9) ? null : DateTimeOffset.Parse(reader.GetString(9)),
        ClearedAt = reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10))
    };
}
