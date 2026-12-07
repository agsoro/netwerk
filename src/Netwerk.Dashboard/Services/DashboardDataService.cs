using System.Collections.Concurrent;
using System.Diagnostics;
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
    private readonly ConcurrentDictionary<string, DateTimeOffset> _authBlockedDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _snapshotLock = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _totalPolls;
    private DateTimeOffset? _lastPollCycleAt;
    private long _lastPollDurationMs;
    private int _lastPollErrorCount;
    private volatile bool _configRestartRequired;

    internal volatile TopologyGraphDto? _cachedFullTopology;
    internal volatile NetworksOverviewDto? _cachedNetworks;
    internal volatile HierarchyOverviewDto? _cachedHierarchy;

    public bool ConfigRestartRequired
    {
        get => _configRestartRequired;
        set => _configRestartRequired = value;
    }

    internal void InvalidateComputedCaches()
    {
        _cachedFullTopology = null;
        _cachedNetworks = null;
        _cachedHierarchy = null;
    }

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
            var snap = _inventory.GetFullDeviceSnapshot(device.Id);
            _states[device.Id] = new DeviceRuntimeState
            {
                Device = device,
                Interfaces = snap.Interfaces,
                Vlans = snap.Vlans,
                Neighbors = snap.Neighbors,
                IpAddresses = snap.IpAddresses,
                MacTable = snap.MacTable,
                ArpTable = snap.ArpTable,
                ProxmoxGuests = snap.ProxmoxGuests,
                DhcpHosts = snap.DhcpHosts,
                Routes = snap.Routes,
                InterfaceCount = snap.Interfaces.Count,
                InterfacesUp = snap.Interfaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase)),
                VlanCount = snap.Vlans.Select(v => v.VlanId).Distinct().Count()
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

    public bool IsAuthBlocked(string deviceId) => _authBlockedDevices.ContainsKey(deviceId);

    public void MarkAuthBlocked(string deviceId) => _authBlockedDevices[deviceId] = DateTimeOffset.UtcNow;

    public void ClearAuthBlock(string deviceId) => _authBlockedDevices.TryRemove(deviceId, out _);

    public void ClearAuthBlocksForCredential(string credentialProfileId)
    {
        if (string.IsNullOrWhiteSpace(credentialProfileId))
        {
            return;
        }

        foreach (var device in _inventory.GetDevices())
        {
            if (string.Equals(device.CredentialProfileId, credentialProfileId, StringComparison.OrdinalIgnoreCase))
            {
                _authBlockedDevices.TryRemove(device.Id, out _);
            }
        }
    }

    public void RemoveDeviceState(string deviceId)
    {
        _states.TryRemove(deviceId, out _);
        _authBlockedDevices.TryRemove(deviceId, out _);
        InvalidateComputedCaches();
    }

    public (int DevicesRemoved, int LinksRemoved) ClearAllDevices()
    {
        var result = _inventory.ClearAllDevicesAndLinks();
        _states.Clear();
        _authBlockedDevices.Clear();
        InvalidateComputedCaches();
        _sse.Broadcast("device", new { cleared = true });
        _sse.Broadcast("poll_cycle_complete", new
        {
            totalDevices = 0,
            onlineDevices = 0,
            durationMs = 0L,
            completedAt = DateTimeOffset.UtcNow
        });
        return result;
    }

    public static DeviceSummaryDto ToDeviceSummary(DeviceRuntimeState s) => new()
    {
        Device = s.Device,
        IsOnline = s.IsOnline,
        LatencyMs = s.LatencyMs,
        SysDescr = s.SysDescr,
        Model = s.Model,
        FirmwareVersion = s.FirmwareVersion,
        UptimeSeconds = s.UptimeSeconds,
        CpuLoadPercent = s.CpuLoadPercent,
        MemoryUsagePercent = s.MemoryUsagePercent,
        TemperatureCelsius = s.TemperatureCelsius,
        InterfaceCount = s.InterfaceCount,
        InterfacesUp = s.InterfacesUp,
        VlanCount = s.VlanCount,
        TotalRxBps = s.Interfaces.Sum(i => i.RxBps ?? 0),
        TotalTxBps = s.Interfaces.Sum(i => i.TxBps ?? 0),
        LastPolledAt = s.LastPolledAt,
        LastError = s.LastError
    };

    public IReadOnlyList<DeviceSummaryDto> GetDeviceSummaries(
        string? site = null,
        string? status = null,
        string? vendor = null,
        string? q = null)
    {
        IEnumerable<DeviceRuntimeState> query = GetDeviceStates();

        if (!string.IsNullOrWhiteSpace(site))
        {
            var siteFilter = site.Trim();
            query = query.Where(s => string.Equals(s.Device.Site, siteFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var statusFilter = status.Trim().ToLowerInvariant();
            query = statusFilter switch
            {
                "online" => query.Where(s => s.IsOnline),
                "offline" => query.Where(s => !s.IsOnline),
                "disabled" => query.Where(s => !s.Device.Enabled),
                _ => query
            };
        }

        if (!string.IsNullOrWhiteSpace(vendor))
        {
            var vendorFilter = vendor.Trim();
            query = query.Where(s =>
                s.Device.VendorProfile.Contains(vendorFilter, StringComparison.OrdinalIgnoreCase) ||
                (s.Model?.Contains(vendorFilter, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(s =>
                s.Device.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Device.Host.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Device.Site.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Device.VendorProfile.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Device.DriverType.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (s.Model?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (s.Device.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                s.Device.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                s.IpAddresses.Any(ip => ip.IpAddress.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return query.Select(ToDeviceSummary).ToList();
    }

    public PagedResultDto<DeviceSummaryDto> GetDeviceSummariesPaged(
        string? site = null,
        string? status = null,
        string? vendor = null,
        string? q = null,
        int page = 1,
        int pageSize = 50)
    {
        var all = GetDeviceSummaries(site, status, vendor, q);
        var safePageSize = Math.Clamp(pageSize, 1, 500);
        var safePage = Math.Max(1, page);
        var items = all.Skip((safePage - 1) * safePageSize).Take(safePageSize).ToList();
        return new PagedResultDto<DeviceSummaryDto>
        {
            Items = items,
            TotalCount = all.Count,
            Page = safePage,
            PageSize = safePageSize
        };
    }

    public GlobalSearchResultDto SearchFleet(string q, int limit = 25)
    {
        var term = (q ?? string.Empty).Trim();
        var maxItems = Math.Clamp(limit, 1, 100);
        var result = new GlobalSearchResultDto { Query = term };
        if (string.IsNullOrEmpty(term))
        {
            return result;
        }

        var states = GetDeviceStates();
        var items = new List<GlobalSearchItemDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddItem(GlobalSearchItemDto item)
        {
            if (items.Count >= maxItems)
            {
                return;
            }

            var dedupeKey = $"{item.Kind}:{item.Id}:{item.DeviceId}";
            if (seen.Add(dedupeKey))
            {
                items.Add(item);
            }
        }

        // 1. Devices
        var deviceHits = 0;
        foreach (var st in states)
        {
            if (deviceHits >= 8 || items.Count >= maxItems) break;
            if (st.Device.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                st.Device.Host.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                st.Device.Site.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (st.Model?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                st.Device.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                AddItem(new GlobalSearchItemDto
                {
                    Kind = "device",
                    Id = st.Device.Id,
                    Title = st.Device.Name,
                    Subtitle = $"{st.Device.Host} · {st.Device.Site}" + (string.IsNullOrWhiteSpace(st.Model) ? "" : $" · {st.Model}"),
                    Href = $"/ntwk/devices/{Uri.EscapeDataString(st.Device.Id)}",
                    DeviceId = st.Device.Id,
                    Site = st.Device.Site,
                    IsOnline = st.IsOnline
                });
                deviceHits++;
            }
        }

        // 2. Locations
        var locationHits = 0;
        var knownSites = _inventory.GetLocations()
            .Select(l => (Name: l.Name, LocationType: l.LocationType, Description: l.Description))
            .Concat(states.Select(s => (Name: s.Device.Site, LocationType: "site", Description: (string?)null)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First());
        foreach (var loc in knownSites)
        {
            if (locationHits >= 4 || items.Count >= maxItems) break;
            if (string.IsNullOrWhiteSpace(loc.Name)) continue;
            if (loc.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                loc.LocationType.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (loc.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                AddItem(new GlobalSearchItemDto
                {
                    Kind = "location",
                    Id = loc.Name,
                    Title = loc.Name,
                    Subtitle = string.IsNullOrWhiteSpace(loc.Description) ? loc.LocationType : $"{loc.LocationType} · {loc.Description}",
                    Href = $"/ntwk/devices?site={Uri.EscapeDataString(loc.Name)}",
                    Site = loc.Name
                });
                locationHits++;
            }
        }

        // 3. VLANs
        var vlanHits = 0;
        foreach (var v in GetVlanMatrix())
        {
            if (vlanHits >= 5 || items.Count >= maxItems) break;
            var vlanLabel = $"VLAN {v.VlanId}";
            if (v.VlanId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase) ||
                vlanLabel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.VlanName.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                AddItem(new GlobalSearchItemDto
                {
                    Kind = "vlan",
                    Id = v.VlanId.ToString(),
                    Title = $"VLAN {v.VlanId} — {v.VlanName}",
                    Subtitle = $"{v.DeviceCount} device(s) · {v.PortCount} port(s)",
                    Href = $"/ntwk/vlans/{v.VlanId}"
                });
                vlanHits++;
            }
        }

        // 4. Networks / Subnets
        var netHits = 0;
        foreach (var net in GetNetworksOverview().Networks)
        {
            if (netHits >= 5 || items.Count >= maxItems) break;
            if (net.Cidr.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                net.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                net.Gateways.Any(g => g.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                AddItem(new GlobalSearchItemDto
                {
                    Kind = "network",
                    Id = net.Cidr,
                    Title = net.Cidr,
                    Subtitle = $"{net.Name}" + (net.VlanId.HasValue ? $" · VLAN {net.VlanId}" : "") + $" · {net.ActiveHostCount} host(s)",
                    Href = "/ntwk/networks"
                });
                netHits++;
            }
        }

        // 5. IPs (interface IPs + ARP table)
        var ipHits = 0;
        foreach (var st in states)
        {
            if (ipHits >= 6 || items.Count >= maxItems) break;
            foreach (var ip in st.IpAddresses)
            {
                if (ipHits >= 6 || items.Count >= maxItems) break;
                if (ip.IpAddress.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    ip.NetworkCidr.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    AddItem(new GlobalSearchItemDto
                    {
                        Kind = "ip",
                        Id = ip.IpAddress,
                        Title = $"{ip.IpAddress}/{ip.PrefixLength}",
                        Subtitle = $"{st.Device.Name} · {ip.InterfaceName}" + (ip.VlanId.HasValue ? $" · VLAN {ip.VlanId}" : ""),
                        Href = $"/ntwk/devices/{Uri.EscapeDataString(st.Device.Id)}",
                        DeviceId = st.Device.Id,
                        Site = st.Device.Site,
                        IsOnline = st.IsOnline
                    });
                    ipHits++;
                }
            }

            foreach (var arp in st.ArpTable)
            {
                if (ipHits >= 6 || items.Count >= maxItems) break;
                if (arp.IpAddress.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    AddItem(new GlobalSearchItemDto
                    {
                        Kind = "ip",
                        Id = arp.IpAddress,
                        Title = arp.IpAddress,
                        Subtitle = $"ARP on {st.Device.Name}" + (string.IsNullOrWhiteSpace(arp.MacAddress) ? "" : $" · {arp.MacAddress}"),
                        Href = $"/ntwk/ips",
                        DeviceId = st.Device.Id,
                        Site = st.Device.Site
                    });
                    ipHits++;
                }
            }
        }

        // 6. MACs (interface MACs, FDB MAC table, ARP MACs)
        var macHits = 0;
        foreach (var st in states)
        {
            if (macHits >= 5 || items.Count >= maxItems) break;
            foreach (var iface in st.Interfaces)
            {
                if (macHits >= 5 || items.Count >= maxItems) break;
                if (!string.IsNullOrWhiteSpace(iface.MacAddress) &&
                    iface.MacAddress.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    AddItem(new GlobalSearchItemDto
                    {
                        Kind = "mac",
                        Id = iface.MacAddress,
                        Title = iface.MacAddress,
                        Subtitle = $"{st.Device.Name} · {iface.Name}",
                        Href = $"/ntwk/interfaces/{Uri.EscapeDataString(st.Device.Id)}/{Uri.EscapeDataString(iface.Name)}",
                        DeviceId = st.Device.Id,
                        Site = st.Device.Site,
                        IsOnline = st.IsOnline
                    });
                    macHits++;
                }
            }

            foreach (var mac in st.MacTable)
            {
                if (macHits >= 5 || items.Count >= maxItems) break;
                if (mac.MacAddress.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    AddItem(new GlobalSearchItemDto
                    {
                        Kind = "mac",
                        Id = mac.MacAddress,
                        Title = mac.MacAddress,
                        Subtitle = $"FDB on {st.Device.Name}:{mac.InterfaceName}" + (mac.VlanId.HasValue ? $" · VLAN {mac.VlanId}" : ""),
                        Href = $"/ntwk/interfaces/{Uri.EscapeDataString(st.Device.Id)}/{Uri.EscapeDataString(mac.InterfaceName)}",
                        DeviceId = st.Device.Id,
                        Site = st.Device.Site
                    });
                    macHits++;
                }
            }
        }

        // 7. Interfaces
        var ifaceHits = 0;
        foreach (var st in states)
        {
            if (ifaceHits >= 6 || items.Count >= maxItems) break;
            foreach (var iface in st.Interfaces)
            {
                if (ifaceHits >= 6 || items.Count >= maxItems) break;
                if (iface.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (iface.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (iface.BridgeName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    AddItem(new GlobalSearchItemDto
                    {
                        Kind = "interface",
                        Id = $"{st.Device.Id}:{iface.Name}",
                        Title = $"{st.Device.Name} — {iface.Name}",
                        Subtitle = $"{iface.OperStatus}" + (iface.SpeedMbps > 0 ? $" · {iface.SpeedMbps} Mbps" : "") + (string.IsNullOrWhiteSpace(iface.Description) ? "" : $" · {iface.Description}"),
                        Href = $"/ntwk/interfaces/{Uri.EscapeDataString(st.Device.Id)}/{Uri.EscapeDataString(iface.Name)}",
                        DeviceId = st.Device.Id,
                        Site = st.Device.Site,
                        IsOnline = iface.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase)
                    });
                    ifaceHits++;
                }
            }
        }

        // 8. Active Alarms
        var alarmHits = 0;
        foreach (var alarm in _alarms.GetAlarms(includeCleared: false, limit: 200))
        {
            if (alarmHits >= 5 || items.Count >= maxItems) break;
            if (alarm.Originator.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                alarm.Type.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                alarm.Message.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                alarm.Severity.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                AddItem(new GlobalSearchItemDto
                {
                    Kind = "alarm",
                    Id = alarm.Id.ToString(),
                    Title = $"{alarm.Severity.ToUpperInvariant()}: {alarm.Type}",
                    Subtitle = $"{alarm.Originator} — {alarm.Message}",
                    Href = "/ntwk/alarms"
                });
                alarmHits++;
            }
        }

        result.Items = items;
        return result;
    }

    public void PostProcessPollCycle()
    {
        EnrichInventoryFromDhcpHosts();
        CorrelateProxmoxVms();
        DeduplicateSecondaryIpDevices();
    }

    public async Task<DeviceRuntimeState?> PollDeviceAsync(
        string deviceId,
        CancellationToken ct,
        bool runPostProcess = true,
        bool isManual = false)
    {
        var device = _inventory.GetDevice(deviceId);
        if (device is null)
        {
            return null;
        }

        if (isManual)
        {
            ClearAuthBlock(device.Id);
        }

        var creds = _inventory.GetCredentialProfile(device.CredentialProfileId);
        var driver = _driverFactory.CreateDriver(device.DriverType, device.VendorProfile);
        var skipSsh = !isManual && IsAuthBlocked(device.Id);
        var poll = driver is CompositeSnmpSshDriver composite
            ? await composite.PollAsync(device, creds, ct, skipSsh)
            : await driver.PollAsync(device, creds, ct);

        Interlocked.Increment(ref _totalPolls);

        var authStatus = poll.ExtendedProperties.GetValueOrDefault("authStatus");
        var isAuthBlockedOutcome = IsAuthFailure(poll.Error, poll.ExtendedProperties) ||
                                   string.Equals(authStatus, "no_credentials", StringComparison.OrdinalIgnoreCase);
        if (isAuthBlockedOutcome)
        {
            if (_authBlockedDevices.TryAdd(device.Id, DateTimeOffset.UtcNow))
            {
                Log.Warning(
                    "Poller",
                    $"Pausing automatic login polling for {device.Name} ({device.Host}) after authentication failure ({poll.Error ?? authStatus}) to prevent fail2ban lockout. Update credentials or trigger a manual poll to retry.");
            }

            poll.ExtendedProperties["authPaused"] = "true";
        }
        else if (poll.IsOnline &&
                 string.IsNullOrWhiteSpace(poll.Error) &&
                 !string.Equals(poll.ExtendedProperties.GetValueOrDefault("sshStatus"), "auth_paused", StringComparison.OrdinalIgnoreCase))
        {
            _authBlockedDevices.TryRemove(device.Id, out _);
        }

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
            Routes = poll.Routes.Count > 0 ? poll.Routes : (prev?.Routes ?? []),
            ExtendedProperties = poll.ExtendedProperties.Count > 0 ? poll.ExtendedProperties : (prev?.ExtendedProperties ?? []),
            LastPolledAt = poll.PolledAt,
            LastError = poll.Error
        };

        if (poll.IsOnline && state.Interfaces.Count > 0)
        {
            _telemetry.ComputeInterfaceRates(device.Id, state.Interfaces, poll.PolledAt);
        }

        state.InterfaceCount = state.Interfaces.Count;
        state.InterfacesUp = state.Interfaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase));
        state.VlanCount = state.Vlans.Select(v => v.VlanId).Distinct().Count();

        _states[device.Id] = state;

        if (poll.IsOnline && (caps.SupportsInterfaces || poll.Interfaces.Count > 0 || poll.Vlans.Count > 0 || poll.Neighbors.Count > 0 || poll.IpAddresses.Count > 0 || poll.MacTable.Count > 0 || poll.ArpTable.Count > 0 || poll.ProxmoxGuests.Count > 0 || poll.DhcpHosts.Count > 0 || poll.Routes.Count > 0))
        {
            _inventory.SaveDeviceSnapshot(
                device.Id,
                state.Interfaces,
                state.Vlans,
                state.Neighbors,
                state.IpAddresses,
                state.MacTable,
                state.ArpTable,
                state.ProxmoxGuests,
                state.DhcpHosts,
                state.Routes);
        }

        if (runPostProcess)
        {
            PostProcessPollCycle();
            InvalidateComputedCaches();
        }

        EvaluateAlarms(device, state, prev);
        await _telemetry.WriteDeviceMetricsAsync(poll, ct);
        _sse.Broadcast("device_summary", ToDeviceSummary(state));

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

        // Build fleet IP -> MACs and MAC -> IPs maps from ARP & DHCP tables for matching multi-VLAN VM devices
        var arpMacsByIp = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var dhcpMacsByIp = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var ipsByMac = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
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

                if (!ipsByMac.TryGetValue(arp.MacAddress, out var macIps))
                {
                    macIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ipsByMac[arp.MacAddress] = macIps;
                }

                macIps.Add(arp.IpAddress);
            }

            foreach (var dhcp in st.DhcpHosts)
            {
                if (string.IsNullOrWhiteSpace(dhcp.IpAddress) || string.IsNullOrWhiteSpace(dhcp.MacAddress))
                {
                    continue;
                }

                if (!dhcpMacsByIp.TryGetValue(dhcp.IpAddress, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    dhcpMacsByIp[dhcp.IpAddress] = set;
                }

                set.Add(dhcp.MacAddress);

                if (!ipsByMac.TryGetValue(dhcp.MacAddress, out var macIps))
                {
                    macIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ipsByMac[dhcp.MacAddress] = macIps;
                }

                macIps.Add(dhcp.IpAddress);
            }
        }

        var allStatesList = allStates.ToList();
        var claimedDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                var autoId = $"pve-{pve.Device.Id}-{guest.Type}-{guest.Vmid}";
                var matches = FindDevicesForProxmoxGuest(
                    guest,
                    allStatesList,
                    pve.Device.Id,
                    autoId,
                    arpMacsByIp,
                    dhcpMacsByIp,
                    claimedDeviceIds);
                var matched = matches.Count > 0 ? matches[0] : null;
                var mergedDuplicateHosts = new List<string>();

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
                            resolvedIp = allStatesList
                                .SelectMany(s => s.DhcpHosts)
                                .FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.MacAddress) && guestMacSet.Contains(h.MacAddress))
                                ?.IpAddress;
                        }
                    }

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
                    allStatesList.Add(matched);
                }
                else
                {
                    if (!matched.Device.Enabled && guest.IpAddresses.Count > 0 &&
                        matched.Device.Id.StartsWith("pve-", StringComparison.OrdinalIgnoreCase))
                    {
                        // Upgrade previously no-IP auto-created VM once an IP is learned
                        matched.Device.Host = guest.IpAddresses[0];
                        matched.Device.Enabled = true;
                        _inventory.UpsertDevice(matched.Device);
                    }

                    // Merge & remove duplicate regular-host entries created for other VLAN IPs of this same VM
                    for (var dupIdx = 1; dupIdx < matches.Count; dupIdx++)
                    {
                        var dup = matches[dupIdx];
                        if (!IsAutoMergeableDuplicateHost(dup.Device))
                        {
                            continue;
                        }

                        var dupVmid = dup.ExtendedProperties.GetValueOrDefault("proxmoxVmid");
                        var dupPveId = dup.ExtendedProperties.GetValueOrDefault("proxmoxHostId");
                        if (!string.IsNullOrWhiteSpace(dupVmid) &&
                            string.Equals(dupPveId, pve.Device.Id, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(dupVmid, guest.Vmid.ToString(), StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (IsIpv4Address(dup.Device.Host))
                        {
                            mergedDuplicateHosts.Add(dup.Device.Host);
                        }

                        pve.Neighbors.RemoveAll(n =>
                            n.Protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(n.RemoteDeviceId, dup.Device.Id, StringComparison.OrdinalIgnoreCase));

                        var orig = $"{dup.Device.Name} ({dup.Device.Id})";
                        _alarms.Clear(orig, "device_down");
                        _alarms.Clear(orig, "auth_failed");
                        _alarms.Clear(orig, "backup_failed");
                        _inventory.DeleteDevice(dup.Device.Id);
                        RemoveDeviceState(dup.Device.Id);
                        allStatesList.Remove(dup);

                        Log.Info("Inventory", $"Merged duplicate multi-VLAN Proxmox VM host '{dup.Device.Name}' ({dup.Device.Host}) into '{matched.Device.Name}' ({matched.Device.Host}) for {guest.Type} #{guest.Vmid}.");
                    }
                }

                claimedDeviceIds.Add(matched.Device.Id);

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

                        var desiredAdmin = nic.LinkDown ? "down" : "up";
                        var desiredOper = guest.Status.Equals("running", StringComparison.OrdinalIgnoreCase) && !nic.LinkDown ? "up" : "down";
                        if (existingIf is null)
                        {
                            existingIf = new DeviceInterface
                            {
                                IfIndex = nextIfIdx++,
                                Name = nic.Name,
                                Description = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid} virtual NIC",
                                BridgeName = nic.Bridge,
                                MacAddress = nic.MacAddress,
                                AdminStatus = desiredAdmin,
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

                            if (isProxmoxSynthesized && existingIf.AdminStatus != desiredAdmin)
                            {
                                existingIf.AdminStatus = desiredAdmin;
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

                    // 4. Sync all known VM IP addresses (from guest config/agent, fleet ARP/DHCP by NIC MAC, and merged duplicate hosts)
                    // so multi-VLAN VMs own all of their IPs and AutoCrawl/Deduplicate never create duplicate devices per VLAN.
                    var guestIpMapping = new Dictionary<string, (string IfName, int? VlanId)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var nic in guest.Nics)
                    {
                        if (IsIpv4Address(nic.IpAddress))
                        {
                            guestIpMapping.TryAdd(nic.IpAddress!, (nic.Name, nic.VlanId));
                        }

                        if (!string.IsNullOrWhiteSpace(nic.MacAddress) &&
                            ipsByMac.TryGetValue(nic.MacAddress, out var nicMacIps))
                        {
                            foreach (var ip in nicMacIps.Where(IsIpv4Address))
                            {
                                guestIpMapping.TryAdd(ip, (nic.Name, nic.VlanId));
                            }
                        }
                    }

                    var defaultIfName = guest.Nics.FirstOrDefault()?.Name ?? "net0";
                    var defaultVlanId = guest.Nics.Count == 1 ? guest.Nics[0].VlanId : null;
                    foreach (var ip in guest.IpAddresses.Where(IsIpv4Address))
                    {
                        guestIpMapping.TryAdd(ip, (defaultIfName, defaultVlanId));
                    }

                    foreach (var mac in guest.MacAddresses)
                    {
                        if (ipsByMac.TryGetValue(mac, out var macIps))
                        {
                            foreach (var ip in macIps.Where(IsIpv4Address))
                            {
                                guestIpMapping.TryAdd(ip, (defaultIfName, defaultVlanId));
                            }
                        }
                    }

                    foreach (var dupIp in mergedDuplicateHosts.Where(IsIpv4Address))
                    {
                        guestIpMapping.TryAdd(dupIp, (defaultIfName, defaultVlanId));
                    }

                    if (IsIpv4Address(matched.Device.Host))
                    {
                        guestIpMapping.TryAdd(matched.Device.Host, (defaultIfName, defaultVlanId));
                    }

                    var pveIpComment = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid}";
                    foreach (var (ip, (ifName, vlanId)) in guestIpMapping)
                    {
                        var existingIp = matched.IpAddresses.FirstOrDefault(x =>
                            x.IpAddress.Equals(ip, StringComparison.OrdinalIgnoreCase));
                        if (existingIp is null)
                        {
                            matched.IpAddresses.Add(new InterfaceIpAddress
                            {
                                IpAddress = ip,
                                PrefixLength = 24,
                                NetworkCidr = InferSlash24Cidr(ip),
                                InterfaceName = ifName,
                                VlanId = vlanId,
                                Comment = pveIpComment
                            });
                            snapshotChanged = true;
                        }
                        else if (existingIp.Comment?.StartsWith("Proxmox ", StringComparison.OrdinalIgnoreCase) == true &&
                                 (!string.Equals(existingIp.InterfaceName, ifName, StringComparison.OrdinalIgnoreCase) || existingIp.VlanId != vlanId))
                        {
                            existingIp.InterfaceName = ifName;
                            existingIp.VlanId = vlanId;
                            snapshotChanged = true;
                        }
                    }

                    if (snapshotChanged)
                    {
                        matched.InterfaceCount = matched.Interfaces.Count;
                        matched.InterfacesUp = matched.Interfaces.Count(i => i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase));
                        matched.VlanCount = matched.Vlans.Select(v => v.VlanId).Distinct().Count();
                        _inventory.SaveDeviceSnapshot(
                            matched.Device.Id,
                            matched.Interfaces,
                            matched.Vlans,
                            matched.Neighbors,
                            matched.IpAddresses,
                            matched.MacTable,
                            matched.ArpTable,
                            matched.ProxmoxGuests,
                            matched.DhcpHosts,
                            matched.Routes);
                    }
                }
            }
        }
    }

    private static bool IsGenericSite(string? site) =>
        string.IsNullOrWhiteSpace(site) ||
        site.Equals("default", StringComparison.OrdinalIgnoreCase) ||
        site.Equals("auto-discovered", StringComparison.OrdinalIgnoreCase);

    private static List<DeviceRuntimeState> FindDevicesForProxmoxGuest(
        ProxmoxGuestInfo guest,
        IReadOnlyList<DeviceRuntimeState> allStates,
        string pveHostId,
        string expectedAutoId,
        Dictionary<string, HashSet<string>> arpMacsByIp,
        Dictionary<string, HashSet<string>> dhcpMacsByIp,
        HashSet<string> claimedDeviceIds)
    {
        var guestMacs = new HashSet<string>(guest.MacAddresses, StringComparer.OrdinalIgnoreCase);
        var guestIps = new HashSet<string>(guest.IpAddresses, StringComparer.OrdinalIgnoreCase);
        var guestShortName = guest.Name.Split('.')[0];
        var vmidStr = guest.Vmid.ToString();

        var matched = new List<DeviceRuntimeState>();
        foreach (var st in allStates)
        {
            if (st.Device.Id.Equals(pveHostId, StringComparison.OrdinalIgnoreCase) ||
                claimedDeviceIds.Contains(st.Device.Id))
            {
                continue;
            }

            var isMatch = false;

            // 0. Exact auto-created ID or existing Proxmox host + VMID link
            if (st.Device.Id.Equals(expectedAutoId, StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(st.ExtendedProperties.GetValueOrDefault("proxmoxHostId"), pveHostId, StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(st.ExtendedProperties.GetValueOrDefault("proxmoxVmid"), vmidStr, StringComparison.OrdinalIgnoreCase)))
            {
                isMatch = true;
            }

            // 1. Match by MAC address (device interfaces, fleet ARP, or fleet DHCP for device.Host)
            if (!isMatch && guestMacs.Count > 0)
            {
                if (st.Interfaces.Any(i => !string.IsNullOrWhiteSpace(i.MacAddress) && guestMacs.Contains(i.MacAddress)) ||
                    (arpMacsByIp.TryGetValue(st.Device.Host, out var hostArpMacs) && hostArpMacs.Any(guestMacs.Contains)) ||
                    (dhcpMacsByIp.TryGetValue(st.Device.Host, out var hostDhcpMacs) && hostDhcpMacs.Any(guestMacs.Contains)))
                {
                    isMatch = true;
                }
            }

            // 2. Match by IP address
            if (!isMatch && guestIps.Count > 0)
            {
                if (guestIps.Contains(st.Device.Host) || st.IpAddresses.Any(ip => guestIps.Contains(ip.IpAddress)))
                {
                    isMatch = true;
                }
            }

            // 3. Match by device name / short hostname
            if (!isMatch && !string.IsNullOrWhiteSpace(guest.Name))
            {
                var devShort = st.Device.Name.Split('.')[0];
                if (st.Device.Name.Equals(guest.Name, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(guestShortName) && devShort.Equals(guestShortName, StringComparison.OrdinalIgnoreCase)))
                {
                    isMatch = true;
                }
            }

            if (isMatch)
            {
                matched.Add(st);
            }
        }

        if (matched.Count <= 1)
        {
            return matched;
        }

        matched.Sort((a, b) => CompareCanonicalDevicePriority(a, b, expectedAutoId, guest.IpAddresses));
        return matched;
    }

    private static int GetCanonicalDeviceTier(ManagedDevice d, string? preferredAutoId = null)
    {
        if (!IsRegularHost(d))
        {
            return 0; // Infrastructure / explicitly profiled vendor device always wins
        }

        var isAutoCrawled = d.Tags.Contains("auto-crawled", StringComparer.OrdinalIgnoreCase);
        var isPveAuto = d.Id.StartsWith("pve-", StringComparison.OrdinalIgnoreCase);
        if (!isAutoCrawled && !isPveAuto)
        {
            return 1; // Manually created device
        }

        if (!string.IsNullOrWhiteSpace(preferredAutoId) &&
            d.Id.Equals(preferredAutoId, StringComparison.OrdinalIgnoreCase))
        {
            return 2; // Canonical pve-{hostId}-{type}-{vmid} device
        }

        if (isPveAuto)
        {
            return 3;
        }

        return 4; // Auto-crawled regular host
    }

    private static int CompareCanonicalDevicePriority(
        DeviceRuntimeState a,
        DeviceRuntimeState b,
        string? preferredAutoId = null,
        IReadOnlyList<string>? preferredIps = null)
    {
        var tierCmp = GetCanonicalDeviceTier(a.Device, preferredAutoId)
            .CompareTo(GetCanonicalDeviceTier(b.Device, preferredAutoId));
        if (tierCmp != 0)
        {
            return tierCmp;
        }

        if (preferredIps is { Count: > 0 })
        {
            var idxA = -1;
            var idxB = -1;
            for (var i = 0; i < preferredIps.Count; i++)
            {
                if (idxA < 0 && preferredIps[i].Equals(a.Device.Host, StringComparison.OrdinalIgnoreCase)) idxA = i;
                if (idxB < 0 && preferredIps[i].Equals(b.Device.Host, StringComparison.OrdinalIgnoreCase)) idxB = i;
            }

            var rankA = idxA >= 0 ? idxA : int.MaxValue;
            var rankB = idxB >= 0 ? idxB : int.MaxValue;
            if (rankA != rankB)
            {
                return rankA.CompareTo(rankB);
            }
        }

        var genericCmp = IsGenericDeviceName(a.Device.Name, a.Device.Host)
            .CompareTo(IsGenericDeviceName(b.Device.Name, b.Device.Host));
        if (genericCmp != 0)
        {
            return genericCmp;
        }

        var enabledCmp = b.Device.Enabled.CompareTo(a.Device.Enabled);
        if (enabledCmp != 0)
        {
            return enabledCmp;
        }

        var onlineCmp = b.IsOnline.CompareTo(a.IsOnline);
        if (onlineCmp != 0)
        {
            return onlineCmp;
        }

        var hostCmp = StringComparer.OrdinalIgnoreCase.Compare(a.Device.Host, b.Device.Host);
        if (hostCmp != 0)
        {
            return hostCmp;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Device.Id, b.Device.Id);
    }

    private static bool IsAutoMergeableDuplicateHost(ManagedDevice device) =>
        IsRegularHost(device) &&
        (IsGenericDeviceName(device.Name, device.Host) ||
         device.Id.StartsWith("pve-", StringComparison.OrdinalIgnoreCase) ||
         device.Tags.Contains("auto-crawled", StringComparer.OrdinalIgnoreCase) ||
         device.DriverType.Equals("ping", StringComparison.OrdinalIgnoreCase) ||
         device.DriverType.Equals("ssh", StringComparison.OrdinalIgnoreCase));

    private static bool IsIpv4Address(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        System.Net.IPAddress.TryParse(value, out var ip) &&
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private static string InferSlash24Cidr(string ipv4)
    {
        var parts = ipv4.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}.0/24" : $"{ipv4}/32";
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
        var allStates = GetDeviceStates().ToList();
        allStates.Sort((a, b) => CompareCanonicalDevicePriority(a, b));

        // Map every secondary IP reported by a multi-homed device to its highest-priority owning device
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

                // allStates is already sorted by canonical priority, so TryAdd keeps the authoritative owner
                secondaryIpOwner.TryAdd(ip.IpAddress, st);
            }
        }

        if (secondaryIpOwner.Count == 0)
        {
            return 0;
        }

        var merged = 0;
        var deletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in allStates)
        {
            if (!secondaryIpOwner.TryGetValue(candidate.Device.Host, out var owner) ||
                owner.Device.Id.Equals(candidate.Device.Id, StringComparison.OrdinalIgnoreCase) ||
                deletedIds.Contains(owner.Device.Id))
            {
                continue;
            }

            // Never delete a higher-priority device in favor of a lower-priority duplicate (prevents mutual deletion)
            if (CompareCanonicalDevicePriority(candidate, owner) <= 0)
            {
                continue;
            }

            // Only auto-remove generic / auto-crawled duplicate hosts (never delete a deliberately configured distinct infra device)
            if (!IsAutoMergeableDuplicateHost(candidate.Device))
            {
                continue;
            }

            var orig = $"{candidate.Device.Name} ({candidate.Device.Id})";
            _alarms.Clear(orig, "device_down");
            _alarms.Clear(orig, "auth_failed");
            _alarms.Clear(orig, "backup_failed");
            _inventory.DeleteDevice(candidate.Device.Id);
            RemoveDeviceState(candidate.Device.Id);
            deletedIds.Add(candidate.Device.Id);
            merged++;

            Log.Info("Inventory", $"Merged duplicate secondary-IP host '{candidate.Device.Name}' ({candidate.Device.Host}) into '{owner.Device.Name}' ({owner.Device.Host}).");
        }

        return merged;
    }

    public bool ShouldPollDevice(ManagedDevice device, DateTimeOffset now)
    {
        // Never retry automatic logins after an auth failure (prevents fail2ban bans).
        // snmp+ssh devices still poll SNMP while skipping the SSH half.
        if (IsAuthBlocked(device.Id) &&
            !device.DriverType.Equals("snmp+ssh", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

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

        var sw = Stopwatch.StartNew();
        var concurrency = Math.Clamp(_config.Polling.MaxConcurrency, 4, 128);
        var errorCount = 0;

        using var sem = new SemaphoreSlim(concurrency);
        var tasks = devices.Select(async d =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var st = await PollDeviceAsync(d.Id, ct, runPostProcess: false);
                if (st is not null && (!st.IsOnline || !string.IsNullOrWhiteSpace(st.LastError)))
                {
                    Interlocked.Increment(ref errorCount);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Interlocked.Increment(ref errorCount);
                Log.Warning("Poller", $"Poll error for {d.Name} ({d.Host}): {ex.Message}");
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);

        PostProcessPollCycle();
        InvalidateComputedCaches();

        sw.Stop();
        Interlocked.Exchange(ref _lastPollDurationMs, sw.ElapsedMilliseconds);
        Volatile.Write(ref _lastPollErrorCount, errorCount);
        _lastPollCycleAt = DateTimeOffset.UtcNow;

        await _telemetry.CheckHealthAsync(ct);
        var hb = GetHeartbeat();
        _sse.Broadcast("poll_cycle_complete", new
        {
            totalDevices = hb.ManagedDevices,
            onlineDevices = hb.OnlineDevices,
            durationMs = hb.LastPollDurationMs,
            completedAt = _lastPollCycleAt
        });
        _sse.Broadcast("heartbeat", hb);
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
