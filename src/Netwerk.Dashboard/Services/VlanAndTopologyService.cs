using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    public NetworksOverviewDto GetNetworksOverview()
    {
        var states = GetDeviceStates();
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

        return new NetworksOverviewDto
        {
            Networks = byCidr.Values
                .OrderBy(n => n.VlanId ?? int.MaxValue)
                .ThenBy(n => n.Cidr, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Vlans = vlans
        };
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

    public IReadOnlyList<VlanMatrixRow> GetVlanMatrix()
    {
        var states = GetDeviceStates();
        var bestNames = ResolveBestVlanNames(states);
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

    public TopologyGraphDto GetTopologyGraph()
    {
        var states = GetDeviceStates();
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

                var localPortKey = $"{st.Device.Id}:{effectiveLocalIf}";
                if (!IsWirelessInterfaceName(effectiveLocalIf))
                {
                    uplinkPorts.Add(localPortKey);
                }

                RecordPortPeer(localPortKey, targetId);
                if (nodeById.TryGetValue(targetId, out var tgt) && tgt.IsManaged)
                {
                    linkedDevicePairs.Add(PairKey(st.Device.Id, targetId));
                    if (!string.IsNullOrWhiteSpace(n.RemoteInterface) && !n.RemoteInterface.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        var remotePortKey = $"{targetId}:{n.RemoteInterface}";
                        if (!IsWirelessInterfaceName(n.RemoteInterface))
                        {
                            uplinkPorts.Add(remotePortKey);
                        }

                        RecordPortPeer(remotePortKey, st.Device.Id);
                    }
                }

                var endpointA = $"{st.Device.Id}:{effectiveLocalIf}";
                var endpointB = $"{targetId}:{n.RemoteInterface}";
                var key = string.Compare(endpointA, endpointB, StringComparison.OrdinalIgnoreCase) <= 0
                    ? $"{endpointA}<->{endpointB}"
                    : $"{endpointB}<->{endpointA}";

                if (edgeSet.Add(key))
                {
                    var edge = BuildEdge(
                        key,
                        st.Device.Id,
                        effectiveLocalIf,
                        targetId,
                        n.RemoteInterface,
                        n.Protocol,
                        label: null,
                        nodeById,
                        n.VlanId);
                    graph.Edges.Add(edge);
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
                nodeById);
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
            var best = sightings
                .Where(s => !string.Equals(s.Device.Device.Id, existingNodeId, StringComparison.OrdinalIgnoreCase))
                .Where(s => !linkedDevicePairs.Contains(PairKey(s.Device.Device.Id, existingNodeId)))
                .OrderBy(s => uplinkPorts.Contains($"{s.Device.Device.Id}:{s.Entry.InterfaceName}") ? 1 : 0)
                .ThenByDescending(s => IsWirelessInterfaceName(s.Entry.InterfaceName) || IsAccessPointState(s.Device))
                .ThenBy(s => portMacCounts.GetValueOrDefault($"{s.Device.Device.Id}:{s.Entry.InterfaceName}", int.MaxValue))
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
                if (targetIsInfra && !IsWirelessInterfaceName(best.Entry.InterfaceName))
                {
                    uplinkPorts.Add(bestPortKey);
                    RecordPortPeer(bestPortKey, existingNodeId);
                }

                graph.Edges.Add(BuildEdge(
                    key,
                    best.Device.Device.Id,
                    best.Entry.InterfaceName,
                    existingNodeId,
                    targetIsInfra ? "uplink" : "nic",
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

        return graph;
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
                UntaggedVlans = untagged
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
        int? explicitVlanId = null)
    {
        nodeById.TryGetValue(sourceId, out var sourceNode);
        nodeById.TryGetValue(targetId, out var targetNode);

        var srcPort = FindOrCreatePort(sourceNode, sourceInterface);
        var dstPort = FindOrCreatePort(targetNode, targetInterface);

        if (srcPort is not null && targetNode is not null)
        {
            srcPort.ConnectedToNodeId = targetNode.Id;
            srcPort.ConnectedToLabel = targetNode.Label;
            srcPort.ConnectedToInterface = targetInterface;
            srcPort.LinkProtocol = protocol;
        }

        if (dstPort is not null && sourceNode is not null)
        {
            dstPort.ConnectedToNodeId = sourceNode.Id;
            dstPort.ConnectedToLabel = sourceNode.Label;
            dstPort.ConnectedToInterface = sourceInterface;
            dstPort.LinkProtocol = protocol;
        }

        var srcIsBridge = IsBridgeInterfaceName(sourceInterface);
        var dstIsBridge = IsBridgeInterfaceName(targetInterface);
        var srcVlans = srcIsBridge ? [] : GetPortVlans(srcPort);
        var dstVlans = dstIsBridge ? [] : GetPortVlans(dstPort);

        var isInfraTrunk =
            (srcPort?.Mode is "trunk" or "hybrid" || dstPort?.Mode is "trunk" or "hybrid") &&
            !protocol.Equals("proxmox-bridge", StringComparison.OrdinalIgnoreCase) &&
            targetNode is { IsManaged: true };

        List<int> combinedVlans;
        if (explicitVlanId.HasValue && !isInfraTrunk)
        {
            // Explicit link VLAN (e.g. proxmox-bridge VM tag or single-host FDB VLAN) is authoritative
            combinedVlans = [explicitVlanId.Value];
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

        var vlanMismatch = sourceNode is { IsManaged: true } &&
                           targetNode is { IsManaged: true } &&
                           srcVlans.Count > 0 &&
                           dstVlans.Count > 0 &&
                           !srcVlans.SequenceEqual(dstVlans);

        long? speed = srcPort is { SpeedMbps: > 0 } ? srcPort.SpeedMbps
            : (dstPort is { SpeedMbps: > 0 } ? dstPort.SpeedMbps : null);

        var operStatus = srcPort?.OperStatus is "down" || dstPort?.OperStatus is "down"
            ? "down"
            : (srcPort?.OperStatus is "up" || dstPort?.OperStatus is "up" ? "up" : null);

        return new TopologyEdgeDto
        {
            Id = id,
            Source = sourceId,
            Target = targetId,
            SourceInterface = sourceInterface,
            TargetInterface = targetInterface,
            Protocol = protocol,
            Label = !string.IsNullOrWhiteSpace(label) ? label : $"{sourceInterface} ↔ {targetInterface}",
            SourcePortMode = srcPort?.Mode,
            TargetPortMode = dstPort?.Mode,
            SourcePvid = srcPort?.Pvid,
            TargetPvid = dstPort?.Pvid,
            SourceVlans = srcVlans,
            TargetVlans = dstVlans,
            Vlans = combinedVlans,
            VlanMismatch = vlanMismatch,
            SpeedMbps = speed,
            OperStatus = operStatus
        };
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
        @"\b(cap|wap|hap|uap|u6|u7|ap\d*|ap-|wifi|wlan|access.?point|zyxel|nwa\d+|wax\d+|wbe\d+|wac\d+|nap\d+|fritz!?repeater)\b",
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
}
