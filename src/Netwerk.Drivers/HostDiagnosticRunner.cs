using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed class HostDiagnosticRunner
{
    public async Task<NetworkTestResult> RunAsync(DiagnosticRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Target))
        {
            return new NetworkTestResult
            {
                TestName = $"{request.TestType} (empty)",
                TestType = request.TestType,
                Source = "host",
                Target = string.Empty,
                Success = false,
                PacketLossPercent = 100,
                Summary = "Diagnostic target is required.",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }

        return request.TestType.Trim().ToLowerInvariant() switch
        {
            "ping" => await RunPingAsync(request, cancellationToken),
            "tcp" => await RunTcpAsync(request, cancellationToken),
            "dns" => await RunDnsAsync(request, cancellationToken),
            "traceroute" => await RunTracerouteAsync(request, cancellationToken),
            _ => new NetworkTestResult
            {
                TestName = $"{request.TestType} {request.Target}",
                TestType = request.TestType,
                Source = "host",
                Target = request.Target,
                Success = false,
                Summary = $"Unsupported host test type '{request.TestType}'",
                ExecutedAt = DateTimeOffset.UtcNow
            }
        };
    }

    private static async Task<NetworkTestResult> RunPingAsync(DiagnosticRequest request, CancellationToken ct)
    {
        var count = Math.Clamp(request.Count, 1, 10);
        var received = 0;
        var latencies = new List<double>();
        var raw = new StringBuilder();

        try
        {
            using var ping = new Ping();
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var reply = await ping.SendPingAsync(request.Target, TimeSpan.FromMilliseconds(request.TimeoutMs), cancellationToken: ct);
                if (reply.Status == IPStatus.Success)
                {
                    received++;
                    latencies.Add(reply.RoundtripTime);
                    raw.AppendLine($"seq={i + 1} from={reply.Address} time={reply.RoundtripTime}ms ttl={reply.Options?.Ttl}");
                }
                else
                {
                    raw.AppendLine($"seq={i + 1} status={reply.Status}");
                }
            }

            var loss = Math.Round((count - received) / (double)count * 100.0, 1);
            var avg = latencies.Count > 0 ? Math.Round(latencies.Average(), 2) : 0;
            var ok = received > 0;
            return new NetworkTestResult
            {
                TestName = $"Ping {request.Target}",
                TestType = "ping",
                Source = "host",
                Target = request.Target,
                Success = ok,
                LatencyMs = avg,
                PacketLossPercent = loss,
                Summary = ok ? $"Ping OK: avg {avg:F2} ms ({received}/{count})" : $"Ping failed: 100% loss ({request.Target})",
                RawOutput = raw.ToString(),
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            return new NetworkTestResult
            {
                TestName = $"Ping {request.Target}",
                TestType = "ping",
                Source = "host",
                Target = request.Target,
                Success = false,
                PacketLossPercent = 100,
                Summary = $"Ping error: {ex.Message}",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
    }

    private static async Task<NetworkTestResult> RunTcpAsync(DiagnosticRequest request, CancellationToken ct)
    {
        var port = request.Port ?? 80;
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(500, request.TimeoutMs));
            await tcp.ConnectAsync(request.Target, port, cts.Token);
            sw.Stop();
            var ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            return new NetworkTestResult
            {
                TestName = $"TCP {request.Target}:{port}",
                TestType = "tcp",
                Source = "host",
                Target = $"{request.Target}:{port}",
                Success = true,
                LatencyMs = ms,
                PacketLossPercent = 0,
                Summary = $"TCP port {port} open ({ms:F2} ms)",
                RawOutput = $"Connected to {request.Target}:{port} in {ms:F2} ms",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new NetworkTestResult
            {
                TestName = $"TCP {request.Target}:{port}",
                TestType = "tcp",
                Source = "host",
                Target = $"{request.Target}:{port}",
                Success = false,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                PacketLossPercent = 100,
                Summary = $"TCP port {port} unreachable: {ex.Message}",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
    }

    private static async Task<NetworkTestResult> RunDnsAsync(DiagnosticRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(request.Target, ct);
            sw.Stop();
            var ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            var list = string.Join(", ", addresses.Select(a => a.ToString()));
            return new NetworkTestResult
            {
                TestName = $"DNS {request.Target}",
                TestType = "dns",
                Source = "host",
                Target = request.Target,
                Success = addresses.Length > 0,
                LatencyMs = ms,
                PacketLossPercent = addresses.Length > 0 ? 0 : 100,
                Summary = $"Resolved {addresses.Length} record(s) in {ms:F2} ms: {list}",
                RawOutput = list,
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new NetworkTestResult
            {
                TestName = $"DNS {request.Target}",
                TestType = "dns",
                Source = "host",
                Target = request.Target,
                Success = false,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                PacketLossPercent = 100,
                Summary = $"DNS lookup failed: {ex.Message}",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
    }

    private static async Task<NetworkTestResult> RunTracerouteAsync(DiagnosticRequest request, CancellationToken ct)
    {
        const int maxHops = 16;
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        var reached = false;

        try
        {
            using var ping = new Ping();
            var buffer = Encoding.ASCII.GetBytes("netwerk-trace");
            for (var ttl = 1; ttl <= maxHops; ttl++)
            {
                ct.ThrowIfCancellationRequested();
                var opts = new PingOptions(ttl, dontFragment: true);
                var reply = await ping.SendPingAsync(request.Target, TimeSpan.FromMilliseconds(Math.Min(request.TimeoutMs, 1500)), buffer, opts, ct);
                if (reply.Status is IPStatus.Success or IPStatus.TtlExpired)
                {
                    sb.AppendLine($"{ttl,2}  {reply.Address}  {reply.RoundtripTime} ms");
                    if (reply.Status == IPStatus.Success)
                    {
                        reached = true;
                        break;
                    }
                }
                else
                {
                    sb.AppendLine($"{ttl,2}  *  ({reply.Status})");
                }
            }

            sw.Stop();
            return new NetworkTestResult
            {
                TestName = $"Traceroute {request.Target}",
                TestType = "traceroute",
                Source = "host",
                Target = request.Target,
                Success = reached,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                PacketLossPercent = reached ? 0 : 100,
                Summary = reached ? $"Reached {request.Target}" : $"Target not reached within {maxHops} hops",
                RawOutput = sb.ToString(),
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            return new NetworkTestResult
            {
                TestName = $"Traceroute {request.Target}",
                TestType = "traceroute",
                Source = "host",
                Target = request.Target,
                Success = false,
                PacketLossPercent = 100,
                Summary = $"Traceroute failed: {ex.Message}",
                RawOutput = sb.ToString(),
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
    }
}
