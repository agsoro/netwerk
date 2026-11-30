using System.Net;
using System.Net.Sockets;
using Netwerk.Core;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    public HierarchyOverviewDto GetHierarchyOverview()
    {
        var states = GetDeviceStates();
        var networksOverview = GetNetworksOverview();
        var vlanNames = networksOverview.Vlans
            .ToDictionary(v => v.VlanId, v => v.VlanName);

        var deviceByHost = states
            .Where(s => !string.IsNullOrWhiteSpace(s.Device.Host))
            .GroupBy(s => s.Device.Host, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var deviceByName = states
            .GroupBy(s => s.Device.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var allInterfaces = new List<HierarchyInterfaceDto>();
        var ipMap = new Dictionary<string, HierarchyIpDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var st in states)
        {
            var site = string.IsNullOrWhiteSpace(st.Device.Site) ? "default" : st.Device.Site.Trim();
            var vlansByIf = st.Vlans
                .GroupBy(v => v.InterfaceName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var ipsByIf = st.IpAddresses
                .Where(ip => !string.IsNullOrWhiteSpace(ip.InterfaceName))
                .GroupBy(ip => ip.InterfaceName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var neighborsByIf = st.Neighbors
                .Where(n => !string.IsNullOrWhiteSpace(n.LocalInterface))
                .GroupBy(n => n.LocalInterface, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var fdbByIf = st.MacTable
                .Where(m => !m.IsLocal && !string.IsNullOrWhiteSpace(m.InterfaceName))
                .GroupBy(m => m.InterfaceName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(m => m.MacAddress).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList(),
                    StringComparer.OrdinalIgnoreCase);

            var seenIfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Detect bridge names on this device (e.g. bridge, bridge1, vmbr0, br0)
            var bridgeNames = st.Interfaces
                .Select(i => i.Name)
                .Concat(st.IpAddresses.Select(ip => ip.InterfaceName))
                .Where(IsBridgeInterfaceName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var defaultBridge = bridgeNames.FirstOrDefault();

            foreach (var iface in st.Interfaces)
            {
                seenIfNames.Add(iface.Name);
                var memberships = vlansByIf.GetValueOrDefault(iface.Name) ?? [];
                var isBridge = IsBridgeInterfaceName(iface.Name);
                var bridgeName = iface.BridgeName;
                if (string.IsNullOrWhiteSpace(bridgeName) && !isBridge && defaultBridge is not null && memberships.Count > 0)
                {
                    bridgeName = defaultBridge;
                }

                var tagged = iface.TaggedVlans
                    .Concat(memberships.Where(m => m.IsTagged).Select(m => m.VlanId))
                    .Distinct().OrderBy(v => v).ToList();
                var untagged = iface.UntaggedVlans
                    .Concat(memberships.Where(m => !m.IsTagged).Select(m => m.VlanId))
                    .Distinct().OrderBy(v => v).ToList();
                int? pvid = iface.Pvid ?? memberships.FirstOrDefault(m => m.IsPvid)?.VlanId ?? (untagged.Count > 0 ? untagged[0] : (int?)null);
                if (pvid == 0) pvid = null;

                var mode = memberships.FirstOrDefault()?.Mode ??
                           (tagged.Count > 0 && untagged.Count > 0 ? "hybrid" :
                            tagged.Count > 0 ? "trunk" :
                            untagged.Count > 0 ? "access" : "routed");

                var frameTypes = memberships.Select(m => m.FrameTypes).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
                var ingressFiltering = memberships.Select(m => m.IngressFiltering).FirstOrDefault(f => f.HasValue);
                var ifIps = (ipsByIf.GetValueOrDefault(iface.Name) ?? [])
                    .Select(ip => $"{ip.IpAddress}/{ip.PrefixLength}")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                neighborsByIf.TryGetValue(iface.Name, out var nbr);
                string? connectedDeviceId = nbr?.RemoteDeviceId;
                if (string.IsNullOrWhiteSpace(connectedDeviceId) && nbr is not null)
                {
                    if (!string.IsNullOrWhiteSpace(nbr.RemoteAddress) && deviceByHost.TryGetValue(nbr.RemoteAddress, out var byIp))
                    {
                        connectedDeviceId = byIp.Device.Id;
                    }
                    else if (!string.IsNullOrWhiteSpace(nbr.RemoteSystemName) && deviceByName.TryGetValue(nbr.RemoteSystemName, out var byN))
                    {
                        connectedDeviceId = byN.Device.Id;
                    }
                }

                allInterfaces.Add(new HierarchyInterfaceDto
                {
                    DeviceId = st.Device.Id,
                    DeviceName = st.Device.Name,
                    Site = site,
                    VendorProfile = st.Device.VendorProfile,
                    Model = st.Model,
                    DeviceOnline = st.IsOnline,
                    Name = iface.Name,
                    Description = iface.Description,
                    BridgeName = bridgeName,
                    IsBridge = isBridge,
                    MacAddress = iface.MacAddress,
                    AdminStatus = iface.AdminStatus,
                    OperStatus = iface.OperStatus,
                    SpeedMbps = iface.SpeedMbps,
                    InOctets = iface.InOctets,
                    OutOctets = iface.OutOctets,
                    InErrors = iface.InErrors,
                    OutErrors = iface.OutErrors,
                    Mode = mode,
                    Pvid = pvid,
                    TaggedVlans = tagged,
                    UntaggedVlans = untagged,
                    FrameTypes = frameTypes,
                    IngressFiltering = ingressFiltering,
                    IpAddresses = ifIps,
                    ConnectedToDeviceId = connectedDeviceId,
                    ConnectedToLabel = nbr?.RemoteSystemName ?? nbr?.RemoteAddress,
                    ConnectedToInterface = nbr?.RemoteInterface,
                    LinkProtocol = nbr?.Protocol,
                    FdbMacs = fdbByIf.GetValueOrDefault(iface.Name) ?? []
                });
            }

            // Include interfaces seen only in VLANs or IP addresses (e.g. SSH-only MikroTik without SNMP ifTable)
            foreach (var extraIfName in vlansByIf.Keys.Concat(ipsByIf.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!seenIfNames.Add(extraIfName))
                {
                    continue;
                }

                var memberships = vlansByIf.GetValueOrDefault(extraIfName) ?? [];
                var isBridge = IsBridgeInterfaceName(extraIfName);
                var tagged = memberships.Where(m => m.IsTagged).Select(m => m.VlanId).Distinct().OrderBy(v => v).ToList();
                var untagged = memberships.Where(m => !m.IsTagged).Select(m => m.VlanId).Distinct().OrderBy(v => v).ToList();
                int? pvid = memberships.FirstOrDefault(m => m.IsPvid)?.VlanId ?? (untagged.Count > 0 ? untagged[0] : (int?)null);
                if (pvid == 0) pvid = null;

                allInterfaces.Add(new HierarchyInterfaceDto
                {
                    DeviceId = st.Device.Id,
                    DeviceName = st.Device.Name,
                    Site = site,
                    VendorProfile = st.Device.VendorProfile,
                    Model = st.Model,
                    DeviceOnline = st.IsOnline,
                    Name = extraIfName,
                    BridgeName = !isBridge && memberships.Count > 0 ? defaultBridge : null,
                    IsBridge = isBridge,
                    AdminStatus = "up",
                    OperStatus = st.IsOnline ? "up" : "unknown",
                    Mode = memberships.FirstOrDefault()?.Mode ?? "routed",
                    Pvid = pvid,
                    TaggedVlans = tagged,
                    UntaggedVlans = untagged,
                    FrameTypes = memberships.Select(m => m.FrameTypes).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f)),
                    IngressFiltering = memberships.Select(m => m.IngressFiltering).FirstOrDefault(f => f.HasValue),
                    IpAddresses = (ipsByIf.GetValueOrDefault(extraIfName) ?? []).Select(ip => $"{ip.IpAddress}/{ip.PrefixLength}").Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    FdbMacs = fdbByIf.GetValueOrDefault(extraIfName) ?? []
                });
            }

            // Integrate ALL Proxmox VM/LXC virtual NICs as switch-port interfaces on the Proxmox host's bridges
            foreach (var guest in st.ProxmoxGuests)
            {
                var matchedVmState = states.FirstOrDefault(s =>
                    s.ExtendedProperties.GetValueOrDefault("proxmoxHostId") == st.Device.Id &&
                    s.ExtendedProperties.GetValueOrDefault("proxmoxVmid") == guest.Vmid.ToString());

                foreach (var nic in guest.Nics)
                {
                    var vmPortName = $"{guest.Name}/{nic.Name}";
                    if (!seenIfNames.Add(vmPortName))
                    {
                        continue;
                    }

                    var nicIps = new List<string>();
                    if (!string.IsNullOrWhiteSpace(nic.IpAddress))
                    {
                        nicIps.Add(nic.IpAddress);
                    }
                    else if (guest.Nics.Count == 1)
                    {
                        nicIps.AddRange(guest.IpAddresses);
                    }

                    var isRunning = guest.Status.Equals("running", StringComparison.OrdinalIgnoreCase);
                    allInterfaces.Add(new HierarchyInterfaceDto
                    {
                        DeviceId = st.Device.Id,
                        DeviceName = st.Device.Name,
                        Site = site,
                        VendorProfile = st.Device.VendorProfile,
                        Model = st.Model,
                        DeviceOnline = st.IsOnline,
                        Name = vmPortName,
                        Description = $"Proxmox {guest.Type.ToUpperInvariant()} #{guest.Vmid} ({guest.Status}) on {guest.Node}",
                        BridgeName = nic.Bridge ?? defaultBridge,
                        IsBridge = false,
                        MacAddress = nic.MacAddress,
                        AdminStatus = "up",
                        OperStatus = isRunning ? "up" : "down",
                        Mode = nic.VlanId.HasValue ? "access" : "trunk",
                        Pvid = nic.VlanId,
                        UntaggedVlans = nic.VlanId.HasValue ? [nic.VlanId.Value] : [],
                        IpAddresses = nicIps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        ConnectedToDeviceId = matchedVmState?.Device.Id,
                        ConnectedToLabel = matchedVmState?.Device.Name ?? $"{guest.Type.ToUpperInvariant()} #{guest.Vmid} {guest.Name}",
                        ConnectedToInterface = nic.Name,
                        LinkProtocol = "proxmox-bridge"
                    });

                    // Register VM/LXC IPs in the Hierarchy IP directory if not already present
                    foreach (var ipStr in nicIps.Where(ip => !string.IsNullOrWhiteSpace(ip)))
                    {
                        var cleanIp = ipStr.Split('/')[0];
                        if (ipMap.ContainsKey(cleanIp))
                        {
                            continue;
                        }

                        var cidr = FindMatchingCidr(cleanIp, networksOverview.Networks) ?? InferSlash24(cleanIp);
                        var vName = nic.VlanId.HasValue && vlanNames.TryGetValue(nic.VlanId.Value, out var vn) ? vn : null;
                        ipMap[cleanIp] = new HierarchyIpDto
                        {
                            IpAddress = cleanIp,
                            NetworkCidr = cidr,
                            DeviceId = matchedVmState?.Device.Id ?? st.Device.Id,
                            DeviceName = matchedVmState?.Device.Name ?? guest.Name,
                            Site = site,
                            VendorProfile = matchedVmState?.Device.VendorProfile ?? "proxmox-vm",
                            BridgeName = nic.Bridge ?? defaultBridge,
                            InterfaceName = matchedVmState is not null ? nic.Name : vmPortName,
                            VlanId = nic.VlanId,
                            VlanName = vName,
                            MacAddresses = !string.IsNullOrWhiteSpace(nic.MacAddress) ? [nic.MacAddress] : [],
                            Source = $"proxmox-{guest.Type}",
                            IsOnline = isRunning
                        };
                    }
                }
            }

            // Register configured device IPs
            foreach (var ip in st.IpAddresses.Where(i => !string.IsNullOrWhiteSpace(i.IpAddress)))
            {
                var matchedIf = st.Interfaces.FirstOrDefault(i => i.Name.Equals(ip.InterfaceName, StringComparison.OrdinalIgnoreCase));
                var vName = ip.VlanId.HasValue && vlanNames.TryGetValue(ip.VlanId.Value, out var vn) ? vn : null;
                var macs = !string.IsNullOrWhiteSpace(matchedIf?.MacAddress) ? new List<string> { matchedIf.MacAddress } : [];
                ipMap[ip.IpAddress] = new HierarchyIpDto
                {
                    IpAddress = ip.IpAddress,
                    PrefixLength = ip.PrefixLength,
                    NetworkCidr = !string.IsNullOrWhiteSpace(ip.NetworkCidr) ? ip.NetworkCidr : InferSlash24(ip.IpAddress),
                    DeviceId = st.Device.Id,
                    DeviceName = st.Device.Name,
                    Site = site,
                    VendorProfile = st.Device.VendorProfile,
                    BridgeName = matchedIf?.BridgeName ?? (IsBridgeInterfaceName(ip.InterfaceName) ? ip.InterfaceName : null),
                    InterfaceName = ip.InterfaceName,
                    VlanId = ip.VlanId,
                    VlanName = vName,
                    MacAddresses = macs,
                    Source = "device",
                    IsOnline = st.IsOnline
                };
            }

            // Register device management Host IP if not already present
            if (IPAddress.TryParse(st.Device.Host, out var hostIp) && hostIp.AddressFamily == AddressFamily.InterNetwork)
            {
                if (!ipMap.ContainsKey(st.Device.Host))
                {
                    var mgmtMacs = st.Interfaces
                        .Select(i => i.MacAddress)
                        .Where(m => !string.IsNullOrWhiteSpace(m))
                        .Cast<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(4)
                        .ToList();
                    ipMap[st.Device.Host] = new HierarchyIpDto
                    {
                        IpAddress = st.Device.Host,
                        PrefixLength = 24,
                        NetworkCidr = FindMatchingCidr(st.Device.Host, networksOverview.Networks) ?? InferSlash24(st.Device.Host),
                        DeviceId = st.Device.Id,
                        DeviceName = st.Device.Name,
                        Site = site,
                        VendorProfile = st.Device.VendorProfile,
                        MacAddresses = mgmtMacs,
                        Source = "management",
                        IsOnline = st.IsOnline
                    };
                }
            }
        }

        // Build fleet DHCP/Unbound host lookup for enriching unmanaged endpoints
        var dhcpByIp = new Dictionary<string, DhcpHostEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in states)
        {
            foreach (var h in st.DhcpHosts)
            {
                if (!string.IsNullOrWhiteSpace(h.IpAddress) &&
                    (!dhcpByIp.TryGetValue(h.IpAddress, out var cur) || (h.IsStatic && !cur.IsStatic)))
                {
                    dhcpByIp[h.IpAddress] = h;
                }
            }
        }

        // Enrich & add ARP-discovered endpoints (grouping multiple MACs per IP)
        foreach (var st in states)
        {
            var site = string.IsNullOrWhiteSpace(st.Device.Site) ? "default" : st.Device.Site.Trim();
            foreach (var arp in st.ArpTable.Where(a => !string.IsNullOrWhiteSpace(a.IpAddress)))
            {
                if (ipMap.TryGetValue(arp.IpAddress, out var existing))
                {
                    if (!string.IsNullOrWhiteSpace(arp.MacAddress) &&
                        !existing.MacAddresses.Contains(arp.MacAddress, StringComparer.OrdinalIgnoreCase))
                    {
                        existing.MacAddresses.Add(arp.MacAddress);
                    }
                }
                else
                {
                    var cidr = FindMatchingCidr(arp.IpAddress, networksOverview.Networks) ?? InferSlash24(arp.IpAddress);
                    var net = networksOverview.Networks.FirstOrDefault(n => n.Cidr.Equals(cidr, StringComparison.OrdinalIgnoreCase));
                    var vlanId = net?.VlanId;
                    var vName = vlanId.HasValue && vlanNames.TryGetValue(vlanId.Value, out var vn) ? vn : null;
                    dhcpByIp.TryGetValue(arp.IpAddress, out var dhcpInfo);
                    var label = !string.IsNullOrWhiteSpace(dhcpInfo?.Hostname)
                        ? dhcpInfo.Hostname!
                        : !string.IsNullOrWhiteSpace(dhcpInfo?.Description)
                            ? dhcpInfo.Description!
                            : $"Endpoint {arp.IpAddress}";
                    ipMap[arp.IpAddress] = new HierarchyIpDto
                    {
                        IpAddress = arp.IpAddress,
                        NetworkCidr = cidr,
                        DeviceName = label,
                        Site = site,
                        InterfaceName = arp.InterfaceName ?? dhcpInfo?.InterfaceName,
                        VlanId = vlanId,
                        VlanName = vName,
                        MacAddresses = !string.IsNullOrWhiteSpace(arp.MacAddress) ? [arp.MacAddress] : [],
                        Source = dhcpInfo is not null ? dhcpInfo.Source : "arp",
                        IsOnline = true
                    };
                }
            }
        }

        // Also include OPNsense static DHCP reservations / Unbound host overrides not yet in ARP
        foreach (var st in states)
        {
            var site = string.IsNullOrWhiteSpace(st.Device.Site) ? "default" : st.Device.Site.Trim();
            foreach (var h in st.DhcpHosts.Where(x => x.IsStatic && !string.IsNullOrWhiteSpace(x.IpAddress)))
            {
                if (ipMap.ContainsKey(h.IpAddress))
                {
                    continue;
                }

                var cidr = FindMatchingCidr(h.IpAddress, networksOverview.Networks) ?? InferSlash24(h.IpAddress);
                var net = networksOverview.Networks.FirstOrDefault(n => n.Cidr.Equals(cidr, StringComparison.OrdinalIgnoreCase));
                var vlanId = net?.VlanId;
                var vName = vlanId.HasValue && vlanNames.TryGetValue(vlanId.Value, out var vn) ? vn : null;
                ipMap[h.IpAddress] = new HierarchyIpDto
                {
                    IpAddress = h.IpAddress,
                    NetworkCidr = cidr,
                    DeviceName = !string.IsNullOrWhiteSpace(h.Hostname) ? h.Hostname! : (!string.IsNullOrWhiteSpace(h.Description) ? h.Description! : $"Reserved {h.IpAddress}"),
                    Site = site,
                    InterfaceName = h.InterfaceName,
                    VlanId = vlanId,
                    VlanName = vName,
                    MacAddresses = !string.IsNullOrWhiteSpace(h.MacAddress) ? [h.MacAddress] : [],
                    Source = h.Source,
                    IsOnline = false
                };
            }
        }

        // Build Locations rollup (merging explicitly saved locations + device-referenced sites)
        var savedLocations = _inventory.GetLocations()
            .ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);

        var deviceGroupsBySite = states
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Device.Site) ? "default" : s.Device.Site.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var allSiteNames = savedLocations.Keys
            .Concat(deviceGroupsBySite.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var locations = allSiteNames
            .Select(siteName =>
            {
                savedLocations.TryGetValue(siteName, out var savedLoc);
                var siteDevices = deviceGroupsBySite.GetValueOrDefault(siteName) ?? [];
                var siteIfs = allInterfaces.Where(i => i.Site.Equals(siteName, StringComparison.OrdinalIgnoreCase)).ToList();
                var siteIps = ipMap.Values.Where(ip => ip.Site.Equals(siteName, StringComparison.OrdinalIgnoreCase)).ToList();
                var siteVlans = siteDevices
                    .SelectMany(d => d.Vlans.Select(v => v.VlanId))
                    .Concat(siteIfs.SelectMany(i => i.TaggedVlans.Concat(i.UntaggedVlans)))
                    .Where(v => v > 0)
                    .Distinct()
                    .OrderBy(v => v)
                    .ToList();
                var siteCidrs = siteIps
                    .Select(ip => ip.NetworkCidr)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var locType = savedLoc?.LocationType ?? InferLocationType(siteName, siteDevices);

                return new LocationSummaryDto
                {
                    Id = savedLoc?.Id,
                    Name = savedLoc?.Name ?? siteName,
                    LocationType = locType,
                    ParentLocation = savedLoc?.ParentLocation,
                    Description = savedLoc?.Description,
                    DeviceCount = siteDevices.Count,
                    OnlineDevices = siteDevices.Count(d => d.IsOnline),
                    BridgeCount = siteIfs.Count(i => i.IsBridge),
                    InterfaceCount = siteIfs.Count,
                    VlanCount = siteVlans.Count,
                    NetworkCount = siteCidrs.Count,
                    IpCount = siteIps.Count,
                    VlanIds = siteVlans,
                    NetworkCidrs = siteCidrs,
                    DeviceIds = siteDevices.Select(d => d.Device.Id).ToList()
                };
            })
            .ToList();

        return new HierarchyOverviewDto
        {
            Locations = locations,
            Interfaces = allInterfaces
                .OrderBy(i => i.Site, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(i => i.IsBridge)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Ips = ipMap.Values
                .OrderBy(ip => Version.TryParse(ip.IpAddress, out var v) ? v : new Version(0, 0, 0, 0))
                .ToList()
        };
    }

    private static string InferLocationType(string siteName, IReadOnlyList<DeviceRuntimeState> devices)
    {
        if (devices.Count > 0 && devices.All(d => d.Device.VendorProfile.Equals("proxmox", StringComparison.OrdinalIgnoreCase)))
        {
            return "proxmox-cluster";
        }

        var lower = siteName.ToLowerInvariant();
        if (lower.Contains("proxmox") || lower.Contains("pve") || lower.Contains("cluster")) return "proxmox-cluster";
        if (lower.Contains("rack")) return "rack";
        if (lower.Contains("dc") || lower.Contains("datacenter")) return "datacenter";
        if (lower.Contains("room") || lower.Contains("floor") || lower.Contains("office")) return "room";
        if (lower.Contains("cloud") || lower.Contains("aws") || lower.Contains("hetzner") || lower.Contains("azure")) return "cloud";
        if (lower.Contains("branch")) return "branch";
        return "site";
    }

    private static bool IsBridgeInterfaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("vmbr", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("br-", StringComparison.OrdinalIgnoreCase) ||
               (name.StartsWith("br", StringComparison.OrdinalIgnoreCase) && name.Length <= 5 && name.Skip(2).All(char.IsDigit));
    }

    private static string? InferSlash24(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}.0/24" : null;
    }

    private static string? FindMatchingCidr(string ipStr, IReadOnlyList<DetectedNetworkDto> networks)
    {
        if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        var ipBytes = ip.GetAddressBytes();
        uint ipVal = ((uint)ipBytes[0] << 24) | ((uint)ipBytes[1] << 16) | ((uint)ipBytes[2] << 8) | ipBytes[3];

        string? best = null;
        int bestPrefix = -1;
        foreach (var net in networks)
        {
            var parts = net.Cidr.Split('/');
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var netIp) || !int.TryParse(parts[1], out var prefix))
            {
                continue;
            }

            var nb = netIp.GetAddressBytes();
            uint netVal = ((uint)nb[0] << 24) | ((uint)nb[1] << 16) | ((uint)nb[2] << 8) | nb[3];
            uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
            if ((ipVal & mask) == (netVal & mask) && prefix > bestPrefix)
            {
                bestPrefix = prefix;
                best = net.Cidr;
            }
        }

        return best;
    }
}
