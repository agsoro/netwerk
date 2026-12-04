using System.Globalization;
using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Drivers;

public interface IVendorCliProfile
{
    string ProfileName { get; }
    string IdentityCommand => string.Empty;
    string SystemInfoCommand { get; }
    string BridgeVlanCommand { get; }
    string BridgePortCommand { get; }
    string VlanInterfaceCommand { get; }
    string NeighborsCommand { get; }
    string MacTableCommand { get; }
    string ArpTableCommand { get; }
    string IpAddressCommand { get; }
    string ExportConfigCommand { get; }
    string FirmwareUpdateCommand => string.Empty;
    string InterfacesCommand => string.Empty;
    string ExtraTelemetryCommand => string.Empty;
    bool PreferInteractiveShell => false;
    string BuildPingCommand(string target, int count);
    void ParseIdentity(string output, DevicePollResult target) { }
    void ParseSystemInfo(string output, DevicePollResult target);
    void ParseFirmwareUpdate(string output, DevicePollResult target) { }
    List<DeviceInterface> ParseInterfaces(string output) => [];
    void ParseExtraTelemetry(string output, DevicePollResult target) { }
    List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput);
    Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput);
    List<NeighborLink> ParseNeighbors(string deviceId, string output);
    List<MacTableEntry> ParseMacTable(string output);
    List<ArpEntry> ParseArpTable(string output);
    List<InterfaceIpAddress> ParseIpAddresses(string output);
    (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output);
}

