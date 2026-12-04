using Netwerk.Core;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    public async Task<NetworkTestResult> RunAdHocDiagnosticAsync(
        string source,
        DiagnosticRequest request,
        string actor,
        CancellationToken ct)
    {
        var result = await ExecuteDiagnosticAsync(source, request, ct);
        if (!result.Success &&
            !string.Equals(source, "host", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(source) &&
            IsAuthFailure(result.Summary))
        {
            MarkAuthBlocked(source);
        }

        _tests.SaveResult(result);
        _audit.Record(actor, "run_diagnostic", $"{source} -> {request.Target}", result.Summary, result.Success);
        await _telemetry.WriteTestMetricAsync(result, ct);
        _sse.Broadcast("test_result", result);
        return result;
    }

    public async Task<NetworkTestResult?> RunScheduledTestAsync(string testId, string actor, CancellationToken ct)
    {
        var def = _tests.GetDefinition(testId);
        if (def is null)
        {
            return null;
        }

        var req = new DiagnosticRequest(def.TestType, def.Target, def.Port, Count: 3, TimeoutMs: def.TimeoutMs);
        var result = await ExecuteDiagnosticAsync(def.Source, req, ct);
        result.TestId = def.Id;
        result.TestName = def.Name;

        if (result.Success && def.MaxLatencyMs.HasValue && result.LatencyMs > def.MaxLatencyMs.Value)
        {
            result.Success = false;
            result.Summary = $"Latency {result.LatencyMs:F2} ms exceeded threshold {def.MaxLatencyMs.Value:F2} ms";
        }

        if (!result.Success &&
            !string.Equals(def.Source, "host", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(def.Source) &&
            IsAuthFailure(result.Summary))
        {
            MarkAuthBlocked(def.Source);
        }

        _tests.SaveResult(result);
        _audit.Record(actor, "run_scheduled_test", def.Name, result.Summary, result.Success);
        await _telemetry.WriteTestMetricAsync(result, ct);
        _sse.Broadcast("test_result", result);

        _lastTestRun[def.Id] = DateTimeOffset.UtcNow;

        var orig = $"test:{def.Name}";
        if (!result.Success)
        {
            var alarm = _alarms.Raise(orig, "synthetic_test_failed", "critical", $"Synthetic test '{def.Name}' failed: {result.Summary}");
            _sse.Broadcast("alarm", alarm);
        }
        else if (_alarms.Clear(orig, "synthetic_test_failed") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "synthetic_test_failed" });
        }

        return result;
    }

    private async Task<NetworkTestResult> ExecuteDiagnosticAsync(
        string source,
        DiagnosticRequest request,
        CancellationToken ct)
    {
        if (string.Equals(source, "host", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(source))
        {
            return await _hostDiagnostics.RunAsync(request, ct);
        }

        var device = _inventory.GetDevice(source);
        if (device is null)
        {
            return new NetworkTestResult
            {
                TestName = $"{request.TestType} {request.Target}",
                TestType = request.TestType,
                Source = source,
                Target = request.Target,
                Success = false,
                Summary = $"Source device '{source}' not found."
            };
        }

        var creds = _inventory.GetCredentialProfile(device.CredentialProfileId);
        var driver = _driverFactory.CreateDriver(device.DriverType, device.VendorProfile);
        if (driver is INetworkDiagnosticDriver diagDriver)
        {
            return await diagDriver.RunDiagnosticAsync(device, creds, request, ct);
        }

        return new NetworkTestResult
        {
            TestName = $"{device.Name} -> {request.Target}",
            TestType = request.TestType,
            Source = device.Id,
            Target = request.Target,
            Success = false,
            Summary = $"Driver '{driver.DriverName}' does not support remote diagnostics."
        };
    }

    public async Task RunDueScheduledTestsAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var defs = _tests.GetDefinitions().Where(d => d.Enabled).ToList();
        foreach (var def in defs)
        {
            if (!string.Equals(def.Source, "host", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(def.Source) &&
                IsAuthBlocked(def.Source))
            {
                continue;
            }

            if (_lastTestRun.TryGetValue(def.Id, out var last) &&
                (now - last).TotalSeconds < def.IntervalSeconds)
            {
                continue;
            }

            try
            {
                await RunScheduledTestAsync(def.Id, "scheduler", ct);
            }
            catch (Exception ex)
            {
                Log.Warning("TestRunner", $"Scheduled test '{def.Name}' error: {ex.Message}");
            }
        }
    }
}
