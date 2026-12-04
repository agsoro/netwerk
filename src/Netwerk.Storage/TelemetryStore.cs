using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class TelemetryStore : IDisposable
{
    private const long Counter32Modulus = 4_294_967_296L; // 2^32

    private readonly InfluxDbConfig _config;
    private readonly ConcurrentDictionary<string, ConcurrentQueue<TelemetryPointDto>> _recentByDevice = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (long InOctets, long OutOctets, DateTimeOffset At)> _lastInterfaceCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _maxPointsPerDevice;
    private InfluxDBClient? _client;
    private WriteApiAsync? _writeApi;
    private volatile bool _isHealthy;

    public bool IsEnabled => _config.Enabled;
    public bool IsHealthy => _isHealthy;

    public TelemetryStore(InfluxDbConfig config, int maxRecentPoints = 500)
    {
        _config = config;
        _maxPointsPerDevice = Math.Max(100, maxRecentPoints);

        if (_config.Enabled && !string.IsNullOrWhiteSpace(_config.Url))
        {
            try
            {
                _client = new InfluxDBClient(_config.Url, _config.Token);
                _writeApi = _client.GetWriteApiAsync();
            }
            catch (Exception ex)
            {
                Log.Warning("TelemetryStore", $"InfluxDB client init failed (will run degraded): {ex.Message}");
            }
        }
    }

    public void ComputeInterfaceRates(string deviceId, IList<DeviceInterface> interfaces, DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || interfaces is null || interfaces.Count == 0)
        {
            return;
        }

        foreach (var iface in interfaces)
        {
            if (string.IsNullOrWhiteSpace(iface.Name))
            {
                continue;
            }

            var key = $"{deviceId}|{iface.Name}";
            if (_lastInterfaceCounters.TryGetValue(key, out var prev))
            {
                var deltaSec = (timestamp - prev.At).TotalSeconds;
                if (deltaSec >= 1.0 && deltaSec <= 3600.0)
                {
                    var inDelta = ComputeCounterDelta(prev.InOctets, iface.InOctets);
                    var outDelta = ComputeCounterDelta(prev.OutOctets, iface.OutOctets);

                    iface.RxBps = Math.Round((inDelta * 8.0) / deltaSec, 2);
                    iface.TxBps = Math.Round((outDelta * 8.0) / deltaSec, 2);

                    if (iface.SpeedMbps > 0)
                    {
                        var maxBps = Math.Max(iface.RxBps.Value, iface.TxBps.Value);
                        iface.UtilizationPercent = Math.Round(
                            Math.Min(100.0, maxBps / (iface.SpeedMbps * 1_000_000.0) * 100.0),
                            2);
                    }
                }
            }

            _lastInterfaceCounters[key] = (iface.InOctets, iface.OutOctets, timestamp);
        }
    }

    private static long ComputeCounterDelta(long prev, long cur)
    {
        if (cur >= prev)
        {
            return cur - prev;
        }

        // Handle 32-bit counter wrap cleanly (prev > 3GB and <= 2^32-1, cur < 1GB)
        if (prev > 3_000_000_000L && prev <= uint.MaxValue && cur >= 0 && cur < 1_000_000_000L)
        {
            return (Counter32Modulus - prev) + cur;
        }

        // Reboot or counter reset
        return 0;
    }

    public async Task CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        if (!_config.Enabled || _client is null)
        {
            _isHealthy = false;
            return;
        }

        try
        {
            _isHealthy = await _client.PingAsync();
        }
        catch
        {
            _isHealthy = false;
        }
    }

    public async Task WriteDeviceMetricsAsync(DevicePollResult poll, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(poll);
        var points = new List<TelemetryPointDto>
        {
            new() { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "latency_ms", Value = poll.LatencyMs },
            new() { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "online", Value = poll.IsOnline ? 1 : 0 }
        };

        if (poll.CpuLoadPercent.HasValue)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "cpu_load", Value = poll.CpuLoadPercent.Value });
        }

        if (poll.MemoryUsagePercent.HasValue)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "memory_usage", Value = poll.MemoryUsagePercent.Value });
        }

        if (poll.TemperatureCelsius.HasValue)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "temperature", Value = poll.TemperatureCelsius.Value });
        }

        foreach (var iface in poll.Interfaces)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "in_octets", Value = iface.InOctets });
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "out_octets", Value = iface.OutOctets });
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "in_errors", Value = iface.InErrors });
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "out_errors", Value = iface.OutErrors });

            if (iface.RxBps.HasValue)
            {
                points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "rx_bps", Value = iface.RxBps.Value });
            }

            if (iface.TxBps.HasValue)
            {
                points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "tx_bps", Value = iface.TxBps.Value });
            }

            if (iface.UtilizationPercent.HasValue)
            {
                points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "utilization_pct", Value = iface.UtilizationPercent.Value });
            }
        }

        await WritePointsAsync(points, cancellationToken);
    }

    public async Task WriteTestMetricAsync(NetworkTestResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var points = new List<TelemetryPointDto>
        {
            new() { Timestamp = result.ExecutedAt, Measurement = "synthetic_test", DeviceId = result.Source, Tag = result.TestName, Field = "latency_ms", Value = result.LatencyMs },
            new() { Timestamp = result.ExecutedAt, Measurement = "synthetic_test", DeviceId = result.Source, Tag = result.TestName, Field = "success", Value = result.Success ? 1 : 0 }
        };

        await WritePointsAsync(points, cancellationToken);
    }

    public async Task WritePointsAsync(IReadOnlyList<TelemetryPointDto> points, CancellationToken cancellationToken = default)
    {
        foreach (var p in points)
        {
            var devKey = string.IsNullOrWhiteSpace(p.DeviceId) ? "_global" : p.DeviceId;
            var queue = _recentByDevice.GetOrAdd(devKey, _ => new ConcurrentQueue<TelemetryPointDto>());
            queue.Enqueue(p);
            while (queue.Count > _maxPointsPerDevice)
            {
                queue.TryDequeue(out _);
            }
        }

        if (!_config.Enabled || _writeApi is null || points.Count == 0)
        {
            return;
        }

        var influxPoints = points.Select(p =>
        {
            var pt = PointData.Measurement(p.Measurement)
                .Tag("device_id", p.DeviceId)
                .Field(p.Field, p.Value)
                .Timestamp(p.Timestamp.UtcDateTime, WritePrecision.Ms);
            if (!string.IsNullOrWhiteSpace(p.Tag))
            {
                pt = pt.Tag("target", p.Tag);
            }

            return pt;
        }).ToList();

        try
        {
            await _writeApi.WritePointsAsync(influxPoints, _config.Bucket, _config.Org, cancellationToken);
            _isHealthy = true;
        }
        catch (Exception ex)
        {
            _isHealthy = false;
            Log.Debug("TelemetryStore", $"InfluxDB write deferred/failed (using in-memory buffer): {ex.Message}");
        }
    }

    public IReadOnlyList<TelemetryPointDto> GetRecentPoints(string? deviceId = null, string? measurement = null, int limit = 200) =>
        QueryRecent(deviceId, measurement, field: null, limit: limit);

    public IReadOnlyList<TelemetryPointDto> QueryRecent(string? deviceId = null, string? measurement = null, string? field = null, int limit = 200, string? tag = null)
    {
        var safeLimit = Math.Max(1, limit);
        IEnumerable<TelemetryPointDto> query;

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            if (!_recentByDevice.TryGetValue(deviceId, out var deviceQueue))
            {
                return [];
            }

            query = deviceQueue;
        }
        else
        {
            query = _recentByDevice.Values.SelectMany(q => q).OrderBy(p => p.Timestamp);
        }

        if (!string.IsNullOrWhiteSpace(measurement))
        {
            query = query.Where(p => string.Equals(p.Measurement, measurement, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(field))
        {
            var normalizedField = NormalizeFieldAlias(field);
            query = query.Where(p =>
                string.Equals(p.Field, field, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Field, normalizedField, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            query = query.Where(p => string.Equals(p.Tag, tag, StringComparison.OrdinalIgnoreCase));
        }

        return query.TakeLast(safeLimit).ToList();
    }

    public Task<IReadOnlyList<TelemetryPointDto>> QueryRecentAsync(
        string? deviceId = null,
        string? measurement = null,
        string? field = null,
        int limit = 200,
        CancellationToken ct = default) =>
        QueryRecentAsync(deviceId, measurement, field, tag: null, limit: limit, ct: ct);

    public async Task<IReadOnlyList<TelemetryPointDto>> QueryRecentAsync(
        string? deviceId,
        string? measurement,
        string? field,
        string? tag,
        int limit = 200,
        CancellationToken ct = default)
    {
        var safeLimit = Math.Clamp(limit, 1, 2000);

        if (_config.Enabled && _isHealthy && _client is not null && !string.IsNullOrWhiteSpace(_config.Bucket) && !string.IsNullOrWhiteSpace(_config.Org))
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append($"from(bucket: \"{EscapeFlux(_config.Bucket)}\")\n");
                sb.Append("  |> range(start: -24h)\n");

                if (!string.IsNullOrWhiteSpace(measurement))
                {
                    sb.Append($"  |> filter(fn: (r) => r._measurement == \"{EscapeFlux(measurement)}\")\n");
                }

                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    sb.Append($"  |> filter(fn: (r) => r.device_id == \"{EscapeFlux(deviceId)}\")\n");
                }

                if (!string.IsNullOrWhiteSpace(field))
                {
                    var normalized = NormalizeFieldAlias(field);
                    if (string.Equals(normalized, field, StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append($"  |> filter(fn: (r) => r._field == \"{EscapeFlux(field)}\")\n");
                    }
                    else
                    {
                        sb.Append($"  |> filter(fn: (r) => r._field == \"{EscapeFlux(field)}\" or r._field == \"{EscapeFlux(normalized)}\")\n");
                    }
                }

                if (!string.IsNullOrWhiteSpace(tag))
                {
                    sb.Append($"  |> filter(fn: (r) => r.target == \"{EscapeFlux(tag)}\")\n");
                }

                sb.Append("  |> sort(columns: [\"_time\"], desc: true)\n");
                sb.Append($"  |> limit(n: {safeLimit})\n");

                var tables = await _client.GetQueryApi().QueryAsync(sb.ToString(), _config.Org, ct);
                var results = new List<TelemetryPointDto>();

                foreach (var table in tables)
                {
                    foreach (var record in table.Records)
                    {
                        var time = record.GetTimeInDateTime();
                        var rawVal = record.GetValue();
                        if (time is null || rawVal is null)
                        {
                            continue;
                        }

                        double numericVal;
                        try
                        {
                            numericVal = Convert.ToDouble(rawVal, CultureInfo.InvariantCulture);
                        }
                        catch
                        {
                            continue;
                        }

                        results.Add(new TelemetryPointDto
                        {
                            Timestamp = new DateTimeOffset(DateTime.SpecifyKind(time.Value, DateTimeKind.Utc)),
                            Measurement = record.GetMeasurement() ?? measurement ?? string.Empty,
                            DeviceId = record.GetValueByKey("device_id")?.ToString() ?? deviceId ?? string.Empty,
                            Field = record.GetField() ?? field ?? string.Empty,
                            Value = numericVal,
                            Tag = record.GetValueByKey("target")?.ToString()
                        });
                    }
                }

                if (results.Count > 0)
                {
                    return results.OrderBy(p => p.Timestamp).TakeLast(safeLimit).ToList();
                }
            }
            catch (Exception ex)
            {
                Log.Debug("TelemetryStore", $"InfluxDB Flux query failed (falling back to in-memory ring buffer): {ex.Message}");
            }
        }

        return QueryRecent(deviceId, measurement, field, safeLimit, tag);
    }

    private static string NormalizeFieldAlias(string field) => field.Trim().ToLowerInvariant() switch
    {
        "cpu_percent" => "cpu_load",
        "memory_percent" => "memory_usage",
        "temp_celsius" => "temperature",
        _ => field
    };

    private static string EscapeFlux(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal)
             .Replace("\r", string.Empty, StringComparison.Ordinal)
             .Replace("\n", string.Empty, StringComparison.Ordinal);

    public void Dispose()
    {
        _client?.Dispose();
    }
}