public sealed partial class MikroTikRouterOsCliProfile : IVendorCliProfile
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _vlanIdByInterfaceName = new(StringComparer.OrdinalIgnoreCase);

    public string ProfileName => "mikrotik-routeros";
    public string IdentityCommand => "/system/identity/print";
    public string SystemInfoCommand => "/system/resource/print";
    public string InterfacesCommand => "/interface/print terse";
    public string BridgeVlanCommand => "/interface/bridge/vlan/print terse";
    public string BridgePortCommand => "/interface/bridge/port/print terse";
    public string VlanInterfaceCommand => "/interface/vlan/print terse";
    public string NeighborsCommand => "/ip/neighbor/print terse";
    public string MacTableCommand => "/interface/bridge/host/print terse";
    public string ArpTableCommand => "/ip/arp/print terse";
    public string IpAddressCommand => "/ip/address/print terse";
    public string ExportConfigCommand => "/export terse";
    public string FirmwareUpdateCommand => "/system/package/update/print; /system/routerboard/print";

    public List<DeviceInterface> ParseInterfaces(string output)
    {
        var list = new List<DeviceInterface>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        var seq = 1;
        foreach (var rawLine in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#') || line.StartsWith("Flags:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var kv = ParseTerseKeyValues(line);
            if (!kv.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var flags = string.Empty;
            var flagMatch = TerseFlagsRegex().Match(line);
            if (flagMatch.Success)
            {
                flags = flagMatch.Groups["flags"].Value;
            }

            var isDisabled = flags.Contains('X') ||
                             (kv.TryGetValue("disabled", out var disRaw) &&
                              (disRaw.Equals("yes", StringComparison.OrdinalIgnoreCase) || disRaw.Equals("true", StringComparison.OrdinalIgnoreCase)));
            var isRunning = flags.Contains('R') ||
                            (kv.TryGetValue("running", out var runRaw) &&
                             (runRaw.Equals("yes", StringComparison.OrdinalIgnoreCase) || runRaw.Equals("true", StringComparison.OrdinalIgnoreCase)));

            var type = kv.GetValueOrDefault("type") ?? string.Empty;
            var comment = kv.GetValueOrDefault("comment");

            var iface = new DeviceInterface
            {
                IfIndex = seq++,
                Name = name.Trim(),
                Description = !string.IsNullOrWhiteSpace(comment) ? comment.Trim() : (string.IsNullOrWhiteSpace(type) ? null : type.Trim()),
                AdminStatus = isDisabled ? "down" : "up",
                OperStatus = isDisabled ? "down" : (isRunning ? "up" : "down"),
                MacAddress = NormalizeMac(kv.GetValueOrDefault("mac-address")),
                MediaType = ClassifyMikroTikMediaType(name, type)
            };

            if (TryParseCounter(kv.GetValueOrDefault("rx-byte"), out var rxBytes))
            {
                iface.InOctets = rxBytes;
            }

            if (TryParseCounter(kv.GetValueOrDefault("tx-byte"), out var txBytes))
            {
                iface.OutOctets = txBytes;
            }

            if (TryParseCounter(kv.GetValueOrDefault("rx-error"), out var rxErr))
            {
                iface.InErrors = rxErr;
            }

            if (TryParseCounter(kv.GetValueOrDefault("tx-error"), out var txErr))
            {
                iface.OutErrors = txErr;
            }

            if (TryParseCounter(kv.GetValueOrDefault("rx-drop"), out var rxDrop))
            {
                iface.InDiscards = rxDrop;
            }

            if (TryParseCounter(kv.GetValueOrDefault("tx-drop"), out var txDrop))
            {
                iface.OutDiscards = txDrop;
            }

            list.Add(iface);
        }

        return list;
    }

    private static bool TryParseCounter(string? raw, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Replace(" ", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal);
        return long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    private static string ClassifyMikroTikMediaType(string name, string type)
    {
        var n = name.Trim().ToLowerInvariant();
        var t = type.Trim().ToLowerInvariant();

        if (n.Contains("sfp", StringComparison.Ordinal) ||
            n.Contains("qsfp", StringComparison.Ordinal) ||
            n.Contains("fiber", StringComparison.Ordinal) ||
            n.Contains("optical", StringComparison.Ordinal))
        {
            return "fiber";
        }

        if (t is "wlan" or "wifi" or "cap" or "wireless" ||
            n.Contains("wlan", StringComparison.Ordinal) ||
            n.Contains("wifi", StringComparison.Ordinal))
        {
            return "wireless";
        }

        if (t is "bond" ||
            n.StartsWith("bond", StringComparison.Ordinal) ||
            n.StartsWith("lag", StringComparison.Ordinal) ||
            n.StartsWith("po", StringComparison.Ordinal) ||
            n.StartsWith("ae", StringComparison.Ordinal))
        {
            return "lag";
        }

        if (t is "vlan" or "bridge" or "wg" or "wireguard" or "gre-tunnel" or "eoip-tunnel" or "ovpn-in" or "ovpn-out" or "l2tp-in" or "l2tp-out" or "pppoe-out" or "vrrp" or "vxlan" or "veth" or "loopback" ||
            n.StartsWith("vlan", StringComparison.Ordinal) ||
            n.StartsWith("bridge", StringComparison.Ordinal) ||
            n.StartsWith("br", StringComparison.Ordinal) ||
            n.StartsWith("lo", StringComparison.Ordinal) ||
            n.StartsWith("veth", StringComparison.Ordinal) ||
            n.StartsWith("wg", StringComparison.Ordinal) ||
            n.StartsWith("tap", StringComparison.Ordinal))
        {
            return "virtual";
        }

        return "copper";
    }

    public void ParseFirmwareUpdate(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        string? channel = null;
        string? installed = null;
        string? latest = null;
        string? status = null;
        string? currentRb = null;
        string? upgradeRb = null;

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = raw.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }

            var key = raw[..idx].Trim().ToLowerInvariant();
            var val = raw[(idx + 1)..].Trim();
            switch (key)
            {
                case "channel": channel = val; break;
                case "installed-version": installed = val; break;
                case "latest-version": latest = val; break;
                case "status": status = val; break;
                case "current-firmware": currentRb = val; break;
                case "upgrade-firmware": upgradeRb = val; break;
            }
        }

        if (!string.IsNullOrWhiteSpace(channel))
        {
            target.ExtendedProperties["firmwareUpdateChannel"] = channel;
        }

        if (!string.IsNullOrWhiteSpace(latest))
        {
            target.ExtendedProperties["firmwareLatestVersion"] = latest;
        }

        var pending = new List<string>();
        var pkgUpdateAvail = (!string.IsNullOrWhiteSpace(status) &&
                              (status.Contains("New version", StringComparison.OrdinalIgnoreCase) ||
                               status.Contains("available", StringComparison.OrdinalIgnoreCase))) ||
                             (!string.IsNullOrWhiteSpace(installed) && !string.IsNullOrWhiteSpace(latest) &&
                              !string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase));

        if (pkgUpdateAvail)
        {
            pending.Add($"RouterOS {installed ?? target.FirmwareVersion ?? "?"} → {latest ?? "newer"} ({channel ?? "stable"})");
        }

        var rbUpgradeAvail = !string.IsNullOrWhiteSpace(currentRb) && !string.IsNullOrWhiteSpace(upgradeRb) &&
                             !string.Equals(currentRb, upgradeRb, StringComparison.OrdinalIgnoreCase);
        if (rbUpgradeAvail)
        {
            pending.Add($"RouterBOOT firmware {currentRb} → {upgradeRb} (reboot required)");
            target.ExtendedProperties["firmwareRebootRequired"] = "Yes";
        }

        target.ExtendedProperties["firmwareUpdatesCount"] = pending.Count.ToString();
        if (pending.Count > 0)
        {
            target.ExtendedProperties["firmwareUpdateStatus"] = rbUpgradeAvail && !pkgUpdateAvail ? "reboot-required" : "update-available";
            target.ExtendedProperties["firmwarePendingItems"] = string.Join("\n", pending);
            target.ExtendedProperties["firmwareUpdateSummary"] = string.Join("; ", pending);
        }
        else if (!string.IsNullOrWhiteSpace(status) && status.Contains("up to date", StringComparison.OrdinalIgnoreCase))
        {
            target.ExtendedProperties["firmwareUpdateStatus"] = "up-to-date";
            target.ExtendedProperties["firmwareUpdateSummary"] = status;
        }
    }

    public string BuildPingCommand(string target, int count) =>
        $"/ping address={CliInputSanitizer.RequireSafeTarget(target)} count={Math.Clamp(count, 1, 10)}";

    public void ParseIdentity(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = raw.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }

            var key = raw[..idx].Trim().ToLowerInvariant();
            if (key != "name")
            {
                continue;
            }

            var val = raw[(idx + 1)..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(val))
            {
                target.ReportedName = val;
                return;
            }
        }
    }

    public void ParseSystemInfo(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        long? totalMem = null;
        long? freeMem = null;

        foreach (var raw in lines)
        {
            var idx = raw.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }

            var key = raw[..idx].Trim().ToLowerInvariant();
            var val = raw[(idx + 1)..].Trim();

            switch (key)
            {
                case "version":
                    target.FirmwareVersion = val;
                    break;
                case "board-name":
                    target.Model = val;
                    break;
                case "cpu-load":
                    if (double.TryParse(val.TrimEnd('%'), CultureInfo.InvariantCulture, out var cpu))
                    {
                        target.CpuLoadPercent = cpu;
                    }

                    break;
                case "total-memory":
                    totalMem = ParseSizeBytes(val);
                    break;
                case "free-memory":
                    freeMem = ParseSizeBytes(val);
                    break;
                case "uptime":
                    target.Uptime = ParseMikroTikUptime(val);
                    break;
                case "temperature":
                    if (double.TryParse(val.Replace("C", "").Trim(), CultureInfo.InvariantCulture, out var temp))
                    {
                        target.TemperatureCelsius = temp;
                    }

                    break;
            }
        }

        if (totalMem is > 0 && freeMem.HasValue)
        {
            target.MemoryUsagePercent = Math.Round((double)(totalMem.Value - freeMem.Value) / totalMem.Value * 100.0, 1);
        }

        if (string.IsNullOrWhiteSpace(target.SysDescr) && !string.IsNullOrWhiteSpace(target.Model))
        {
            target.SysDescr = $"MikroTik {target.Model} RouterOS {target.FirmwareVersion}".Trim();
        }
    }

    public List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput)
    {
        var portInfo = new Dictionary<string, (int? Pvid, string? FrameTypes, bool? IngressFiltering)>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(bridgePortOutput))
        {
            foreach (var line in bridgePortOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = ParseTerseKeyValues(line);
                if (!kv.TryGetValue("interface", out var iface) || string.IsNullOrWhiteSpace(iface))
                {
                    continue;
                }

                int? pvid = kv.TryGetValue("pvid", out var pvidRaw) && int.TryParse(pvidRaw, out var parsedPvid) ? parsedPvid : null;
                var frameTypes = kv.GetValueOrDefault("frame-types");
                bool? ingressFiltering = kv.TryGetValue("ingress-filtering", out var infRaw)
                    ? infRaw.Equals("yes", StringComparison.OrdinalIgnoreCase) || infRaw.Equals("true", StringComparison.OrdinalIgnoreCase)
                    : null;

                portInfo[iface] = (pvid, frameTypes, ingressFiltering);
            }
        }

        var memberships = new List<PortVlanMembership>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(bridgeVlanOutput))
        {
            foreach (var line in bridgeVlanOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = ParseTerseKeyValues(line);
                if (!kv.TryGetValue("vlan-ids", out var vlanIdsRaw))
                {
                    continue;
                }

                var vlanName = kv.TryGetValue("comment", out var c) ? c : string.Empty;
                var taggedPorts = SplitList(kv.GetValueOrDefault("tagged"))
                    .Concat(SplitList(kv.GetValueOrDefault("current-tagged")))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var untaggedPorts = SplitList(kv.GetValueOrDefault("untagged"))
                    .Concat(SplitList(kv.GetValueOrDefault("current-untagged")))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var vid in ExpandVlanRange(vlanIdsRaw))
                {
                    var name = string.IsNullOrWhiteSpace(vlanName) ? $"VLAN {vid}" : vlanName;
                    foreach (var port in taggedPorts)
                    {
                        var info = portInfo.GetValueOrDefault(port);
                        // If port is forced untagged-only, skip tagged membership noise.
                        if (string.Equals(info.FrameTypes, "admit-only-untagged-and-priority-tagged", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var key = $"{vid}:{port}:T";
                        if (seen.Add(key))
                        {
                            var isTaggedOnly = string.Equals(info.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase);
                            memberships.Add(new PortVlanMembership
                            {
                                DeviceId = deviceId,
                                DeviceName = deviceName,
                                VlanId = vid,
                                VlanName = name,
                                InterfaceName = port,
                                IsTagged = true,
                                IsPvid = !isTaggedOnly && info.Pvid == vid,
                                FrameTypes = info.FrameTypes,
                                IngressFiltering = info.IngressFiltering,
                                Mode = "trunk"
                            });
                        }
                    }

                    foreach (var port in untaggedPorts)
                    {
                        var info = portInfo.GetValueOrDefault(port);
                        // If port is forced tagged-only (admit-only-vlan-tagged), untagged frames are dropped on ingress.
                        if (string.Equals(info.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var key = $"{vid}:{port}:U";
                        if (seen.Add(key))
                        {
                            memberships.Add(new PortVlanMembership
                            {
                                DeviceId = deviceId,
                                DeviceName = deviceName,
                                VlanId = vid,
                                VlanName = name,
                                InterfaceName = port,
                                IsTagged = false,
                                IsPvid = info.Pvid == vid,
                                FrameTypes = info.FrameTypes,
                                IngressFiltering = info.IngressFiltering,
                                Mode = "access"
                            });
                        }
                    }
                }
            }
        }

        // Ensure ports forced untagged-only (or with an explicit PVID != 1 and not tagged-only) appear as untagged access ports even if not listed in /interface/bridge/vlan.
        foreach (var (port, info) in portInfo)
        {
            if (!info.Pvid.HasValue)
            {
                continue;
            }

            if (string.Equals(info.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isForcedUntagged = string.Equals(info.FrameTypes, "admit-only-untagged-and-priority-tagged", StringComparison.OrdinalIgnoreCase);
            if (!isForcedUntagged && info.Pvid.Value == 1)
            {
                continue;
            }

            var key = $"{info.Pvid.Value}:{port}:U";
            if (seen.Add(key))
            {
                memberships.Add(new PortVlanMembership
                {
                    DeviceId = deviceId,
                    DeviceName = deviceName,
                    VlanId = info.Pvid.Value,
                    VlanName = $"VLAN {info.Pvid.Value}",
                    InterfaceName = port,
                    IsTagged = false,
                    IsPvid = true,
                    FrameTypes = info.FrameTypes,
                    IngressFiltering = info.IngressFiltering,
                    Mode = "access"
                });
            }
        }

        // Classify port mode respecting frame-types first, then tagged+untagged presence.
        var portsWithTagged = memberships.Where(m => m.IsTagged).Select(m => m.InterfaceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var portsWithUntagged = memberships.Where(m => !m.IsTagged).Select(m => m.InterfaceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in memberships)
        {
            if (string.Equals(m.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase))
            {
                m.Mode = "trunk";
            }
            else if (string.Equals(m.FrameTypes, "admit-only-untagged-and-priority-tagged", StringComparison.OrdinalIgnoreCase))
            {
                m.Mode = "access";
            }
            else if (portsWithTagged.Contains(m.InterfaceName) && portsWithUntagged.Contains(m.InterfaceName))
            {
                m.Mode = "hybrid";
            }
        }

        return memberships;
    }

    public Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput)
    {
        var names = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(vlanInterfaceOutput))
        {
            return names;
        }

        _vlanIdByInterfaceName.Clear();
        foreach (var line in vlanInterfaceOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = ParseTerseKeyValues(line);
            if (!kv.TryGetValue("vlan-id", out var vidRaw) || !int.TryParse(vidRaw, out var vid) || vid is < 1 or > 4094)
            {
                continue;
            }

            var comment = kv.GetValueOrDefault("comment");
            var name = kv.GetValueOrDefault("name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                _vlanIdByInterfaceName[name.Trim()] = vid;
            }

            var best = !string.IsNullOrWhiteSpace(comment) ? comment.Trim() : name?.Trim();
            if (!string.IsNullOrWhiteSpace(best) && !names.ContainsKey(vid))
            {
                names[vid] = best;
            }
        }

        return names;
    }

    public List<NeighborLink> ParseNeighbors(string deviceId, string output)
    {
        var links = new List<NeighborLink>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return links;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = ParseTerseKeyValues(line);
            if (!kv.TryGetValue("interface", out var rawIface) || string.IsNullOrWhiteSpace(rawIface))
            {
                continue;
            }

            // RouterOS often reports "bridge1,sfp-sfpplus1" — take the physical member port (last segment).
            var localIface = rawIface.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? rawIface;
            var remoteName = kv.GetValueOrDefault("identity");
            var remoteAddr = kv.GetValueOrDefault("address") ?? kv.GetValueOrDefault("address4");
            var remoteMac = NormalizeMac(kv.GetValueOrDefault("mac-address"));
            var remoteIface = kv.GetValueOrDefault("interface-name") ?? "unknown";
            var discoveredBy = kv.GetValueOrDefault("discovered-by") ?? string.Empty;

            if (string.IsNullOrWhiteSpace(remoteName) && string.IsNullOrWhiteSpace(remoteAddr) && string.IsNullOrWhiteSpace(remoteMac))
            {
                continue;
            }

            var protocol = discoveredBy.Contains("lldp", StringComparison.OrdinalIgnoreCase)
                ? "lldp"
                : discoveredBy.Contains("cdp", StringComparison.OrdinalIgnoreCase)
                    ? "cdp"
                    : "mndp";

            links.Add(new NeighborLink
            {
                LocalDeviceId = deviceId,
                LocalInterface = localIface,
                RemoteSystemName = !string.IsNullOrWhiteSpace(remoteName) ? remoteName : (remoteAddr ?? remoteMac ?? "neighbor"),
                RemoteInterface = remoteIface,
                RemoteAddress = remoteAddr,
                RemoteMac = remoteMac,
                Protocol = protocol
            });
        }

        return links;
    }

    public List<MacTableEntry> ParseMacTable(string output)
    {
        var entries = new List<MacTableEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = ParseTerseKeyValues(line);
            var mac = NormalizeMac(kv.GetValueOrDefault("mac-address"));
            var iface = kv.GetValueOrDefault("on-interface") ?? kv.GetValueOrDefault("interface");
            if (string.IsNullOrWhiteSpace(mac) || string.IsNullOrWhiteSpace(iface))
            {
                continue;
            }

            var isLocal = kv.TryGetValue("local", out var loc) && loc.Equals("yes", StringComparison.OrdinalIgnoreCase);
            int? vid = kv.TryGetValue("vid", out var vidRaw) && int.TryParse(vidRaw, out var parsedVid) ? parsedVid : null;

            entries.Add(new MacTableEntry
            {
                MacAddress = mac,
                InterfaceName = iface,
                VlanId = vid,
                IsLocal = isLocal
            });
        }

        return entries;
    }

    public List<ArpEntry> ParseArpTable(string output)
    {
        var entries = new List<ArpEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = ParseTerseKeyValues(line);
            var ip = kv.GetValueOrDefault("address");
            var mac = NormalizeMac(kv.GetValueOrDefault("mac-address"));
            if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(mac))
            {
                continue;
            }

            entries.Add(new ArpEntry
            {
                IpAddress = ip,
                MacAddress = mac,
                InterfaceName = kv.GetValueOrDefault("interface")
            });
        }

        return entries;
    }

    public List<InterfaceIpAddress> ParseIpAddresses(string output)
    {
        var list = new List<InterfaceIpAddress>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = ParseTerseKeyValues(line);
            var rawAddr = kv.GetValueOrDefault("address");
            var iface = kv.GetValueOrDefault("interface") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawAddr))
            {
                continue;
            }

            if (TryParseIpv4Cidr(rawAddr, out var ip, out var prefix, out var cidr))
            {
                var vlanId = !string.IsNullOrWhiteSpace(iface) && _vlanIdByInterfaceName.TryGetValue(iface.Trim(), out var mappedVid)
                    ? mappedVid
                    : ExtractVlanIdFromInterfaceName(iface);

                list.Add(new InterfaceIpAddress
                {
                    IpAddress = ip,
                    PrefixLength = prefix,
                    NetworkCidr = cidr,
                    InterfaceName = iface,
                    VlanId = vlanId,
                    Comment = kv.GetValueOrDefault("comment")
                });
            }
        }

        return list;
    }

    internal static bool TryParseIpv4Cidr(string raw, out string ipString, out int prefixLength, out string networkCidr)
    {
        ipString = string.Empty;
        prefixLength = 0;
        networkCidr = string.Empty;

        var parts = raw.Trim().Split('/');
        if (parts.Length != 2 ||
            !System.Net.IPAddress.TryParse(parts[0], out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !int.TryParse(parts[1], out var prefix) ||
            prefix is < 1 or > 30)
        {
            return false;
        }

        var b = ip.GetAddressBytes();
        if (b[0] == 127)
        {
            return false;
        }

        uint addr = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        uint mask = uint.MaxValue << (32 - prefix);
        uint net = addr & mask;
        var netIp = new System.Net.IPAddress([(byte)(net >> 24), (byte)(net >> 16), (byte)(net >> 8), (byte)net]);

        ipString = ip.ToString();
        prefixLength = prefix;
        networkCidr = $"{netIp}/{prefix}";
        return true;
    }

    internal static int? ExtractVlanIdFromInterfaceName(string? iface)
    {
        if (string.IsNullOrWhiteSpace(iface))
        {
            return null;
        }

        var m = VlanIfaceRegex().Match(iface);
        if (m.Success && int.TryParse(m.Groups["vid"].Value, out var vid) && vid is >= 1 and <= 4094)
        {
            return vid;
        }

        return null;
    }

    private static Dictionary<string, string> ParseTerseKeyValues(string line)
    {
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TerseKeyValueRegex().Matches(line))
        {
            var val = m.Groups["qv"].Success ? m.Groups["qv"].Value : m.Groups["v"].Value;
            kv[m.Groups["k"].Value] = val;
        }

        return kv;
    }

    internal static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
        {
            return null;
        }

        var hex = mac.Trim().Replace("-", ":").ToUpperInvariant();
        return hex.Length == 17 && hex.Count(c => c == ':') == 5 ? hex : null;
    }

    public (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return (false, 0, 100, "No output from remote ping");
        }

        var lossMatch = LossRegex().Match(output);
        var avgMatch = AvgRttRegex().Match(output);

        double loss = lossMatch.Success && double.TryParse(lossMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedLoss)
            ? parsedLoss
            : (output.Contains("timeout", StringComparison.OrdinalIgnoreCase) ? 100 : 0);

        double avg = 0;
        if (avgMatch.Success && double.TryParse(avgMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedAvg))
        {
            avg = parsedAvg;
            if (avgMatch.Groups[2].Value.Equals("us", StringComparison.OrdinalIgnoreCase))
            {
                avg /= 1000.0;
            }
        }

        var success = loss < 100;
        var summary = success
            ? $"Remote ping OK: avg {avg:F2} ms, {loss:F0}% loss"
            : $"Remote ping failed: {loss:F0}% packet loss";
        return (success, Math.Round(avg, 2), loss, summary);
    }

    private static IEnumerable<string> SplitList(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<int> ExpandVlanRange(string raw)
    {
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length == 2 && int.TryParse(bounds[0], out var start) && int.TryParse(bounds[1], out var end))
            {
                for (var v = Math.Max(1, start); v <= Math.Min(4094, end); v++)
                {
                    yield return v;
                }
            }
            else if (int.TryParse(part, out var single) && single is >= 1 and <= 4094)
            {
                yield return single;
            }
        }
    }

    private static long? ParseSizeBytes(string value)
    {
        var m = SizeRegex().Match(value);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var num))
        {
            return null;
        }

        return m.Groups[2].Value.ToUpperInvariant() switch
        {
            "KIB" or "KB" => (long)(num * 1024),
            "MIB" or "MB" => (long)(num * 1024 * 1024),
            "GIB" or "GB" => (long)(num * 1024 * 1024 * 1024),
            _ => (long)num
        };
    }

    private static TimeSpan? ParseMikroTikUptime(string value)
    {
        var m = UptimeRegex().Match(value);
        if (!m.Success)
        {
            return null;
        }

        var weeks = m.Groups["w"].Success ? int.Parse(m.Groups["w"].Value, CultureInfo.InvariantCulture) : 0;
        var days = m.Groups["d"].Success ? int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture) : 0;
        var hours = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
        var mins = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        var secs = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
        return new TimeSpan(weeks * 7 + days, hours, mins, secs);
    }

    [GeneratedRegex(@"(?<k>[a-zA-Z0-9\-]+)=(?<v>[^\s]+)")]
    private static partial Regex KeyValueRegex();

    [GeneratedRegex(@"(?<k>[a-zA-Z0-9\-]+)=(?:""(?<qv>[^""]*)""|(?<v>[^\s]+))")]
    private static partial Regex TerseKeyValueRegex();

    [GeneratedRegex(@"^\s*\d+\s+(?:(?<flags>[A-Z]+)\s+)?(?=[a-zA-Z0-9\-]+=)")]
    private static partial Regex TerseFlagsRegex();

    [GeneratedRegex(@"(?:vlan[\.\-_]?|\.)(?<vid>\d{1,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex VlanIfaceRegex();

    [GeneratedRegex(@"packet-loss=(\d+(?:\.\d+)?)%")]
    private static partial Regex LossRegex();

    [GeneratedRegex(@"avg-rtt=(\d+(?:\.\d+)?)(ms|us)")]
    private static partial Regex AvgRttRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(KiB|MiB|GiB|KB|MB|GB|B)?", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"(?:(?<w>\d+)w)?(?:(?<d>\d+)d)?(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s)?")]
    private static partial Regex UptimeRegex();
}

internal static partial class CliInputSanitizer
{
    public static string RequireSafeTarget(string target)
    {
        var sanitized = SafeTargetRegex().Replace((target ?? string.Empty).Trim(), string.Empty);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            throw new ArgumentException("Diagnostic target contains no valid hostname or IP characters.", nameof(target));
        }

        return sanitized;
    }

    [GeneratedRegex(@"[^a-zA-Z0-9\.\-\:]")]
    private static partial Regex SafeTargetRegex();
}

