using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Netwerk.Core;
using Netwerk.Storage;

namespace Netwerk.Dashboard.Controllers;

public sealed partial class ApiController
{
    [HttpGet("tests")]
    public IActionResult GetTests([FromQuery] int resultLimit = 100) => Ok(new
    {
        definitions = _data.Tests.GetDefinitions(),
        results = _data.Tests.GetRecentResults(limit: resultLimit)
    });

    [HttpPost("tests")]
    public ActionResult<NetworkTestDefinition> UpsertTest([FromBody] NetworkTestDefinition def)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canRunTests"))
        {
            return ForbiddenResult();
        }

        if (string.IsNullOrWhiteSpace(def.Name) || string.IsNullOrWhiteSpace(def.Target))
        {
            return BadRequest(new { error = "Test name and target are required." });
        }

        var saved = _data.Tests.UpsertDefinition(def);
        _data.Audit.Record(idt.User, "upsert_test", saved.Name, $"{saved.TestType} {saved.Source}->{saved.Target}");
        return Ok(saved);
    }

    [HttpDelete("tests/{id}")]
    public IActionResult DeleteTest(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canRunTests"))
        {
            return ForbiddenResult();
        }

        if (!_data.Tests.DeleteDefinition(id))
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "delete_test", id, "Deleted synthetic test definition");
        return Ok(new { ok = true });
    }

    [HttpPost("tests/run")]
    public async Task<ActionResult<NetworkTestResult>> RunAdHocTest([FromBody] AdHocTestRequest req, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canRunTests"))
        {
            return ForbiddenResult();
        }

        if (string.IsNullOrWhiteSpace(req.Target))
        {
            return BadRequest(new { error = "Target is required." });
        }

        var result = await _data.RunAdHocDiagnosticAsync(
            req.Source ?? "host",
            new DiagnosticRequest(req.TestType, req.Target, req.Port, req.Count ?? 3, req.TimeoutMs ?? 3000),
            idt.User,
            ct);
        return Ok(result);
    }

    [HttpPost("tests/{id}/run")]
    public async Task<ActionResult<NetworkTestResult>> RunScheduledTest(string id, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canRunTests"))
        {
            return ForbiddenResult();
        }

        var result = await _data.RunScheduledTestAsync(id, idt.User, ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("backups")]
    public ActionResult<IReadOnlyList<ConfigSnapshot>> GetBackups(
        [FromQuery] string? deviceId = null,
        [FromQuery] int limit = 100,
        [FromQuery] string? configType = null) =>
        Ok(_data.Backups.GetBackups(deviceId, limit, includeContent: false, configType: configType));

    [HttpGet("backups/{id:long}")]
    public ActionResult<ConfigSnapshot> GetBackup(long id)
    {
        var snap = _data.Backups.GetBackup(id);
        return snap is null ? NotFound() : Ok(snap);
    }

    [HttpGet("backups/diff")]
    public ActionResult<IReadOnlyList<ConfigDiffLine>> DiffBackups([FromQuery] long leftId, [FromQuery] long rightId)
    {
        var left = _data.Backups.GetBackup(leftId);
        var right = _data.Backups.GetBackup(rightId);
        if (left is null || right is null)
        {
            return NotFound(new { error = "One or both backup revisions were not found." });
        }

        return Ok(ConfigBackupStore.ComputeDiff(left.Content, right.Content));
    }

    [HttpPost("devices/{id}/backups")]
    public async Task<IActionResult> TriggerBackup(string id, CancellationToken ct)
    {
        if (!_auth.IsModuleEnabled("backups"))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Module 'backups' is disabled." });
        }

        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canBackupConfig"))
        {
            return ForbiddenResult();
        }

        var (snapshot, changed, error) = await _data.CaptureBackupAsync(id, idt.User, ct);
        if (error is not null)
        {
            return BadRequest(new { error });
        }

        return Ok(new { snapshot, changed });
    }

    [HttpGet("dashboards")]
    public ActionResult<IReadOnlyList<DashboardLayout>> GetDashboards() => Ok(_data.Dashboards.GetAll());

    [HttpPost("dashboards")]
    public ActionResult<DashboardLayout> SaveDashboard([FromBody] DashboardLayout layout)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canEditDashboard"))
        {
            return ForbiddenResult();
        }

        var saved = _data.Dashboards.Upsert(layout);
        _data.Audit.Record(idt.User, "save_dashboard", saved.Name, $"{saved.Widgets.Count} widget(s)");
        return Ok(saved);
    }

    [HttpDelete("dashboards/{id}")]
    public IActionResult DeleteDashboard(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canEditDashboard"))
        {
            return ForbiddenResult();
        }

        if (!_data.Dashboards.Delete(id))
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "delete_dashboard", id, "Deleted custom dashboard");
        return Ok(new { ok = true });
    }

    [HttpGet("telemetry")]
    public async Task<ActionResult<IReadOnlyList<TelemetryPointDto>>> GetTelemetry(
        [FromQuery] string? deviceId = null,
        [FromQuery] string? measurement = null,
        [FromQuery] string? field = null,
        [FromQuery] string? tag = null,
        [FromQuery] int limit = 200,
        CancellationToken ct = default) =>
        Ok(await _data.Telemetry.QueryRecentAsync(deviceId, measurement, field, tag, limit, ct));

    public sealed record AdHocTestRequest(string TestType, string Target, string? Source = "host", int? Port = null, int? Count = 3, int? TimeoutMs = 3000);
}
