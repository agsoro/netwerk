using System.Collections.Concurrent;
using Netwerk.Core;
using Netwerk.Drivers;
using Netwerk.Storage;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    private readonly NetwerkConfig _config;
    private readonly InventoryStore _inventory;
    private readonly AlarmStore _alarms;
    private readonly ConfigBackupStore _backups;
    private readonly TestStore _tests;
    private readonly AuditLogStore _audit;
    private readonly DashboardStore _dashboards;
    private readonly TelemetryStore _telemetry;
    private readonly DeviceDriverFactory _driverFactory;
    private readonly HostDiagnosticRunner _hostDiagnostics;
    private readonly NetworkScanService _scanner;
    private readonly SseHub _sse;

    private readonly ConcurrentDictionary<string, DeviceRuntimeState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastTestRun = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _snapshotLock = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _totalPolls;
    private DateTimeOffset? _lastPollCycleAt;

    public InventoryStore Inventory => _inventory;
    public AlarmStore Alarms => _alarms;
    public ConfigBackupStore Backups => _backups;
    public TestStore Tests => _tests;
    public AuditLogStore Audit => _audit;
    public DashboardStore Dashboards => _dashboards;
    public TelemetryStore Telemetry => _telemetry;
    public NetworkScanService Scanner => _scanner;
    public SseHub Sse => _sse;

    public DashboardDataService(
        NetwerkConfig config,
        InventoryStore inventory,
        AlarmStore alarms,
        ConfigBackupStore backups,
        TestStore tests,
        AuditLogStore audit,
        DashboardStore dashboards,
        TelemetryStore telemetry,
        DeviceDriverFactory driverFactory,
        HostDiagnosticRunner hostDiagnostics,
        NetworkScanService scanner,
        SseHub sse)
    {
        _config = config;
        _inventory = inventory;
        _alarms = alarms;
        _backups = backups;
        _tests = tests;
        _audit = audit;
        _dashboards = dashboards;
        _telemetry = telemetry;
        _driverFactory = driverFactory;
        _hostDiagnostics = hostDiagnostics;
        _scanner = scanner;
        _sse = sse;

        HydrateFromStorage();
        Log.Buffer.OnEntryAdded += entry => _sse.Broadcast("log", entry);
    }

    private void HydrateFromStorage()
    {
        foreach (var device in _inventory.GetDevices())
        {
            var (ifaces, vlans, neighbors) = _inventory.GetDeviceSnapshot(device.Id);
            _states[device.Id] = new DeviceRuntimeState
            {
                Device = device,
                Interfaces = ifaces,
                Vlans = vlans,
                Neighbors = neighbors,
                InterfaceCount = ifaces.Count,
                InterfacesUp = ifaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase)),
                VlanCount = vlans.Select(v => v.VlanId).Distinct().Count()
            };
        }
    }

    public IReadOnlyList<DeviceRuntimeState> GetDeviceStates()
    {
        lock (_snapshotLock)
        {
            var devices = _inventory.GetDevices();
            var list = new List<DeviceRuntimeState>(devices.Count);
            foreach (var d in devices)
            {
                if (_states.TryGetValue(d.Id, out var st))
                {
                    st.Device = d;
                    list.Add(st);
                }
                else
                {
                    var fresh = new DeviceRuntimeState { Device = d };
                    _states[d.Id] = fresh;
                    list.Add(fresh);
                }
            }

            return list;
        }
    }

    public DeviceRuntimeState? GetDeviceState(string deviceId)
    {
        var dev = _inventory.GetDevice(deviceId);
        if (dev is null)
        {
            return null;
        }

        var st = _states.GetOrAdd(deviceId, _ => new DeviceRuntimeState { Device = dev });
        st.Device = dev;
        return st;
    }

    public void RemoveDeviceState(string deviceId) => _states.TryRemove(deviceId, out _);

    public (int DevicesRemoved, int LinksRemoved) ClearAllDevices()
    {
        var result = _inventory.ClearAllDevicesAndLinks();
        _states.Clear();
        _sse.Broadcast("device", new { cleared = true });
        return result;
    }

    public async Task<DeviceRuntimeState?> PollDeviceAsync(string deviceId, CancellationToken ct)
    {
        var device = _inventory.GetDevice(deviceId);
        if (device is null)
        {
            return null;
        }

        var creds = _inventory.GetCredentialProfile(device.CredentialProfileId);
        var driver = _driverFactory.CreateDriver(device.DriverType, device.VendorProfile);
        var poll = await driver.PollAsync(device, creds, ct);

        Interlocked.Increment(ref _totalPolls);

        var caps = driver.GetCapabilities();
        var prev = _states.GetValueOrDefault(device.Id);

        if (poll.IsOnline && !string.IsNullOrWhiteSpace(poll.ReportedName))
        {
            var reportedName = poll.ReportedName.Trim();
            var isMikroTik = device.VendorProfile.Equals("mikrotik-routeros", StringComparison.OrdinalIgnoreCase) ||
                             device.VendorProfile.Equals("mikrotik", StringComparison.OrdinalIgnoreCase) ||
                             (poll.SysDescr?.Contains("RouterOS", StringComparison.OrdinalIgnoreCase) ?? false) ||
                             (poll.SysDescr?.Contains("MikroTik", StringComparison.OrdinalIgnoreCase) ?? false);
            var isFactoryDefaultMikroTik = reportedName.Equals("MikroTik", StringComparison.OrdinalIgnoreCase);

            var shouldUpdateName = isMikroTik
                ? (!isFactoryDefaultMikroTik || IsGenericDeviceName(device.Name, device.Host))
                : IsGenericDeviceName(device.Name, device.Host);

            if (shouldUpdateName && !device.Name.Equals(reportedName, StringComparison.Ordinal))
            {
                device.Name = reportedName;
                _inventory.UpsertDevice(device);
                foreach (var v in poll.Vlans)
                {
                    v.DeviceName = reportedName;
                }
            }
        }

        var state = new DeviceRuntimeState
        {
            Device = device,
            IsOnline = poll.IsOnline,
            LatencyMs = poll.LatencyMs,
            SysDescr = poll.SysDescr ?? prev?.SysDescr,
            Model = poll.Model ?? prev?.Model,
            FirmwareVersion = poll.FirmwareVersion ?? prev?.FirmwareVersion,
            UptimeSeconds = poll.Uptime.HasValue ? (long)poll.Uptime.Value.TotalSeconds : prev?.UptimeSeconds,
            CpuLoadPercent = poll.CpuLoadPercent ?? prev?.CpuLoadPercent,
            MemoryUsagePercent = poll.MemoryUsagePercent ?? prev?.MemoryUsagePercent,
            TemperatureCelsius = poll.TemperatureCelsius ?? prev?.TemperatureCelsius,
            Interfaces = (poll.IsOnline && caps.SupportsInterfaces) || poll.Interfaces.Count > 0 ? poll.Interfaces : (prev?.Interfaces ?? []),
            Vlans = (poll.IsOnline && caps.SupportsVlans) || poll.Vlans.Count > 0 ? poll.Vlans : (prev?.Vlans ?? []),
            Neighbors = poll.Neighbors.Count > 0 ? poll.Neighbors : (prev?.Neighbors ?? []),
            MacTable = poll.MacTable.Count > 0 ? poll.MacTable : (prev?.MacTable ?? []),
            ArpTable = poll.ArpTable.Count > 0 ? poll.ArpTable : (prev?.ArpTable ?? []),
            IpAddresses = poll.IpAddresses.Count > 0 ? poll.IpAddresses : (prev?.IpAddresses ?? []),
            ProxmoxGuests = poll.ProxmoxGuests.Count > 0 ? poll.ProxmoxGuests : (prev?.ProxmoxGuests ?? []),
            DhcpHosts = poll.DhcpHosts.Count > 0 ? poll.DhcpHosts : (prev?.DhcpHosts ?? []),
            ExtendedProperties = poll.ExtendedProperties.Count > 0 ? poll.ExtendedProperties : (prev?.ExtendedProperties ?? []),
            LastPolledAt = poll.PolledAt,
            LastError = poll.Error
        };

        state.InterfaceCount = state.Interfaces.Count;
        state.InterfacesUp = state.Interfaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase));
        state.VlanCount = state.Vlans.Select(v => v.VlanId).Distinct().Count();

        _states[device.Id] = state;

        if (poll.IsOnline && (caps.SupportsInterfaces || poll.Interfaces.Count > 0 || poll.Vlans.Count > 0 || poll.Neighbors.Count > 0))
        {
            _inventory.SaveDeviceSnapshot(device.Id, state.Interfaces, state.Vlans, state.Neighbors);
        }

        EnrichInventoryFromDhcpHosts();
        CorrelateProxmoxVms();
        DeduplicateSecondaryIpDevices();
        EvaluateAlarms(device, state, prev);
        await _telemetry.WriteDeviceMetricsAsync(poll, ct);
        _sse.Broadcast("device", state);

        return state;
    }

    public void CorrelateProxmoxVms()
    {
        var allStates = GetDeviceStates();
        var pveStates = allStates.Where(s => s.ProxmoxGuests.Count > 0).ToList();
        if (pveStates.Count == 0)
        {
            return;
        }

        // Build fleet IP -> MACs map from ARP tables for matching ping/SSH-only VM devices
        var arpMacsByIp = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in allStates)
        {
            foreach (var arp in st.ArpTable)
            {
                if (string.IsNullOrWhiteSpace(arp.IpAddress) || string.IsNullOrWhiteSpace(arp.MacAddress))
                {
                    continue;
                }

                if (!arpMacsByIp.TryGetValue(arp.IpAddress, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    arpMacsByIp[arp.IpAddress] = set;
                }

                set.Add(arp.MacAddress);
            }
        }

        // Build fleet VLAN name lookup so synthesized VM VLANs get human-readable names (e.g. from OPNsense/switches)
        var vlanNameLookup = new Dictionary<int, string>();
        foreach (var st in allStates)
        {
            foreach (var v in st.Vlans)
            {
                if (v.VlanId > 0 && !string.IsNullOrWhiteSpace(v.VlanName) &&
                    !v.VlanName.Equals($"VLAN {v.VlanId}", StringComparison.OrdinalIgnoreCase))
                {
                    vlanNameLookup.TryAdd(v.VlanId, v.VlanName);
                }
            }
        }

        foreach (var pve in pveStates)
        {
            var detectedClusterName = pve.ExtendedProperties.GetValueOrDefault("proxmoxClusterName");
            var clusterLocation = !IsGenericSite(pve.Device.Site)
                ? pve.Device.Site.Trim()
                : !string.IsNullOrWhiteSpace(detectedClusterName)
                    ? detectedClusterName.Trim()
                    : pve.Device.Name;

            // Ensure the Proxmox cluster location exists with type "proxmox-cluster" if not already defined
            var existingLocs = _inventory.GetLocations();
            if (!existingLocs.Any(l => l.Name.Equals(clusterLocation, StringComparison.OrdinalIgnoreCase)))
            {
                _inventory.UpsertLocation(new NetworkLocation
                {
                    Name = clusterLocation,
                    LocationType = "proxmox-cluster",
                    Description = $"Proxmox VE cluster/host ({pve.Device.Name})"
                });
            }

            // If the Proxmox host itself still has a generic site, move it into its cluster location alongside its VMs
            if (IsGenericSite(pve.Device.Site) &&
                !pve.Device.Site.Equals(clusterLocation, StringComparison.OrdinalIgnoreCase))
            {
                pve.Device.Site = clusterLocation;
                _inventory.UpsertDevice(pve.Device);
            }

            foreach (var guest in pve.ProxmoxGuests)
            {
                var matched = FindDeviceForProxmoxGuest(guest, allStates, pve.Device.Id, arpMacsByIp);
                if (matched is null)
                {
                    // Resolve IP from guest config/agent, or fleet ARP/DHCP by MAC/hostname
                    var resolvedIp = guest.IpAddresses.FirstOrDefault(ip => !string.IsNullOrWhiteSpace(ip));
                    if (string.IsNullOrWhiteSpace(resolvedIp) && guest.MacAddresses.Count > 0)
                    {
                        var guestMacSet = new HashSet<string>(guest.MacAddresses, StringComparer.OrdinalIgnoreCase);
                        resolvedIp = arpMacsByIp.FirstOrDefault(kv => kv.Value.Any(guestMacSet.Contains)).Key;
                        if (string.IsNullOrWhiteSpace(resolvedIp))
                        {
                            resolvedIp = allStates
                                .SelectMany(s => s.DhcpHosts)
                                .FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.MacAddress) && guestMacSet.Contains(h.MacAddress))
                                ?.IpAddress;
                        }
                    }

                    var autoId = $"pve-{pve.Device.Id}-{guest.Type}-{guest.Vmid}";
                    var hasIp = !string.IsNullOrWhiteSpace(resolvedIp);
                    var created = _inventory.UpsertDevice(new ManagedDevice
                    {
                        Id = autoId,
                        Name = string.IsNullOrWhiteSpace(guest.Name) ? $"{guest.Type}-{guest.Vmid}" : guest.Name,
                        Host = hasIp ? resolvedIp! : (guest.MacAddresses.FirstOrDefault() ?? $"{guest.Type}-{guest.Vmid}"),
                        DriverType = "ping",
                        VendorProfile = "generic-posix",
                        Site = clusterLocation,
                        Tags = ["proxmox-vm", guest.Type],
                        Enabled = hasIp,
                        Notes = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid} on {pve.Device.Name} (node: {guest.Node})"
                    });

                    matched = new DeviceRuntimeState
                    {
                        Device = created,
                        IsOnline = guest.Status.Equals("running", StringComparison.OrdinalIgnoreCase),
                        Model = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid}",
                        LastPolledAt = DateTimeOffset.UtcNow
                    };
                    _states[created.Id] = matched;
                    allStates = [.. allStates, matched];
                }
                else if (!matched.Device.Enabled && guest.IpAddresses.Count > 0 &&
                         matched.Device.Id.StartsWith("pve-", StringComparison.OrdinalIgnoreCase))
                {
                    // Upgrade previously no-IP auto-created VM once an IP is learned
                    matched.Device.Host = guest.IpAddresses[0];
                    matched.Device.Enabled = true;
                    _inventory.UpsertDevice(matched.Device);
                }

                matched.ExtendedProperties["isVirtualMachine"] = "true";
                matched.ExtendedProperties["vmType"] = guest.Type;
                matched.ExtendedProperties["proxmoxVmid"] = guest.Vmid.ToString();
                matched.ExtendedProperties["proxmoxNode"] = guest.Node;
                matched.ExtendedProperties["proxmoxVmStatus"] = guest.Status;
                matched.ExtendedProperties["proxmoxHostId"] = pve.Device.Id;
                matched.ExtendedProperties["proxmoxHostName"] = pve.Device.Name;
                matched.ExtendedProperties["proxmoxCluster"] = clusterLocation;
                if (!matched.Device.Enabled)
                {
                    matched.IsOnline = guest.Status.Equals("running", StringComparison.OrdinalIgnoreCase);
                }
                if (guest.Bridges.Count > 0)
                {
                    matched.ExtendedProperties["proxmoxBridge"] = string.Join(", ", guest.Bridges);
                }

                if (guest.VlanIds.Count > 0)
                {
                    matched.ExtendedProperties["proxmoxVlan"] = string.Join(", ", guest.VlanIds);
                }

                // Automatically place the VM into its Proxmox cluster location if it only has a generic/default site
                if (IsGenericSite(matched.Device.Site) &&
                    !matched.Device.Site.Equals(clusterLocation, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Device.Site = clusterLocation;
                    _inventory.UpsertDevice(matched.Device);
                }

                // Sync virtual NICs, Bridges, MACs, and VLAN tags from the Proxmox VM config onto the VM device (adding, updating, AND pruning deleted NICs)
                {
                    var snapshotChanged = false;
                    var activeNicNames = new HashSet<string>(guest.Nics.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
                    var activeNicMacs = new HashSet<string>(guest.Nics.Select(n => n.MacAddress).Where(m => !string.IsNullOrWhiteSpace(m))!, StringComparer.OrdinalIgnoreCase);

                    // 1. Prune Proxmox-synthesized interfaces that were deleted from the VM config
                    var removedIfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (var i = matched.Interfaces.Count - 1; i >= 0; i--)
                    {
                        var existing = matched.Interfaces[i];
                        var isProxmoxSynthesized = existing.Description?.StartsWith("Proxmox ", StringComparison.OrdinalIgnoreCase) == true;
                        if (!isProxmoxSynthesized)
                        {
                            continue;
                        }

                        var stillPresent = activeNicNames.Contains(existing.Name) ||
                                           (!string.IsNullOrWhiteSpace(existing.MacAddress) && activeNicMacs.Contains(existing.MacAddress));
                        if (!stillPresent)
                        {
                            removedIfNames.Add(existing.Name);
                            matched.Interfaces.RemoveAt(i);
                            snapshotChanged = true;
                        }
                    }

                    if (removedIfNames.Count > 0)
                    {
                        matched.Vlans.RemoveAll(v => removedIfNames.Contains(v.InterfaceName));
                    }

                    // 2. Prune stale proxmox-bridge neighbor links on the Proxmox host for this VM
                    var activeBridgeLinks = guest.Nics
                        .Where(n => !string.IsNullOrWhiteSpace(n.Bridge))
                        .Select(n => $"{n.Bridge}|{n.Name}")
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    pve.Neighbors.RemoveAll(n =>
                        n.Protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(n.RemoteDeviceId, matched.Device.Id, StringComparison.OrdinalIgnoreCase) &&
                        !activeBridgeLinks.Contains($"{n.LocalInterface}|{n.RemoteInterface}"));

                    // 3. Upsert current NICs, MACs, Bridges, VLANs, and proxmox-bridge Topology links
                    var nextIfIdx = matched.Interfaces.Count > 0 ? matched.Interfaces.Max(i => i.IfIndex) + 1 : 1;
                    foreach (var nic in guest.Nics)
                    {
                        var existingIf = matched.Interfaces.FirstOrDefault(i =>
                            i.Name.Equals(nic.Name, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(nic.MacAddress) &&
                             string.Equals(i.MacAddress, nic.MacAddress, StringComparison.OrdinalIgnoreCase)));

                        var desiredOper = guest.Status.Equals("running", StringComparison.OrdinalIgnoreCase) ? "up" : "down";
                        if (existingIf is null)
                        {
                            existingIf = new DeviceInterface
                            {
                                IfIndex = nextIfIdx++,
                                Name = nic.Name,
                                Description = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid} virtual NIC",
                                BridgeName = nic.Bridge,
                                MacAddress = nic.MacAddress,
                                AdminStatus = "up",
                                OperStatus = desiredOper,
                                Pvid = nic.VlanId,
                                UntaggedVlans = nic.VlanId.HasValue ? [nic.VlanId.Value] : []
                            };
                            matched.Interfaces.Add(existingIf);
                            snapshotChanged = true;
                        }
                        else
                        {
                            var isProxmoxSynthesized = existingIf.Description?.StartsWith("Proxmox ", StringComparison.OrdinalIgnoreCase) == true;
                            if ((isProxmoxSynthesized || string.IsNullOrWhiteSpace(existingIf.BridgeName)) &&
                                !string.Equals(existingIf.BridgeName, nic.Bridge, StringComparison.OrdinalIgnoreCase))
                            {
                                existingIf.BridgeName = nic.Bridge;
                                snapshotChanged = true;
                            }

                            if ((isProxmoxSynthesized || string.IsNullOrWhiteSpace(existingIf.MacAddress)) &&
                                !string.Equals(existingIf.MacAddress, nic.MacAddress, StringComparison.OrdinalIgnoreCase))
                            {
                                existingIf.MacAddress = nic.MacAddress;
                                snapshotChanged = true;
                            }

                            if (isProxmoxSynthesized && existingIf.OperStatus != desiredOper)
                            {
                                existingIf.OperStatus = desiredOper;
                                snapshotChanged = true;
                            }

                            if (isProxmoxSynthesized && existingIf.Pvid != nic.VlanId)
                            {
                                existingIf.Pvid = nic.VlanId;
                                existingIf.UntaggedVlans = nic.VlanId.HasValue ? [nic.VlanId.Value] : [];
                                matched.Vlans.RemoveAll(v => v.InterfaceName.Equals(existingIf.Name, StringComparison.OrdinalIgnoreCase));
                                snapshotChanged = true;
                            }
                            else if (!existingIf.Pvid.HasValue && nic.VlanId.HasValue)
                            {
                                existingIf.Pvid = nic.VlanId;
                                if (!existingIf.UntaggedVlans.Contains(nic.VlanId.Value))
                                {
                                    existingIf.UntaggedVlans.Add(nic.VlanId.Value);
                                }

                                snapshotChanged = true;
                            }
                        }

                        if (nic.VlanId.HasValue)
                        {
                            var vid = nic.VlanId.Value;
                            var ifName = existingIf.Name;
                            if (!matched.Vlans.Any(v => v.VlanId == vid && v.InterfaceName.Equals(ifName, StringComparison.OrdinalIgnoreCase)))
                            {
                                matched.Vlans.Add(new PortVlanMembership
                                {
                                    DeviceId = matched.Device.Id,
                                    DeviceName = matched.Device.Name,
                                    VlanId = vid,
                                    VlanName = vlanNameLookup.GetValueOrDefault(vid) ?? $"VLAN {vid}",
                                    InterfaceName = ifName,
                                    Mode = "access",
                                    IsTagged = false,
                                    IsPvid = true,
                                    FrameTypes = "admit-only-untagged-and-priority-tagged"
                                });
                                snapshotChanged = true;
                            }
                        }

                        // Wire Proxmox host bridge (vmbr*) as a virtual L2 switch link to this VM's NIC in Topology
                        if (!string.IsNullOrWhiteSpace(nic.Bridge))
                        {
                            var bridgeName = nic.Bridge!;
                            var existingNbr = pve.Neighbors.FirstOrDefault(n =>
                                n.LocalInterface.Equals(bridgeName, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(n.RemoteDeviceId, matched.Device.Id, StringComparison.OrdinalIgnoreCase) &&
                                n.RemoteInterface.Equals(existingIf.Name, StringComparison.OrdinalIgnoreCase));
                            if (existingNbr is null)
                            {
                                pve.Neighbors.Add(new NeighborLink
                                {
                                    LocalDeviceId = pve.Device.Id,
                                    LocalInterface = bridgeName,
                                    RemoteDeviceId = matched.Device.Id,
                                    RemoteSystemName = matched.Device.Name,
                                    RemoteInterface = existingIf.Name,
                                    RemoteAddress = matched.Device.Host,
                                    RemoteMac = nic.MacAddress,
                                    Protocol = "proxmox-bridge",
                                    VlanId = nic.VlanId
                                });
                            }
                            else
                            {
                                existingNbr.VlanId = nic.VlanId;
                                existingNbr.RemoteMac = nic.MacAddress;
                            }
                        }
                    }

                    if (snapshotChanged)
                    {
                        matched.InterfaceCount = matched.Interfaces.Count;
                        matched.InterfacesUp = matched.Interfaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase));
                        matched.VlanCount = matched.Vlans.Select(v => v.VlanId).Distinct().Count();
                        _inventory.SaveDeviceSnapshot(matched.Device.Id, matched.Interfaces, matched.Vlans, matched.Neighbors);
                    }
                }
            }
        }
    }

    private static bool IsGenericSite(string? site) =>
        string.IsNullOrWhiteSpace(site) ||
        site.Equals("default", StringComparison.OrdinalIgnoreCase) ||
        site.Equals("auto-discovered", StringComparison.OrdinalIgnoreCase);

    private static DeviceRuntimeState? FindDeviceForProxmoxGuest(
        ProxmoxGuestInfo guest,
        IReadOnlyList<DeviceRuntimeState> allStates,
        string pveHostId,
        Dictionary<string, HashSet<string>> arpMacsByIp)
    {
        var guestMacs = new HashSet<string>(guest.MacAddresses, StringComparer.OrdinalIgnoreCase);
        var guestIps = new HashSet<string>(guest.IpAddresses, StringComparer.OrdinalIgnoreCase);
        var guestShortName = guest.Name.Split('.')[0];

        // 1. Match by MAC address (device interfaces or fleet ARP for device.Host)
        if (guestMacs.Count > 0)
        {
            foreach (var st in allStates)
            {
                if (st.Device.Id.Equals(pveHostId, StringComparison.OrdinalIgnoreCase)) continue;
                if (st.Interfaces.Any(i => !string.IsNullOrWhiteSpace(i.MacAddress) && guestMacs.Contains(i.MacAddress)))
                {
                    return st;
                }

                if (arpMacsByIp.TryGetValue(st.Device.Host, out var hostMacs) && hostMacs.Any(guestMacs.Contains))
                {
                    return st;
                }
            }
        }

        // 2. Match by IP address
        if (guestIps.Count > 0)
        {
            foreach (var st in allStates)
            {
                if (st.Device.Id.Equals(pveHostId, StringComparison.OrdinalIgnoreCase)) continue;
                if (guestIps.Contains(st.Device.Host) || st.IpAddresses.Any(ip => guestIps.Contains(ip.IpAddress)))
                {
                    return st;
                }
            }
        }

        // 3. Match by device name / short hostname
        if (!string.IsNullOrWhiteSpace(guest.Name))
        {
            foreach (var st in allStates)
            {
                if (st.Device.Id.Equals(pveHostId, StringComparison.OrdinalIgnoreCase)) continue;
                var devShort = st.Device.Name.Split('.')[0];
                if (st.Device.Name.Equals(guest.Name, StringComparison.OrdinalIgnoreCase) ||
                    devShort.Equals(guestShortName, StringComparison.OrdinalIgnoreCase))
                {
                    return st;
                }
            }
        }

        return null;
    }

    public void EnrichInventoryFromDhcpHosts()
    {
        var allStates = GetDeviceStates();
        var dhcpSources = allStates.Where(s => s.DhcpHosts.Count > 0).ToList();
        if (dhcpSources.Count == 0)
        {
            return;
        }

        var byIp = new Dictionary<string, (DhcpHostEntry Entry, string ServerName)>(StringComparer.OrdinalIgnoreCase);
        var byMac = new Dictionary<string, (DhcpHostEntry Entry, string ServerName)>(StringComparer.OrdinalIgnoreCase);

        foreach (var src in dhcpSources)
        {
            foreach (var h in src.DhcpHosts)
            {
                if (!string.IsNullOrWhiteSpace(h.IpAddress))
                {
                    if (!byIp.TryGetValue(h.IpAddress, out var cur) || (h.IsStatic && !cur.Entry.IsStatic))
                    {
                        byIp[h.IpAddress] = (h, src.Device.Name);
                    }
                }

                if (!string.IsNullOrWhiteSpace(h.MacAddress))
                {
                    if (!byMac.TryGetValue(h.MacAddress, out var cur) || (h.IsStatic && !cur.Entry.IsStatic))
                    {
                        byMac[h.MacAddress] = (h, src.Device.Name);
                    }
                }
            }
        }

        foreach (var st in allStates)
        {
            (DhcpHostEntry Entry, string ServerName)? match = null;
            if (byIp.TryGetValue(st.Device.Host, out var mIp))
            {
                match = mIp;
            }
            else
            {
                foreach (var ip in st.IpAddresses)
                {
                    if (byIp.TryGetValue(ip.IpAddress, out var mIfIp))
                    {
                        match = mIfIp;
                        break;
                    }
                }
            }

            if (match is null)
            {
                foreach (var iface in st.Interfaces)
                {
                    if (!string.IsNullOrWhiteSpace(iface.MacAddress) && byMac.TryGetValue(iface.MacAddress, out var mMac))
                    {
                        match = mMac;
                        break;
                    }
                }
            }

            if (match is null)
            {
                continue;
            }

            var (entry, serverName) = match.Value;
            if (!string.IsNullOrWhiteSpace(entry.Hostname))
            {
                st.ExtendedProperties["dhcpHostname"] = entry.Hostname;
            }

            if (!string.IsNullOrWhiteSpace(entry.Description))
            {
                st.ExtendedProperties["dhcpDescription"] = entry.Description;
            }

            st.ExtendedProperties["dhcpType"] = entry.Source == "unbound-override"
                ? "DNS Override"
                : entry.IsStatic ? "Static Reservation" : "Dynamic Lease";
            st.ExtendedProperties["dhcpSource"] = entry.Source;
            st.ExtendedProperties["dhcpServer"] = serverName;

            // Upgrade generic auto-crawled device names / notes in inventory automatically
            var changed = false;
            if (!string.IsNullOrWhiteSpace(entry.Hostname) && IsGenericDeviceName(st.Device.Name, st.Device.Host))
            {
                st.Device.Name = entry.Hostname;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(entry.Description) &&
                (string.IsNullOrWhiteSpace(st.Device.Notes) || st.Device.Notes.StartsWith("Auto-crawled", StringComparison.OrdinalIgnoreCase)))
            {
                st.Device.Notes = entry.Description;
                changed = true;
            }

            if (changed)
            {
                _inventory.UpsertDevice(st.Device);
            }
        }
    }

    private static bool IsGenericDeviceName(string name, string host)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Equals(host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return name.StartsWith("host-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("mikrotik-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("opnsense-", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("proxmox-", StringComparison.OrdinalIgnoreCase);
    }

    public int DeduplicateSecondaryIpDevices()
    {
        var allStates = GetDeviceStates();
        // Map every secondary IP reported by a multi-homed device to its owning device
        var secondaryIpOwner = new Dictionary<string, DeviceRuntimeState>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in allStates)
        {
            if (st.IpAddresses.Count == 0)
            {
                continue;
            }

            foreach (var ip in st.IpAddresses)
            {
                if (string.IsNullOrWhiteSpace(ip.IpAddress) ||
                    ip.IpAddress.Equals(st.Device.Host, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Prefer infrastructure / non-regular hosts as the authoritative owner
                if (!secondaryIpOwner.TryGetValue(ip.IpAddress, out var cur) ||
                    (IsRegularHost(cur.Device) && !IsRegularHost(st.Device)))
                {
                    secondaryIpOwner[ip.IpAddress] = st;
                }
            }
        }

        if (secondaryIpOwner.Count == 0)
        {
            return 0;
        }

        var merged = 0;
        foreach (var candidate in allStates)
        {
            if (!secondaryIpOwner.TryGetValue(candidate.Device.Host, out var owner) ||
                owner.Device.Id.Equals(candidate.Device.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Only auto-remove generic / auto-crawled duplicate hosts (never delete a deliberately configured distinct infra device)
            var isDuplicateGhost = IsRegularHost(candidate.Device) &&
                                   (IsGenericDeviceName(candidate.Device.Name, candidate.Device.Host) ||
                                    candidate.Device.Tags.Contains("auto-crawled", StringComparer.OrdinalIgnoreCase) ||
                                    candidate.Device.DriverType.Equals("ping", StringComparison.OrdinalIgnoreCase) ||
                                    candidate.Device.DriverType.Equals("ssh", StringComparison.OrdinalIgnoreCase));
            if (!isDuplicateGhost)
            {
                continue;
            }

            var orig = $"{candidate.Device.Name} ({candidate.Device.Id})";
            _alarms.Clear(orig, "device_down");
            _alarms.Clear(orig, "auth_failed");
            _alarms.Clear(orig, "backup_failed");
            _inventory.DeleteDevice(candidate.Device.Id);
            RemoveDeviceState(candidate.Device.Id);
            merged++;

            Log.Info("Inventory", $"Merged duplicate secondary-IP host '{candidate.Device.Name}' ({candidate.Device.Host}) into '{owner.Device.Name}' ({owner.Device.Host}).");
        }

        return merged;
    }

    public bool ShouldPollDevice(ManagedDevice device, DateTimeOffset now)
    {
        if (!_states.TryGetValue(device.Id, out var prev) || !prev.LastPolledAt.HasValue)
        {
            return true;
        }

        int? effectiveIntervalSeconds = null;
        if (device.PollIntervalSeconds.HasValue && device.PollIntervalSeconds.Value > 0)
        {
            effectiveIntervalSeconds = device.PollIntervalSeconds.Value;
        }
        else if (device.DriverType.Equals("ping", StringComparison.OrdinalIgnoreCase))
        {
            effectiveIntervalSeconds = Math.Max(1, _config.Polling.IcmpPollIntervalMinutes) * 60;
        }

        if (!effectiveIntervalSeconds.HasValue)
        {
            return true;
        }

        return (now - prev.LastPolledAt.Value).TotalSeconds >= effectiveIntervalSeconds.Value;
    }

    public async Task PollAllDevicesAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var devices = _inventory.GetDevices()
            .Where(d => d.Enabled)
            .Where(d => ShouldPollDevice(d, now))
            .ToList();
        if (devices.Count == 0)
        {
            return;
        }

        using var sem = new SemaphoreSlim(8);
        var tasks = devices.Select(async d =>
        {
            await sem.WaitAsync(ct);
            try
            {
                await PollDeviceAsync(d.Id, ct);
            }
            catch (Exception ex)
            {
                Log.Warning("Poller", $"Poll error for {d.Name} ({d.Host}): {ex.Message}");
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);
        _lastPollCycleAt = DateTimeOffset.UtcNow;
        await _telemetry.CheckHealthAsync(ct);
        _sse.Broadcast("heartbeat", GetHeartbeat());
    }

    private static readonly HashSet<string> InfrastructureTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "router", "switch", "firewall", "ap", "access-point", "core", "edge", "gateway",
        "mikrotik", "opnsense", "proxmox", "netgear", "zyxel", "infrastructure"
    };

    public static bool IsRegularHost(ManagedDevice device)
    {
        var vendor = device.VendorProfile?.Trim() ?? string.Empty;
        var isGenericVendor = string.IsNullOrEmpty(vendor) ||
                              vendor.Equals("generic-posix", StringComparison.OrdinalIgnoreCase) ||
                              vendor.Equals("generic", StringComparison.OrdinalIgnoreCase);
        if (!isGenericVendor)
        {
            return false;
        }

        return !device.Tags.Any(t => InfrastructureTags.Contains(t));
    }

    public static bool IsAuthFailure(string? error, IReadOnlyDictionary<string, string>? extendedProperties = null)
    {
        if (extendedProperties is not null &&
            extendedProperties.TryGetValue("authStatus", out var status) &&
            status.Equals("permission_denied", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(error))
        {
            return false;
        }

        return error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("authentication failed", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("No suitable authentication method", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("401", StringComparison.OrdinalIgnoreCase) ||
               error.Contains("403", StringComparison.OrdinalIgnoreCase);
    }

    public void EvaluateAlarms(ManagedDevice device, DeviceRuntimeState current, DeviceRuntimeState? previous)
    {
        var orig = $"{device.Name} ({device.Id})";
        var isAuthError = IsAuthFailure(current.LastError, current.ExtendedProperties);
        var isRegularHost = IsRegularHost(device);

        if (!current.IsOnline)
        {
            if (isAuthError)
            {
                if (_alarms.Clear(orig, "device_down") > 0)
                {
                    _sse.Broadcast("alarm_cleared", new { originator = orig, type = "device_down" });
                }

                if (isRegularHost)
                {
                    if (_alarms.Clear(orig, "auth_failed") > 0)
                    {
                        _sse.Broadcast("alarm_cleared", new { originator = orig, type = "auth_failed" });
                    }
                    return;
                }

                var authAlarm = _alarms.Raise(orig, "auth_failed", "warning", $"Authentication failed on {device.Name} ({device.Host}): {current.LastError}");
                _sse.Broadcast("alarm", authAlarm);
                return;
            }

            var alarm = _alarms.Raise(orig, "device_down", "critical", $"Device {device.Name} ({device.Host}) is unreachable: {current.LastError ?? "timeout"}");
            _sse.Broadcast("alarm", alarm);
            return;
        }

        if (_alarms.Clear(orig, "device_down") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "device_down" });
        }

        if (isAuthError)
        {
            if (isRegularHost)
            {
                if (_alarms.Clear(orig, "auth_failed") > 0)
                {
                    _sse.Broadcast("alarm_cleared", new { originator = orig, type = "auth_failed" });
                }

                if (_alarms.Clear(orig, "backup_failed") > 0)
                {
                    _sse.Broadcast("alarm_cleared", new { originator = orig, type = "backup_failed" });
                }
            }
            else
            {
                var authAlarm = _alarms.Raise(orig, "auth_failed", "warning", $"Authentication failed on {device.Name} ({device.Host}): {current.LastError}");
                _sse.Broadcast("alarm", authAlarm);
            }
        }
        else if (_alarms.Clear(orig, "auth_failed") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "auth_failed" });
        }

        if (current.CpuLoadPercent.HasValue && current.CpuLoadPercent.Value >= _config.Polling.HighCpuThresholdPercent)
        {
            var alarm = _alarms.Raise(orig, "high_cpu", "warning", $"High CPU load on {device.Name}: {current.CpuLoadPercent.Value:F1}%");
            _sse.Broadcast("alarm", alarm);
        }
        else if (_alarms.Clear(orig, "high_cpu") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "high_cpu" });
        }

        if (current.TemperatureCelsius.HasValue && current.TemperatureCelsius.Value >= _config.Polling.HighTempThresholdCelsius)
        {
            var alarm = _alarms.Raise(orig, "high_temp", "warning", $"High temperature on {device.Name}: {current.TemperatureCelsius.Value:F1}°C");
            _sse.Broadcast("alarm", alarm);
        }
        else if (_alarms.Clear(orig, "high_temp") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "high_temp" });
        }

        if (current.ExtendedProperties.TryGetValue("gatewaysDown", out var gwDownStr) &&
            int.TryParse(gwDownStr, out var gwDown) && gwDown > 0)
        {
            var gwSummary = current.ExtendedProperties.GetValueOrDefault("gateways") ?? $"{gwDown} gateway(s) down";
            var alarm = _alarms.Raise(orig, "gateway_down", "critical", $"OPNsense gateway alert on {device.Name}: {gwSummary}");
            _sse.Broadcast("alarm", alarm);
        }
        else if (_alarms.Clear(orig, "gateway_down") > 0)
        {
            _sse.Broadcast("alarm_cleared", new { originator = orig, type = "gateway_down" });
        }

        if (previous is not null)
        {
            var prevUp = previous.Interfaces
                .Where(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase))
                .Select(i => i.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var iface in current.Interfaces)
            {
                var alarmType = $"iface_down:{iface.Name}";
                if (iface.OperStatus.Equals("down", StringComparison.OrdinalIgnoreCase) &&
                    iface.AdminStatus.Equals("up", StringComparison.OrdinalIgnoreCase) &&
                    prevUp.Contains(iface.Name))
                {
                    var alarm = _alarms.Raise(orig, alarmType, "warning", $"Interface {iface.Name} on {device.Name} went down");
                    _sse.Broadcast("alarm", alarm);
                }
                else if (iface.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase))
                {
                    if (_alarms.Clear(orig, alarmType) > 0)
                    {
                        _sse.Broadcast("alarm_cleared", new { originator = orig, type = alarmType });
                    }
                }
            }
        }
    }
}