public sealed partial class GenericPosixCliProfile : IVendorCliProfile
{
    public string ProfileName => "generic-posix";
    public string SystemInfoCommand => "uname -a";
    public string BridgeVlanCommand => "bridge vlan show 2>/dev/null || true";
    public string BridgePortCommand => "ip -br link show 2>/dev/null || true";
    public string VlanInterfaceCommand => string.Empty;
    public string NeighborsCommand => "lldpcli show neighbors 2>/dev/null || true";
    public string MacTableCommand => "bridge fdb show 2>/dev/null || true";
    public string ArpTableCommand => "ip neigh show 2>/dev/null || true";
    public string IpAddressCommand => "ip -4 -o addr show 2>/dev/null || true";
    public string ExportConfigCommand => "cat /etc/network/interfaces 2>/dev/null || uname -a";
    public string BuildPingCommand(string target, int count) =>
        $"ping -c {Math.Clamp(count, 1, 10)} {CliInputSanitizer.RequireSafeTarget(target)}";

    public void ParseSystemInfo(string output, DevicePollResult target)
    {
        if (!string.IsNullOrWhiteSpace(output))
        {
            target.SysDescr = output.Trim();
        }
    }

    public List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput) => [];

    public Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput) => [];

    public List<NeighborLink> ParseNeighbors(string deviceId, string output) => [];

    public List<MacTableEntry> ParseMacTable(string output) => [];

    public List<ArpEntry> ParseArpTable(string output)
    {
        var entries = new List<ArpEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = PosixArpRegex().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var mac = MikroTikRouterOsCliProfile.NormalizeMac(m.Groups["mac"].Value);
            if (mac is null)
            {
                continue;
            }

            entries.Add(new ArpEntry
            {
                IpAddress = m.Groups["ip"].Value,
                InterfaceName = m.Groups["dev"].Value,
                MacAddress = mac
            });
        }

        return entries;
    }

    public List<InterfaceIpAddress> ParseIpAddresses(string output)
    {
        var list = new List<InterfaceIpAddress>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = PosixAddrRegex().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var iface = m.Groups["dev"].Value;
            if (MikroTikRouterOsCliProfile.TryParseIpv4Cidr(m.Groups["cidr"].Value, out var ip, out var prefix, out var cidr))
            {
                list.Add(new InterfaceIpAddress
                {
                    IpAddress = ip,
                    PrefixLength = prefix,
                    NetworkCidr = cidr,
                    InterfaceName = iface,
                    VlanId = MikroTikRouterOsCliProfile.ExtractVlanIdFromInterfaceName(iface)
                });
            }
        }

        return list;
    }

    public (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return (false, 0, 100, "No output from remote ping");
        }

        var lossMatch = PosixLossRegex().Match(output);
        var rttMatch = PosixRttRegex().Match(output);
        var hasReply = output.Contains("bytes from", StringComparison.OrdinalIgnoreCase);

        double loss = lossMatch.Success && double.TryParse(lossMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedLoss)
            ? parsedLoss
            : (hasReply ? 0 : 100);

        double avg = rttMatch.Success && double.TryParse(rttMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedAvg)
            ? Math.Round(parsedAvg, 2)
            : 0;

        var ok = hasReply || loss < 100;
        var summary = ok
            ? $"Remote ping OK: avg {avg:F2} ms, {loss:F0}% loss"
            : $"Remote ping failed: {loss:F0}% packet loss";
        return (ok, avg, loss, summary);
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%\s+packet loss", RegexOptions.IgnoreCase)]
    private static partial Regex PosixLossRegex();

    [GeneratedRegex(@"rtt\s+min/avg/max/(?:mdev|stddev)\s*=\s*\d+(?:\.\d+)?/(\d+(?:\.\d+)?)/", RegexOptions.IgnoreCase)]
    private static partial Regex PosixRttRegex();

    [GeneratedRegex(@"^(?<ip>\d+\.\d+\.\d+\.\d+)\s+dev\s+(?<dev>\S+)\s+lladdr\s+(?<mac>[0-9a-fA-F:]{17})\b")]
    private static partial Regex PosixArpRegex();

    [GeneratedRegex(@"^\d+:\s+(?<dev>\S+)\s+inet\s+(?<cidr>\d+\.\d+\.\d+\.\d+/\d+)\b")]
    private static partial Regex PosixAddrRegex();
}

