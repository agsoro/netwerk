using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Netwerk.Core;

namespace Netwerk.Dashboard.Controllers;

public sealed partial class ApiController
{
    [HttpGet("devices")]
    public IActionResult GetDevices(
        [FromQuery] bool summary = false,
        [FromQuery] string? site = null,
        [FromQuery] string? status = null,
        [FromQuery] string? vendor = null,
        [FromQuery] string? q = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        if (summary)
        {
            if (page.HasValue)
            {
                return Ok(_data.GetDeviceSummariesPaged(site, status, vendor, q, page.Value, pageSize ?? 50));
            }

            return Ok(_data.GetDeviceSummaries(site, status, vendor, q));
        }

        return Ok(_data.GetDeviceStates());
    }

    [HttpGet("devices/{id}")]
    public ActionResult<DeviceRuntimeState> GetDevice(string id)
    {
        var st = _data.GetDeviceState(id);
        return st is null ? NotFound() : Ok(st);
    }

    [HttpGet("devices/{id}/interfaces")]
    public ActionResult<IReadOnlyList<DeviceInterface>> GetDeviceInterfaces(string id)
    {
        var st = _data.GetDeviceState(id);
        return st is null ? NotFound() : Ok(st.Interfaces);
    }

    [HttpPost("devices")]
    public ActionResult<ManagedDevice> CreateOrUpdateDevice([FromBody] ManagedDevice device)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (string.IsNullOrWhiteSpace(device.Name) || string.IsNullOrWhiteSpace(device.Host))
        {
            return BadRequest(new { error = "Device name and host are required." });
        }

