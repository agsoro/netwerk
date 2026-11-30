using System.Collections.Concurrent;
using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class TelemetryStore : IDisposable
{
    private readonly InfluxDbConfig _config;
    private readonly ConcurrentQueue<TelemetryPointDto> _recentPoints = new();
    private readonly int _maxRecentPoints;
    private InfluxDBClient? _client;
    private WriteApiAsync? _writeApi;
    private volatile bool _isHealthy;

    public bool IsEnabled => _config.Enabled;
    public bool IsHealthy => _isHealthy;

    public TelemetryStore(InfluxDbConfig config, int maxRecentPoints = 2000)
    {
        _config = config;
        _maxRecentPoints = Math.Max(100, maxRecentPoints);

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
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "cpu_percent", Value = poll.CpuLoadPercent.Value });
        }

        if (poll.MemoryUsagePercent.HasValue)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "memory_percent", Value = poll.MemoryUsagePercent.Value });
        }

        if (poll.TemperatureCelsius.HasValue)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "device_health", DeviceId = poll.DeviceId, Field = "temp_celsius", Value = poll.TemperatureCelsius.Value });
        }

        foreach (var iface in poll.Interfaces)
        {
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "in_octets", Value = iface.InOctets });
            points.Add(new TelemetryPointDto { Timestamp = poll.PolledAt, Measurement = "interface_traffic", DeviceId = poll.DeviceId, Tag = iface.Name, Field = "out_octets", Value = iface.OutOctets });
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
            _recentPoints.Enqueue(p);
            while (_recentPoints.Count > _maxRecentPoints)
            {
                _recentPoints.TryDequeue(out _);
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

    public IReadOnlyList<TelemetryPointDto> GetRecentPoints(string? deviceId = null, string? measurement = null, int limit = 200)
    {
        IEnumerable<TelemetryPointDto> query = _recentPoints;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            query = query.Where(p => string.Equals(p.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(measurement))
        {
            query = query.Where(p => string.Equals(p.Measurement, measurement, StringComparison.OrdinalIgnoreCase));
        }

        return query.TakeLast(Math.Max(1, limit)).ToList();
    }

    public void Dispose()
    {
        _client?.Dispose();
    }
}