public sealed partial class OpnsenseCliProfile : IVendorCliProfile
{
    public string ProfileName => "opnsense";
    public string SystemInfoCommand => "opnsense-version 2>/dev/null; uname -sm; uptime; pfctl -si 2>/dev/null | head -n 20 || true";
    public string BridgeVlanCommand => "ifconfig 2>/dev/null || true";
    public string BridgePortCommand => string.Empty;
    public string VlanInterfaceCommand => string.Empty;
    public string NeighborsCommand => "lldpcli show neighbors 2>/dev/null || true";
    public string MacTableCommand => string.Empty;
    public string ArpTableCommand => "arp -an 2>/dev/null || true";
    public string IpAddressCommand => "ifconfig 2>/dev/null || true";
    public string ExportConfigCommand => "cat /conf/config.xml";

    public string BuildPingCommand(string target, int count) =>
        $"ping -c {Math.Clamp(count, 1, 10)} {CliInputSanitizer.RequireSafeTarget(target)}";

    public void ParseSystemInfo(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("OPNsense", StringComparison.OrdinalIgnoreCase))
            {
                target.Model = "OPNsense Firewall";
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    target.FirmwareVersion = parts[1];
                }

                target.SysDescr = trimmed;
            }

            var statesMatch = PfStatesRegex().Match(trimmed);
            if (statesMatch.Success)
            {
                target.ExtendedProperties["pfStates"] = statesMatch.Groups[1].Value;
            }
        }

        if (string.IsNullOrWhiteSpace(target.Model))
        {
            target.Model = "OPNsense Firewall";
        }
    }

    public List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput)
    {
        var list = new List<PortVlanMembership>();
        if (string.IsNullOrWhiteSpace(bridgeVlanOutput))
        {
            return list;
        }

        string? currentIface = null;
        foreach (var raw in bridgeVlanOutput.Replace("\r\n", "\n").Split('\n'))
        {
            if (!raw.StartsWith('\t') && !raw.StartsWith(' ') && raw.Contains(':'))
            {
                currentIface = raw.Split(':')[0].Trim();
                continue;
            }

            if (currentIface is null)
            {
                continue;
            }

            var m = FreeBsdVlanRegex().Match(raw);
            if (m.Success && int.TryParse(m.Groups["vid"].Value, out var vid) && vid is >= 1 and <= 4094)
            {
                var parent = m.Groups["parent"].Value.Trim();
                list.Add(new PortVlanMembership
                {
                    DeviceId = deviceId,
                    DeviceName = deviceName,
                    VlanId = vid,
                    VlanName = $"VLAN {vid}",
                    InterfaceName = string.IsNullOrWhiteSpace(parent) ? currentIface : parent,
                    Mode = "trunk",
                    IsTagged = true,
                    IsPvid = false
                });
            }
        }

        return list;
    }

    public List<NeighborLink> ParseNeighbors(string deviceId, string output) => [];
    public Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput) => [];
    public List<MacTableEntry> ParseMacTable(string output) => [];

    public List<ArpEntry> ParseArpTable(string output)
    {
        var entries = new List<ArpEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = FreeBsdArpRegex().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var mac = MikroTikRouterOsCliProfile.NormalizeMac(m.Groups["mac"].Value);
            if (mac is null)
            {
                continue;
            }

            entries.Add(new ArpEntry
            {
                IpAddress = m.Groups["ip"].Value,
                MacAddress = mac,
                InterfaceName = m.Groups["iface"].Value
            });
        }

        return entries;
    }

    public List<InterfaceIpAddress> ParseIpAddresses(string output)
    {
        var list = new List<InterfaceIpAddress>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        string? currentIface = null;
        int? currentVlan = null;

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (!raw.StartsWith('\t') && !raw.StartsWith(' ') && raw.Contains(':'))
            {
                currentIface = raw.Split(':')[0].Trim();
                currentVlan = MikroTikRouterOsCliProfile.ExtractVlanIdFromInterfaceName(currentIface);
                continue;
            }

            if (currentIface is null)
            {
                continue;
            }

            var vm = FreeBsdVlanRegex().Match(raw);
            if (vm.Success && int.TryParse(vm.Groups["vid"].Value, out var vid))
            {
                currentVlan = vid;
            }

            var im = FreeBsdInetRegex().Match(raw);
            if (im.Success && uint.TryParse(im.Groups["mask"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var maskVal))
            {
                var prefix = System.Numerics.BitOperations.PopCount(maskVal);
                if (MikroTikRouterOsCliProfile.TryParseIpv4Cidr($"{im.Groups["ip"].Value}/{prefix}", out var ip, out var p, out var cidr))
                {
                    list.Add(new InterfaceIpAddress
                    {
                        IpAddress = ip,
                        PrefixLength = p,
                        NetworkCidr = cidr,
                        InterfaceName = currentIface,
                        VlanId = currentVlan
                    });
                }
            }
        }

        return list;
    }

    public (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return (false, 0, 100, "No output from OPNsense ping");
        }

        var lossMatch = FreeBsdLossRegex().Match(output);
        var rttMatch = FreeBsdRttRegex().Match(output);
        var hasReply = output.Contains("bytes from", StringComparison.OrdinalIgnoreCase);

        double loss = lossMatch.Success && double.TryParse(lossMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedLoss)
            ? parsedLoss
            : (hasReply ? 0 : 100);

        double avg = rttMatch.Success && double.TryParse(rttMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedAvg)
            ? Math.Round(parsedAvg, 2)
            : 0;

        var ok = hasReply || loss < 100;
        var summary = ok
            ? $"OPNsense ping OK: avg {avg:F2} ms, {loss:F0}% loss"
            : $"OPNsense ping failed: {loss:F0}% packet loss";
        return (ok, avg, loss, summary);
    }

    [GeneratedRegex(@"current entries\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PfStatesRegex();

    [GeneratedRegex(@"vlan:\s*(?<vid>\d+).*parent interface:\s*(?<parent>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex FreeBsdVlanRegex();

    [GeneratedRegex(@"\((?<ip>\d+\.\d+\.\d+\.\d+)\)\s+at\s+(?<mac>[0-9a-fA-F:]{17})\s+on\s+(?<iface>\S+)")]
    private static partial Regex FreeBsdArpRegex();

    [GeneratedRegex(@"inet\s+(?<ip>\d+\.\d+\.\d+\.\d+)\s+netmask\s+0x(?<mask>[0-9a-fA-F]{8})")]
    private static partial Regex FreeBsdInetRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%\s+packet loss", RegexOptions.IgnoreCase)]
    private static partial Regex FreeBsdLossRegex();

    [GeneratedRegex(@"round-trip\s+min/avg/max/(?:stddev|mdev)\s*=\s*\d+(?:\.\d+)?/(\d+(?:\.\d+)?)/", RegexOptions.IgnoreCase)]
    private static partial Regex FreeBsdRttRegex();
}

public sealed partial class NetgearCliProfile : IVendorCliProfile
{
    public string ProfileName => "netgear";
    public string SystemInfoCommand => "show version";
    public string BridgeVlanCommand => "show vlan brief";
    public string BridgePortCommand => string.Empty;
    public string VlanInterfaceCommand => string.Empty;
    public string NeighborsCommand => "show lldp remote-device all";
    public string MacTableCommand => "show mac-addr-table";
    public string ArpTableCommand => "show arp";
    public string IpAddressCommand => "show network";
    public string ExportConfigCommand => "show running-config";

    public string BuildPingCommand(string target, int count) =>
        $"ping {CliInputSanitizer.RequireSafeTarget(target)} count {Math.Clamp(count, 1, 10)}";

    public void ParseSystemInfo(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("Machine Model", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("System Description", StringComparison.OrdinalIgnoreCase))
            {
                var parts = NetgearKvSplitRegex().Split(line);
                if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[^1]))
                {
                    target.Model ??= $"Netgear {parts[^1].Trim()}";
                }
            }
            else if (line.StartsWith("Software Version", StringComparison.OrdinalIgnoreCase))
            {
                var parts = NetgearKvSplitRegex().Split(line);
                if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[^1]))
                {
                    target.FirmwareVersion = parts[^1].Trim();
                }
            }
        }

        target.Model ??= "Netgear Switch";
        target.SysDescr ??= $"{target.Model} {target.FirmwareVersion}".Trim();
    }

    public List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput) => [];
    public Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput) => [];
    public List<NeighborLink> ParseNeighbors(string deviceId, string output) => [];
    public List<MacTableEntry> ParseMacTable(string output) => [];
    public List<ArpEntry> ParseArpTable(string output) => [];
    public List<InterfaceIpAddress> ParseIpAddresses(string output) => [];

    public (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output)
    {
        var ok = !string.IsNullOrWhiteSpace(output) &&
                 (output.Contains("Reply from", StringComparison.OrdinalIgnoreCase) ||
                  output.Contains("Receive count=", StringComparison.OrdinalIgnoreCase) && !output.Contains("Receive count=0", StringComparison.OrdinalIgnoreCase));
        return (ok, 0, ok ? 0 : 100, ok ? "Netgear ping OK" : "Netgear ping failed");
    }

    [GeneratedRegex(@"\.{2,}|:")]
    private static partial Regex NetgearKvSplitRegex();
}

