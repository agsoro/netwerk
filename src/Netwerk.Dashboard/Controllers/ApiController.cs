using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Netwerk.Core;
using Netwerk.Dashboard.Services;

namespace Netwerk.Dashboard.Controllers;

[ApiController]
[Route("ntwk/api")]
public sealed partial class ApiController : ControllerBase, IActionFilter
{
    private readonly DashboardDataService _data;
    private readonly DashboardAuth _auth;
    private readonly NetwerkConfig _config;
    private readonly ConfigPathHolder _configPath;

    public ApiController(
        DashboardDataService data,
        DashboardAuth auth,
        NetwerkConfig config,
        ConfigPathHolder configPath)
    {
        _data = data;
        _auth = auth;
        _config = config;
        _configPath = configPath;
    }

    private UserIdentityDto CurrentIdentity => _auth.ResolveIdentity(HttpContext);

    private ObjectResult ForbiddenResult() =>
        StatusCode(StatusCodes.Status403Forbidden, new { error = "Forbidden" });

    public void OnActionExecuting(ActionExecutingContext context)
    {
        var path = context.HttpContext.Request.Path.Value ?? string.Empty;
        if (path.EndsWith("/user/identity", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var identity = _auth.ResolveIdentity(context.HttpContext);
        if (!identity.Permissions.GetValueOrDefault("canView"))
        {
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        if (path.EndsWith("/sse", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var apiIdx = Array.FindIndex(segments, s => s.Equals("api", StringComparison.OrdinalIgnoreCase));
        if (apiIdx >= 0 && apiIdx + 1 < segments.Length)
        {
            var moduleSegment = segments[apiIdx + 1];
            if (!_auth.IsModuleEnabled(moduleSegment))
            {
                context.Result = new ObjectResult(new { error = $"Module '{moduleSegment}' is disabled." })
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
            }
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }

    [HttpGet("user/identity")]
    public ActionResult<UserIdentityDto> GetIdentity() => Ok(CurrentIdentity);

    [HttpGet("sse")]
    public async Task StreamEvents(CancellationToken ct)
    {
        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";

        var (id, reader) = _data.Sse.Subscribe();
        try
        {
            await Response.WriteAsync(": connected\n\n", Encoding.UTF8, ct);
            await Response.Body.FlushAsync(ct);

            using var keepAliveTimer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            var readTask = reader.WaitToReadAsync(ct).AsTask();
            var tickTask = keepAliveTimer.WaitForNextTickAsync(ct).AsTask();

            while (!ct.IsCancellationRequested)
            {
                var done = await Task.WhenAny(readTask, tickTask);
                if (done == readTask)
                {
                    if (!await readTask)
                    {
                        break;
                    }

                    while (reader.TryRead(out var msg))
                    {
                        await Response.WriteAsync(msg, Encoding.UTF8, ct);
                    }

                    await Response.Body.FlushAsync(ct);
                    readTask = reader.WaitToReadAsync(ct).AsTask();
                }
                else
                {
                    await tickTask;
                    await Response.WriteAsync(": keep-alive\n\n", Encoding.UTF8, ct);
                    await Response.Body.FlushAsync(ct);
                    tickTask = keepAliveTimer.WaitForNextTickAsync(ct).AsTask();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal client disconnect
        }
        finally
        {
            _data.Sse.Unsubscribe(id);
        }
    }

    [HttpGet("heartbeat")]
    public ActionResult<HeartbeatDto> GetHeartbeat() => Ok(_data.GetHeartbeat());

    [HttpGet("logs")]
    public ActionResult<IReadOnlyList<LogEntry>> GetLogs([FromQuery] string? severity = null, [FromQuery] bool includeDebug = false, [FromQuery] int limit = 200)
    {
        LogSeverity? min = Enum.TryParse<LogSeverity>(severity, ignoreCase: true, out var parsed) ? parsed : null;
        return Ok(Log.Buffer.GetEntries(min, includeDebug, limit));
    }

    [HttpGet("audit")]
    public ActionResult<IReadOnlyList<AuditLogEntry>> GetAuditLogs([FromQuery] int limit = 100)
    {
        var perms = CurrentIdentity.Permissions;
        if (!perms.GetValueOrDefault("canEditConfig") && !perms.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        return Ok(_data.Audit.GetRecent(limit));
    }

    [HttpGet("search")]
    public ActionResult<GlobalSearchResultDto> SearchFleet([FromQuery] string q = "", [FromQuery] int limit = 25) =>
        Ok(_data.SearchFleet(q, limit));

    [HttpGet("alarms")]
    public ActionResult<IReadOnlyList<AlarmRecord>> GetAlarms([FromQuery] bool includeCleared = true, [FromQuery] int limit = 200) =>
        Ok(_data.Alarms.GetAlarms(includeCleared, limit));

    [HttpPost("alarms/{id:long}/ack")]
    public IActionResult AckAlarm(long id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canAckAlarm"))
        {
            return ForbiddenResult();
        }

        if (!_data.Alarms.Acknowledge(id, idt.User))
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "ack_alarm", id.ToString(), "Acknowledged alarm");
        _data.Sse.Broadcast("alarm_acked", new { id, by = idt.User });
        return Ok(new { ok = true });
    }

    [HttpPost("alarms/{id:long}/clear")]
    public IActionResult ClearAlarm(long id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canAckAlarm"))
        {
            return ForbiddenResult();
        }

        if (!_data.Alarms.ClearById(id))
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "clear_alarm", id.ToString(), "Cleared alarm");
        _data.Sse.Broadcast("alarm_cleared", new { id });
        return Ok(new { ok = true });
    }

    private NetwerkConfig ToSafeConfigDto() => new()
    {
        Server = _config.Server,
        Modules = _config.Modules,
        Polling = _config.Polling,
        InfluxDb = new InfluxDbConfig
        {
            Enabled = _config.InfluxDb.Enabled,
            Url = _config.InfluxDb.Url,
            Org = _config.InfluxDb.Org,
            Bucket = _config.InfluxDb.Bucket,
            Token = string.Empty,
            BatchSize = _config.InfluxDb.BatchSize,
            FlushIntervalSeconds = _config.InfluxDb.FlushIntervalSeconds
        },
        TestingSeed = _config.TestingSeed
    };

    [HttpGet("config")]
    public ActionResult<NetwerkConfig> GetConfig()
    {
        if (!CurrentIdentity.Permissions.GetValueOrDefault("canEditConfig"))
        {
            return ForbiddenResult();
        }

        return Ok(ToSafeConfigDto());
    }

    [HttpPut("config")]
    public IActionResult UpdateConfig([FromBody] NetwerkConfig updated)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canEditConfig"))
        {
            return ForbiddenResult();
        }

        var errors = ConfigValidator.Validate(updated);
        if (errors.Count > 0)
        {
            return BadRequest(new { error = string.Join("; ", errors), errors });
        }

        if (string.IsNullOrWhiteSpace(updated.InfluxDb.Token))
        {
            updated.InfluxDb.Token = _config.InfluxDb.Token;
        }

        var influxChanged =
            _config.InfluxDb.Enabled != updated.InfluxDb.Enabled ||
            !string.Equals(_config.InfluxDb.Url, updated.InfluxDb.Url, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_config.InfluxDb.Org, updated.InfluxDb.Org, StringComparison.Ordinal) ||
            !string.Equals(_config.InfluxDb.Bucket, updated.InfluxDb.Bucket, StringComparison.Ordinal) ||
            !string.Equals(_config.InfluxDb.Token, updated.InfluxDb.Token, StringComparison.Ordinal);
        if (influxChanged)
        {
            _data.ConfigRestartRequired = true;
        }

        _config.Modules = updated.Modules;
        _config.Polling = updated.Polling;
        _config.InfluxDb = updated.InfluxDb;

        if (!string.IsNullOrWhiteSpace(_configPath.Path))
        {
            try
            {
                var json = JsonSerializer.Serialize(_config, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                System.IO.File.WriteAllText(_configPath.Path, json);
            }
            catch (Exception ex)
            {
                Log.Warning("Config", $"Could not persist config file {_configPath.Path} (may be read-only mount): {ex.Message}");
            }
        }

        _data.Audit.Record(idt.User, "update_config", "netwerk.json", "Updated bootstrap config");
        return Ok(ToSafeConfigDto());
    }

    [HttpPost("discover")]
    public async Task<ActionResult<IReadOnlyList<DiscoveredHostDto>>> DiscoverSubnet([FromBody] DiscoverRequest request, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        try
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in _data.GetDeviceStates())
            {
                if (!string.IsNullOrWhiteSpace(st.Device.Host))
                {
                    existing.Add(st.Device.Host);
                }

                foreach (var ip in st.IpAddresses)
                {
                    if (!string.IsNullOrWhiteSpace(ip.IpAddress))
                    {
                        existing.Add(ip.IpAddress);
                    }
                }
            }

            var hosts = await _data.Scanner.ScanCidrAsync(request.Cidr, existing, ct, request.SnmpCommunity ?? "public");
            _data.Audit.Record(idt.User, "subnet_discover", request.Cidr, $"Found {hosts.Count} host(s)");
            return Ok(hosts);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("discover/autocrawl")]
    public async Task<ActionResult<AutoCrawlResultDto>> AutoCrawl([FromBody] AutoCrawlRequest? request, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        try
        {
            var res = await _data.RunAutoCrawlAsync(
                idt.User,
                ct,
                explicitSubnets: request?.Subnets,
                autoAddDevices: request?.AutoAddDevices ?? true,
                snmpCommunity: request?.SnmpCommunity);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    public sealed record DiscoverRequest(string Cidr, string? SnmpCommunity = "public");
    public sealed record AutoCrawlRequest(List<string>? Subnets = null, bool AutoAddDevices = true, string? SnmpCommunity = null);
}
