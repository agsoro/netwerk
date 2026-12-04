using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed class CompositeSnmpSshDriver : INetworkDeviceDriver, IConfigBackupDriver, INetworkDiagnosticDriver
{
    private readonly SnmpDriver _snmp;
    private readonly SshCliDriver _ssh;

    public string DriverName => $"snmp+{_ssh.DriverName}";
    public bool IsBusy => _snmp.IsBusy || _ssh.IsBusy;

    public CompositeSnmpSshDriver(SnmpDriver snmp, SshCliDriver ssh)
    {
        _snmp = snmp;
        _ssh = ssh;
    }

    public DriverCapabilities GetCapabilities() => new(
        SupportsPolling: true,
        SupportsInterfaces: true,
        SupportsVlans: true,
        SupportsNeighbors: true,
        SupportsConfigBackup: true,
        SupportsDiagnostics: true,
        SupportsWriteBack: false);

    public Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        PollAsync(device, credentials, cancellationToken, skipSsh: false);

    public async Task<DevicePollResult> PollAsync(
        ManagedDevice device,
        CredentialProfile? credentials,
        CancellationToken cancellationToken,
        bool skipSsh)
    {
        var shouldRunSsh = !skipSsh && SshCliDriver.HasSshCredentials(credentials);
        if (!shouldRunSsh)
        {
            var snmpOnly = await _snmp.PollAsync(device, credentials, cancellationToken);
            if (skipSsh)
            {
                snmpOnly.ExtendedProperties["sshStatus"] = "auth_paused";
            }
            else if (!SshCliDriver.HasSshCredentials(credentials))
            {
                snmpOnly.ExtendedProperties["sshStatus"] = "no_credentials";
            }

            return snmpOnly;
        }

        var snmpTask = _snmp.PollAsync(device, credentials, cancellationToken);
        var sshTask = _ssh.PollAsync(device, credentials, cancellationToken);
        await Task.WhenAll(snmpTask, sshTask);

        var snmp = snmpTask.Result;
        var ssh = sshTask.Result;

        var interfaces = snmp.Interfaces.Count > 0 ? snmp.Interfaces : ssh.Interfaces;
        var vlans = ssh.Vlans.Count > 0 ? ssh.Vlans : snmp.Vlans;

        if (ssh.Vlans.Count > 0 && interfaces.Count > 0)
        {
            foreach (var iface in interfaces)
            {
                iface.Pvid = null;
                iface.TaggedVlans.Clear();
                iface.UntaggedVlans.Clear();
            }

            var ifaceByName = interfaces
                .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var m in ssh.Vlans)
            {
                if (!ifaceByName.TryGetValue(m.InterfaceName, out var iface))
                {
                    continue;
                }

                if (m.IsPvid)
                {
                    iface.Pvid = m.VlanId;
                }

                if (m.IsTagged)
                {
                    if (!iface.TaggedVlans.Contains(m.VlanId))
                    {
                        iface.TaggedVlans.Add(m.VlanId);
                    }
                }
                else
                {
                    if (!iface.UntaggedVlans.Contains(m.VlanId))
                    {
                        iface.UntaggedVlans.Add(m.VlanId);
                    }
                }
            }
        }

        var mergedProps = new Dictionary<string, string>(snmp.ExtendedProperties, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in ssh.ExtendedProperties)
        {
            mergedProps[k] = v;
        }

        var merged = new DevicePollResult
        {
            DeviceId = device.Id,
            IsOnline = snmp.IsOnline || ssh.IsOnline,
            LatencyMs = snmp.IsOnline ? snmp.LatencyMs : ssh.LatencyMs,
            ReportedName = ssh.ReportedName ?? snmp.ReportedName,
            SysDescr = ssh.SysDescr ?? snmp.SysDescr,
            Model = ssh.Model ?? snmp.Model,
            FirmwareVersion = ssh.FirmwareVersion ?? snmp.FirmwareVersion,
            Uptime = ssh.Uptime ?? snmp.Uptime,
            CpuLoadPercent = ssh.CpuLoadPercent ?? snmp.CpuLoadPercent,
            MemoryUsagePercent = ssh.MemoryUsagePercent ?? snmp.MemoryUsagePercent,
            TemperatureCelsius = ssh.TemperatureCelsius ?? snmp.TemperatureCelsius,
            Interfaces = interfaces,
            Vlans = vlans,
            Neighbors = MergeNeighbors(snmp.Neighbors, ssh.Neighbors),
            MacTable = ssh.MacTable.Count > 0 ? ssh.MacTable : snmp.MacTable,
            ArpTable = MergeArp(snmp.ArpTable, ssh.ArpTable),
            IpAddresses = MergeIpAddresses(snmp.IpAddresses, ssh.IpAddresses),
            Routes = ssh.Routes.Count > 0 ? ssh.Routes : snmp.Routes,
            ExtendedProperties = mergedProps,
            PolledAt = DateTimeOffset.UtcNow
        };

        if (!merged.IsOnline)
        {
            merged.Error = string.Join(" | ", new[] { snmp.Error, ssh.Error }.Where(e => !string.IsNullOrWhiteSpace(e)));
        }

        return merged;
    }

    public Task<string> ExportRunningConfigAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        _ssh.ExportRunningConfigAsync(device, credentials, cancellationToken);

    public Task<DeviceChangeResult> RestoreConfigAsync(ManagedDevice device, CredentialProfile? credentials, string configContent, CancellationToken cancellationToken) =>
        _ssh.RestoreConfigAsync(device, credentials, configContent, cancellationToken);

    public Task<NetworkTestResult> RunDiagnosticAsync(ManagedDevice device, CredentialProfile? credentials, DiagnosticRequest request, CancellationToken cancellationToken) =>
        _ssh.RunDiagnosticAsync(device, credentials, request, cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["driver"] = DriverName });

    private static List<NeighborLink> MergeNeighbors(List<NeighborLink> snmpNeighbors, List<NeighborLink> sshNeighbors)
    {
        var merged = new List<NeighborLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in sshNeighbors.Concat(snmpNeighbors))
        {
            var key = $"{n.LocalInterface}|{n.RemoteSystemName}|{n.RemoteAddress}|{n.RemoteInterface}";
            if (seen.Add(key))
            {
                merged.Add(n);
            }
        }

        return merged;
    }

    private static List<ArpEntry> MergeArp(List<ArpEntry> snmpArp, List<ArpEntry> sshArp)
    {
        var merged = new List<ArpEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in sshArp.Concat(snmpArp))
        {
            var key = $"{a.IpAddress}|{a.MacAddress}";
            if (seen.Add(key))
            {
                merged.Add(a);
            }
        }

        return merged;
    }

    private static List<InterfaceIpAddress> MergeIpAddresses(List<InterfaceIpAddress> snmpIps, List<InterfaceIpAddress> sshIps)
    {
        var merged = new List<InterfaceIpAddress>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ip in sshIps.Concat(snmpIps))
        {
            var key = $"{ip.IpAddress}/{ip.PrefixLength}";
            if (seen.Add(key))
            {
                merged.Add(ip);
            }
        }

        return merged;
    }
}

public sealed class DeviceDriverFactory
{
    public INetworkDeviceDriver CreateDriver(string driverType, string vendorProfile)
    {
        var profile = ResolveProfile(vendorProfile);
        return driverType.Trim().ToLowerInvariant() switch
        {
            "ping" => new PingIcmpDriver(),
            "snmp" => new SnmpDriver(),
            "ssh" => new SshCliDriver(profile),
            "snmp+ssh" => new CompositeSnmpSshDriver(new SnmpDriver(), new SshCliDriver(profile)),
            "opnsense-api" => new OpnsenseApiDriver(),
            "proxmox-api" => new ProxmoxApiDriver(),
            _ => new PingIcmpDriver()
        };
    }

    public static IVendorCliProfile ResolveProfile(string vendorProfile) =>
        vendorProfile.Trim().ToLowerInvariant() switch
        {
            "mikrotik-routeros" or "mikrotik" => new MikroTikRouterOsCliProfile(),
            "opnsense" => new OpnsenseCliProfile(),
            "netgear" => new NetgearCliProfile(),
            "zyxel-ap" or "zyxel" => new ZyxelApCliProfile(),
            _ => new GenericPosixCliProfile()
        };
}