public sealed class ZyxelApCliProfile : IVendorCliProfile
{
    private static readonly Regex MacRegex = new(@"([0-9a-f]{2}[:-]){5}[0-9a-f]{2}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Ipv4Regex = new(@"\b(\d{1,3}(?:\.\d{1,3}){3})(?:/(\d{1,2}))?\b", RegexOptions.Compiled);
    private static readonly Regex ModelRegex = new(@"\b((?:NWA|WAX|WBE|WAC|NAP)\d+[A-Za-z0-9\-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string ProfileName => "zyxel-ap";
    public bool PreferInteractiveShell => true;
    public string SystemInfoCommand => "show version";
    public string InterfacesCommand => "show interface all";
    public string ExtraTelemetryCommand => "show cpu status\nshow mem status\nshow wlan-slot\nshow wireless-hal station";
    public string BridgeVlanCommand => "show vlan";
    public string BridgePortCommand => string.Empty;
    public string VlanInterfaceCommand => string.Empty;
    public string NeighborsCommand => "show lldp neighbors";
    public string MacTableCommand => "show wireless-hal station";
    public string ArpTableCommand => "show ip arp";
    public string IpAddressCommand => "show ip interface";
    public string ExportConfigCommand => "show running-config";

    public string BuildPingCommand(string target, int count) =>
        $"ping {CliInputSanitizer.RequireSafeTarget(target)} count {Math.Clamp(count, 1, 10)}";

    public void ParseSystemInfo(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = raw.IndexOf(':');
            if (idx > 0)
            {
                var key = raw[..idx].Trim().ToLowerInvariant();
                var val = raw[(idx + 1)..].Trim();
                if (key.Contains("model") || key.Contains("product"))
                {
                    target.Model = val.StartsWith("Zyxel", StringComparison.OrdinalIgnoreCase) ? val : $"Zyxel {val}";
                }
                else if (key.Contains("firmware") || key.Contains("version"))
                {
                    target.FirmwareVersion ??= val;
                }
                else if (key.Contains("uptime"))
                {
                    var uptime = TryParseUptime(val);
                    if (uptime.HasValue)
                    {
                        target.Uptime = uptime;
                    }
                }
            }

            if (target.Model is null)
            {
                var m = ModelRegex.Match(raw);
                if (m.Success)
                {
                    target.Model = $"Zyxel {m.Groups[1].Value}";
                }
            }
        }

        target.Model ??= "Zyxel Access Point";
        target.SysDescr ??= $"{target.Model} {target.FirmwareVersion}".Trim();
    }

    public List<DeviceInterface> ParseInterfaces(string output)
    {
        var list = new List<DeviceInterface>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        var idx = 1;
        DeviceInterface? current = null;
        var seen = new Dictionary<string, DeviceInterface>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("---") || line.StartsWith("==="))
            {
                continue;
            }

            // Format A: Block style "interface: ge1" or "Name : ge1"
            var blockMatch = Regex.Match(line, @"^(?:interface|name)\s*[:=]\s*(\S+)", RegexOptions.IgnoreCase);
            if (blockMatch.Success)
            {
                var name = blockMatch.Groups[1].Value.Trim();
                if (!seen.TryGetValue(name, out current))
                {
                    current = new DeviceInterface { IfIndex = idx++, Name = name };
                    seen[name] = current;
                    list.Add(current);
                }

                continue;
            }

            // Format B: Table row like "ge1   up   1000M/full   AA:BB:CC:DD:EE:FF   10.10.0.11/24"
            var tableMatch = Regex.Match(line, @"^((?:ge|eth|lan|br|vlan|wlan)[A-Za-z0-9\-\._/]*)\s+(up|down|enable|disable|active|inactive)\b(.*)$", RegexOptions.IgnoreCase);
            if (tableMatch.Success)
            {
                var name = tableMatch.Groups[1].Value.Trim();
                var status = tableMatch.Groups[2].Value.Trim().ToLowerInvariant();
                var rest = tableMatch.Groups[3].Value;

                if (!seen.TryGetValue(name, out current))
                {
                    current = new DeviceInterface { IfIndex = idx++, Name = name };
                    seen[name] = current;
                    list.Add(current);
                }

                var isUp = status is "up" or "enable" or "active";
                current.AdminStatus = isUp ? "up" : "down";
                current.OperStatus = isUp ? "up" : "down";

                var spd = Regex.Match(rest, @"(\d+)\s*(G|M)", RegexOptions.IgnoreCase);
                if (spd.Success && long.TryParse(spd.Groups[1].Value, out var speedVal))
                {
                    current.SpeedMbps = spd.Groups[2].Value.Equals("G", StringComparison.OrdinalIgnoreCase) ? speedVal * 1000 : speedVal;
                }

                var mac = MacRegex.Match(rest);
                if (mac.Success)
                {
                    current.MacAddress = mac.Value.Replace('-', ':').ToUpperInvariant();
                }

                continue;
            }

            // Key-value properties inside a block
            if (current is not null)
            {
                if (line.Contains("status", StringComparison.OrdinalIgnoreCase) || line.Contains("link", StringComparison.OrdinalIgnoreCase))
                {
                    if (line.Contains("up", StringComparison.OrdinalIgnoreCase) || line.Contains("connected", StringComparison.OrdinalIgnoreCase))
                    {
                        current.AdminStatus = "up";
                        current.OperStatus = "up";
                    }
                    else if (line.Contains("down", StringComparison.OrdinalIgnoreCase) || line.Contains("disconnected", StringComparison.OrdinalIgnoreCase))
                    {
                        current.OperStatus = "down";
                    }
                }

                var mac = MacRegex.Match(line);
                if (mac.Success && string.IsNullOrWhiteSpace(current.MacAddress))
                {
                    current.MacAddress = mac.Value.Replace('-', ':').ToUpperInvariant();
                }

                var spd = Regex.Match(line, @"(\d+)\s*(Gbps|Mbps|G|M)\b", RegexOptions.IgnoreCase);
                if (spd.Success && current.SpeedMbps == 0 && long.TryParse(spd.Groups[1].Value, out var speedVal))
                {
                    current.SpeedMbps = spd.Groups[2].Value.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? speedVal * 1000 : speedVal;
                }
            }
        }