        var saved = _data.Inventory.UpsertDevice(device);
        _data.ClearAuthBlock(saved.Id);
        _data.InvalidateComputedCaches();
        _data.Audit.Record(idt.User, "upsert_device", saved.Name, $"Host={saved.Host}, Driver={saved.DriverType}");
        _data.Sse.Broadcast("device", new { id = saved.Id, name = saved.Name, action = "upsert" });
        return Ok(saved);
    }

    [HttpDelete("devices/{id}")]
    public IActionResult DeleteDevice(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        var removed = _data.Inventory.DeleteDevice(id);
        _data.RemoveDeviceState(id);
        if (!removed)
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "delete_device", id, "Deleted device");
        _data.Sse.Broadcast("device", new { id, action = "delete" });
        return Ok(new { ok = true });
    }

    [HttpDelete("devices")]
    public IActionResult ClearAllDevices()
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canEditConfig") || !idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        var (devicesRemoved, linksRemoved) = _data.ClearAllDevices();
        _data.Audit.Record(
            idt.User,
            "clear_all_devices",
            "inventory",
            $"Cleared {devicesRemoved} device(s) and {linksRemoved} manual link(s)");
        return Ok(new { ok = true, devicesRemoved, linksRemoved });
    }

    [HttpPost("devices/{id}/poll")]
    public async Task<ActionResult<DeviceRuntimeState>> PollDevice(string id, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canRunTests"))
        {
            return ForbiddenResult();
        }

        var st = await _data.PollDeviceAsync(id, ct, isManual: true);
        if (st is null)
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "poll_device", st.Device.Name, st.IsOnline ? $"Online ({st.LatencyMs:F1} ms)" : (st.LastError ?? "Offline"), st.IsOnline);
        return Ok(st);
    }

    [HttpGet("firmware")]
    public ActionResult<FirmwareOverviewDto> GetFirmwareOverview() => Ok(_data.GetFirmwareOverview());

    [HttpGet("hierarchy")]
    public ActionResult<HierarchyOverviewDto> GetHierarchyOverview(
        [FromQuery] string? site = null,
        [FromQuery] int? vlan = null,
        [FromQuery] string? q = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null) =>
        Ok(_data.GetHierarchyOverview(site, vlan, q, page, pageSize));

    [HttpGet("locations")]
    public ActionResult<IReadOnlyList<NetworkLocation>> GetLocations() => Ok(_data.Inventory.GetLocations());

    [HttpPost("locations")]
    public ActionResult<NetworkLocation> UpsertLocation([FromBody] NetworkLocation location)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (string.IsNullOrWhiteSpace(location.Name))
        {
            return BadRequest(new { error = "Location name is required." });
        }

        var saved = _data.Inventory.UpsertLocation(location);
        _data.InvalidateComputedCaches();
        _data.Audit.Record(idt.User, "upsert_location", saved.Name, $"Type={saved.LocationType}");
        return Ok(saved);
    }

    [HttpDelete("locations/{id}")]
    public ActionResult DeleteLocation(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (!_data.Inventory.DeleteLocation(id))
        {
            return NotFound();
        }

        _data.InvalidateComputedCaches();
        _data.Audit.Record(idt.User, "delete_location", id, "Deleted location metadata");
        return Ok(new { ok = true });
    }

    [HttpPost("devices/{id}/write")]
    public async Task<ActionResult<DeviceChangeResult>> WriteDevice(string id, [FromBody] DeviceChangeRequest request, CancellationToken ct)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canWriteDevice"))
        {
            return ForbiddenResult();
        }

        var res = await _data.ApplyWriteBackAsync(id, request, idt.User, ct);
        return StatusCode(StatusCodes.Status501NotImplemented, res);
    }

    [HttpGet("credentials")]
    public ActionResult<IReadOnlyList<CredentialProfileSummaryDto>> GetCredentials()
    {
        var perms = CurrentIdentity.Permissions;
        if (!perms.GetValueOrDefault("canManageInventory") && !perms.GetValueOrDefault("canEditConfig"))
        {
            return ForbiddenResult();
        }

        var list = _data.Inventory.GetCredentialProfiles().Select(c => new CredentialProfileSummaryDto
        {
            Id = c.Id,
            Name = c.Name,
            Protocol = c.Protocol,
            SnmpUsername = c.SnmpUsername,
            SnmpAuthProtocol = c.SnmpAuthProtocol,
            SnmpPrivProtocol = c.SnmpPrivProtocol,
            SshUsername = c.SshUsername,
            HasSnmpCommunity = !string.IsNullOrEmpty(c.SnmpCommunity),
            HasSnmpAuthPassword = !string.IsNullOrEmpty(c.SnmpAuthPassword),
            HasSnmpPrivPassword = !string.IsNullOrEmpty(c.SnmpPrivPassword),
            HasSshPassword = !string.IsNullOrEmpty(c.SshPassword),
            HasSshPrivateKey = !string.IsNullOrEmpty(c.SshPrivateKeyPem),
            UpdatedAt = c.UpdatedAt
        }).ToList();

        return Ok(list);
    }

    [HttpPost("credentials")]
    public ActionResult<CredentialProfileSummaryDto> UpsertCredential([FromBody] CredentialProfile profile)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            return BadRequest(new { error = "Credential profile name is required." });
        }

        var saved = _data.Inventory.UpsertCredentialProfile(profile);
        _data.ClearAuthBlocksForCredential(saved.Id);
        _data.Audit.Record(idt.User, "upsert_credential", saved.Name, $"Protocol={saved.Protocol}");
        return Ok(new CredentialProfileSummaryDto
        {
            Id = saved.Id,
            Name = saved.Name,
            Protocol = saved.Protocol,
            SnmpUsername = saved.SnmpUsername,
            SnmpAuthProtocol = saved.SnmpAuthProtocol,
            SnmpPrivProtocol = saved.SnmpPrivProtocol,
            SshUsername = saved.SshUsername,
            HasSnmpCommunity = !string.IsNullOrEmpty(saved.SnmpCommunity),
            HasSnmpAuthPassword = !string.IsNullOrEmpty(saved.SnmpAuthPassword),
            HasSnmpPrivPassword = !string.IsNullOrEmpty(saved.SnmpPrivPassword),
            HasSshPassword = !string.IsNullOrEmpty(saved.SshPassword),
            HasSshPrivateKey = !string.IsNullOrEmpty(saved.SshPrivateKeyPem),
            UpdatedAt = saved.UpdatedAt
        });
    }

    [HttpDelete("credentials/{id}")]
    public IActionResult DeleteCredential(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (!_data.Inventory.DeleteCredentialProfile(id))
        {
            return NotFound();
        }

        _data.Audit.Record(idt.User, "delete_credential", id, "Deleted credential profile");
        return Ok(new { ok = true });
    }

    [HttpGet("vlans")]
    public ActionResult<IReadOnlyList<VlanMatrixRow>> GetVlans([FromQuery] string? site = null) =>
        Ok(_data.GetVlanMatrix(site));

    [HttpGet("networks")]
    public ActionResult<NetworksOverviewDto> GetNetworks() => Ok(_data.GetNetworksOverview());

    [HttpGet("topology")]
    public ActionResult<TopologyGraphDto> GetTopology(
        [FromQuery] string? site = null,
        [FromQuery] int? vlan = null,
        [FromQuery] bool includeHosts = true,
        [FromQuery] bool clusterSites = false) =>
        Ok(_data.GetTopologyGraph(site, vlan, includeHosts, clusterSites));

    [HttpGet("topology/path")]
    public ActionResult<TopologyPathResponseDto> TraceTopologyPath(
        [FromQuery] string from = "",
        [FromQuery] string to = "",
        [FromQuery] int? vlan = null,
        [FromQuery] int maxPaths = 3)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
        {
            return BadRequest(new { error = "Both 'from' and 'to' query parameters are required." });
        }

        return Ok(_data.TraceTopologyPath(from, to, vlan, Math.Clamp(maxPaths, 1, 5)));
    }

    [HttpGet("topology/positions")]
    public ActionResult<IReadOnlyList<TopologyNodePosition>> GetTopologyPositions([FromQuery] string viewKey = "default") =>
        Ok(_data.Inventory.GetTopologyPositions(viewKey));

    [HttpPut("topology/positions")]
    public IActionResult SaveTopologyPositions([FromBody] List<TopologyNodePosition> positions, [FromQuery] string? viewKey = null)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory") && !idt.Permissions.GetValueOrDefault("canEditDashboard"))
        {
            return ForbiddenResult();
        }

        if (positions is null)
        {
            return BadRequest(new { error = "Positions payload is required." });
        }

        if (!string.IsNullOrWhiteSpace(viewKey))
        {
            foreach (var p in positions)
            {
                if (string.IsNullOrWhiteSpace(p.ViewKey))
                {
                    p.ViewKey = viewKey;
                }
            }
        }

        _data.Inventory.UpsertTopologyPositions(positions);
        return Ok(new { ok = true, count = positions.Count });
    }

    [HttpPost("topology/links")]
    public ActionResult<ManualTopologyLink> AddTopologyLink([FromBody] ManualTopologyLink link)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (link is null || string.IsNullOrWhiteSpace(link.SourceDeviceId) || string.IsNullOrWhiteSpace(link.TargetDeviceId))
        {
            return BadRequest(new { error = "Source and target device IDs are required." });
        }

        var saved = _data.Inventory.AddManualTopologyLink(link);
        _data.InvalidateComputedCaches();
        _data.Audit.Record(idt.User, "add_topology_link", saved.Id, $"{saved.SourceDeviceId} -> {saved.TargetDeviceId}");
        return Ok(saved);
    }

    [HttpDelete("topology/links/{id}")]
    public IActionResult DeleteTopologyLink(string id)
    {
        var idt = CurrentIdentity;
        if (!idt.Permissions.GetValueOrDefault("canManageInventory"))
        {
            return ForbiddenResult();
        }

        if (!_data.Inventory.DeleteManualTopologyLink(id))
        {
            return NotFound();
        }

        _data.InvalidateComputedCaches();
        _data.Audit.Record(idt.User, "delete_topology_link", id, "Deleted manual topology link");
        return Ok(new { ok = true });
    }
}
