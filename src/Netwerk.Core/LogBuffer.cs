namespace Netwerk.Core;

public enum LogSeverity
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3
}

public sealed record LogEntry(
    long Sequence,
    DateTimeOffset Timestamp,
    LogSeverity Severity,
    string Source,
    string Message);

public sealed class LogBuffer
{
    private readonly int _maxMainEntries;
    private readonly int _maxDebugEntries;
    private readonly LinkedList<LogEntry> _mainEntries = new();
    private readonly LinkedList<LogEntry> _debugEntries = new();
    private readonly Lock _lock = new();
    private long _sequence;

    public event Action<LogEntry>? OnEntryAdded;

    public LogBuffer(int maxMainEntries = 1000, int maxDebugEntries = 500)
    {
        _maxMainEntries = Math.Max(10, maxMainEntries);
        _maxDebugEntries = Math.Max(10, maxDebugEntries);
    }

    public LogEntry Add(LogSeverity severity, string source, string message)
    {
        LogEntry entry;
        lock (_lock)
        {
            entry = new LogEntry(
                ++_sequence,
                DateTimeOffset.UtcNow,
                severity,
                string.IsNullOrWhiteSpace(source) ? "Netwerk" : source,
                message);

            if (severity == LogSeverity.Debug)
            {
                _debugEntries.AddLast(entry);
                while (_debugEntries.Count > _maxDebugEntries)
                {
                    _debugEntries.RemoveFirst();
                }
            }
            else
            {
                _mainEntries.AddLast(entry);
                while (_mainEntries.Count > _maxMainEntries)
                {
                    _mainEntries.RemoveFirst();
                }
            }
        }

        OnEntryAdded?.Invoke(entry);
        return entry;
    }

    public IReadOnlyList<LogEntry> GetEntries(LogSeverity? minSeverity = null, bool includeDebug = false, int limit = 200)
    {
        lock (_lock)
        {
            IEnumerable<LogEntry> query = includeDebug
                ? _mainEntries.Concat(_debugEntries).OrderBy(e => e.Sequence)
                : _mainEntries;

            if (minSeverity.HasValue)
            {
                query = query.Where(e => e.Severity >= minSeverity.Value);
            }

            return query.TakeLast(Math.Max(1, limit)).ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _mainEntries.Clear();
            _debugEntries.Clear();
        }
    }
}

public static class Log
{
    public static LogBuffer Buffer { get; set; } = new();

    public static void Debug(string source, string message) => Buffer.Add(LogSeverity.Debug, source, message);
    public static void Info(string source, string message) => Buffer.Add(LogSeverity.Info, source, message);
    public static void Warning(string source, string message) => Buffer.Add(LogSeverity.Warning, source, message);
    public static void Error(string source, string message) => Buffer.Add(LogSeverity.Error, source, message);
}