        return list;
    }

    public void ParseExtraTelemetry(string output, DevicePollResult target)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        var ssids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stationMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? explicitStationCount = null;

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();

            var cpuMatch = Regex.Match(line, @"\bcpu\b[^0-9]{0,24}(\d+(?:\.\d+)?)\s*%", RegexOptions.IgnoreCase);
            if (cpuMatch.Success && double.TryParse(cpuMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var cpu) && cpu is >= 0 and <= 100)
            {
                target.CpuLoadPercent ??= Math.Round(cpu, 1);
            }

            var memMatch = Regex.Match(line, @"\bmem(?:ory)?\b[^0-9]{0,24}(\d+(?:\.\d+)?)\s*%", RegexOptions.IgnoreCase);
            if (memMatch.Success && double.TryParse(memMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var mem) && mem is >= 0 and <= 100)
            {
                target.MemoryUsagePercent ??= Math.Round(mem, 1);
            }

            var ssidMatch = Regex.Match(line, @"\bssid\s*[:=]\s*(.+)$", RegexOptions.IgnoreCase);
            if (ssidMatch.Success)
            {
                var ssid = ssidMatch.Groups[1].Value.Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(ssid) && !ssid.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    ssids.Add(ssid);
                }
            }

            var totalStaMatch = Regex.Match(line, @"\b(?:total\s+)?(?:stations?|clients?)\s*[:=]\s*(\d+)\b", RegexOptions.IgnoreCase);
            if (totalStaMatch.Success && int.TryParse(totalStaMatch.Groups[1].Value, out var count))
            {
                explicitStationCount = count;
            }

            // Station table rows typically contain a MAC address + wlan/radio/rssi/signal tokens
            if ((line.Contains("wlan", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("radio", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("dBm", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("vap", StringComparison.OrdinalIgnoreCase)) &&
                MacRegex.Match(line) is { Success: true } staMac)
            {
                stationMacs.Add(staMac.Value.Replace('-', ':').ToUpperInvariant());
            }
        }

        if (ssids.Count > 0)
        {
            target.ExtendedProperties["ssids"] = string.Join(", ", ssids.Take(8));
        }

        if (explicitStationCount.HasValue || stationMacs.Count > 0)
        {
            target.ExtendedProperties["wifiClients"] = (explicitStationCount ?? stationMacs.Count).ToString(CultureInfo.InvariantCulture);
        }
    }

    public List<PortVlanMembership> ParseVlans(string deviceId, string deviceName, string bridgeVlanOutput, string bridgePortOutput)
    {
        var list = new List<PortVlanMembership>();
        if (string.IsNullOrWhiteSpace(bridgeVlanOutput))
        {
            return list;
        }

        foreach (var raw in bridgeVlanOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            // e.g. "10   Corp-WiFi   ge1(T), wlan-1-1(U)" or "vlan 20  ge1  tagged"
            var m = Regex.Match(line, @"^(?:vlan\s+)?(\d{1,4})\s+(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out var vlanId) || vlanId is < 1 or > 4094)
            {
                continue;
            }

            var rest = m.Groups[2].Value;
            var tokens = rest.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
            var vlanName = $"VLAN {vlanId}";
            var ports = new List<(string Port, bool Tagged)>();

            foreach (var tok in tokens)
            {
                var portMatch = Regex.Match(tok, @"^((?:ge|eth|lan|wlan|vap|br)[A-Za-z0-9\-\._/]*)(?:\(([TU])\))?$", RegexOptions.IgnoreCase);
                if (portMatch.Success)
                {
                    var isTagged = portMatch.Groups[2].Success
                        ? portMatch.Groups[2].Value.Equals("T", StringComparison.OrdinalIgnoreCase)
                        : !rest.Contains("untagged", StringComparison.OrdinalIgnoreCase);
                    ports.Add((portMatch.Groups[1].Value, isTagged));
                }
                else if (vlanName == $"VLAN {vlanId}" &&
                         !tok.Equals("tagged", StringComparison.OrdinalIgnoreCase) &&
                         !tok.Equals("untagged", StringComparison.OrdinalIgnoreCase) &&
                         !tok.Equals("active", StringComparison.OrdinalIgnoreCase) &&
                         !tok.Equals("static", StringComparison.OrdinalIgnoreCase))
                {
                    vlanName = tok;
                }
            }

            foreach (var (port, isTagged) in ports)
            {
                list.Add(new PortVlanMembership
                {
                    DeviceId = deviceId,
                    DeviceName = deviceName,
                    VlanId = vlanId,
                    VlanName = vlanName,
                    InterfaceName = port,
                    Mode = isTagged ? "trunk" : "access",
                    IsTagged = isTagged,
                    IsPvid = !isTagged
                });
            }
        }

        return list;
    }

    public Dictionary<int, string> ParseVlanNames(string vlanInterfaceOutput) => [];

    public List<NeighborLink> ParseNeighbors(string deviceId, string output)
    {
        var links = new List<NeighborLink>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return links;
        }

        string? localPort = null;
        string? remoteSys = null;
        string? remotePort = null;
        string? remoteIp = null;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(remoteSys))
            {
                links.Add(new NeighborLink
                {
                    LocalDeviceId = deviceId,
                    LocalInterface = localPort ?? "ge1",
                    RemoteSystemName = remoteSys,
                    RemoteInterface = remotePort ?? "unknown",
                    RemoteAddress = remoteIp,
                    Protocol = "lldp"
                });
            }

            localPort = null;
            remoteSys = null;
            remotePort = null;
            remoteIp = null;
        }

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("Local Port", StringComparison.OrdinalIgnoreCase) && line.Contains(':'))
            {
                if (!string.IsNullOrWhiteSpace(remoteSys)) Flush();
                localPort = line[(line.IndexOf(':') + 1)..].Trim();
                continue;
            }

            if (line.StartsWith("System Name", StringComparison.OrdinalIgnoreCase) && line.Contains(':'))
            {
                remoteSys = line[(line.IndexOf(':') + 1)..].Trim();
                continue;
            }

            if ((line.StartsWith("Port ID", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Remote Port", StringComparison.OrdinalIgnoreCase)) && line.Contains(':'))
            {
                remotePort = line[(line.IndexOf(':') + 1)..].Trim();
                continue;
            }

            if (line.StartsWith("Management Address", StringComparison.OrdinalIgnoreCase) && line.Contains(':'))
            {
                var ipM = Ipv4Regex.Match(line[(line.IndexOf(':') + 1)..]);
                if (ipM.Success) remoteIp = ipM.Groups[1].Value;
                continue;
            }

            // Tabular LLDP row: "ge1   CRS326-Core   ether5   10.10.0.9"
            var row = Regex.Match(line, @"^((?:ge|eth|lan)\S*)\s+(\S+)\s+(\S+)(?:\s+(\d{1,3}(?:\.\d{1,3}){3}))?", RegexOptions.IgnoreCase);
            if (row.Success && !row.Groups[2].Value.Equals("Chassis", StringComparison.OrdinalIgnoreCase))
            {
                links.Add(new NeighborLink
                {
                    LocalDeviceId = deviceId,
                    LocalInterface = row.Groups[1].Value,
                    RemoteSystemName = row.Groups[2].Value,
                    RemoteInterface = row.Groups[3].Value,
                    RemoteAddress = row.Groups[4].Success ? row.Groups[4].Value : null,
                    Protocol = "lldp"
                });
            }
        }

        Flush();
        return links;
    }

    public List<MacTableEntry> ParseMacTable(string output)
    {
        var entries = new List<MacTableEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            var macMatch = MacRegex.Match(line);
            if (!macMatch.Success)
            {
                continue;
            }

            var mac = macMatch.Value.Replace('-', ':').ToUpperInvariant();
            if (!seen.Add(mac))
            {
                continue;
            }

            var ifMatch = Regex.Match(line, @"\b((?:wlan|vap|wifi|radio)[A-Za-z0-9\-\._/]*)\b", RegexOptions.IgnoreCase);
            var iface = ifMatch.Success ? ifMatch.Groups[1].Value : "wifi";

            int? vlanId = null;
            var vlanMatch = Regex.Match(line, @"\bvlan\s*[:=]?\s*(\d{1,4})\b", RegexOptions.IgnoreCase);
            if (vlanMatch.Success && int.TryParse(vlanMatch.Groups[1].Value, out var vid) && vid is >= 1 and <= 4094)
            {
                vlanId = vid;
            }

            entries.Add(new MacTableEntry
            {
                MacAddress = mac,
                InterfaceName = iface,
                VlanId = vlanId,
                IsLocal = false
            });
        }

        return entries;
    }

    public List<ArpEntry> ParseArpTable(string output)
    {
        var list = new List<ArpEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var ipM = Ipv4Regex.Match(raw);
            var macM = MacRegex.Match(raw);
            if (!ipM.Success || !macM.Success)
            {
                continue;
            }

            var ifM = Regex.Match(raw, @"\b((?:ge|eth|lan|vlan|br|wlan)[A-Za-z0-9\-\._/]*)\b", RegexOptions.IgnoreCase);
            list.Add(new ArpEntry
            {
                IpAddress = ipM.Groups[1].Value,
                MacAddress = macM.Value.Replace('-', ':').ToUpperInvariant(),
                InterfaceName = ifM.Success ? ifM.Groups[1].Value : null
            });
        }

        return list;
    }

    public List<InterfaceIpAddress> ParseIpAddresses(string output)
    {
        var list = new List<InterfaceIpAddress>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        string currentIf = "lan1";
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var ifM = Regex.Match(raw, @"\b((?:ge|eth|lan|vlan|br|wlan)[A-Za-z0-9\-\._/]*)\b", RegexOptions.IgnoreCase);
            if (ifM.Success)
            {
                currentIf = ifM.Groups[1].Value;
            }

            var ipM = Ipv4Regex.Match(raw);
            if (!ipM.Success)
            {
                continue;
            }

            var ip = ipM.Groups[1].Value;
            if (ip.StartsWith("127.", StringComparison.Ordinal) || ip == "0.0.0.0")
            {
                continue;
            }

            var prefix = ipM.Groups[2].Success && int.TryParse(ipM.Groups[2].Value, out var p) && p is >= 1 and <= 32 ? p : 24;
            if (MikroTikRouterOsCliProfile.TryParseIpv4Cidr($"{ip}/{prefix}", out var parsedIp, out var parsedPrefix, out var cidr))
            {
                if (!list.Any(x => x.IpAddress.Equals(parsedIp, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(new InterfaceIpAddress
                    {
                        IpAddress = parsedIp,
                        PrefixLength = parsedPrefix,
                        NetworkCidr = cidr,
                        InterfaceName = currentIf
                    });
                }
            }
        }

        return list;
    }

    private static TimeSpan? TryParseUptime(string val)
    {
        var m = Regex.Match(val, @"(?:(\d+)\s*(?:days?|d)[,\s]*)?(?:(\d+)\s*(?:hours?|h|:)[,\s]*)?(?:(\d+)\s*(?:minutes?|mins?|m|:)[,\s]*)?(\d+)?", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            return null;
        }

        var days = m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out var d) ? d : 0;
        var hours = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var h) ? h : 0;
        var mins = m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var mn) ? mn : 0;
        var secs = m.Groups[4].Success && int.TryParse(m.Groups[4].Value, out var s) ? s : 0;
        var ts = new TimeSpan(days, hours, mins, secs);
        return ts > TimeSpan.Zero ? ts : null;
    }

    public (bool Success, double AvgLatencyMs, double PacketLossPercent, string Summary) ParsePingOutput(string output)
    {
        var ok = !string.IsNullOrWhiteSpace(output) &&
                 (output.Contains("bytes from", StringComparison.OrdinalIgnoreCase) ||
                  output.Contains("Reply from", StringComparison.OrdinalIgnoreCase));
        return (ok, 0, ok ? 0 : 100, ok ? "Zyxel AP ping OK" : "Zyxel AP ping failed");
    }
}
