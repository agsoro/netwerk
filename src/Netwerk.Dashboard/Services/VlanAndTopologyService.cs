using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    private volatile string? _cachedNetworksKey;
    private volatile string? _cachedTopologyKey;
    private volatile string? _cachedHierarchyKey;

    private string ComputeStateCacheKey(IReadOnlyList<DeviceRuntimeState> states)
    {
        var hc = new HashCode();
        hc.Add(states.Count);
        var manualLinksCount = _inventory.GetManualTopologyLinks().Count;
        var locationsCount = _inventory.GetLocations().Count;
        hc.Add(manualLinksCount);
        hc.Add(locationsCount);

        long maxPolledTicks = 0;
        int ifSum = 0, vlanSum = 0, nbrSum = 0, ipSum = 0, arpSum = 0, macSum = 0, pveSum = 0, dhcpSum = 0, onlineSum = 0;
        foreach (var st in states)
        {
            ifSum += st.Interfaces.Count;
            vlanSum += st.Vlans.Count;
            nbrSum += st.Neighbors.Count;
            ipSum += st.IpAddresses.Count;
            arpSum += st.ArpTable.Count;
            macSum += st.MacTable.Count;
            pveSum += st.ProxmoxGuests.Count;
            dhcpSum += st.DhcpHosts.Count;
            if (st.IsOnline) onlineSum++;
            var ticks = st.LastPolledAt?.UtcTicks ?? 0;
            if (ticks > maxPolledTicks) maxPolledTicks = ticks;
            hc.Add(st.Device.Id, StringComparer.OrdinalIgnoreCase);
            hc.Add(st.Device.Site, StringComparer.OrdinalIgnoreCase);
            hc.Add(st.Device.Name, StringComparer.OrdinalIgnoreCase);
            hc.Add(st.Device.UpdatedAt.UtcTicks);
        }

        hc.Add(ifSum);
        hc.Add(vlanSum);
        hc.Add(nbrSum);
        hc.Add(ipSum);
        hc.Add(arpSum);
        hc.Add(macSum);
        hc.Add(pveSum);
        hc.Add(dhcpSum);
        hc.Add(onlineSum);
        hc.Add(maxPolledTicks);
        return $"{states.Count}:{manualLinksCount}:{locationsCount}:{ifSum}:{vlanSum}:{nbrSum}:{ipSum}:{arpSum}:{macSum}:{pveSum}:{dhcpSum}:{onlineSum}:{maxPolledTicks}:{hc.ToHashCode()}";
    }

    public NetworksOverviewDto GetNetworksOverview()
    {
        var states = GetDeviceStates();
        var cacheKey = ComputeStateCacheKey(states);
        var cached = _cachedNetworks;
        if (cached is not null && string.Equals(_cachedNetworksKey, cacheKey, StringComparison.Ordinal))
        {
            return cached;
        }
        var vlans = GetVlanMatrix().ToList();
        var vlanById = vlans.ToDictionary(v => v.VlanId);
        var byCidr = new Dictionary<string, DetectedNetworkDto>(StringComparer.OrdinalIgnoreCase);

        // 1. Explicitly configured networks from router/switch/host interface IP tables (SNMP IP-MIB + SSH /ip/address)
        foreach (var st in states)
        {
            foreach (var ip in st.IpAddresses)
            {
                if (string.IsNullOrWhiteSpace(ip.NetworkCidr))
                {
                    continue;
                }

                if (!byCidr.TryGetValue(ip.NetworkCidr, out var net))
                {
                    net = new DetectedNetworkDto
                    {
                        Cidr = ip.NetworkCidr,
                        Source = "device",
                        VlanId = ip.VlanId,
                        Name = !string.IsNullOrWhiteSpace(ip.Comment)
                            ? ip.Comment
                            : (ip.VlanId.HasValue && vlanById.TryGetValue(ip.VlanId.Value, out var vr) ? vr.VlanName : ip.InterfaceName)
                    };
                    byCidr[ip.NetworkCidr] = net;
                }

                if (!net.VlanId.HasValue && ip.VlanId.HasValue)
                {
                    net.VlanId = ip.VlanId;
                }

                if (string.IsNullOrWhiteSpace(net.Name) && !string.IsNullOrWhiteSpace(ip.Comment))
                {
                    net.Name = ip.Comment;
                }

                if (!string.IsNullOrWhiteSpace(ip.IpAddress) && !net.Gateways.Contains(ip.IpAddress, StringComparer.OrdinalIgnoreCase))
                {
                    net.Gateways.Add(ip.IpAddress);
                }

                if (!net.DeviceNames.Contains(st.Device.Name, StringComparer.OrdinalIgnoreCase))
                {
                    net.DeviceNames.Add(st.Device.Name);
                }

                if (!string.IsNullOrWhiteSpace(ip.InterfaceName))
                {
                    var label = $"{st.Device.Name}:{ip.InterfaceName}";
                    if (!net.Interfaces.Contains(label, StringComparer.OrdinalIgnoreCase))
                    {
                        net.Interfaces.Add(label);
                    }
                }
            }
        }

        // 2. Gather all observed IPv4 hosts across managed devices, ARP tables, and LLDP/MNDP neighbors
        var allHostIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in states)
        {
            if (IsRoutableIpv4(st.Device.Host))
            {
                allHostIps.Add(st.Device.Host);
            }

            foreach (var arp in st.ArpTable)
            {
                if (IsRoutableIpv4(arp.IpAddress))
                {
                    allHostIps.Add(arp.IpAddress);
                }
            }

            foreach (var n in st.Neighbors)
            {
                if (!string.IsNullOrWhiteSpace(n.RemoteAddress) && IsRoutableIpv4(n.RemoteAddress))
                {
                    allHostIps.Add(n.RemoteAddress);
                }
            }
        }

        // 3. Assign active hosts to detected networks; infer /24 networks for uncovered host IPs
        foreach (var hostIp in allHostIps)
        {
            var matched = false;
            foreach (var net in byCidr.Values)
            {
                if (IsIpInCidr(hostIp, net.Cidr))
                {
                    net.ActiveHosts.Add(hostIp);
                    matched = true;
                }
            }

            if (!matched && TryInferSlash24(hostIp, out var inferredCidr))
            {
                if (!byCidr.TryGetValue(inferredCidr, out var net))
                {
                    net = new DetectedNetworkDto
                    {
                        Cidr = inferredCidr,
                        Name = $"Detected Subnet ({inferredCidr})",
                        Source = "inferred"
                    };
                    byCidr[inferredCidr] = net;
                }

                net.ActiveHosts.Add(hostIp);
            }
        }

        // 4. Attach matching L2 VLAN port memberships and sort cleanly
        foreach (var net in byCidr.Values)
        {
            net.ActiveHosts = net.ActiveHosts
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(ip => Version.TryParse(ip, out var v) ? v : new Version(0, 0, 0, 0))
                .ToList();
            net.ActiveHostCount = net.ActiveHosts.Count;

            if (net.VlanId.HasValue && vlanById.TryGetValue(net.VlanId.Value, out var vr))
            {
                net.VlanMemberships = vr.Memberships;
                if (string.IsNullOrWhiteSpace(net.Name))
                {
                    net.Name = vr.VlanName;
                }
            }

            if (string.IsNullOrWhiteSpace(net.Name))
            {
                net.Name = net.Cidr;
            }
        }

        var result = new NetworksOverviewDto
        {
            Networks = byCidr.Values
                .OrderBy(n => n.VlanId ?? int.MaxValue)
                .ThenBy(n => n.Cidr, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Vlans = vlans
        };
        _cachedNetworks = result;
        _cachedNetworksKey = cacheKey;
        return result;
    }

    private static bool IsRoutableIpv4(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        IPAddress.TryParse(value.Trim(), out var ip) &&
        ip.AddressFamily == AddressFamily.InterNetwork &&
        ip.GetAddressBytes()[0] != 127;

    private static bool IsIpInCidr(string ipStr, string cidr)
    {
        var parts = cidr.Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(ipStr, out var ip) ||
            !IPAddress.TryParse(parts[0], out var netIp) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            netIp.AddressFamily != AddressFamily.InterNetwork ||
            !int.TryParse(parts[1], out var prefix) ||
            prefix is < 0 or > 32)
        {
            return false;
        }

        var ipBytes = ip.GetAddressBytes();
        var netBytes = netIp.GetAddressBytes();
        uint ipVal = ((uint)ipBytes[0] << 24) | ((uint)ipBytes[1] << 16) | ((uint)ipBytes[2] << 8) | ipBytes[3];
        uint netVal = ((uint)netBytes[0] << 24) | ((uint)netBytes[1] << 16) | ((uint)netBytes[2] << 8) | netBytes[3];
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        return (ipVal & mask) == (netVal & mask);
    }

    private static bool TryInferSlash24(string ipStr, out string cidr)
    {
        cidr = string.Empty;
        if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = ip.GetAddressBytes();
        cidr = $"{b[0]}.{b[1]}.{b[2]}.0/24";
        return true;
    }

    private static bool IsGenericVlanName(int vlanId, string? name) =>
        string.IsNullOrWhiteSpace(name) ||
        name.Trim().Equals($"VLAN {vlanId}", StringComparison.OrdinalIgnoreCase) ||
        name.Trim().Equals($"VLAN{vlanId}", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<int, string> ResolveBestVlanNames(IReadOnlyList<DeviceRuntimeState> states)
    {
        var names = new Dictionary<int, string>();

        void Consider(int vlanId, string? candidate)
        {
            if (IsGenericVlanName(vlanId, candidate))
            {
                return;
            }

            if (!names.ContainsKey(vlanId))
            {
                names[vlanId] = candidate!.Trim();
            }
        }

        // Priority 1: OPNsense / router firewalls first (authoritative VLAN descriptions)
        foreach (var st in states.OrderByDescending(s =>
                     s.Device.VendorProfile.Equals("opnsense", StringComparison.OrdinalIgnoreCase) ||
                     s.Device.DriverType.Equals("opnsense-api", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var m in st.Vlans)
            {
                Consider(m.VlanId, m.VlanName);
            }

            foreach (var ip in st.IpAddresses)
            {
                if (ip.VlanId.HasValue)
                {
                    Consider(ip.VlanId.Value, ip.Comment);
                }
            }
        }

        return names;
    }

    public IReadOnlyList<VlanMatrixRow> GetVlanMatrix(string? site = null)
    {
        var allStates = GetDeviceStates();
        var bestNames = ResolveBestVlanNames(allStates);
        var states = string.IsNullOrWhiteSpace(site)
            ? allStates
            : allStates
                .Where(s => NormalizeSite(s.Device.Site).Equals(site.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
        var byVlan = new Dictionary<int, VlanMatrixRow>();

        foreach (var st in states)
        {
            foreach (var m in st.Vlans)
            {
                if (!byVlan.TryGetValue(m.VlanId, out var row))
                {
                    row = new VlanMatrixRow
                    {
                        VlanId = m.VlanId,
                        VlanName = bestNames.TryGetValue(m.VlanId, out var resolved)
                            ? resolved
                            : (string.IsNullOrWhiteSpace(m.VlanName) ? $"VLAN {m.VlanId}" : m.VlanName)
                    };
                    byVlan[m.VlanId] = row;
                }

                row.Memberships.Add(m);
            }
        }

        foreach (var row in byVlan.Values)
        {
            row.DeviceCount = row.Memberships.Select(m => m.DeviceId).Distinct().Count();
            row.PortCount = row.Memberships.Count;
        }

        return byVlan.Values.OrderBy(r => r.VlanId).ToList();
    }

    private static string NormalizeSite(string? site) =>
        string.IsNullOrWhiteSpace(site) ? "default" : site.Trim();

    private static bool IsUnmanagedHostNode(TopologyNodeDto node) =>
        !node.IsManaged && node.VendorProfile.Equals("host", StringComparison.OrdinalIgnoreCase);

    public TopologyGraphDto GetTopologyGraph(
        string? site = null,
        int? vlanId = null,
        bool includeHosts = true,
        bool clusterSites = false)
    {
        var states = GetDeviceStates();
        var cacheKey = ComputeStateCacheKey(states);
        var full = _cachedFullTopology;
        if (full is null || !string.Equals(_cachedTopologyKey, cacheKey, StringComparison.Ordinal))
        {
            full = BuildFullTopologyGraph(states);
            _cachedFullTopology = full;
            _cachedTopologyKey = cacheKey;
        }

        if (string.IsNullOrWhiteSpace(site) && !vlanId.HasValue && includeHosts && !clusterSites)
        {
            return full;
        }

        return ProjectTopologyGraph(full, site, vlanId, includeHosts, clusterSites);
    }

    private TopologyGraphDto BuildFullTopologyGraph(IReadOnlyList<DeviceRuntimeState> states)
    {
        var graph = new TopologyGraphDto();
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byHost = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nodeById = new Dictionary<string, TopologyNodeDto>(StringComparer.OrdinalIgnoreCase);
        var vlanNames = ResolveBestVlanNames(states);

        foreach (var st in states)
        {
            var ports = BuildNodePorts(st, vlanNames);
            var nodeVlans = ports
                .SelectMany(p => p.TaggedVlans.Concat(p.UntaggedVlans).Concat(p.Pvid.HasValue ? [p.Pvid.Value] : Array.Empty<int>()))
                .Concat(st.Vlans.Select(v => v.VlanId))
                .Distinct()
                .OrderBy(v => v)
                .ToList();

            var nodeMacs = st.Interfaces
                .Where(i => !string.IsNullOrWhiteSpace(i.MacAddress))
                .Select(i => i.MacAddress!.ToUpperInvariant())
                .Concat(st.MacTable.Where(m => m.IsLocal && !string.IsNullOrWhiteSpace(m.MacAddress)).Select(m => m.MacAddress.ToUpperInvariant()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var nodeIps = st.IpAddresses
                .Select(ip => $"{ip.IpAddress}/{ip.PrefixLength}")
                .Prepend(st.Device.Host)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var node = new TopologyNodeDto
            {
                Id = st.Device.Id,
                Label = st.Device.Name,
                Host = st.Device.Host,
                Site = st.Device.Site,
                VendorProfile = st.Device.VendorProfile,
                Model = st.Model,
                IsOnline = st.IsOnline,
                IsManaged = true,
                InterfaceCount = st.InterfaceCount > 0 ? st.InterfaceCount : ports.Count,
                InterfacesUp = st.InterfacesUp > 0 ? st.InterfacesUp : ports.Count(p => p.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase)),
                VlanIds = nodeVlans,
                IpAddresses = nodeIps,
                MacAddresses = nodeMacs,
                Ports = ports
            };

            graph.Nodes.Add(node);
            nodeById[node.Id] = node;
            byName[st.Device.Name] = st.Device.Id;
            if (!string.IsNullOrWhiteSpace(st.Device.Host))
            {
                byHost[st.Device.Host] = st.Device.Id;
            }

            foreach (var ip in st.IpAddresses)
            {
                if (!string.IsNullOrWhiteSpace(ip.IpAddress))
                {
                    byHost.TryAdd(ip.IpAddress, st.Device.Id);
                }
            }
        }

        var edgeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var linkedDevicePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uplinkPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stateById = states.ToDictionary(s => s.Device.Id, StringComparer.OrdinalIgnoreCase);
        var portToConnectedNodes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        void RecordPortPeer(string portKey, string peerId)
        {
            if (!portToConnectedNodes.TryGetValue(portKey, out var peers))
            {
                peers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                portToConnectedNodes[portKey] = peers;
            }

            peers.Add(peerId);
        }

        bool TryResolveSingleApOnPort(string portKey, out DeviceRuntimeState? apState)
        {
            apState = null;
            if (!portToConnectedNodes.TryGetValue(portKey, out var peers) || peers.Count != 1)
            {
                return false;
            }

            var peerId = peers.First();
            if (stateById.TryGetValue(peerId, out var candidate) && IsAccessPointState(candidate))
            {
                apState = candidate;
                return true;
            }

            return false;
        }

        // Fleet-wide ARP (MAC -> IP) and Managed Device MAC lookup (MAC -> DeviceId)
        var macToIp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var macToManagedId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var st in states)
        {
            if (nodeById.TryGetValue(st.Device.Id, out var managedNode))
            {
                foreach (var mac in managedNode.MacAddresses)
                {
                    macToManagedId[mac] = st.Device.Id;
                }
            }

            foreach (var arp in st.ArpTable)
            {
                if (!string.IsNullOrWhiteSpace(arp.MacAddress) && !string.IsNullOrWhiteSpace(arp.IpAddress))
                {
                    var normMac = arp.MacAddress.ToUpperInvariant();
                    macToIp.TryAdd(normMac, arp.IpAddress);
                    if (byHost.TryGetValue(arp.IpAddress, out var managedId))
                    {
                        macToManagedId.TryAdd(normMac, managedId);
                        if (nodeById.TryGetValue(managedId, out var mNode) && !mNode.MacAddresses.Contains(normMac, StringComparer.OrdinalIgnoreCase))
                        {
                            mNode.MacAddresses.Add(normMac);
                        }
                    }
                }
            }
        }

        // Also map any neighbor RemoteMac to an already-known node (managed or discovered) so FDB doesn't duplicate it.
        var macToNodeId = new Dictionary<string, string>(macToManagedId, StringComparer.OrdinalIgnoreCase);
        var ipToNodeId = new Dictionary<string, string>(byHost, StringComparer.OrdinalIgnoreCase);

        static string PairKey(string a, string b) =>
            string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? $"{a}<->{b}" : $"{b}<->{a}";

        var neighborObservations = new List<ResolvedNeighborObservation>();
        var seenObservations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var st in states)
        {
            foreach (var n in st.Neighbors)
            {
                var targetId = n.RemoteDeviceId;
                if (string.IsNullOrWhiteSpace(targetId) && !string.IsNullOrWhiteSpace(n.RemoteSystemName))
                {
                    byName.TryGetValue(n.RemoteSystemName, out targetId);
                }

                if (string.IsNullOrWhiteSpace(targetId) && !string.IsNullOrWhiteSpace(n.RemoteAddress))
                {
                    byHost.TryGetValue(n.RemoteAddress, out targetId);
                }

                if (string.IsNullOrWhiteSpace(targetId) && !string.IsNullOrWhiteSpace(n.RemoteMac))
                {
                    macToNodeId.TryGetValue(n.RemoteMac, out targetId);
                }

                if (string.Equals(targetId, st.Device.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(targetId) && (!string.IsNullOrWhiteSpace(n.RemoteSystemName) || !string.IsNullOrWhiteSpace(n.RemoteAddress)))
                {
                    var extLabel = !string.IsNullOrWhiteSpace(n.RemoteSystemName) ? n.RemoteSystemName : n.RemoteAddress!;
                    targetId = "ext:" + extLabel;
                    if (unknownNodes.Add(targetId))
                    {
                        var extNode = new TopologyNodeDto
                        {
                            Id = targetId,
                            Label = extLabel,
                            Host = n.RemoteAddress ?? n.RemoteMac ?? "discovered",
                            Site = st.Device.Site,
                            VendorProfile = "discovered",
                            IsOnline = true,
                            IsManaged = false,
                            MacAddresses = !string.IsNullOrWhiteSpace(n.RemoteMac) ? [n.RemoteMac.ToUpperInvariant()] : []
                        };
                        graph.Nodes.Add(extNode);
                        nodeById[extNode.Id] = extNode;
                    }
                }

                if (string.IsNullOrWhiteSpace(targetId))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(n.RemoteMac))
                {
                    var normMac = n.RemoteMac.ToUpperInvariant();
                    macToNodeId.TryAdd(normMac, targetId);
                    if (nodeById.TryGetValue(targetId, out var tNode) && !tNode.MacAddresses.Contains(normMac, StringComparer.OrdinalIgnoreCase))
                    {
                        tNode.MacAddresses.Add(normMac);
                    }
                }

                if (!string.IsNullOrWhiteSpace(n.RemoteAddress))
                {
                    ipToNodeId.TryAdd(n.RemoteAddress, targetId);
                }

                var effectiveLocalIf = n.LocalInterface;
                if (IsBridgeInterfaceName(effectiveLocalIf) && !n.Protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase))
                {
                    var candidateMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(n.RemoteMac))
                    {
                        candidateMacs.Add(n.RemoteMac);
                    }

                    if (nodeById.TryGetValue(targetId, out var tNodeForMac))
                    {
                        foreach (var m in tNodeForMac.MacAddresses)
                        {
                            candidateMacs.Add(m);
                        }
                    }

                    var fdbMatch = st.MacTable.FirstOrDefault(m =>
                        !m.IsLocal &&
                        !IsBridgeInterfaceName(m.InterfaceName) &&
                        candidateMacs.Contains(m.MacAddress));
                    if (fdbMatch is not null)
                    {
                        effectiveLocalIf = fdbMatch.InterfaceName;
                    }
                }

                var effectiveRemoteIf = ResolveRemoteInterfaceName(
                    nodeById.GetValueOrDefault(targetId),
                    stateById.GetValueOrDefault(targetId),
                    n.RemoteInterface,
                    n.RemoteMac);

                // Ignore MNDP/LLDP neighbor sightings reported on L3 VLAN SVI or loopback interfaces
                // (e.g. MikroTik MNDP flooding across VLAN10-MANAGEMENT creates fake virtual mesh edges
                // between non-adjacent switches/APs). Real physical ports come from LLDP/CDP or FDB.
                if (!n.Protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase) &&
                    (IsVlanSviOrLoopbackInterface(effectiveLocalIf, nodeById.GetValueOrDefault(st.Device.Id)) ||
                     IsVlanSviOrLoopbackInterface(effectiveRemoteIf, nodeById.GetValueOrDefault(targetId))))
                {
                    continue;
                }

                var localPortKey = $"{st.Device.Id}:{effectiveLocalIf}";
                if (!IsWirelessInterfaceName(effectiveLocalIf))
                {
                    uplinkPorts.Add(localPortKey);
                }

                RecordPortPeer(localPortKey, targetId);
                if (nodeById.TryGetValue(targetId, out var tgt) && tgt.IsManaged)
                {
                    linkedDevicePairs.Add(PairKey(st.Device.Id, targetId));
                    if (!string.IsNullOrWhiteSpace(effectiveRemoteIf) && !effectiveRemoteIf.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        var remotePortKey = $"{targetId}:{effectiveRemoteIf}";
                        if (!IsWirelessInterfaceName(effectiveRemoteIf))
                        {
                            uplinkPorts.Add(remotePortKey);
                        }

                        RecordPortPeer(remotePortKey, st.Device.Id);
                    }
                }

                var obsKey = $"{st.Device.Id}:{effectiveLocalIf}->{targetId}";
                if (seenObservations.Add(obsKey))
                {
                    neighborObservations.Add(new ResolvedNeighborObservation(
                        st.Device.Id,
                        effectiveLocalIf,
                        targetId,
                        effectiveRemoteIf,
                        n.Protocol,
                        n.VlanId));
                }
            }
        }

        // Correlate and merge reciprocal A->B and B->A neighbor observations into a single undirected edge
        // so mismatched LLDP/MNDP remote interface strings never produce duplicate parallel links.
        foreach (var pairGroup in neighborObservations.GroupBy(o => PairKey(o.SourceId, o.TargetId), StringComparer.OrdinalIgnoreCase))
        {
            var endpoints = pairGroup.Key.Split("<->");
            var devA = endpoints[0];
            var aToB = pairGroup.Where(o => o.SourceId.Equals(devA, StringComparison.OrdinalIgnoreCase)).ToList();
            var bToA = pairGroup.Where(o => !o.SourceId.Equals(devA, StringComparison.OrdinalIgnoreCase)).ToList();

            var usedA = new bool[aToB.Count];
            var usedB = new bool[bToA.Count];

            void EmitMergedEdge(ResolvedNeighborObservation a, ResolvedNeighborObservation b)
            {
                var proto = PickPreferredProtocol(a.Protocol, b.Protocol);
                var epA = $"{a.SourceId}:{a.LocalInterface}";
                var epB = $"{b.SourceId}:{b.LocalInterface}";
                var key = string.Compare(epA, epB, StringComparison.OrdinalIgnoreCase) <= 0
                    ? $"{epA}<->{epB}"
                    : $"{epB}<->{epA}";

                if (edgeSet.Add(key))
                {
                    graph.Edges.Add(BuildEdge(
                        key,
                        a.SourceId,
                        a.LocalInterface,
                        b.SourceId,
                        b.LocalInterface,
                        proto,
                        label: null,
                        nodeById,
                        a.VlanId ?? b.VlanId));
                }
            }

            // Pass 1: exact bidirectional port match
            for (var i = 0; i < aToB.Count; i++)
            {
                if (usedA[i]) continue;
                for (var j = 0; j < bToA.Count; j++)
                {
                    if (usedB[j]) continue;
                    if (aToB[i].RemoteInterface.Equals(bToA[j].LocalInterface, StringComparison.OrdinalIgnoreCase) &&
                        bToA[j].RemoteInterface.Equals(aToB[i].LocalInterface, StringComparison.OrdinalIgnoreCase))
                    {
                        usedA[i] = true;
                        usedB[j] = true;
                        EmitMergedEdge(aToB[i], bToA[j]);
                        break;
                    }
                }
            }

            // Pass 2: one-sided port match (one side resolved peer port, the other sent bridge/MAC/unknown)
            for (var i = 0; i < aToB.Count; i++)
            {
                if (usedA[i]) continue;
                for (var j = 0; j < bToA.Count; j++)
                {
                    if (usedB[j]) continue;
                    if (aToB[i].RemoteInterface.Equals(bToA[j].LocalInterface, StringComparison.OrdinalIgnoreCase) ||
                        bToA[j].RemoteInterface.Equals(aToB[i].LocalInterface, StringComparison.OrdinalIgnoreCase))
                    {
                        usedA[i] = true;
                        usedB[j] = true;
                        EmitMergedEdge(aToB[i], bToA[j]);
                        break;
                    }
                }
            }

            // Pass 3: pair remaining reciprocal halves 1-to-1 using both sides' authoritative LocalInterface
            for (var i = 0; i < aToB.Count; i++)
            {
                if (usedA[i]) continue;
                for (var j = 0; j < bToA.Count; j++)
                {
                    if (usedB[j]) continue;
                    usedA[i] = true;
                    usedB[j] = true;
                    EmitMergedEdge(aToB[i], bToA[j]);
                    break;
                }
            }

            // Pass 4: emit any remaining one-sided observations
            foreach (var obs in aToB.Where((_, idx) => !usedA[idx]).Concat(bToA.Where((_, idx) => !usedB[idx])))
            {
                var epA = $"{obs.SourceId}:{obs.LocalInterface}";
                var epB = $"{obs.TargetId}:{obs.RemoteInterface}";
                var key = string.Compare(epA, epB, StringComparison.OrdinalIgnoreCase) <= 0
                    ? $"{epA}<->{epB}"
                    : $"{epB}<->{epA}";

                if (edgeSet.Add(key))
                {
                    graph.Edges.Add(BuildEdge(
                        key,
                        obs.SourceId,
                        obs.LocalInterface,
                        obs.TargetId,
                        obs.RemoteInterface,
                        obs.Protocol,
                        label: null,
                        nodeById,
                        obs.VlanId));
                }
            }
        }

        foreach (var manual in _inventory.GetManualTopologyLinks())
        {
            linkedDevicePairs.Add(PairKey(manual.SourceDeviceId, manual.TargetDeviceId));
            var srcPortKey = $"{manual.SourceDeviceId}:{manual.SourceInterface}";
            var dstPortKey = $"{manual.TargetDeviceId}:{manual.TargetInterface}";
            if (!IsWirelessInterfaceName(manual.SourceInterface))
            {
                uplinkPorts.Add(srcPortKey);
            }

            if (!IsWirelessInterfaceName(manual.TargetInterface))
            {
                uplinkPorts.Add(dstPortKey);
            }

            RecordPortPeer(srcPortKey, manual.TargetDeviceId);
            RecordPortPeer(dstPortKey, manual.SourceDeviceId);
            var edge = BuildEdge(
                "manual:" + manual.Id,
                manual.SourceDeviceId,
                manual.SourceInterface,
                manual.TargetDeviceId,
                manual.TargetInterface,
                "manual",
                manual.Label,
                nodeById,
                explicitVlanId: null,
                explicitCableType: manual.CableType,
                explicitCableColor: manual.CableColor);
            graph.Edges.Add(edge);
        }

        // Correlate Bridge FDB (MAC table) + Fleet ARP to discover switch-to-switch fallback links
        // and endpoint hosts connected to specific switch access ports.
        var portMacCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sightingsByMac = new Dictionary<string, List<(DeviceRuntimeState Device, MacTableEntry Entry)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var st in states)
        {
            foreach (var entry in st.MacTable.Where(e => !e.IsLocal && !string.IsNullOrWhiteSpace(e.MacAddress) && !string.IsNullOrWhiteSpace(e.InterfaceName)))
            {
                var portKey = $"{st.Device.Id}:{entry.InterfaceName}";
                portMacCounts[portKey] = portMacCounts.GetValueOrDefault(portKey) + 1;

                if (!sightingsByMac.TryGetValue(entry.MacAddress, out var list))
                {
                    list = [];
                    sightingsByMac[entry.MacAddress] = list;
                }

                list.Add((st, entry));
            }
        }

        // Pass 1: Known managed and neighbor devices (infrastructure devices first so switch->AP/switch uplinks
        // are established before endpoint hosts are placed).
        var orderedKnownSightings = sightingsByMac
            .Where(kv => macToNodeId.ContainsKey(kv.Key.ToUpperInvariant()))
            .OrderByDescending(kv =>
            {
                var nid = macToNodeId[kv.Key.ToUpperInvariant()];
                return stateById.TryGetValue(nid, out var st) && IsInfraDevice(st);
            })
            .ToList();

        var fdbPlacedNonInfraHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (mac, sightings) in orderedKnownSightings)
        {
            var normMac = mac.ToUpperInvariant();
            var existingNodeId = macToNodeId[normMac];
            if (nodeById.TryGetValue(existingNodeId, out var existingNode) && !existingNode.MacAddresses.Contains(normMac, StringComparer.OrdinalIgnoreCase))
            {
                existingNode.MacAddresses.Add(normMac);
            }

            if (!macToManagedId.ContainsKey(normMac))
            {
                continue;
            }

            var targetIsInfra = stateById.TryGetValue(existingNodeId, out var targetState) && IsInfraDevice(targetState);
            var targetIsAp = targetState is not null && IsAccessPointState(targetState);

            // Multi-NIC regular hosts/VMs (e.g. a VM with net0..net9) must not be attached to multiple switches
            // via FDB, which would turn an endpoint VM into a fake transit bridge between switches.
            if (!targetIsInfra && fdbPlacedNonInfraHosts.Contains(existingNodeId))
            {
                continue;
            }

            // Proxmox VMs/LXCs already wired to their parent hypervisor via proxmox-bridge should not
            // receive duplicate upstream switch FDB links (which bypass the hypervisor and inherit switch trunk VLANs).
            if (targetState is not null &&
                string.Equals(targetState.ExtendedProperties.GetValueOrDefault("isVirtualMachine"), "true", StringComparison.OrdinalIgnoreCase) &&
                targetState.ExtendedProperties.TryGetValue("proxmoxHostId", out var pveHostId) &&
                !string.IsNullOrWhiteSpace(pveHostId) &&
                linkedDevicePairs.Contains(PairKey(pveHostId, existingNodeId)))
            {
                continue;
            }

            var best = sightings
                .Where(s => !string.Equals(s.Device.Device.Id, existingNodeId, StringComparison.OrdinalIgnoreCase))
                .Where(s => !linkedDevicePairs.Contains(PairKey(s.Device.Device.Id, existingNodeId)))
                // An AP's wired uplink port (e.g. cAP ax ether1) faces upstream toward the switch/LAN, never downstream.
                .Where(s => !IsApWiredUplinkSighting(s.Device, s.Entry.InterfaceName))
                // Leaf Access Points must never be chosen as an FDB transit parent for switches/routers/firewalls.
                .Where(s => !(targetIsInfra && !targetIsAp && IsAccessPointState(s.Device)))
                .OrderBy(s => uplinkPorts.Contains($"{s.Device.Device.Id}:{s.Entry.InterfaceName}") ? 1 : 0)
                .ThenByDescending(s => !targetIsInfra && (IsWirelessInterfaceName(s.Entry.InterfaceName) || IsAccessPointState(s.Device)))
                .ThenBy(s => portMacCounts.GetValueOrDefault($"{s.Device.Device.Id}:{s.Entry.InterfaceName}", int.MaxValue))
                .ThenByDescending(s => targetIsInfra && IsFiberInterfaceName(s.Entry.InterfaceName))
                .FirstOrDefault();

            if (best.Device is null)
            {
                continue;
            }

            var bestPortKey = $"{best.Device.Device.Id}:{best.Entry.InterfaceName}";
            // If this host was only seen on a switch uplink port that feeds a single leaf AP, attribute it to that AP.
            if (!targetIsInfra &&
                uplinkPorts.Contains(bestPortKey) &&
                TryResolveSingleApOnPort(bestPortKey, out var leafAp) &&
                leafAp is not null &&
                !string.Equals(leafAp.Device.Id, existingNodeId, StringComparison.OrdinalIgnoreCase) &&
                !linkedDevicePairs.Contains(PairKey(leafAp.Device.Id, existingNodeId)))
            {
                var apIf = GetApClientInterface(leafAp);
                var apKey = $"fdb:{leafAp.Device.Id}:{apIf}->{existingNodeId}";
                if (edgeSet.Add(apKey))
                {
                    linkedDevicePairs.Add(PairKey(leafAp.Device.Id, existingNodeId));
                    if (!targetIsInfra)
                    {
                        fdbPlacedNonInfraHosts.Add(existingNodeId);
                    }
                    graph.Edges.Add(BuildEdge(
                        apKey,
                        leafAp.Device.Id,
                        apIf,
                        existingNodeId,
                        "nic",
                        "fdb",
                        label: null,
                        nodeById,
                        best.Entry.VlanId));
                }

                continue;
            }

            var key = $"fdb:{best.Device.Device.Id}:{best.Entry.InterfaceName}->{existingNodeId}";
            if (edgeSet.Add(key))
            {
                linkedDevicePairs.Add(PairKey(best.Device.Device.Id, existingNodeId));
                if (!targetIsInfra)
                {
                    fdbPlacedNonInfraHosts.Add(existingNodeId);
                }
                if (targetIsInfra && !IsWirelessInterfaceName(best.Entry.InterfaceName))
                {
                    uplinkPorts.Add(bestPortKey);
                    RecordPortPeer(bestPortKey, existingNodeId);
                }

                // For switch-to-switch FDB fallback links, resolve the peer's real port from its own MAC table
                // (e.g. sfp-sfpplus1) instead of creating a synthetic "uplink" port.
                var resolvedTargetIf = targetIsInfra ? "uplink" : "nic";
                if (targetIsInfra && targetState is not null && nodeById.TryGetValue(best.Device.Device.Id, out var srcNodeForFdb))
                {
                    var srcMacs = new HashSet<string>(srcNodeForFdb.MacAddresses, StringComparer.OrdinalIgnoreCase);
                    var peerFdbMatch = targetState.MacTable
                        .Where(m => !m.IsLocal && !IsBridgeInterfaceName(m.InterfaceName) && srcMacs.Contains(m.MacAddress))
                        .OrderBy(m => portMacCounts.GetValueOrDefault($"{targetState.Device.Id}:{m.InterfaceName}", int.MaxValue))
                        .ThenByDescending(m => IsFiberInterfaceName(m.InterfaceName))
                        .FirstOrDefault();
                    if (peerFdbMatch is not null)
                    {
                        resolvedTargetIf = peerFdbMatch.InterfaceName;
                        var peerPortKey = $"{existingNodeId}:{resolvedTargetIf}";
                        if (!IsWirelessInterfaceName(resolvedTargetIf))
                        {
                            uplinkPorts.Add(peerPortKey);
                            RecordPortPeer(peerPortKey, best.Device.Device.Id);
                        }
                    }
                }

                graph.Edges.Add(BuildEdge(
                    key,
                    best.Device.Device.Id,
                    best.Entry.InterfaceName,
                    existingNodeId,
                    resolvedTargetIf,
                    "fdb",
                    label: null,
                    nodeById,
                    best.Entry.VlanId));
            }
        }

        // Pass 2: Unmanaged endpoint devices — group by resolved IP/DHCP (device-centric, not MAC-centric).
        // Wireless interfaces and APs are exempt from the 12-MAC switch-port uplink heuristic, and hosts seen
        // only on a switch port feeding a single leaf AP are attributed to that AP.
        foreach (var (mac, sightings) in sightingsByMac)
        {
            var normMac = mac.ToUpperInvariant();
            if (macToNodeId.ContainsKey(normMac))
            {
                continue;
            }

            var accessCandidates = sightings
                .Where(s => !uplinkPorts.Contains($"{s.Device.Device.Id}:{s.Entry.InterfaceName}"))
                .Where(s => !IsApWiredUplinkSighting(s.Device, s.Entry.InterfaceName))
                .Where(s =>
                    IsWirelessInterfaceName(s.Entry.InterfaceName) ||
                    IsAccessPointState(s.Device) ||
                    portMacCounts.GetValueOrDefault($"{s.Device.Device.Id}:{s.Entry.InterfaceName}", 0) <= 12)
                .OrderByDescending(s => IsWirelessInterfaceName(s.Entry.InterfaceName) || IsAccessPointState(s.Device))
                .ThenBy(s => portMacCounts.GetValueOrDefault($"{s.Device.Device.Id}:{s.Entry.InterfaceName}", int.MaxValue))
                .ToList();

            DeviceRuntimeState chosenDevice;
            string chosenInterface;
            int? chosenVlanId;

            if (accessCandidates.Count > 0)
            {
                var chosen = accessCandidates[0];
                chosenDevice = chosen.Device;
                chosenInterface = chosen.Entry.InterfaceName;
                chosenVlanId = chosen.Entry.VlanId;
            }
            else
            {
                // Fallback: if the MAC was seen on a switch uplink port feeding a single leaf AP (whose own
                // MAC table wasn't reported), connect the host to that AP.
                var apFallback = sightings
                    .Select(s =>
                    {
                        var pk = $"{s.Device.Device.Id}:{s.Entry.InterfaceName}";
                        return TryResolveSingleApOnPort(pk, out var ap) && ap is not null
                            ? (Ap: ap, Sighting: s, Count: portMacCounts.GetValueOrDefault(pk, int.MaxValue))
                            : default;
                    })
                    .Where(x => x.Ap is not null)
                    .OrderBy(x => x.Count)
                    .FirstOrDefault();

                if (apFallback.Ap is null)
                {
                    continue;
                }

                chosenDevice = apFallback.Ap;
                chosenInterface = GetApClientInterface(apFallback.Ap);
                chosenVlanId = apFallback.Sighting.Entry.VlanId;
            }

            var resolvedIp = macToIp.GetValueOrDefault(normMac);
            var dhcpEntry = states
                .SelectMany(s => s.DhcpHosts)
                .FirstOrDefault(h =>
                    (!string.IsNullOrWhiteSpace(resolvedIp) && h.IpAddress.Equals(resolvedIp, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(h.MacAddress) && h.MacAddress.Equals(normMac, StringComparison.OrdinalIgnoreCase)));
            if (string.IsNullOrWhiteSpace(resolvedIp) && !string.IsNullOrWhiteSpace(dhcpEntry?.IpAddress))
            {
                resolvedIp = dhcpEntry.IpAddress;
            }

            if (!string.IsNullOrWhiteSpace(resolvedIp) && ipToNodeId.TryGetValue(resolvedIp, out var nodeByIp))
            {
                if (nodeById.TryGetValue(nodeByIp, out var existingIpNode) && !existingIpNode.MacAddresses.Contains(normMac, StringComparer.OrdinalIgnoreCase))
                {
                    existingIpNode.MacAddresses.Add(normMac);
                }

                macToNodeId.TryAdd(normMac, nodeByIp);
                continue;
            }

            // Unresolved L2-only MACs (no ARP IP or DHCP identity) stay as learned MACs on the switch/AP port
            // rather than creating synthetic "Device on <switch>:<port>" boxes.
            if (string.IsNullOrWhiteSpace(resolvedIp) && string.IsNullOrWhiteSpace(dhcpEntry?.Hostname))
            {
                if (nodeById.TryGetValue(chosenDevice.Device.Id, out var switchNode))
                {
                    var switchPort = FindOrCreatePort(switchNode, chosenInterface);
                    if (switchPort is not null && !switchPort.LearnedMacs.Contains(normMac, StringComparer.OrdinalIgnoreCase))
                    {
                        switchPort.LearnedMacs.Add(normMac);
                    }
                }

                continue;
            }

            var hostNodeId = !string.IsNullOrWhiteSpace(resolvedIp)
                ? "host-ip:" + resolvedIp
                : "host-dhcp:" + dhcpEntry!.Hostname!.Trim().ToLowerInvariant();

            if (unknownNodes.Add(hostNodeId))
            {
                var hostLabel = !string.IsNullOrWhiteSpace(dhcpEntry?.Hostname)
                    ? dhcpEntry.Hostname!
                    : resolvedIp!;
                var hostNode = new TopologyNodeDto
                {
                    Id = hostNodeId,
                    Label = hostLabel,
                    Host = !string.IsNullOrWhiteSpace(resolvedIp) ? resolvedIp : normMac,
                    Site = chosenDevice.Device.Site,
                    VendorProfile = "host",
                    Model = !string.IsNullOrWhiteSpace(dhcpEntry?.Description) ? dhcpEntry.Description : "Connected Device",
                    IsOnline = true,
                    IsManaged = false,
                    MacAddresses = [normMac],
                    VlanIds = chosenVlanId.HasValue ? [chosenVlanId.Value] : []
                };
                graph.Nodes.Add(hostNode);
                nodeById[hostNode.Id] = hostNode;
                if (!string.IsNullOrWhiteSpace(resolvedIp))
                {
                    ipToNodeId[resolvedIp] = hostNodeId;
                }
            }
            else if (nodeById.TryGetValue(hostNodeId, out var groupedNode))
            {
                if (!groupedNode.MacAddresses.Contains(normMac, StringComparer.OrdinalIgnoreCase))
                {
                    groupedNode.MacAddresses.Add(normMac);
                }

                if (chosenVlanId.HasValue && !groupedNode.VlanIds.Contains(chosenVlanId.Value))
                {
                    groupedNode.VlanIds.Add(chosenVlanId.Value);
                    groupedNode.VlanIds.Sort();
                }
            }

            macToNodeId.TryAdd(normMac, hostNodeId);

            var edgeKey = $"fdb:{chosenDevice.Device.Id}:{chosenInterface}->{hostNodeId}";
            if (edgeSet.Add(edgeKey))
            {
                graph.Edges.Add(BuildEdge(
                    edgeKey,
                    chosenDevice.Device.Id,
                    chosenInterface,
                    hostNodeId,
                    "nic",
                    "fdb",
                    label: null,
                    nodeById,
                    chosenVlanId));
            }
        }

        foreach (var node in graph.Nodes)
        {
            foreach (var port in node.Ports)
            {
                if (port.LearnedMacs.Count > 1)
                {
                    port.LearnedMacs.Sort(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        // Propagate discovered VLANs onto unmanaged connected hosts so VLAN filtering highlights them too.
        foreach (var edge in graph.Edges)
        {
            if (nodeById.TryGetValue(edge.Target, out var targetNode) && !targetNode.IsManaged && edge.Vlans.Count > 0)
            {
                targetNode.VlanIds = targetNode.VlanIds.Concat(edge.Vlans).Distinct().OrderBy(v => v).ToList();
            }
        }

        // Build summary of available VLANs for UI filtering.
        var allVlanIds = graph.Nodes.SelectMany(n => n.VlanIds)
            .Concat(graph.Edges.SelectMany(e => e.Vlans))
            .Distinct()
            .OrderBy(v => v)
            .ToList();

        foreach (var vid in allVlanIds)
        {
            graph.AvailableVlans.Add(new TopologyVlanSummaryDto
            {
                VlanId = vid,
                VlanName = vlanNames.TryGetValue(vid, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"VLAN {vid}",
                NodeCount = graph.Nodes.Count(n => n.VlanIds.Contains(vid)),
                LinkCount = graph.Edges.Count(e => e.Vlans.Contains(vid))
            });
        }

        graph.TotalDeviceCount = states.Count;
        graph.HiddenHostCount = 0;
        graph.SiteClusters = BuildSiteClusters(graph.Nodes, states);

        return graph;
    }

    private List<TopologySiteClusterDto> BuildSiteClusters(
        IReadOnlyList<TopologyNodeDto> nodes,
        IReadOnlyList<DeviceRuntimeState> states)
    {
        var savedLocations = _inventory.GetLocations()
            .ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);
        var activeAlarms = _alarms.GetAlarms(includeCleared: false, limit: 1000);

        var statesBySite = states
            .GroupBy(s => NormalizeSite(s.Device.Site), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var nodesBySite = nodes
            .GroupBy(n => NormalizeSite(n.Site), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var allSites = nodesBySite.Keys
            .Concat(statesBySite.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var clusters = new List<TopologySiteClusterDto>(allSites.Count);
        foreach (var siteName in allSites)
        {
            savedLocations.TryGetValue(siteName, out var savedLoc);
            var siteNodes = nodesBySite.GetValueOrDefault(siteName) ?? [];
            var siteStates = statesBySite.GetValueOrDefault(siteName) ?? [];

            var siteDeviceIds = siteStates.Select(s => s.Device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var siteDeviceNames = siteStates.Select(s => s.Device.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var alarmCount = activeAlarms.Count(a =>
                siteDeviceIds.Any(id => a.Originator.Contains(id, StringComparison.OrdinalIgnoreCase)) ||
                siteDeviceNames.Any(name => !string.IsNullOrWhiteSpace(name) && a.Originator.StartsWith(name, StringComparison.OrdinalIgnoreCase)));

            var managedNodes = siteNodes.Where(n => n.IsManaged).ToList();
            clusters.Add(new TopologySiteClusterDto
            {
                Site = savedLoc?.Name ?? siteName,
                LocationType = savedLoc?.LocationType ?? InferLocationType(siteName, siteStates),
                ParentLocation = savedLoc?.ParentLocation,
                DeviceCount = managedNodes.Count > 0 ? managedNodes.Count : siteNodes.Count,
                OnlineCount = managedNodes.Count > 0 ? managedNodes.Count(n => n.IsOnline) : siteNodes.Count(n => n.IsOnline),
                AlarmCount = alarmCount,
                VlanIds = siteNodes.SelectMany(n => n.VlanIds).Distinct().OrderBy(v => v).ToList(),
                NodeIds = siteNodes.Select(n => n.Id).ToList()
            });
        }

        return clusters;
    }

    private static TopologyGraphDto ProjectTopologyGraph(
        TopologyGraphDto full,
        string? site,
        int? vlanId,
        bool includeHosts,
        bool clusterSites)
    {
        IEnumerable<TopologyNodeDto> nodeQuery = full.Nodes;
        var hiddenHostCount = 0;

        if (!includeHosts)
        {
            hiddenHostCount = full.Nodes.Count(IsUnmanagedHostNode);
            nodeQuery = nodeQuery.Where(n => !IsUnmanagedHostNode(n));
        }

        if (!string.IsNullOrWhiteSpace(site))
        {
            var targetSite = site.Trim();
            nodeQuery = nodeQuery.Where(n => NormalizeSite(n.Site).Equals(targetSite, StringComparison.OrdinalIgnoreCase));
        }

        var filteredNodes = nodeQuery.ToList();
        var allowedNodeIds = filteredNodes.Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filteredEdges = full.Edges
            .Where(e => allowedNodeIds.Contains(e.Source) && allowedNodeIds.Contains(e.Target))
            .ToList();

        if (vlanId.HasValue)
        {
            var vid = vlanId.Value;
            filteredEdges = filteredEdges
                .Where(e => e.Vlans.Contains(vid) || e.SourceVlans.Contains(vid) || e.TargetVlans.Contains(vid))
                .ToList();

            var edgeEndpointIds = filteredEdges
                .SelectMany(e => new[] { e.Source, e.Target })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            filteredNodes = filteredNodes
                .Where(n => n.VlanIds.Contains(vid) || edgeEndpointIds.Contains(n.Id))
                .ToList();

            var finalIds = filteredNodes.Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            filteredEdges = filteredEdges
                .Where(e => finalIds.Contains(e.Source) && finalIds.Contains(e.Target))
                .ToList();
        }

        if (clusterSites && string.IsNullOrWhiteSpace(site))
        {
            var nodeToSite = filteredNodes.ToDictionary(
                n => n.Id,
                n => NormalizeSite(n.Site),
                StringComparer.OrdinalIgnoreCase);

            var clusterBySite = full.SiteClusters.ToDictionary(
                c => NormalizeSite(c.Site),
                StringComparer.OrdinalIgnoreCase);

            var activeSites = filteredNodes
                .Select(n => NormalizeSite(n.Site))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var clusterNodes = new List<TopologyNodeDto>(activeSites.Count);
            foreach (var siteName in activeSites)
            {
                var siteNodes = filteredNodes
                    .Where(n => NormalizeSite(n.Site).Equals(siteName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                clusterBySite.TryGetValue(siteName, out var meta);
                var managed = siteNodes.Where(n => n.IsManaged).ToList();
                var devCount = managed.Count > 0 ? managed.Count : siteNodes.Count;
                var onlineCount = managed.Count > 0 ? managed.Count(n => n.IsOnline) : siteNodes.Count(n => n.IsOnline);

                clusterNodes.Add(new TopologyNodeDto
                {
                    Id = "cluster:" + siteName,
                    Label = meta?.Site ?? siteName,
                    Host = $"{devCount} device{(devCount == 1 ? "" : "s")}",
                    Site = meta?.Site ?? siteName,
                    VendorProfile = "site-cluster",
                    Model = meta?.LocationType ?? "site",
                    IsOnline = onlineCount > 0 || devCount == 0,
                    IsManaged = true,
                    InterfaceCount = devCount,
                    InterfacesUp = onlineCount,
                    VlanIds = siteNodes.SelectMany(n => n.VlanIds).Distinct().OrderBy(v => v).ToList()
                });
            }

            var interSiteGroups = new Dictionary<string, List<TopologyEdgeDto>>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in filteredEdges)
            {
                if (!nodeToSite.TryGetValue(edge.Source, out var srcSite) ||
                    !nodeToSite.TryGetValue(edge.Target, out var dstSite) ||
                    srcSite.Equals(dstSite, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var a = "cluster:" + srcSite;
                var b = "cluster:" + dstSite;
                var pairKey = string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0
                    ? $"{a}<->{b}"
                    : $"{b}<->{a}";

                if (!interSiteGroups.TryGetValue(pairKey, out var list))
                {
                    list = [];
                    interSiteGroups[pairKey] = list;
                }

                list.Add(edge);
            }

            var aggregatedEdges = new List<TopologyEdgeDto>(interSiteGroups.Count);
            foreach (var (pairKey, group) in interSiteGroups)
            {
                var parts = pairKey.Split("<->");
                var clusterA = parts[0];
                var clusterB = parts[1];
                var combinedVlans = group.SelectMany(e => e.Vlans).Distinct().OrderBy(v => v).ToList();
                long? totalSpeed = group.Any(e => e.SpeedMbps is > 0)
                    ? group.Where(e => e.SpeedMbps is > 0).Sum(e => e.SpeedMbps!.Value)
                    : null;
                var anyMismatch = group.Any(e => e.VlanMismatch);
                var mismatchReasons = group
                    .Where(e => !string.IsNullOrWhiteSpace(e.VlanMismatchReason))
                    .Select(e => e.VlanMismatchReason!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .ToList();
                var cableType = group.Any(e => e.CableType.Equals("fiber", StringComparison.OrdinalIgnoreCase))
                    ? "fiber"
                    : group.Any(e => e.CableType.Equals("lag", StringComparison.OrdinalIgnoreCase))
                        ? "lag"
                        : group.Any(e => e.CableType.Equals("wireless", StringComparison.OrdinalIgnoreCase))
                            ? "wireless"
                            : group[0].CableType;

                aggregatedEdges.Add(new TopologyEdgeDto
                {
                    Id = "agg:" + pairKey,
                    Source = clusterA,
                    Target = clusterB,
                    SourceInterface = $"{group.Count} link{(group.Count == 1 ? "" : "s")}",
                    TargetInterface = $"{group.Count} link{(group.Count == 1 ? "" : "s")}",
                    Protocol = group.Select(e => e.Protocol).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                        ? group[0].Protocol
                        : "aggregated",
                    CableType = cableType,
                    Label = $"{group.Count} inter-site link{(group.Count == 1 ? "" : "s")}",
                    Vlans = combinedVlans,
                    SourceVlans = combinedVlans,
                    TargetVlans = combinedVlans,
                    VlanMismatch = anyMismatch,
                    VlanMismatchReason = mismatchReasons.Count > 0 ? string.Join("; ", mismatchReasons) : null,
                    SpeedMbps = totalSpeed,
                    OperStatus = group.Any(e => string.Equals(e.OperStatus, "up", StringComparison.OrdinalIgnoreCase))
                        ? "up"
                        : (group.Any(e => string.Equals(e.OperStatus, "down", StringComparison.OrdinalIgnoreCase)) ? "down" : null),
                    RxBps = group.Any(e => e.RxBps.HasValue) ? group.Sum(e => e.RxBps ?? 0) : null,
                    TxBps = group.Any(e => e.TxBps.HasValue) ? group.Sum(e => e.TxBps ?? 0) : null,
                    UtilizationPercent = group.Any(e => e.UtilizationPercent.HasValue) ? group.Max(e => e.UtilizationPercent ?? 0) : null,
                    ErrorCount = group.Sum(e => e.ErrorCount),
                    IsAggregated = true,
                    AggregatedLinkCount = group.Count
                });
            }

            return new TopologyGraphDto
            {
                Nodes = clusterNodes,
                Edges = aggregatedEdges,
                AvailableVlans = full.AvailableVlans,
                SiteClusters = full.SiteClusters,
                TotalDeviceCount = full.TotalDeviceCount,
                HiddenHostCount = hiddenHostCount
            };
        }

        return new TopologyGraphDto
        {
            Nodes = filteredNodes,
            Edges = filteredEdges,
            AvailableVlans = full.AvailableVlans,
            SiteClusters = full.SiteClusters,
            TotalDeviceCount = full.TotalDeviceCount,
            HiddenHostCount = hiddenHostCount
        };
    }

    private static List<TopologyPortDto> BuildNodePorts(DeviceRuntimeState st, Dictionary<int, string> vlanNames)
    {
        var portMap = new Dictionary<string, TopologyPortDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var iface in st.Interfaces)
        {
            var tagged = iface.TaggedVlans.Distinct().OrderBy(v => v).ToList();
            var untagged = iface.UntaggedVlans.Distinct().OrderBy(v => v).ToList();
            var mode = DerivePortMode(tagged, untagged, iface.Pvid);

            portMap[iface.Name] = new TopologyPortDto
            {
                Name = iface.Name,
                AdminStatus = iface.AdminStatus,
                OperStatus = iface.OperStatus,
                SpeedMbps = iface.SpeedMbps,
                Mode = mode,
                Pvid = iface.Pvid,
                TaggedVlans = tagged,
                UntaggedVlans = untagged,
                CableType = InferCableType(iface.Name, null, null, iface.SpeedMbps, iface.MediaType),
                MediaType = iface.MediaType,
                Duplex = iface.Duplex,
                RxBps = iface.RxBps,
                TxBps = iface.TxBps,
                UtilizationPercent = iface.UtilizationPercent,
                InErrors = iface.InErrors,
                OutErrors = iface.OutErrors
            };
        }

        foreach (var m in st.Vlans)
        {
            if (!string.IsNullOrWhiteSpace(m.VlanName) && !vlanNames.ContainsKey(m.VlanId))
            {
                vlanNames[m.VlanId] = m.VlanName;
            }

            if (!portMap.TryGetValue(m.InterfaceName, out var port))
            {
                port = new TopologyPortDto
                {
                    Name = m.InterfaceName,
                    AdminStatus = "up",
                    OperStatus = "up"
                };
                portMap[m.InterfaceName] = port;
            }

            if (m.IsTagged)
            {
                if (!port.TaggedVlans.Contains(m.VlanId))
                {
                    port.TaggedVlans.Add(m.VlanId);
                }
            }
            else
            {
                if (!port.UntaggedVlans.Contains(m.VlanId))
                {
                    port.UntaggedVlans.Add(m.VlanId);
                }
            }

            if (m.IsPvid)
            {
                port.Pvid = m.VlanId;
            }

            if (!string.IsNullOrWhiteSpace(m.FrameTypes))
            {
                port.FrameTypes = m.FrameTypes;
            }

            if (m.IngressFiltering.HasValue)
            {
                port.IngressFiltering = m.IngressFiltering;
            }
        }

        foreach (var port in portMap.Values)
        {
            port.TaggedVlans.Sort();
            port.UntaggedVlans.Sort();
            port.Mode = DerivePortMode(port.TaggedVlans, port.UntaggedVlans, port.Pvid, port.FrameTypes);
        }

        return portMap.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string DerivePortMode(List<int> tagged, List<int> untagged, int? pvid, string? frameTypes = null)
    {
        if (string.Equals(frameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase))
        {
            return "trunk";
        }

        if (string.Equals(frameTypes, "admit-only-untagged-and-priority-tagged", StringComparison.OrdinalIgnoreCase))
        {
            return "access";
        }

        var hasTagged = tagged.Count > 0;
        var hasUntagged = untagged.Count > 0 || pvid.HasValue;
        return (hasTagged, hasUntagged) switch
        {
            (true, true) => "hybrid",
            (true, false) => "trunk",
            (false, true) => "access",
            _ => "routed"
        };
    }

    private static TopologyEdgeDto BuildEdge(
        string id,
        string sourceId,
        string sourceInterface,
        string targetId,
        string targetInterface,
        string protocol,
        string? label,
        Dictionary<string, TopologyNodeDto> nodeById,
        int? explicitVlanId = null,
        string? explicitCableType = null,
        string? explicitCableColor = null)
    {
        nodeById.TryGetValue(sourceId, out var sourceNode);
        nodeById.TryGetValue(targetId, out var targetNode);

        var srcPort = FindOrCreatePort(sourceNode, sourceInterface);
        var dstPort = FindOrCreatePort(targetNode, targetInterface);

        long? speed = srcPort is { SpeedMbps: > 0 } ? srcPort.SpeedMbps
            : (dstPort is { SpeedMbps: > 0 } ? dstPort.SpeedMbps : null);

        var cableType = InferCableType(
            sourceInterface,
            targetInterface,
            protocol,
            speed,
            srcPort?.MediaType ?? dstPort?.MediaType,
            explicitCableType);

        AttachPortPeer(srcPort, targetNode, targetInterface, protocol, cableType);
        AttachPortPeer(dstPort, sourceNode, sourceInterface, protocol, cableType);

        var srcIsBridge = IsBridgeInterfaceName(sourceInterface);
        var dstIsBridge = IsBridgeInterfaceName(targetInterface);
        var srcVlans = srcIsBridge ? [] : GetPortVlans(srcPort);
        var dstVlans = dstIsBridge ? [] : GetPortVlans(dstPort);
        var srcTagged = srcIsBridge || srcPort is null ? [] : srcPort.TaggedVlans.Distinct().OrderBy(v => v).ToList();
        var srcUntagged = srcIsBridge || srcPort is null ? [] : srcPort.UntaggedVlans.Distinct().OrderBy(v => v).ToList();
        var dstTagged = dstIsBridge || dstPort is null ? [] : dstPort.TaggedVlans.Distinct().OrderBy(v => v).ToList();
        var dstUntagged = dstIsBridge || dstPort is null ? [] : dstPort.UntaggedVlans.Distinct().OrderBy(v => v).ToList();

        var isFdbHostEndpoint = protocol.Equals("fdb", StringComparison.OrdinalIgnoreCase) &&
                                targetInterface.Equals("nic", StringComparison.OrdinalIgnoreCase);
        var isInfraTrunk =
            (srcPort?.Mode is "trunk" or "hybrid" || dstPort?.Mode is "trunk" or "hybrid") &&
            !protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase) &&
            !isFdbHostEndpoint &&
            targetNode is { IsManaged: true };

        List<int> combinedVlans;
        if (explicitVlanId.HasValue && !isInfraTrunk)
        {
            // Explicit link VLAN (e.g. proxmox-bridge VM tag or single-host FDB VLAN) is authoritative
            combinedVlans = [explicitVlanId.Value];
        }
        else if (isFdbHostEndpoint && srcPort?.Mode is "trunk" or "hybrid")
        {
            // Never dump a switch trunk port's full VLAN list (e.g. WAN VLAN 2) onto a single host/VM NIC
            combinedVlans = dstVlans.Count > 0
                ? dstVlans
                : (targetNode?.VlanIds.Distinct().OrderBy(v => v).ToList() ?? []);
        }
        else if (srcIsBridge && !dstIsBridge)
        {
            // Never dump all bridge VLANs onto a single-port/host link
            combinedVlans = dstVlans;
        }
        else if (dstIsBridge && !srcIsBridge)
        {
            combinedVlans = srcVlans;
        }
        else
        {
            combinedVlans = srcVlans
                .Concat(dstVlans)
                .Distinct()
                .OrderBy(v => v)
                .ToList();
        }

        if (combinedVlans.Count == 0 && explicitVlanId.HasValue)
        {
            combinedVlans = [explicitVlanId.Value];
        }

        var (vlanMismatch, vlanMismatchReason) = EvaluateVlanMismatch(
            sourceNode,
            targetNode,
            srcPort,
            dstPort,
            srcIsBridge,
            dstIsBridge,
            protocol,
            srcTagged,
            srcUntagged,
            dstTagged,
            dstUntagged);

        var operStatus = srcPort?.OperStatus is "down" || dstPort?.OperStatus is "down"
            ? "down"
            : (srcPort?.OperStatus is "up" || dstPort?.OperStatus is "up" ? "up" : null);

        double? rxBps = srcPort?.RxBps ?? dstPort?.TxBps;
        double? txBps = srcPort?.TxBps ?? dstPort?.RxBps;
        double? utilization = (srcPort?.UtilizationPercent, dstPort?.UtilizationPercent) switch
        {
            (double a, double b) => Math.Max(a, b),
            (double a, null) => a,
            (null, double b) => b,
            _ => null
        };
        long errorCount = (srcPort?.InErrors ?? 0) + (srcPort?.OutErrors ?? 0) +
                          (dstPort?.InErrors ?? 0) + (dstPort?.OutErrors ?? 0);

        return new TopologyEdgeDto
        {
            Id = id,
            Source = sourceId,
            Target = targetId,
            SourceInterface = sourceInterface,
            TargetInterface = targetInterface,
            Protocol = protocol,
            CableType = cableType,
            CableColor = explicitCableColor,
            Label = !string.IsNullOrWhiteSpace(label) ? label : $"{sourceInterface} ↔ {targetInterface}",
            SourcePortMode = srcPort?.Mode,
            TargetPortMode = dstPort?.Mode,
            SourcePvid = srcPort?.Pvid,
            TargetPvid = dstPort?.Pvid,
            SourceTaggedVlans = srcTagged,
            SourceUntaggedVlans = srcUntagged,
            TargetTaggedVlans = dstTagged,
            TargetUntaggedVlans = dstUntagged,
            SourceVlans = srcVlans,
            TargetVlans = dstVlans,
            Vlans = combinedVlans,
            VlanMismatch = vlanMismatch,
            VlanMismatchReason = vlanMismatchReason,
            SpeedMbps = speed,
            OperStatus = operStatus,
            RxBps = rxBps,
            TxBps = txBps,
            UtilizationPercent = utilization,
            ErrorCount = errorCount
        };
    }

    private static void AttachPortPeer(
        TopologyPortDto? port,
        TopologyNodeDto? peerNode,
        string peerInterface,
        string protocol,
        string cableType)
    {
        if (port is null || peerNode is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(port.ConnectedToNodeId))
        {
            port.ConnectedToNodeId = peerNode.Id;
            port.ConnectedToLabel = peerNode.Label;
            port.ConnectedToInterface = peerInterface;
            port.LinkProtocol = protocol;
            if (string.IsNullOrWhiteSpace(port.CableType) ||
                port.CableType.Equals("copper", StringComparison.OrdinalIgnoreCase))
            {
                port.CableType = cableType;
            }
        }
        else if (!string.Equals(port.ConnectedToNodeId, peerNode.Id, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(port.ConnectedToInterface, peerInterface, StringComparison.OrdinalIgnoreCase))
        {
            var peerDesc = $"{peerNode.Label}:{peerInterface}";
            if (!port.AdditionalPeers.Contains(peerDesc, StringComparer.OrdinalIgnoreCase))
            {
                port.AdditionalPeers.Add(peerDesc);
            }
        }
    }

    private static (bool Mismatch, string? Reason) EvaluateVlanMismatch(
        TopologyNodeDto? sourceNode,
        TopologyNodeDto? targetNode,
        TopologyPortDto? srcPort,
        TopologyPortDto? dstPort,
        bool srcIsBridge,
        bool dstIsBridge,
        string protocol,
        List<int> srcTagged,
        List<int> srcUntagged,
        List<int> dstTagged,
        List<int> dstUntagged)
    {
        if (sourceNode is not { IsManaged: true } ||
            targetNode is not { IsManaged: true } ||
            srcPort is null ||
            dstPort is null ||
            srcIsBridge ||
            dstIsBridge ||
            protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null);
        }

        var srcHasConfig = srcTagged.Count > 0 || srcUntagged.Count > 0 || srcPort.Pvid is > 0;
        var dstHasConfig = dstTagged.Count > 0 || dstUntagged.Count > 0 || dstPort.Pvid is > 0;
        if (!srcHasConfig || !dstHasConfig)
        {
            return (false, null);
        }

        // Normalize implicit VLAN 1 suppression between MikroTik SSH (which reports pvid=1 even on
        // admit-only-vlan-tagged trunks) and SNMP switches (which omit VLAN 1 on pure trunks).
        var srcOnlyTagged = string.Equals(srcPort.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase);
        var dstOnlyTagged = string.Equals(dstPort.FrameTypes, "admit-only-vlan-tagged", StringComparison.OrdinalIgnoreCase);

        int? effSrcPvid = srcOnlyTagged ? null : (srcPort.Pvid is > 0 ? srcPort.Pvid : (srcUntagged.Count > 0 ? srcUntagged[0] : null));
        int? effDstPvid = dstOnlyTagged ? null : (dstPort.Pvid is > 0 ? dstPort.Pvid : (dstUntagged.Count > 0 ? dstUntagged[0] : null));

        // If one side is a trunk with tagged VLANs and only implicit default PVID=1 while the other side
        // is also a trunk with no untagged VLANs (or admit-only-vlan-tagged), suppress implicit VLAN 1.
        if (effSrcPvid == 1 && srcTagged.Count > 0 && (srcUntagged.Count == 0 || (srcUntagged.Count == 1 && srcUntagged[0] == 1)) &&
            dstTagged.Count > 0 && effDstPvid is null)
        {
            effSrcPvid = null;
        }

        if (effDstPvid == 1 && dstTagged.Count > 0 && (dstUntagged.Count == 0 || (dstUntagged.Count == 1 && dstUntagged[0] == 1)) &&
            srcTagged.Count > 0 && effSrcPvid is null)
        {
            effDstPvid = null;
        }

        var srcTaggedSet = srcTagged.ToHashSet();
        var dstTaggedSet = dstTagged.ToHashSet();
        var srcUntaggedSet = srcOnlyTagged
            ? new HashSet<int>()
            : srcUntagged.Concat(effSrcPvid.HasValue ? [effSrcPvid.Value] : Array.Empty<int>()).ToHashSet();
        var dstUntaggedSet = dstOnlyTagged
            ? new HashSet<int>()
            : dstUntagged.Concat(effDstPvid.HasValue ? [effDstPvid.Value] : Array.Empty<int>()).ToHashSet();

        if (effSrcPvid is null && srcTagged.Count > 0)
        {
            srcUntaggedSet.Remove(1);
        }

        if (effDstPvid is null && dstTagged.Count > 0)
        {
            dstUntaggedSet.Remove(1);
        }

        var reasons = new List<string>();

        // 1. PVID / native VLAN mismatch
        if (effSrcPvid.HasValue && effDstPvid.HasValue && effSrcPvid.Value != effDstPvid.Value)
        {
            reasons.Add($"PVID mismatch ({effSrcPvid.Value} vs {effDstPvid.Value})");
        }

        // 2. Tagged vs untagged conflict (one side tags VLAN X, other side sends VLAN X untagged)
        var taggedVsUntagged = new HashSet<int>();
        foreach (var v in srcTaggedSet.Where(dstUntaggedSet.Contains).OrderBy(v => v))
        {
            taggedVsUntagged.Add(v);
            reasons.Add($"VLAN {v} tagged on source but untagged on target");
        }

        foreach (var v in dstTaggedSet.Where(srcUntaggedSet.Contains).OrderBy(v => v))
        {
            taggedVsUntagged.Add(v);
            reasons.Add($"VLAN {v} untagged on source but tagged on target");
        }

        // 3. Disjoint VLANs (both sides have VLANs configured, yet zero VLANs can pass across the link).
        // Note: Normal asymmetric trunk pruning (one side carrying a superset of tagged VLANs while
        // sharing the needed VLANs with matching tagging) is valid and NOT a mismatch.
        var srcAll = srcTaggedSet.Union(srcUntaggedSet).ToHashSet();
        var dstAll = dstTaggedSet.Union(dstUntaggedSet).ToHashSet();
        if (srcAll.Count > 0 && dstAll.Count > 0 && !srcAll.Overlaps(dstAll))
        {
            reasons.Add($"No common VLANs (source: {string.Join(", ", srcAll.OrderBy(v => v))}; target: {string.Join(", ", dstAll.OrderBy(v => v))})");
        }

        return reasons.Count > 0 ? (true, string.Join("; ", reasons)) : (false, null);
    }

    internal static string InferCableType(
        string? interfaceName,
        string? remoteInterfaceName = null,
        string? protocol = null,
        long? speedMbps = null,
        string? mediaType = null,
        string? explicitCableType = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitCableType))
        {
            return explicitCableType.Trim().ToLowerInvariant();
        }

        if (string.Equals(protocol, "manual", StringComparison.OrdinalIgnoreCase))
        {
            return "manual";
        }

        if (string.Equals(protocol, "proxmox-bridge", StringComparison.OrdinalIgnoreCase) ||
            IsVirtualInterfaceName(interfaceName) ||
            IsVirtualInterfaceName(remoteInterfaceName))
        {
            return "virtual";
        }

        if (IsWirelessInterfaceName(interfaceName) || IsWirelessInterfaceName(remoteInterfaceName))
        {
            return "wireless";
        }

        if (IsLagInterfaceName(interfaceName) || IsLagInterfaceName(remoteInterfaceName))
        {
            return "lag";
        }

        if ((speedMbps is >= 10000) ||
            IsFiberInterfaceName(interfaceName) ||
            IsFiberInterfaceName(remoteInterfaceName))
        {
            return "fiber";
        }

        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            var m = mediaType.Trim().ToLowerInvariant();
            if (m is "fiber" or "wireless" or "virtual" or "lag" or "copper")
            {
                return m;
            }
        }

        return "copper";
    }

    private static bool IsVirtualInterfaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        return trimmed.StartsWith("vmbr", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("tap", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("fwbr", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("fwpr", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("fwln", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("virbr", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
               (trimmed.StartsWith("net", StringComparison.OrdinalIgnoreCase) &&
                trimmed.Length > 3 && char.IsDigit(trimmed[3]));
    }

    private static bool IsVlanSviOrLoopbackInterface(string? name, TopologyNodeDto? node)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        if (trimmed.Equals("lo", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("lo0", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("loopback", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("vlan", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("svi", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (node is not null)
        {
            var port = node.Ports.FirstOrDefault(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (port is not null &&
                string.Equals(port.MediaType, "virtual", StringComparison.OrdinalIgnoreCase) &&
                !IsBridgeInterfaceName(trimmed) &&
                !IsVirtualInterfaceName(trimmed))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLagInterfaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        return trimmed.StartsWith("bond", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("lag", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("port-channel", StringComparison.OrdinalIgnoreCase) ||
               (trimmed.StartsWith("po", StringComparison.OrdinalIgnoreCase) &&
                trimmed.Length > 2 && (char.IsDigit(trimmed[2]) || trimmed[2] == '-')) ||
               (trimmed.StartsWith("ae", StringComparison.OrdinalIgnoreCase) &&
                trimmed.Length > 2 && char.IsDigit(trimmed[2]));
    }

    private static bool IsFiberInterfaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("sfp", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("qsfp", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("fiber", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("fibre", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("xfp", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ResolvedNeighborObservation(
        string SourceId,
        string LocalInterface,
        string TargetId,
        string RemoteInterface,
        string Protocol,
        int? VlanId);

    private static string PickPreferredProtocol(string a, string b)
    {
        static int Rank(string proto) => proto.ToLowerInvariant() switch
        {
            "lldp" => 0,
            "cdp" => 1,
            "mndp" => 2,
            "proxmox-bridge" => 3,
            _ => 4
        };

        return Rank(a) <= Rank(b) ? a : b;
    }

    private static string ResolveRemoteInterfaceName(
        TopologyNodeDto? targetNode,
        DeviceRuntimeState? targetState,
        string? rawRemoteInterface,
        string? remoteMac)
    {
        var raw = (rawRemoteInterface ?? string.Empty).Trim();
        if (targetNode is null || targetNode.Ports.Count == 0)
        {
            return string.IsNullOrWhiteSpace(raw) ? "unknown" : raw;
        }

        if (!string.IsNullOrWhiteSpace(raw))
        {
            var exact = targetNode.Ports.FirstOrDefault(p => p.Name.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact.Name;
            }

            // Handle MikroTik/bridge-prefixed format like "bridge/sfp-sfpplus1" or "bridge1,ether2"
            var sepIdx = raw.LastIndexOfAny(['/', ',']);
            if (sepIdx >= 0 && sepIdx < raw.Length - 1)
            {
                var suffix = raw[(sepIdx + 1)..].Trim();
                var suffixMatch = targetNode.Ports.FirstOrDefault(p => p.Name.Equals(suffix, StringComparison.OrdinalIgnoreCase));
                if (suffixMatch is not null)
                {
                    return suffixMatch.Name;
                }
            }

            // Handle MAC address reported as LLDP PortId
            var normRawMac = raw.Replace('-', ':');
            if (normRawMac.Length == 17 && normRawMac.Count(c => c == ':') == 5 && targetState is not null)
            {
                var macMatch = targetState.Interfaces.FirstOrDefault(i =>
                    !IsBridgeInterfaceName(i.Name) &&
                    string.Equals(i.MacAddress?.Replace('-', ':'), normRawMac, StringComparison.OrdinalIgnoreCase));
                if (macMatch is not null)
                {
                    return macMatch.Name;
                }
            }

            // Handle numeric SNMP ifIndex reported as LLDP PortId
            if (int.TryParse(raw, out var ifIndex) && targetState is not null)
            {
                var byIdx = targetState.Interfaces.FirstOrDefault(i => i.IfIndex == ifIndex);
                if (byIdx is not null)
                {
                    return byIdx.Name;
                }
            }
        }

        // Fallback: match NeighborLink.RemoteMac against a unique non-bridge interface MAC on target
        if (!string.IsNullOrWhiteSpace(remoteMac) && targetState is not null)
        {
            var normMac = remoteMac.Replace('-', ':');
            var macMatches = targetState.Interfaces
                .Where(i => !IsBridgeInterfaceName(i.Name) &&
                            string.Equals(i.MacAddress?.Replace('-', ':'), normMac, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (macMatches.Count == 1)
            {
                return macMatches[0].Name;
            }
        }

        return string.IsNullOrWhiteSpace(raw) ? "unknown" : raw;
    }

    private static TopologyPortDto? FindOrCreatePort(TopologyNodeDto? node, string interfaceName)
    {
        if (node is null || string.IsNullOrWhiteSpace(interfaceName))
        {
            return null;
        }

        var existing = node.Ports.FirstOrDefault(p => p.Name.Equals(interfaceName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        var created = new TopologyPortDto
        {
            Name = interfaceName,
            AdminStatus = "up",
            OperStatus = "up",
            Mode = "routed"
        };
        node.Ports.Add(created);
        return created;
    }

    private static List<int> GetPortVlans(TopologyPortDto? port)
    {
        if (port is null)
        {
            return [];
        }

        return port.TaggedVlans
            .Concat(port.UntaggedVlans)
            .Concat(port.Pvid.HasValue ? [port.Pvid.Value] : Array.Empty<int>())
            .Distinct()
            .OrderBy(v => v)
            .ToList();
    }

    private static readonly Regex ApHintRegex = new(
        @"\b(cap|capsman|wap|hap|uap|u6|u7|ap\d*|ap-|wifi|wlan|access.?point|zyxel|nwa\d+|wax\d+|wbe\d+|wac\d+|nap\d+|fritz!?repeater)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WirelessIfRegex = new(
        @"^(?:wlan|wifi|vap|ath|wlp|cap-wifi|phy\d+-ap|ra\d)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsWirelessInterfaceName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (WirelessIfRegex.IsMatch(name.Trim()) ||
         name.Contains("wifi", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("wlan", StringComparison.OrdinalIgnoreCase));

    private static bool IsAccessPointState(DeviceRuntimeState st)
    {
        if (st.Device.VendorProfile.Equals("zyxel-ap", StringComparison.OrdinalIgnoreCase) ||
            st.Device.VendorProfile.Contains("ap", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (st.Device.Tags.Any(t =>
                t.Equals("ap", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("access-point", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("wifi", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (st.ExtendedProperties.ContainsKey("wifiClients") || st.ExtendedProperties.ContainsKey("ssids"))
        {
            return true;
        }

        var haystack = $"{st.Device.Name} {st.Model}";
        return ApHintRegex.IsMatch(haystack);
    }

    private static bool IsApWiredUplinkSighting(DeviceRuntimeState device, string interfaceName) =>
        IsAccessPointState(device) &&
        !IsWirelessInterfaceName(interfaceName) &&
        device.Interfaces.Any(i => IsWirelessInterfaceName(i.Name));

    private static bool IsInfraDevice(DeviceRuntimeState st)
    {
        if (IsAccessPointState(st))
        {
            return true;
        }

        var vp = st.Device.VendorProfile;
        if (vp.Equals("mikrotik", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("mikrotik-routeros", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("opnsense", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("netgear", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("proxmox", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("cisco", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("unifi", StringComparison.OrdinalIgnoreCase) ||
            vp.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (st.Device.Tags.Any(t =>
                t.Equals("router", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("switch", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("firewall", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("core", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Multi-NIC regular Proxmox VMs/LXCs (e.g. a VM with net0..net9 across multiple VLANs)
        // are endpoint hosts, not network switches/routers, unless they have an infra profile/tag or FDB MAC table.
        if (string.Equals(st.ExtendedProperties.GetValueOrDefault("isVirtualMachine"), "true", StringComparison.OrdinalIgnoreCase) ||
            st.Device.Tags.Contains("proxmox-vm", StringComparer.OrdinalIgnoreCase))
        {
            return st.MacTable.Count > 0;
        }

        return st.MacTable.Count > 0 || st.Interfaces.Count > 1;
    }

    private static string GetApClientInterface(DeviceRuntimeState apState)
    {
        var upWifi = apState.Interfaces.FirstOrDefault(i =>
            IsWirelessInterfaceName(i.Name) &&
            i.OperStatus.Equals("up", StringComparison.OrdinalIgnoreCase));
        if (upWifi is not null)
        {
            return upWifi.Name;
        }

        var anyWifi = apState.Interfaces.FirstOrDefault(i => IsWirelessInterfaceName(i.Name));
        return anyWifi?.Name ?? "wifi";
    }

    private sealed record PathStep(string FromId, string ToId, TopologyEdgeDto Edge, bool Forward);

    public TopologyPathResponseDto TraceTopologyPath(
        string fromQuery,
        string toQuery,
        int? vlanId = null,
        int maxPaths = 3)
    {
        var response = new TopologyPathResponseDto
        {
            FromQuery = fromQuery?.Trim() ?? string.Empty,
            ToQuery = toQuery?.Trim() ?? string.Empty,
            FilterVlanId = vlanId
        };

        if (string.IsNullOrWhiteSpace(response.FromQuery) || string.IsNullOrWhiteSpace(response.ToQuery))
        {
            response.Message = "Both 'from' and 'to' endpoints are required.";
            return response;
        }

        // Always use the full topology graph including unmanaged FDB/ARP hosts
        var graph = GetTopologyGraph(includeHosts: true);
        var fromNode = ResolveTopologyNode(graph, response.FromQuery);
        var toNode = ResolveTopologyNode(graph, response.ToQuery);
        response.FromNode = fromNode;
        response.ToNode = toNode;

        if (fromNode is null && toNode is null)
        {
            response.Message = $"Could not resolve source '{response.FromQuery}' or destination '{response.ToQuery}'.";
            return response;
        }

        if (fromNode is null)
        {
            response.Message = $"Could not resolve source endpoint '{response.FromQuery}'.";
            return response;
        }

        if (toNode is null)
        {
            response.Message = $"Could not resolve destination endpoint '{response.ToQuery}'.";
            return response;
        }

        if (string.Equals(fromNode.Id, toNode.Id, StringComparison.OrdinalIgnoreCase))
        {
            response.PathNodes = [fromNode];
            response.Message = $"Source and destination both resolved to '{fromNode.Label}'.";
            return response;
        }

        var nodeById = graph.Nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        var stateById = GetDeviceStates().ToDictionary(s => s.Device.Id, StringComparer.OrdinalIgnoreCase);
        var vlanNames = graph.AvailableVlans.ToDictionary(v => v.VlanId, v => v.VlanName);

        // Build undirected adjacency list
        var adj = new Dictionary<string, List<PathStep>>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in graph.Edges)
        {
            if (string.IsNullOrWhiteSpace(edge.Source) || string.IsNullOrWhiteSpace(edge.Target))
            {
                continue;
            }

            if (!adj.TryGetValue(edge.Source, out var fwdList))
            {
                fwdList = [];
                adj[edge.Source] = fwdList;
            }

            fwdList.Add(new PathStep(edge.Source, edge.Target, edge, Forward: true));

            if (!adj.TryGetValue(edge.Target, out var revList))
            {
                revList = [];
                adj[edge.Target] = revList;
            }

            revList.Add(new PathStep(edge.Target, edge.Source, edge, Forward: false));
        }

        var transitCapableNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accessPointNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var routerOnStickNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in graph.Nodes)
        {
            stateById.TryGetValue(node.Id, out var st);
            if (IsTransitCapableNode(node, st))
            {
                transitCapableNodes.Add(node.Id);
            }

            var isAp = st is not null && IsAccessPointState(st);
            if (isAp)
            {
                accessPointNodes.Add(node.Id);
            }

            if (!isAp && IsL3FirewallOrGateway(node, st))
            {
                routerOnStickNodes.Add(node.Id);
            }
        }

        var k = Math.Clamp(maxPaths, 1, 5);
        var rawPaths = FindKShortestPaths(adj, fromNode.Id, toNode.Id, vlanId, k, transitCapableNodes, accessPointNodes, routerOnStickNodes);
        if (rawPaths.Count == 0)
        {
            response.PathNodes = [fromNode, toNode];
            response.Message = $"No path found between '{fromNode.Label}' and '{toNode.Label}'.";
            return response;
        }

        var seenPathNodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var pIdx = 0; pIdx < rawPaths.Count; pIdx++)
        {
            var steps = rawPaths[pIdx];
            var pathDto = BuildTopologyPathDto(pIdx, steps, nodeById, stateById, vlanNames, vlanId);
            response.Paths.Add(pathDto);

            foreach (var nid in pathDto.NodeIds)
            {
                if (seenPathNodeIds.Add(nid) && nodeById.TryGetValue(nid, out var pNode))
                {
                    response.PathNodes.Add(pNode);
                }
            }
        }

        return response;
    }

    private static TopologyNodeDto? ResolveTopologyNode(TopologyGraphDto graph, string query)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
        {
            return null;
        }

        var normMacQuery = NormalizeMacForLookup(q);

        // 1. Exact Node Id
        var match = graph.Nodes.FirstOrDefault(n => n.Id.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;

        // 2. Exact Label
        match = graph.Nodes.FirstOrDefault(n => n.Label.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;

        // 3. Exact Host IP
        match = graph.Nodes.FirstOrDefault(n => n.Host.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;

        // 4. Any IP in node.IpAddresses (exact or without CIDR prefix)
        match = graph.Nodes.FirstOrDefault(n => n.IpAddresses.Any(ip =>
            ip.Equals(q, StringComparison.OrdinalIgnoreCase) ||
            ip.Split('/')[0].Equals(q, StringComparison.OrdinalIgnoreCase)));
        if (match is not null) return match;

        // 5. Any MAC in node.MacAddresses
        if (normMacQuery.Length >= 12)
        {
            match = graph.Nodes.FirstOrDefault(n => n.MacAddresses.Any(m =>
                NormalizeMacForLookup(m).Equals(normMacQuery, StringComparison.OrdinalIgnoreCase)));
            if (match is not null) return match;
        }

        // 6. Prefix match on Label (prefer managed devices)
        match = graph.Nodes
            .OrderByDescending(n => n.IsManaged)
            .FirstOrDefault(n => n.Label.StartsWith(q, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;

        // 7. Substring match on Label, Host, or Model (prefer managed devices)
        return graph.Nodes
            .OrderByDescending(n => n.IsManaged)
            .FirstOrDefault(n =>
                n.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                n.Host.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(n.Model) && n.Model.Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    private static string NormalizeMacForLookup(string value) =>
        value.Replace(":", string.Empty)
             .Replace("-", string.Empty)
             .Replace(".", string.Empty)
             .Trim()
             .ToUpperInvariant();

    private static double ComputeStepCost(PathStep step, int? vlanId)
    {
        var e = step.Edge;
        double cost = 10.0;

        if (string.Equals(e.OperStatus, "down", StringComparison.OrdinalIgnoreCase))
        {
            cost += 1000.0;
        }

        cost += e.Protocol.ToLowerInvariant() switch
        {
            "lldp" or "cdp" or "mndp" or "manual" => 0.0,
            "proxmox-bridge" => 1.0,
            "fdb" => 5.0,
            _ => 3.0
        };

        if (string.Equals(e.CableType, "virtual", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(e.Protocol, "proxmox-bridge", StringComparison.OrdinalIgnoreCase))
        {
            cost += 200.0;
        }

        if (e.VlanMismatch)
        {
            cost += 25.0;
        }

        if (vlanId.HasValue &&
            !e.Vlans.Contains(vlanId.Value) &&
            !e.SourceVlans.Contains(vlanId.Value) &&
            !e.TargetVlans.Contains(vlanId.Value))
        {
            cost += 500.0;
        }

        cost += e.SpeedMbps switch
        {
            >= 10000 => 0.0,
            >= 1000 => 0.2,
            > 0 => 0.5,
            _ => 0.4
        };

        return cost;
    }

    private static bool IsTransitCapableNode(TopologyNodeDto? node, DeviceRuntimeState? state)
    {
        if (node is null || !node.IsManaged)
        {
            return false;
        }

        if (state is not null)
        {
            if (state.ProxmoxGuests.Count > 0 ||
                state.Device.DriverType.Equals("proxmox-api", StringComparison.OrdinalIgnoreCase) ||
                state.Device.VendorProfile.Equals("proxmox", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Proxmox VMs are endpoints unless they are dedicated L3 firewalls/gateways (e.g. OPNsense VM).
            if (string.Equals(state.ExtendedProperties.GetValueOrDefault("isVirtualMachine"), "true", StringComparison.OrdinalIgnoreCase) &&
                !IsL3FirewallOrGateway(node, state))
            {
                return false;
            }

            if (IsInfraDevice(state) || IsRouterOrFirewall(node, state))
            {
                return true;
            }

            // Regular hosts and non-router VMs are endpoints, never intermediate transit hops.
            return false;
        }

        var vp = node.VendorProfile?.Trim() ?? string.Empty;
        return !string.IsNullOrEmpty(vp) &&
               !vp.Equals("generic-posix", StringComparison.OrdinalIgnoreCase) &&
               !vp.Equals("generic", StringComparison.OrdinalIgnoreCase) &&
               !vp.Equals("host", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsL3FirewallOrGateway(TopologyNodeDto? node, DeviceRuntimeState? state)
    {
        if (state is not null)
        {
            if (state.Device.DriverType.Equals("opnsense-api", StringComparison.OrdinalIgnoreCase) ||
                state.Device.VendorProfile.Equals("opnsense", StringComparison.OrdinalIgnoreCase) ||
                state.Device.VendorProfile.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (state.Device.Tags.Any(t =>
                    t.Equals("firewall", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("gateway", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        var vp = node?.VendorProfile ?? string.Empty;
        return vp.Equals("opnsense", StringComparison.OrdinalIgnoreCase) ||
               vp.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase) ||
               vp.Contains("firewall", StringComparison.OrdinalIgnoreCase);
    }

    private static List<List<PathStep>> FindKShortestPaths(
        Dictionary<string, List<PathStep>> adj,
        string startId,
        string endId,
        int? vlanId,
        int k,
        HashSet<string> transitCapableNodes,
        HashSet<string> accessPointNodes,
        HashSet<string> routerOnStickNodes)
    {
        var results = new List<List<PathStep>>();
        var first = RunDijkstra(adj, startId, endId, vlanId, bannedNodes: null, bannedEdges: null, transitCapableNodes, accessPointNodes, routerOnStickNodes);
        if (first is null)
        {
            return results;
        }

        results.Add(first);
        if (k <= 1)
        {
            return results;
        }

        var candidates = new List<(double Cost, List<PathStep> Steps)>();
        var seenSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            GetPathSignature(first)
        };

        for (var idx = 1; idx < k; idx++)
        {
            var prevPath = results[idx - 1];
            for (var spurIdx = 0; spurIdx < prevPath.Count; spurIdx++)
            {
                var spurNode = prevPath[spurIdx].FromId;
                var rootSteps = prevPath.Take(spurIdx).ToList();

                var bannedNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rs in rootSteps)
                {
                    bannedNodes.Add(rs.FromId);
                }

                var bannedEdges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in results)
                {
                    if (p.Count > spurIdx && RootMatches(p, rootSteps))
                    {
                        bannedEdges.Add(p[spurIdx].Edge.Id);
                    }
                }

                var spurPath = RunDijkstra(adj, spurNode, endId, vlanId, bannedNodes, bannedEdges, transitCapableNodes, accessPointNodes, routerOnStickNodes);
                if (spurPath is null)
                {
                    continue;
                }

                var totalSteps = new List<PathStep>(rootSteps.Count + spurPath.Count);
                totalSteps.AddRange(rootSteps);
                totalSteps.AddRange(spurPath);

                var sig = GetPathSignature(totalSteps);
                if (seenSignatures.Add(sig))
                {
                    var totalCost = totalSteps.Sum(s => ComputeStepCost(s, vlanId));
                    candidates.Add((totalCost, totalSteps));
                }
            }

            if (candidates.Count == 0)
            {
                break;
            }

            candidates.Sort((a, b) => a.Cost.CompareTo(b.Cost));
            results.Add(candidates[0].Steps);
            candidates.RemoveAt(0);
        }

        return results;
    }

    private static bool RootMatches(List<PathStep> path, List<PathStep> rootSteps)
    {
        for (var i = 0; i < rootSteps.Count; i++)
        {
            if (!string.Equals(path[i].Edge.Id, rootSteps[i].Edge.Id, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string GetPathSignature(List<PathStep> steps) =>
        string.Join("|", steps.Select(s => s.Edge.Id));

    private static List<PathStep>? RunDijkstra(
        Dictionary<string, List<PathStep>> adj,
        string startId,
        string endId,
        int? vlanId,
        HashSet<string>? bannedNodes,
        HashSet<string>? bannedEdges,
        HashSet<string> transitCapableNodes,
        HashSet<string> accessPointNodes,
        HashSet<string> routerOnStickNodes)
    {
        var dist = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            [startId] = 0.0
        };
        var prev = new Dictionary<string, PathStep>(StringComparer.OrdinalIgnoreCase);
        var pq = new PriorityQueue<string, double>();
        pq.Enqueue(startId, 0.0);

        while (pq.TryDequeue(out var current, out var curDist))
        {
            if (curDist > dist.GetValueOrDefault(current, double.PositiveInfinity))
            {
                continue;
            }

            if (string.Equals(current, endId, StringComparison.OrdinalIgnoreCase))
            {
                var steps = new List<PathStep>();
                var walk = endId;
                while (!string.Equals(walk, startId, StringComparison.OrdinalIgnoreCase) &&
                       prev.TryGetValue(walk, out var step))
                {
                    steps.Add(step);
                    walk = step.FromId;
                }

                steps.Reverse();
                return steps;
            }

            if (!adj.TryGetValue(current, out var neighbors))
            {
                continue;
            }

            foreach (var step in neighbors)
            {
                if (bannedEdges is not null && bannedEdges.Contains(step.Edge.Id))
                {
                    continue;
                }

                if (bannedNodes is not null && bannedNodes.Contains(step.ToId))
                {
                    continue;
                }

                // Never route transit traffic through regular endpoint hosts/VMs (e.g. a multi-NIC Linux VM or CAPsMAN VM).
                if (!string.Equals(step.ToId, endId, StringComparison.OrdinalIgnoreCase) &&
                    !transitCapableNodes.Contains(step.ToId))
                {
                    continue;
                }

                // Never hairpin L2 traffic in and right back out the exact same port (e.g. Capsman ether1 -> ether1)
                // unless the node is an L3 router-on-a-stick firewall/gateway.
                if (!string.Equals(current, startId, StringComparison.OrdinalIgnoreCase) &&
                    prev.TryGetValue(current, out var ingressStep) &&
                    !routerOnStickNodes.Contains(current))
                {
                    var ingressPort = ingressStep.Forward ? ingressStep.Edge.TargetInterface : ingressStep.Edge.SourceInterface;
                    var egressPort = step.Forward ? step.Edge.SourceInterface : step.Edge.TargetInterface;
                    if (!string.IsNullOrWhiteSpace(ingressPort) &&
                        ingressPort.Equals(egressPort, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                // Leaf Access Points only connect wireless/client endpoints to their switch uplink;
                // never transit wired switch-to-switch traffic through an AP.
                if (accessPointNodes.Contains(current) &&
                    !string.Equals(current, startId, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(step.ToId, endId, StringComparison.OrdinalIgnoreCase))
                {
                    var ingressIsWireless = prev.TryGetValue(current, out var inStep) &&
                                            string.Equals(inStep.Edge.CableType, "wireless", StringComparison.OrdinalIgnoreCase);
                    var egressIsWireless = string.Equals(step.Edge.CableType, "wireless", StringComparison.OrdinalIgnoreCase);
                    if (!ingressIsWireless && !egressIsWireless)
                    {
                        continue;
                    }
                }

                var nextDist = curDist + ComputeStepCost(step, vlanId);
                if (nextDist < dist.GetValueOrDefault(step.ToId, double.PositiveInfinity))
                {
                    dist[step.ToId] = nextDist;
                    prev[step.ToId] = step;
                    pq.Enqueue(step.ToId, nextDist);
                }
            }
        }

        return null;
    }

    private static TopologyPathDto BuildTopologyPathDto(
        int pathIndex,
        List<PathStep> steps,
        Dictionary<string, TopologyNodeDto> nodeById,
        Dictionary<string, DeviceRuntimeState> stateById,
        Dictionary<int, string> vlanNames,
        int? filterVlanId)
    {
        var hops = new List<TopologyPathHopDto>(steps.Count);
        var nodeIds = new List<string>(steps.Count + 1);
        var edgeIds = new List<string>(steps.Count);

        if (steps.Count > 0)
        {
            nodeIds.Add(steps[0].FromId);
        }

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var edge = step.Edge;
            nodeById.TryGetValue(step.FromId, out var fromNode);
            nodeById.TryGetValue(step.ToId, out var toNode);
            stateById.TryGetValue(step.FromId, out var fromState);
            stateById.TryGetValue(step.ToId, out var toState);

            nodeIds.Add(step.ToId);
            edgeIds.Add(edge.Id);

            var egressPort = step.Forward ? edge.SourceInterface : edge.TargetInterface;
            var ingressPort = step.Forward ? edge.TargetInterface : edge.SourceInterface;
            var egressPvid = step.Forward ? edge.SourcePvid : edge.TargetPvid;
            var ingressPvid = step.Forward ? edge.TargetPvid : edge.SourcePvid;
            var egressTagged = step.Forward ? edge.SourceTaggedVlans : edge.TargetTaggedVlans;
            var egressUntagged = step.Forward ? edge.SourceUntaggedVlans : edge.TargetUntaggedVlans;
            var ingressTagged = step.Forward ? edge.TargetTaggedVlans : edge.SourceTaggedVlans;
            var ingressUntagged = step.Forward ? edge.TargetUntaggedVlans : edge.SourceUntaggedVlans;
            var egressMode = step.Forward ? edge.SourcePortMode : edge.TargetPortMode;
            var ingressMode = step.Forward ? edge.TargetPortMode : edge.SourcePortMode;

            var egressAll = egressTagged
                .Concat(egressUntagged)
                .Concat(egressPvid is > 0 ? [egressPvid.Value] : Array.Empty<int>())
                .ToHashSet();
            var ingressAll = ingressTagged
                .Concat(ingressUntagged)
                .Concat(ingressPvid is > 0 ? [ingressPvid.Value] : Array.Empty<int>())
                .ToHashSet();

            List<int> sharedVlans;
            if (egressAll.Count > 0 && ingressAll.Count > 0)
            {
                sharedVlans = egressAll.Intersect(ingressAll).OrderBy(v => v).ToList();
            }
            else if (edge.Vlans.Count > 0)
            {
                sharedVlans = edge.Vlans.Distinct().OrderBy(v => v).ToList();
            }
            else
            {
                sharedVlans = egressAll.Union(ingressAll).OrderBy(v => v).ToList();
            }

            var (isL3, gatewayIp) = DetectL3Transition(
                fromNode, toNode, fromState, toState, egressPort, ingressPort, egressMode, ingressMode);

            var hopMismatch = edge.VlanMismatch;
            var hopMismatchReason = edge.VlanMismatchReason;
            if (filterVlanId.HasValue && !isL3)
            {
                var vid = filterVlanId.Value;
                var egressHasTagged = egressTagged.Contains(vid);
                var egressHasUntagged = egressUntagged.Contains(vid) || egressPvid == vid;
                var ingressHasTagged = ingressTagged.Contains(vid);
                var ingressHasUntagged = ingressUntagged.Contains(vid) || ingressPvid == vid;
                var egressHas = egressHasTagged || egressHasUntagged;
                var ingressHas = ingressHasTagged || ingressHasUntagged;

                if (egressAll.Count > 0 && ingressAll.Count > 0)
                {
                    if (egressHas && ingressHas)
                    {
                        if ((egressHasTagged && !ingressHasTagged && ingressHasUntagged) ||
                            (!egressHasTagged && egressHasUntagged && ingressHasTagged))
                        {
                            hopMismatch = true;
                            hopMismatchReason = $"VLAN {vid} tagged/untagged conflict across hop";
                        }
                        else
                        {
                            hopMismatch = false;
                            hopMismatchReason = null;
                        }
                    }
                    else if (egressHas && !ingressHas)
                    {
                        hopMismatch = true;
                        hopMismatchReason = $"VLAN {vid} missing on ingress port {ingressPort}";
                    }
                    else if (!egressHas && ingressHas)
                    {
                        hopMismatch = true;
                        hopMismatchReason = $"VLAN {vid} missing on egress port {egressPort}";
                    }
                }
            }

            hops.Add(new TopologyPathHopDto
            {
                HopIndex = i,
                FromNodeId = step.FromId,
                FromLabel = fromNode?.Label ?? step.FromId,
                FromSite = fromNode?.Site ?? string.Empty,
                FromVendorProfile = fromNode?.VendorProfile ?? string.Empty,
                FromModel = fromNode?.Model,
                EgressPort = egressPort,
                ToNodeId = step.ToId,
                ToLabel = toNode?.Label ?? step.ToId,
                ToSite = toNode?.Site ?? string.Empty,
                ToVendorProfile = toNode?.VendorProfile ?? string.Empty,
                ToModel = toNode?.Model,
                IngressPort = ingressPort,
                EdgeId = edge.Id,
                Protocol = edge.Protocol,
                CableType = edge.CableType,
                CableLabel = edge.Label,
                SpeedMbps = edge.SpeedMbps,
                OperStatus = edge.OperStatus,
                RxBps = step.Forward ? edge.RxBps : edge.TxBps,
                TxBps = step.Forward ? edge.TxBps : edge.RxBps,
                UtilizationPercent = edge.UtilizationPercent,
                ErrorCount = edge.ErrorCount,
                EgressPvid = egressPvid,
                IngressPvid = ingressPvid,
                EgressTaggedVlans = egressTagged.ToList(),
                EgressUntaggedVlans = egressUntagged.ToList(),
                IngressTaggedVlans = ingressTagged.ToList(),
                IngressUntaggedVlans = ingressUntagged.ToList(),
                SharedVlans = sharedVlans,
                VlanMismatch = hopMismatch,
                VlanMismatchReason = hopMismatchReason,
                IsL3Transition = isL3,
                GatewayIp = gatewayIp
            });
        }

        // Compute EndToEndVlans and DroppedVlans across L2 hops
        var candidateVlans = new HashSet<int>();
        if (hops.Count > 0)
        {
            foreach (var v in hops[0].SharedVlans)
            {
                candidateVlans.Add(v);
            }
        }

        if (filterVlanId.HasValue)
        {
            candidateVlans.Add(filterVlanId.Value);
        }

        var activeVlans = new HashSet<int>(candidateVlans);
        var droppedVlans = new List<TopologyPathDroppedVlanDto>();

        for (var i = 0; i < hops.Count; i++)
        {
            var hop = hops[i];
            if (hop.IsL3Transition)
            {
                // L3 boundary does not drop L2 VLANs unless the operator specifically filtered for a VLAN
                // that is not present on this hop
                if (filterVlanId.HasValue && activeVlans.Contains(filterVlanId.Value) && !hop.SharedVlans.Contains(filterVlanId.Value))
                {
                    var vid = filterVlanId.Value;
                    droppedVlans.Add(new TopologyPathDroppedVlanDto
                    {
                        VlanId = vid,
                        VlanName = vlanNames.GetValueOrDefault(vid, $"VLAN {vid}"),
                        DroppedAtHopIndex = i,
                        Reason = $"L3 routed transition between {hop.FromLabel}:{hop.EgressPort} and {hop.ToLabel}:{hop.IngressPort}"
                    });
                    activeVlans.Remove(vid);
                }

                continue;
            }

            var hopEgressAll = hop.EgressTaggedVlans
                .Concat(hop.EgressUntaggedVlans)
                .Concat(hop.EgressPvid is > 0 ? [hop.EgressPvid.Value] : Array.Empty<int>())
                .ToHashSet();
            var hopIngressAll = hop.IngressTaggedVlans
                .Concat(hop.IngressUntaggedVlans)
                .Concat(hop.IngressPvid is > 0 ? [hop.IngressPvid.Value] : Array.Empty<int>())
                .ToHashSet();

            var toRemove = new List<int>();
            foreach (var vid in activeVlans.OrderBy(v => v))
            {
                if (hop.SharedVlans.Contains(vid))
                {
                    continue;
                }

                string reason;
                if (hop.VlanMismatch && !string.IsNullOrWhiteSpace(hop.VlanMismatchReason))
                {
                    reason = hop.VlanMismatchReason;
                }
                else if (hopEgressAll.Count > 0 && !hopEgressAll.Contains(vid) && hopIngressAll.Contains(vid))
                {
                    reason = $"VLAN {vid} not configured on egress port {hop.FromLabel}:{hop.EgressPort}";
                }
                else if (hopIngressAll.Count > 0 && hopEgressAll.Contains(vid) && !hopIngressAll.Contains(vid))
                {
                    reason = $"VLAN {vid} not configured on ingress port {hop.ToLabel}:{hop.IngressPort}";
                }
                else
                {
                    reason = $"VLAN {vid} not carried on hop {hop.FromLabel}:{hop.EgressPort} ↔ {hop.ToLabel}:{hop.IngressPort}";
                }

                droppedVlans.Add(new TopologyPathDroppedVlanDto
                {
                    VlanId = vid,
                    VlanName = vlanNames.GetValueOrDefault(vid, $"VLAN {vid}"),
                    DroppedAtHopIndex = i,
                    Reason = reason
                });
                toRemove.Add(vid);
            }

            foreach (var vid in toRemove)
            {
                activeVlans.Remove(vid);
            }
        }

        long? minSpeed = hops.Any(h => h.SpeedMbps is > 0)
            ? hops.Where(h => h.SpeedMbps is > 0).Min(h => h.SpeedMbps!.Value)
            : null;

        double? maxUtil = hops.Any(h => h.UtilizationPercent.HasValue)
            ? hops.Where(h => h.UtilizationPercent.HasValue).Max(h => h.UtilizationPercent!.Value)
            : null;

        int? bottleneckIndex = null;
        if (hops.Count > 0)
        {
            var highUtilHop = hops
                .Where(h => h.UtilizationPercent is >= 70)
                .OrderByDescending(h => h.UtilizationPercent)
                .FirstOrDefault();

            if (highUtilHop is not null)
            {
                bottleneckIndex = highUtilHop.HopIndex;
            }
            else if (minSpeed.HasValue)
            {
                bottleneckIndex = hops
                    .Where(h => h.SpeedMbps is > 0)
                    .OrderBy(h => h.SpeedMbps)
                    .ThenByDescending(h => h.UtilizationPercent ?? -1)
                    .First()
                    .HopIndex;
            }
            else if (maxUtil.HasValue)
            {
                bottleneckIndex = hops
                    .Where(h => h.UtilizationPercent.HasValue)
                    .OrderByDescending(h => h.UtilizationPercent)
                    .First()
                    .HopIndex;
            }
        }

        return new TopologyPathDto
        {
            PathIndex = pathIndex,
            NodeIds = nodeIds,
            EdgeIds = edgeIds,
            Hops = hops,
            EndToEndVlans = activeVlans.OrderBy(v => v).ToList(),
            DroppedVlans = droppedVlans,
            BottleneckHopIndex = bottleneckIndex,
            MinSpeedMbps = minSpeed,
            MaxUtilizationPercent = maxUtil,
            HasDownHop = hops.Any(h => string.Equals(h.OperStatus, "down", StringComparison.OrdinalIgnoreCase)),
            HasVlanMismatch = hops.Any(h => h.VlanMismatch)
        };
    }

    private static (bool IsL3, string? GatewayIp) DetectL3Transition(
        TopologyNodeDto? fromNode,
        TopologyNodeDto? toNode,
        DeviceRuntimeState? fromState,
        DeviceRuntimeState? toState,
        string egressPort,
        string ingressPort,
        string? egressMode,
        string? ingressMode)
    {
        var fromIsRouter = IsRouterOrFirewall(fromNode, fromState);
        var toIsRouter = IsRouterOrFirewall(toNode, toState);
        if (!fromIsRouter && !toIsRouter)
        {
            return (false, null);
        }

        var isRoutedPort = string.Equals(egressMode, "routed", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(ingressMode, "routed", StringComparison.OrdinalIgnoreCase);

        // Check if endpoints are in different /24 subnets
        var differentSubnets = false;
        if (fromNode is not null && toNode is not null &&
            TryInferSlash24(fromNode.Host, out var fromNet) &&
            TryInferSlash24(toNode.Host, out var toNet) &&
            !fromNet.Equals(toNet, StringComparison.OrdinalIgnoreCase))
        {
            differentSubnets = true;
        }

        if (!isRoutedPort && !differentSubnets)
        {
            return (false, null);
        }

        string? gatewayIp = null;
        if (fromIsRouter && fromState is not null)
        {
            gatewayIp = fromState.IpAddresses
                .FirstOrDefault(ip => ip.InterfaceName.Equals(egressPort, StringComparison.OrdinalIgnoreCase))
                ?.IpAddress ?? fromNode?.Host;
        }
        else if (toIsRouter && toState is not null)
        {
            gatewayIp = toState.IpAddresses
                .FirstOrDefault(ip => ip.InterfaceName.Equals(ingressPort, StringComparison.OrdinalIgnoreCase))
                ?.IpAddress ?? toNode?.Host;
        }

        return (true, gatewayIp);
    }

    private static bool IsRouterOrFirewall(TopologyNodeDto? node, DeviceRuntimeState? state)
    {
        if (state is not null)
        {
            if (state.Routes.Count > 0)
            {
                return true;
            }

            if (state.Device.Tags.Any(t =>
                    t.Equals("router", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("firewall", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("gateway", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        var vp = node?.VendorProfile ?? string.Empty;
        return vp.Equals("opnsense", StringComparison.OrdinalIgnoreCase) ||
               vp.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase) ||
               vp.Contains("router", StringComparison.OrdinalIgnoreCase) ||
               vp.Contains("firewall", StringComparison.OrdinalIgnoreCase);
    }
}
