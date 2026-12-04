using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed class SnmpDriver : INetworkDeviceDriver
{
    private static readonly ObjectIdentifier OidSysDescr = new("1.3.6.1.2.1.1.1.0");
    private static readonly ObjectIdentifier OidSysUpTime = new("1.3.6.1.2.1.1.3.0");
    private static readonly ObjectIdentifier OidSysName = new("1.3.6.1.2.1.1.5.0");
    private static readonly ObjectIdentifier OidIfDescr = new("1.3.6.1.2.1.2.2.1.2");
    private static readonly ObjectIdentifier OidIfType = new("1.3.6.1.2.1.2.2.1.3");
    private static readonly ObjectIdentifier OidIfName = new("1.3.6.1.2.1.31.1.1.1.1");
    private static readonly ObjectIdentifier OidIfHCInOctets = new("1.3.6.1.2.1.31.1.1.1.6");
    private static readonly ObjectIdentifier OidIfHCOutOctets = new("1.3.6.1.2.1.31.1.1.1.10");
    private static readonly ObjectIdentifier OidIfHighSpeed = new("1.3.6.1.2.1.31.1.1.1.15");
    private static readonly ObjectIdentifier OidIfSpeed = new("1.3.6.1.2.1.2.2.1.5");
    private static readonly ObjectIdentifier OidIfPhysAddr = new("1.3.6.1.2.1.2.2.1.6");
    private static readonly ObjectIdentifier OidIfAdminStatus = new("1.3.6.1.2.1.2.2.1.7");
    private static readonly ObjectIdentifier OidIfOperStatus = new("1.3.6.1.2.1.2.2.1.8");
    private static readonly ObjectIdentifier OidIfInOctets = new("1.3.6.1.2.1.2.2.1.10");
    private static readonly ObjectIdentifier OidIfOutOctets = new("1.3.6.1.2.1.2.2.1.16");
    private static readonly ObjectIdentifier OidIfInDiscards = new("1.3.6.1.2.1.2.2.1.13");
    private static readonly ObjectIdentifier OidIfOutDiscards = new("1.3.6.1.2.1.2.2.1.19");
    private static readonly ObjectIdentifier OidIfInErrors = new("1.3.6.1.2.1.2.2.1.14");
    private static readonly ObjectIdentifier OidIfOutErrors = new("1.3.6.1.2.1.2.2.1.20");

    // BRIDGE-MIB & Q-BRIDGE-MIB
    private static readonly ObjectIdentifier OidDot1dBasePortIfIndex = new("1.3.6.1.2.1.17.1.4.1.2");
    private static readonly ObjectIdentifier OidDot1dTpFdbPort = new("1.3.6.1.2.1.17.4.3.1.2");
    private static readonly ObjectIdentifier OidDot1qTpFdbPort = new("1.3.6.1.2.1.17.7.1.2.2.1.2");
    private static readonly ObjectIdentifier OidDot1qVlanStaticName = new("1.3.6.1.2.1.17.7.1.4.3.1.1");
    private static readonly ObjectIdentifier OidDot1qVlanStaticEgressPorts = new("1.3.6.1.2.1.17.7.1.4.3.1.2");
    private static readonly ObjectIdentifier OidDot1qVlanStaticUntaggedPorts = new("1.3.6.1.2.1.17.7.1.4.3.1.4");
    private static readonly ObjectIdentifier OidDot1qPvid = new("1.3.6.1.2.1.17.7.1.4.5.1.1");
    private static readonly ObjectIdentifier OidDot1qPortAcceptableFrameTypes = new("1.3.6.1.2.1.17.7.1.4.5.1.2");
    private static readonly ObjectIdentifier OidDot1qPortIngressFiltering = new("1.3.6.1.2.1.17.7.1.4.5.1.3");

    // LLDP-MIB
    private static readonly ObjectIdentifier OidLldpLocPortId = new("1.0.8802.1.1.2.1.3.7.1.3");
    private static readonly ObjectIdentifier OidLldpLocPortDesc = new("1.0.8802.1.1.2.1.3.7.1.4");
    private static readonly ObjectIdentifier OidLldpRemPortId = new("1.0.8802.1.1.2.1.4.1.1.7");
    private static readonly ObjectIdentifier OidLldpRemPortDesc = new("1.0.8802.1.1.2.1.4.1.1.8");
    private static readonly ObjectIdentifier OidLldpRemSysName = new("1.0.8802.1.1.2.1.4.1.1.9");
    private static readonly ObjectIdentifier OidLldpRemManAddrIfSubtype = new("1.0.8802.1.1.2.1.4.2.1.3");

    // IP-MIB (ARP, Interface IP Subnets & Routing Table)
    private static readonly ObjectIdentifier OidIpAdEntIfIndex = new("1.3.6.1.2.1.4.20.1.2");
    private static readonly ObjectIdentifier OidIpAdEntNetMask = new("1.3.6.1.2.1.4.20.1.3");
    private static readonly ObjectIdentifier OidIpRouteDest = new("1.3.6.1.2.1.4.21.1.1");
    private static readonly ObjectIdentifier OidIpRouteIfIndex = new("1.3.6.1.2.1.4.21.1.2");
    private static readonly ObjectIdentifier OidIpRouteMetric1 = new("1.3.6.1.2.1.4.21.1.3");
    private static readonly ObjectIdentifier OidIpRouteNextHop = new("1.3.6.1.2.1.4.21.1.7");
    private static readonly ObjectIdentifier OidIpRouteProto = new("1.3.6.1.2.1.4.21.1.9");
    private static readonly ObjectIdentifier OidIpRouteMask = new("1.3.6.1.2.1.4.21.1.11");
    private static readonly ObjectIdentifier OidIpNetToMediaPhysAddress = new("1.3.6.1.2.1.4.22.1.2");

    // POWER-ETHERNET-MIB (PoE consumption in Watts across Netgear/Cisco/Aruba switches)
    private static readonly ObjectIdentifier OidPethMainPseConsumptionPower = new("1.3.6.1.2.1.105.1.3.1.1.4");

    // Netgear FASTPATH / Enterprise MIB (1.3.6.1.4.1.4526)
    private static readonly ObjectIdentifier OidNetgearTempSensor = new("1.3.6.1.4.1.4526.10.43.1.8.1.4");

    // Zyxel Enterprise AP MIB (1.3.6.1.4.1.890.1.15.3)
    private static readonly ObjectIdentifier OidZyxelCpuLoad = new("1.3.6.1.4.1.890.1.15.3.2.4.0");
    private static readonly ObjectIdentifier OidZyxelMemUsage = new("1.3.6.1.4.1.890.1.15.3.2.5.0");
    private static readonly ObjectIdentifier OidZyxelWlanStationCount = new("1.3.6.1.4.1.890.1.15.3.5.1.1.2");
    private static readonly ObjectIdentifier OidZyxelWlanSsid = new("1.3.6.1.4.1.890.1.15.3.5.1.1.3");
    private static readonly ObjectIdentifier OidZyxelWlanStaMac = new("1.3.6.1.4.1.890.1.15.3.5.11.1.1.2");

    public string DriverName => "snmp";
    public bool IsBusy { get; private set; }

    public DriverCapabilities GetCapabilities() => new(
        SupportsPolling: true,
        SupportsInterfaces: true,
        SupportsVlans: true,
        SupportsNeighbors: true,
        SupportsConfigBackup: false,
        SupportsDiagnostics: false,
        SupportsWriteBack: false);

    public static bool IsSnmpV3(CredentialProfile? credentials)
    {
        if (credentials is null)
        {
            return false;
        }

        if (credentials.Protocol.StartsWith("snmpv3", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(credentials.SnmpUsername) &&
               string.IsNullOrWhiteSpace(credentials.SnmpCommunity);
    }

    public static IPrivacyProvider BuildV3PrivacyProvider(CredentialProfile credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        var authProto = (credentials.SnmpAuthProtocol ?? (string.IsNullOrWhiteSpace(credentials.SnmpAuthPassword) ? "None" : "SHA1"))
            .Trim()
            .ToUpperInvariant();
        var privProto = (credentials.SnmpPrivProtocol ?? (string.IsNullOrWhiteSpace(credentials.SnmpPrivPassword) ? "None" : "AES128"))
            .Trim()
            .ToUpperInvariant();

        if (authProto == "NONE" || string.IsNullOrWhiteSpace(credentials.SnmpAuthPassword))
        {
            return DefaultPrivacyProvider.DefaultPair;
        }

        var authPhrase = new OctetString(credentials.SnmpAuthPassword);
        IAuthenticationProvider authProvider = authProto switch
        {
            "MD5" => new MD5AuthenticationProvider(authPhrase),
            "SHA" or "SHA1" or "SHA-1" => new SHA1AuthenticationProvider(authPhrase),
            "SHA256" or "SHA-256" => new SHA256AuthenticationProvider(authPhrase),
            "SHA384" or "SHA-384" => new SHA384AuthenticationProvider(authPhrase),
            "SHA512" or "SHA-512" => new SHA512AuthenticationProvider(authPhrase),
            _ => throw new ArgumentException($"Unsupported SNMPv3 auth protocol: {credentials.SnmpAuthProtocol}")
        };

        if (privProto == "NONE" || string.IsNullOrWhiteSpace(credentials.SnmpPrivPassword))
        {
            return new DefaultPrivacyProvider(authProvider);
        }

        var privPhrase = new OctetString(credentials.SnmpPrivPassword);
        return privProto switch
        {
            "DES" => new DESPrivacyProvider(privPhrase, authProvider),
            "AES" or "AES128" or "AES-128" => new AESPrivacyProvider(privPhrase, authProvider),
            "AES192" or "AES-192" => new AES192PrivacyProvider(privPhrase, authProvider),
            "AES256" or "AES-256" => new AES256PrivacyProvider(privPhrase, authProvider),
            _ => throw new ArgumentException($"Unsupported SNMPv3 privacy protocol: {credentials.SnmpPrivProtocol}")
        };
    }

    public async Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        IsBusy = true;
        var sw = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(device.Host, cancellationToken);
            var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.First();
            var endpoint = new IPEndPoint(ip, device.SnmpPort ?? 161);
            var session = await SnmpSession.CreateAsync(endpoint, credentials, cancellationToken);

            var scalars = await session.GetAsync(
                [new Variable(OidSysDescr), new Variable(OidSysUpTime), new Variable(OidSysName)],
                cancellationToken);

            sw.Stop();
            var result = new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = true,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                PolledAt = DateTimeOffset.UtcNow
            };

            foreach (var v in scalars)
            {
                if (v.Id == OidSysDescr && v.Data is OctetString)
                {
                    result.SysDescr = v.Data.ToString();
                }
                else if (v.Id == OidSysUpTime && v.Data is TimeTicks ticks)
                {
                    result.Uptime = ticks.ToTimeSpan();
                }
                else if (v.Id == OidSysName && v.Data is OctetString sysNameOctet)
                {
                    var name = sysNameOctet.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        result.ReportedName = name;
                    }
                }
            }

            result.Interfaces = await WalkInterfacesAsync(session, cancellationToken);
            var bridgePortToIfIndex = await WalkBridgePortMapAsync(session, cancellationToken);
            result.Vlans = await WalkVlansAsync(device, session, result.Interfaces, bridgePortToIfIndex, cancellationToken);
            result.Neighbors = await WalkLldpAsync(device, session, result.Interfaces, cancellationToken);
            result.MacTable = await WalkMacTableAsync(session, result.Interfaces, bridgePortToIfIndex, cancellationToken);
            result.ArpTable = await WalkArpTableAsync(session, result.Interfaces, cancellationToken);
            result.IpAddresses = await WalkIpAddressesAsync(session, result.Interfaces, cancellationToken);
            result.Routes = await WalkRoutesAsync(session, result.Interfaces, cancellationToken);
            await EnrichSwitchInsightsAsync(session, result, cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = $"SNMP poll failed: {ex.Message}",
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>
        {
            ["driver"] = DriverName,
            ["snmpVersion"] = IsSnmpV3(credentials) ? "v3" : "v2c",
            ["snmpPort"] = (device.SnmpPort ?? 161).ToString()
        });

    private static Task<List<Variable>> SafeWalkAsync(SnmpSession session, ObjectIdentifier oid, CancellationToken ct) =>
        session.SafeWalkAsync(oid, ct);

    private sealed class SnmpSession
    {
        private static readonly ObjectIdentifier OidUsmStatsUnknownUserNames = new("1.3.6.1.6.3.15.1.1.3.0");
        private static readonly ObjectIdentifier OidUsmStatsWrongDigests = new("1.3.6.1.6.3.15.1.1.5.0");
        private static readonly ObjectIdentifier OidUsmStatsDecryptionErrors = new("1.3.6.1.6.3.15.1.1.6.0");
        private static readonly ObjectIdentifier OidUsmStatsNotInTimeWindows = new("1.3.6.1.6.3.15.1.1.2.0");

        private readonly IPEndPoint _endpoint;
        private readonly bool _isV3;
        private readonly OctetString _communityOrUser;
        private readonly IPrivacyProvider? _privacy;
        private ReportMessage? _report;

        private SnmpSession(IPEndPoint endpoint, bool isV3, OctetString communityOrUser, IPrivacyProvider? privacy, ReportMessage? report)
        {
            _endpoint = endpoint;
            _isV3 = isV3;
            _communityOrUser = communityOrUser;
            _privacy = privacy;
            _report = report;
        }

        public static async Task<SnmpSession> CreateAsync(IPEndPoint endpoint, CredentialProfile? credentials, CancellationToken ct)
        {
            if (IsSnmpV3(credentials))
            {
                if (string.IsNullOrWhiteSpace(credentials?.SnmpUsername))
                {
                    throw new InvalidOperationException("SNMPv3 requires a username in the credential profile.");
                }

                var privacy = BuildV3PrivacyProvider(credentials);
                var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var report = await discovery.GetResponseAsync(endpoint, cts.Token);
                return new SnmpSession(endpoint, true, new OctetString(credentials.SnmpUsername.Trim()), privacy, report);
            }

            var community = new OctetString(string.IsNullOrWhiteSpace(credentials?.SnmpCommunity) ? "public" : credentials.SnmpCommunity);
            return new SnmpSession(endpoint, false, community, null, null);
        }

        public async Task<IList<Variable>> GetAsync(IList<Variable> variables, CancellationToken ct)
        {
            if (!_isV3)
            {
                return await Messenger.GetAsync(VersionCode.V2, _endpoint, _communityOrUser, variables, ct);
            }

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var request = new GetRequestMessage(
                    VersionCode.V3,
                    Messenger.NextMessageId,
                    Messenger.NextRequestId,
                    _communityOrUser,
                    OctetString.Empty,
                    variables,
                    _privacy!,
                    Messenger.MaxMessageSize,
                    _report!);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var response = await request.GetResponseAsync(_endpoint, cts.Token);

                if (response is ReportMessage reportMsg)
                {
                    var pduVars = reportMsg.Pdu().Variables;
                    if (attempt == 0 && pduVars.Any(v => v.Id == OidUsmStatsNotInTimeWindows))
                    {
                        _report = reportMsg;
                        continue;
                    }

                    if (pduVars.Any(v => v.Id == OidUsmStatsUnknownUserNames))
                    {
                        throw new InvalidOperationException("SNMPv3 unknown username.");
                    }

                    if (pduVars.Any(v => v.Id == OidUsmStatsWrongDigests))
                    {
                        throw new InvalidOperationException("SNMPv3 authentication failed (wrong auth password or algorithm).");
                    }

                    if (pduVars.Any(v => v.Id == OidUsmStatsDecryptionErrors))
                    {
                        throw new InvalidOperationException("SNMPv3 decryption failed (wrong privacy password or algorithm).");
                    }

                    var reportOids = string.Join(", ", pduVars.Select(v => v.Id.ToString()));
                    throw new InvalidOperationException($"SNMPv3 agent returned report ({reportOids}).");
                }

                var pdu = response.Pdu();
                if (pdu.ErrorStatus.ToInt32() != 0)
                {
                    throw new InvalidOperationException($"SNMPv3 error status {pdu.ErrorStatus.ToInt32()} at index {pdu.ErrorIndex.ToInt32()}.");
                }

                return pdu.Variables;
            }

            throw new InvalidOperationException("SNMPv3 request failed after time-window sync.");
        }

        public async Task<List<Variable>> SafeWalkAsync(ObjectIdentifier oid, CancellationToken ct)
        {
            var list = new List<Variable>();
            try
            {
                if (!_isV3)
                {
                    await Messenger.WalkAsync(VersionCode.V2, _endpoint, _communityOrUser, oid, list, WalkMode.WithinSubtree, ct);
                }
                else
                {
                    await Messenger.BulkWalkAsync(
                        VersionCode.V3,
                        _endpoint,
                        _communityOrUser,
                        OctetString.Empty,
                        oid,
                        list,
                        10,
                        WalkMode.WithinSubtree,
                        _privacy!,
                        _report!,
                        ct);
                }
            }
            catch
            {
                // Optional MIB subtree
            }

            return list;
        }
    }

    private static async Task<List<DeviceInterface>> WalkInterfacesAsync(SnmpSession session, CancellationToken ct)
    {
        var map = new Dictionary<int, DeviceInterface>();

        async Task WalkCol(ObjectIdentifier oid, Action<DeviceInterface, ISnmpData> setter)
        {
            var list = await SafeWalkAsync(session, oid, ct);
            foreach (var v in list)
            {
                var idxStr = v.Id.ToString().Split('.').LastOrDefault();
                if (!int.TryParse(idxStr, out var ifIdx))
                {
                    continue;
                }

                if (!map.TryGetValue(ifIdx, out var iface))
                {
                    iface = new DeviceInterface { IfIndex = ifIdx, Name = $"if{ifIdx}" };
                    map[ifIdx] = iface;
                }

                setter(iface, v.Data);
            }
        }

        var ifTypes = new Dictionary<int, int>();
        var hasHcIn = new HashSet<int>();
        var hasHcOut = new HashSet<int>();

        await WalkCol(OidIfDescr, (i, d) =>
        {
            var descr = d.ToString();
            i.Description = descr;
            if (string.IsNullOrWhiteSpace(i.Name) || i.Name.StartsWith("if", StringComparison.Ordinal))
            {
                i.Name = descr;
            }
        });
        await WalkCol(OidIfType, (i, d) => { if (int.TryParse(d.ToString(), out var t)) ifTypes[i.IfIndex] = t; });
        await WalkCol(OidIfName, (i, d) =>
        {
            var name = d.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                i.Name = name;
            }
        });
        await WalkCol(OidIfSpeed, (i, d) => { if (long.TryParse(d.ToString(), out var bps)) i.SpeedMbps = bps / 1_000_000; });
        await WalkCol(OidIfHighSpeed, (i, d) => { if (long.TryParse(d.ToString(), out var mbps) && mbps > 0) i.SpeedMbps = mbps; });
        await WalkCol(OidIfPhysAddr, (i, d) => { if (d is OctetString os && os.GetRaw().Length == 6) i.MacAddress = FormatMac(os.GetRaw()); });
        await WalkCol(OidIfAdminStatus, (i, d) => i.AdminStatus = MapIfStatus(d.ToString()));
        await WalkCol(OidIfOperStatus, (i, d) => i.OperStatus = MapIfStatus(d.ToString()));

        // Prefer 64-bit IF-MIB HC counters, falling back to 32-bit counters when absent
        await WalkCol(OidIfHCInOctets, (i, d) =>
        {
            if (ulong.TryParse(d.ToString(), out var v))
            {
                i.InOctets = (long)Math.Min(v, (ulong)long.MaxValue);
                hasHcIn.Add(i.IfIndex);
            }
        });
        await WalkCol(OidIfHCOutOctets, (i, d) =>
        {
            if (ulong.TryParse(d.ToString(), out var v))
            {
                i.OutOctets = (long)Math.Min(v, (ulong)long.MaxValue);
                hasHcOut.Add(i.IfIndex);
            }
        });

        if (hasHcIn.Count < map.Count)
        {
            await WalkCol(OidIfInOctets, (i, d) =>
            {
                if (!hasHcIn.Contains(i.IfIndex) && long.TryParse(d.ToString(), out var v))
                {
                    i.InOctets = v;
                }
            });
        }

        if (hasHcOut.Count < map.Count)
        {
            await WalkCol(OidIfOutOctets, (i, d) =>
            {
                if (!hasHcOut.Contains(i.IfIndex) && long.TryParse(d.ToString(), out var v))
                {
                    i.OutOctets = v;
                }
            });
        }

        await WalkCol(OidIfInErrors, (i, d) => { if (long.TryParse(d.ToString(), out var v)) i.InErrors = v; });
        await WalkCol(OidIfOutErrors, (i, d) => { if (long.TryParse(d.ToString(), out var v)) i.OutErrors = v; });
        await WalkCol(OidIfInDiscards, (i, d) => { if (long.TryParse(d.ToString(), out var v)) i.InDiscards = v; });
        await WalkCol(OidIfOutDiscards, (i, d) => { if (long.TryParse(d.ToString(), out var v)) i.OutDiscards = v; });

        foreach (var iface in map.Values)
        {
            iface.MediaType = InferMediaType(iface.Name, iface.Description, ifTypes.GetValueOrDefault(iface.IfIndex));
        }

        return map.Values.OrderBy(i => i.IfIndex).ToList();
    }

    private static string InferMediaType(string name, string? description, int ifType)
    {
        var n = (name ?? string.Empty).Trim().ToLowerInvariant();
        var d = (description ?? string.Empty).Trim().ToLowerInvariant();
        var combined = $"{n} {d}";

        if (combined.Contains("sfp", StringComparison.Ordinal) ||
            combined.Contains("qsfp", StringComparison.Ordinal) ||
            combined.Contains("fiber", StringComparison.Ordinal) ||
            combined.Contains("optical", StringComparison.Ordinal))
        {
            return "fiber";
        }

        if (ifType == 71 ||
            combined.Contains("wlan", StringComparison.Ordinal) ||
            combined.Contains("wifi", StringComparison.Ordinal))
        {
            return "wireless";
        }

        if (ifType == 161 ||
            n.StartsWith("bond", StringComparison.Ordinal) ||
            n.StartsWith("lag", StringComparison.Ordinal) ||
            n.StartsWith("ae", StringComparison.Ordinal) ||
            (n.StartsWith("po", StringComparison.Ordinal) && !n.StartsWith("port", StringComparison.Ordinal)) ||
            combined.Contains("port-channel", StringComparison.Ordinal))
        {
            return "lag";
        }

        if (ifType is 24 or 53 or 135 or 136 or 209 ||
            n.StartsWith("vlan", StringComparison.Ordinal) ||
            n.StartsWith("lo", StringComparison.Ordinal) ||
            n.StartsWith("br", StringComparison.Ordinal) ||
            n.StartsWith("vmbr", StringComparison.Ordinal) ||
            n.StartsWith("veth", StringComparison.Ordinal) ||
            n.StartsWith("tap", StringComparison.Ordinal))
        {
            return "virtual";
        }

        return "copper";
    }

    private static async Task<Dictionary<int, int>> WalkBridgePortMapAsync(SnmpSession session, CancellationToken ct)
    {
        var map = new Dictionary<int, int>();
        var list = await SafeWalkAsync(session, OidDot1dBasePortIfIndex, ct);
        foreach (var v in list)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var bridgePort) &&
                int.TryParse(v.Data.ToString(), out var ifIndex))
            {
                map[bridgePort] = ifIndex;
            }
        }

        return map;
    }

    private static async Task<List<PortVlanMembership>> WalkVlansAsync(
        ManagedDevice device,
        SnmpSession session,
        List<DeviceInterface> interfaces,
        Dictionary<int, int> bridgePortToIfIndex,
        CancellationToken ct)
    {
        var vlanNames = new Dictionary<int, string>();
        var pvidByPort = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var frameTypesByPort = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ingressFilteringByPort = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var memberships = new List<PortVlanMembership>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        DeviceInterface? ResolvePort(int bridgePort)
        {
            var ifIdx = bridgePortToIfIndex.TryGetValue(bridgePort, out var mapped) ? mapped : bridgePort;
            return interfaces.FirstOrDefault(i => i.IfIndex == ifIdx);
        }

        var names = await SafeWalkAsync(session, OidDot1qVlanStaticName, ct);
        foreach (var v in names)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var vid))
            {
                vlanNames[vid] = v.Data.ToString();
            }
        }

        var pvids = await SafeWalkAsync(session, OidDot1qPvid, ct);
        foreach (var v in pvids)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var portIdx) &&
                int.TryParse(v.Data.ToString(), out var vid))
            {
                var iface = ResolvePort(portIdx);
                var ifaceName = iface?.Name ?? $"port{portIdx}";
                pvidByPort[ifaceName] = vid;
                if (iface is not null)
                {
                    iface.Pvid = vid;
                    if (!iface.UntaggedVlans.Contains(vid))
                    {
                        iface.UntaggedVlans.Add(vid);
                    }
                }
            }
        }

        var acceptableFrameVars = await SafeWalkAsync(session, OidDot1qPortAcceptableFrameTypes, ct);
        foreach (var v in acceptableFrameVars)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var portIdx))
            {
                var mapped = v.Data.ToString() switch
                {
                    "1" => "admit-all",
                    "2" => "admit-only-vlan-tagged",
                    "3" => "admit-only-untagged-and-priority-tagged",
                    _ => null
                };
                if (mapped is not null)
                {
                    var ifaceName = ResolvePort(portIdx)?.Name ?? $"port{portIdx}";
                    frameTypesByPort[ifaceName] = mapped;
                }
            }
        }

        var ingressFilterVars = await SafeWalkAsync(session, OidDot1qPortIngressFiltering, ct);
        foreach (var v in ingressFilterVars)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var portIdx))
            {
                var raw = v.Data.ToString();
                if (raw is "1" or "2")
                {
                    var ifaceName = ResolvePort(portIdx)?.Name ?? $"port{portIdx}";
                    ingressFilteringByPort[ifaceName] = raw == "1";
                }
            }
        }

        var egressVars = await SafeWalkAsync(session, OidDot1qVlanStaticEgressPorts, ct);
        var untaggedVars = await SafeWalkAsync(session, OidDot1qVlanStaticUntaggedPorts, ct);
        var untaggedByVlan = new Dictionary<int, HashSet<int>>();

        foreach (var v in untaggedVars)
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var vid) && v.Data is OctetString os)
            {
                untaggedByVlan[vid] = DecodePortListBitmask(os.GetRaw());
            }
        }

        foreach (var v in egressVars)
        {
            if (!int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var vid) || v.Data is not OctetString os)
            {
                continue;
            }

            var egressPorts = DecodePortListBitmask(os.GetRaw());
            var untaggedPorts = untaggedByVlan.GetValueOrDefault(vid) ?? [];
            var vName = vlanNames.GetValueOrDefault(vid, $"VLAN {vid}");

            foreach (var bridgePort in egressPorts)
            {
                var iface = ResolvePort(bridgePort);
                var ifaceName = iface?.Name ?? $"port{bridgePort}";
                var isUntagged = untaggedPorts.Contains(bridgePort);
                var isTagged = !isUntagged;

                if (iface is not null)
                {
                    if (isTagged && !iface.TaggedVlans.Contains(vid))
                    {
                        iface.TaggedVlans.Add(vid);
                    }
                    else if (isUntagged && !iface.UntaggedVlans.Contains(vid))
                    {
                        iface.UntaggedVlans.Add(vid);
                    }
                }

                var key = $"{vid}:{ifaceName}:{isTagged}";
                if (seen.Add(key))
                {
                    memberships.Add(new PortVlanMembership
                    {
                        DeviceId = device.Id,
                        DeviceName = device.Name,
                        VlanId = vid,
                        VlanName = vName,
                        InterfaceName = ifaceName,
                        IsTagged = isTagged,
                        IsPvid = pvidByPort.TryGetValue(ifaceName, out var p) && p == vid,
                        FrameTypes = frameTypesByPort.GetValueOrDefault(ifaceName),
                        IngressFiltering = ingressFilteringByPort.TryGetValue(ifaceName, out var ing) ? ing : null,
                        Mode = isTagged ? "trunk" : "access"
                    });
                }
            }
        }

        // Ensure PVID-only entries are represented even if static egress bitmasks were unavailable.
        foreach (var (ifaceName, vid) in pvidByPort)
        {
            var key = $"{vid}:{ifaceName}:False";
            if (seen.Add(key))
            {
                memberships.Add(new PortVlanMembership
                {
                    DeviceId = device.Id,
                    DeviceName = device.Name,
                    VlanId = vid,
                    VlanName = vlanNames.GetValueOrDefault(vid, $"VLAN {vid}"),
                    InterfaceName = ifaceName,
                    Mode = "access",
                    IsTagged = false,
                    IsPvid = true,
                    FrameTypes = frameTypesByPort.GetValueOrDefault(ifaceName),
                    IngressFiltering = ingressFilteringByPort.TryGetValue(ifaceName, out var ing) ? ing : null
                });
            }
        }

        // Classify ports with both tagged and untagged VLANs as hybrid.
        var taggedPorts = memberships.Where(m => m.IsTagged).Select(m => m.InterfaceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var untaggedPortSet = memberships.Where(m => !m.IsTagged).Select(m => m.InterfaceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in memberships)
        {
            if (taggedPorts.Contains(m.InterfaceName) && untaggedPortSet.Contains(m.InterfaceName))
            {
                m.Mode = "hybrid";
            }
        }

        return memberships;
    }

    private static async Task<List<NeighborLink>> WalkLldpAsync(
        ManagedDevice device,
        SnmpSession session,
        List<DeviceInterface> interfaces,
        CancellationToken ct)
    {
        var links = new List<NeighborLink>();

        var locPortIds = await SafeWalkAsync(session, OidLldpLocPortId, ct);
        var locPortDescs = await SafeWalkAsync(session, OidLldpLocPortDesc, ct);
        var sysNames = await SafeWalkAsync(session, OidLldpRemSysName, ct);
        var portIds = await SafeWalkAsync(session, OidLldpRemPortId, ct);
        var portDescs = await SafeWalkAsync(session, OidLldpRemPortDesc, ct);
        var manAddrs = await SafeWalkAsync(session, OidLldpRemManAddrIfSubtype, ct);

        var localPortNameByNum = new Dictionary<int, string>();
        foreach (var v in locPortDescs.Concat(locPortIds))
        {
            if (int.TryParse(v.Id.ToString().Split('.').LastOrDefault(), out var portNum))
            {
                var label = v.Data.ToString();
                if (!string.IsNullOrWhiteSpace(label) && !localPortNameByNum.ContainsKey(portNum))
                {
                    localPortNameByNum[portNum] = label;
                }
            }
        }

        var portIdMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in portIds)
        {
            portIdMap[SuffixKey(v.Id.ToString(), 3)] = v.Data.ToString();
        }

        var portDescMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in portDescs)
        {
            portDescMap[SuffixKey(v.Id.ToString(), 3)] = v.Data.ToString();
        }

        // lldpRemManAddrIfSubtype OID suffix: <timeMark>.<localPortNum>.<remIndex>.<addrSubtype=1>.<addrLen=4>.<ip1>.<ip2>.<ip3>.<ip4>
        var manAddrByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in manAddrs)
        {
            var parts = v.Id.ToString().Split('.');
            if (parts.Length >= 9 && parts[^6] == "1" && parts[^5] == "4")
            {
                var key = string.Join('.', parts[^9], parts[^8], parts[^7]);
                var ipStr = string.Join('.', parts[^4], parts[^3], parts[^2], parts[^1]);
                manAddrByKey[key] = ipStr;
            }
        }

        foreach (var v in sysNames)
        {
            var parts = v.Id.ToString().Split('.');
            if (parts.Length < 3)
            {
                continue;
            }

            var key = SuffixKey(v.Id.ToString(), 3);
            var localPortNum = int.TryParse(parts[^2], out var lp) ? lp : 0;
            var localIface = localPortNameByNum.GetValueOrDefault(localPortNum)
                ?? interfaces.FirstOrDefault(i => i.IfIndex == localPortNum)?.Name
                ?? $"port{localPortNum}";

            var remotePort = portIdMap.GetValueOrDefault(key);
            if (string.IsNullOrWhiteSpace(remotePort))
            {
                remotePort = portDescMap.GetValueOrDefault(key) ?? "unknown";
            }

            links.Add(new NeighborLink
            {
                LocalDeviceId = device.Id,
                LocalInterface = localIface,
                RemoteSystemName = v.Data.ToString(),
                RemoteInterface = remotePort,
                RemoteAddress = manAddrByKey.GetValueOrDefault(key),
                Protocol = "lldp"
            });
        }

        return links;
    }

    private static async Task<List<MacTableEntry>> WalkMacTableAsync(
        SnmpSession session,
        List<DeviceInterface> interfaces,
        Dictionary<int, int> bridgePortToIfIndex,
        CancellationToken ct)
    {
        var entries = new List<MacTableEntry>();
        var ownMacs = interfaces
            .Where(i => !string.IsNullOrWhiteSpace(i.MacAddress))
            .Select(i => i.MacAddress!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string ResolvePortName(int bridgePort)
        {
            var ifIdx = bridgePortToIfIndex.TryGetValue(bridgePort, out var mapped) ? mapped : bridgePort;
            return interfaces.FirstOrDefault(i => i.IfIndex == ifIdx)?.Name ?? $"port{bridgePort}";
        }

        var qFdb = await SafeWalkAsync(session, OidDot1qTpFdbPort, ct);
        if (qFdb.Count > 0)
        {
            foreach (var v in qFdb)
            {
                var parts = v.Id.ToString().Split('.');
                if (parts.Length < 7 || !int.TryParse(v.Data.ToString(), out var bridgePort) || bridgePort <= 0)
                {
                    continue;
                }

                if (!int.TryParse(parts[^7], out var vlanId))
                {
                    continue;
                }

                var mac = ParseMacFromOidArcs(parts[^6..]);
                if (mac is null)
                {
                    continue;
                }

                entries.Add(new MacTableEntry
                {
                    MacAddress = mac,
                    InterfaceName = ResolvePortName(bridgePort),
                    VlanId = vlanId,
                    IsLocal = ownMacs.Contains(mac)
                });
            }

            return entries;
        }

        var dFdb = await SafeWalkAsync(session, OidDot1dTpFdbPort, ct);
        foreach (var v in dFdb)
        {
            var parts = v.Id.ToString().Split('.');
            if (parts.Length < 6 || !int.TryParse(v.Data.ToString(), out var bridgePort) || bridgePort <= 0)
            {
                continue;
            }

            var mac = ParseMacFromOidArcs(parts[^6..]);
            if (mac is null)
            {
                continue;
            }

            entries.Add(new MacTableEntry
            {
                MacAddress = mac,
                InterfaceName = ResolvePortName(bridgePort),
                IsLocal = ownMacs.Contains(mac)
            });
        }

        return entries;
    }

    private static async Task<List<ArpEntry>> WalkArpTableAsync(
        SnmpSession session,
        List<DeviceInterface> interfaces,
        CancellationToken ct)
    {
        var entries = new List<ArpEntry>();
        var list = await SafeWalkAsync(session, OidIpNetToMediaPhysAddress, ct);
        foreach (var v in list)
        {
            if (v.Data is not OctetString os || os.GetRaw().Length != 6)
            {
                continue;
            }

            var parts = v.Id.ToString().Split('.');
            if (parts.Length < 5)
            {
                continue;
            }

            var ip = string.Join('.', parts[^4], parts[^3], parts[^2], parts[^1]);
            var ifIdx = int.TryParse(parts[^5], out var parsedIf) ? parsedIf : 0;
            var ifaceName = interfaces.FirstOrDefault(i => i.IfIndex == ifIdx)?.Name;

            entries.Add(new ArpEntry
            {
                IpAddress = ip,
                MacAddress = FormatMac(os.GetRaw()),
                InterfaceName = ifaceName
            });
        }

        return entries;
    }

    private static async Task<List<InterfaceIpAddress>> WalkIpAddressesAsync(
        SnmpSession session,
        List<DeviceInterface> interfaces,
        CancellationToken ct)
    {
        var list = new List<InterfaceIpAddress>();
        var ifIdxVars = await SafeWalkAsync(session, OidIpAdEntIfIndex, ct);
        var maskVars = await SafeWalkAsync(session, OidIpAdEntNetMask, ct);
        var ifIdxByIp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var v in ifIdxVars)
        {
            var parts = v.Id.ToString().Split('.');
            if (parts.Length >= 4 && int.TryParse(v.Data.ToString(), out var ifIdx))
            {
                var ip = string.Join('.', parts[^4], parts[^3], parts[^2], parts[^1]);
                ifIdxByIp[ip] = ifIdx;
            }
        }

        foreach (var v in maskVars)
        {
            var parts = v.Id.ToString().Split('.');
            if (parts.Length < 4 || !IPAddress.TryParse(v.Data.ToString(), out var maskIp) || maskIp.AddressFamily != AddressFamily.InterNetwork)
            {
                continue;
            }

            var ipStr = string.Join('.', parts[^4], parts[^3], parts[^2], parts[^1]);
            var prefix = CountMaskBits(maskIp.GetAddressBytes());
            if (!MikroTikRouterOsCliProfile.TryParseIpv4Cidr($"{ipStr}/{prefix}", out var cleanIp, out var cleanPrefix, out var cidr))
            {
                continue;
            }

            var ifaceName = ifIdxByIp.TryGetValue(ipStr, out var ifIdx)
                ? (interfaces.FirstOrDefault(i => i.IfIndex == ifIdx)?.Name ?? $"if{ifIdx}")
                : string.Empty;

            list.Add(new InterfaceIpAddress
            {
                IpAddress = cleanIp,
                PrefixLength = cleanPrefix,
                NetworkCidr = cidr,
                InterfaceName = ifaceName,
                VlanId = MikroTikRouterOsCliProfile.ExtractVlanIdFromInterfaceName(ifaceName)
            });
        }

        return list;
    }

    private static async Task<List<RouteEntry>> WalkRoutesAsync(
        SnmpSession session,
        List<DeviceInterface> interfaces,
        CancellationToken ct)
    {
        var routes = new List<RouteEntry>();
        try
        {
            var destVars = await SafeWalkAsync(session, OidIpRouteDest, ct);
            if (destVars.Count == 0)
            {
                return routes;
            }

            var nextHopVars = await SafeWalkAsync(session, OidIpRouteNextHop, ct);
            var maskVars = await SafeWalkAsync(session, OidIpRouteMask, ct);
            var ifIdxVars = await SafeWalkAsync(session, OidIpRouteIfIndex, ct);
            var metricVars = await SafeWalkAsync(session, OidIpRouteMetric1, ct);
            var protoVars = await SafeWalkAsync(session, OidIpRouteProto, ct);

            var nextHopByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in nextHopVars)
            {
                var key = SuffixKey(v.Id.ToString(), 4);
                var gw = v.Data.ToString().Trim();
                if (IPAddress.TryParse(gw, out var gwIp) && gwIp.AddressFamily == AddressFamily.InterNetwork)
                {
                    nextHopByKey[key] = gwIp.ToString();
                }
            }

            var maskByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in maskVars)
            {
                var key = SuffixKey(v.Id.ToString(), 4);
                if (IPAddress.TryParse(v.Data.ToString().Trim(), out var maskIp) && maskIp.AddressFamily == AddressFamily.InterNetwork)
                {
                    maskByKey[key] = CountMaskBits(maskIp.GetAddressBytes());
                }
            }

            var ifIdxByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in ifIdxVars)
            {
                if (int.TryParse(v.Data.ToString(), out var idx))
                {
                    ifIdxByKey[SuffixKey(v.Id.ToString(), 4)] = idx;
                }
            }

            var metricByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in metricVars)
            {
                if (int.TryParse(v.Data.ToString(), out var m) && m >= 0)
                {
                    metricByKey[SuffixKey(v.Id.ToString(), 4)] = m;
                }
            }

            var protoByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in protoVars)
            {
                protoByKey[SuffixKey(v.Id.ToString(), 4)] = v.Data.ToString() switch
                {
                    "2" => "connected",
                    "3" => "static",
                    "13" => "ospf",
                    "14" => "bgp",
                    _ => "unknown"
                };
            }

            foreach (var v in destVars)
            {
                if (routes.Count >= 256)
                {
                    break;
                }

                var destStr = v.Data.ToString().Trim();
                if (!IPAddress.TryParse(destStr, out var destIp) || destIp.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                if (destIp.GetAddressBytes()[0] == 127)
                {
                    continue;
                }

                var key = SuffixKey(v.Id.ToString(), 4);
                var prefix = maskByKey.TryGetValue(key, out var p) ? p : (destStr == "0.0.0.0" ? 0 : 32);
                var isDefault = destStr == "0.0.0.0" && prefix == 0;
                var gw = nextHopByKey.GetValueOrDefault(key);
                if (gw == "0.0.0.0")
                {
                    gw = null;
                }

                var ifaceName = ifIdxByKey.TryGetValue(key, out var ifIdx)
                    ? interfaces.FirstOrDefault(i => i.IfIndex == ifIdx)?.Name
                    : null;

                routes.Add(new RouteEntry
                {
                    DestinationCidr = $"{destIp}/{prefix}",
                    Gateway = gw,
                    InterfaceName = ifaceName,
                    Metric = metricByKey.TryGetValue(key, out var metric) ? metric : null,
                    Protocol = protoByKey.GetValueOrDefault(key, isDefault ? "static" : "unknown"),
                    IsDefault = isDefault
                });
            }
        }
        catch
        {
            // Optional IP-MIB ipRouteTable
        }

        return routes;
    }

    private static int CountMaskBits(byte[] maskBytes)
    {
        var bits = 0;
        foreach (var b in maskBytes)
        {
            bits += System.Numerics.BitOperations.PopCount(b);
        }

        return bits;
    }

    private static async Task EnrichSwitchInsightsAsync(SnmpSession session, DevicePollResult result, CancellationToken ct)
    {
        ParseVendorSysDescr(result);

        var poeVars = await SafeWalkAsync(session, OidPethMainPseConsumptionPower, ct);
        var totalWatts = 0L;
        foreach (var v in poeVars)
        {
            if (long.TryParse(v.Data.ToString(), out var w) && w >= 0)
            {
                totalWatts += w;
            }
        }

        if (poeVars.Count > 0)
        {
            result.ExtendedProperties["poeTotalWatts"] = $"{totalWatts} W";
            result.ExtendedProperties["poeWatts"] = $"{totalWatts} W";
        }

        if (result.TemperatureCelsius is null &&
            (result.SysDescr?.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) == true ||
             result.SysDescr?.Contains("ProSAFE", StringComparison.OrdinalIgnoreCase) == true))
        {
            var temps = await SafeWalkAsync(session, OidNetgearTempSensor, ct);
            var validTemps = temps
                .Select(v => double.TryParse(v.Data.ToString(), out var t) ? t : -1)
                .Where(t => t is > 0 and < 130)
                .ToList();
            if (validTemps.Count > 0)
            {
                result.TemperatureCelsius = Math.Round(validTemps.Max(), 1);
            }
        }

        if (result.SysDescr?.Contains("Zyxel", StringComparison.OrdinalIgnoreCase) == true ||
            result.Model?.Contains("Zyxel", StringComparison.OrdinalIgnoreCase) == true)
        {
            var stationVars = await SafeWalkAsync(session, OidZyxelWlanStationCount, ct);
            if (stationVars.Count > 0)
            {
                var totalClients = stationVars.Sum(v => int.TryParse(v.Data.ToString(), out var c) ? Math.Max(0, c) : 0);
                result.ExtendedProperties["wifiClients"] = totalClients.ToString();
            }

            var ssidVars = await SafeWalkAsync(session, OidZyxelWlanSsid, ct);
            var ssids = ssidVars
                .Select(v => v.Data.ToString().Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ssids.Count > 0)
            {
                result.ExtendedProperties["ssids"] = string.Join(", ", ssids.Take(8));
            }

            var staMacVars = await SafeWalkAsync(session, OidZyxelWlanStaMac, ct);
            if (staMacVars.Count > 0)
            {
                var existingMacs = result.MacTable
                    .Select(m => m.MacAddress)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var v in staMacVars)
                {
                    string? mac = null;
                    if (v.Data is OctetString os && os.GetRaw().Length == 6)
                    {
                        mac = FormatMac(os.GetRaw());
                    }
                    else
                    {
                        var text = v.Data.ToString().Trim();
                        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^[0-9A-Fa-f]{2}(?:[:-][0-9A-Fa-f]{2}){5}$"))
                        {
                            mac = text.Replace('-', ':').ToUpperInvariant();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(mac) && existingMacs.Add(mac))
                    {
                        result.MacTable.Add(new MacTableEntry
                        {
                            MacAddress = mac,
                            InterfaceName = "wifi",
                            IsLocal = false
                        });
                    }
                }
            }

            try
            {
                var zyScalars = await session.GetAsync(
                    [new Variable(OidZyxelCpuLoad), new Variable(OidZyxelMemUsage)],
                    ct);
                foreach (var v in zyScalars)
                {
                    if (v.Id == OidZyxelCpuLoad && double.TryParse(v.Data.ToString(), out var cpu) && cpu is >= 0 and <= 100)
                    {
                        result.CpuLoadPercent ??= cpu;
                    }
                    else if (v.Id == OidZyxelMemUsage && double.TryParse(v.Data.ToString(), out var mem) && mem is >= 0 and <= 100)
                    {
                        result.MemoryUsagePercent ??= mem;
                    }
                }
            }
            catch
            {
                // Optional Zyxel CPU/Mem OIDs
            }
        }
    }

    public static void ParseVendorSysDescr(DevicePollResult result)
    {
        if (string.IsNullOrWhiteSpace(result.SysDescr))
        {
            return;
        }

        var descr = result.SysDescr.Trim();
        if (descr.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) ||
            descr.Contains("ProSAFE", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(descr, @"\b(GS[1357]\d{2}|MS5\d{2}|M4[123]\d{2}|XS[57]\d{2})[A-Za-z0-9\-]*\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            var modelMatch = System.Text.RegularExpressions.Regex.Match(
                descr,
                @"\b(GS[1357]\d{2}[A-Za-z0-9\-]*|MS5\d{2}[A-Za-z0-9\-]*|M4[123]\d{2}[A-Za-z0-9\-]*|XS[57]\d{2}[A-Za-z0-9\-]*)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            result.Model ??= modelMatch.Success ? $"Netgear {modelMatch.Groups[1].Value}" : "Netgear Switch";

            var fwMatch = System.Text.RegularExpressions.Regex.Match(descr, @"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b");
            if (fwMatch.Success && string.IsNullOrWhiteSpace(result.FirmwareVersion))
            {
                result.FirmwareVersion = fwMatch.Groups[1].Value;
            }
        }
        else if (descr.Contains("ZyXEL", StringComparison.OrdinalIgnoreCase) ||
                 System.Text.RegularExpressions.Regex.IsMatch(descr, @"\b(NWA|WAX|WAC|NAP)\d{2,4}[A-Za-z0-9\-]*\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            var modelMatch = System.Text.RegularExpressions.Regex.Match(
                descr,
                @"\b((?:NWA|WAX|WAC|NAP)\d{2,4}[A-Za-z0-9\-]*(?:\s+Pro)?)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            result.Model ??= modelMatch.Success ? $"Zyxel {modelMatch.Groups[1].Value}" : "Zyxel Access Point";

            var fwMatch = System.Text.RegularExpressions.Regex.Match(descr, @"\bV?(\d+\.\d+(?:\([A-Za-z0-9\.]+\))?)");
            if (fwMatch.Success && string.IsNullOrWhiteSpace(result.FirmwareVersion))
            {
                result.FirmwareVersion = fwMatch.Groups[1].Value;
            }
        }
    }

    public static HashSet<int> DecodePortListBitmask(byte[] bytes)
    {
        var ports = new HashSet<int>();
        for (var byteIdx = 0; byteIdx < bytes.Length; byteIdx++)
        {
            var b = bytes[byteIdx];
            if (b == 0)
            {
                continue;
            }

            for (var bit = 0; bit < 8; bit++)
            {
                if ((b & (1 << (7 - bit))) != 0)
                {
                    ports.Add(byteIdx * 8 + bit + 1);
                }
            }
        }

        return ports;
    }

    private static string? ParseMacFromOidArcs(string[] arcs)
    {
        if (arcs.Length != 6)
        {
            return null;
        }

        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(arcs[i], out bytes[i]))
            {
                return null;
            }
        }

        return FormatMac(bytes);
    }

    private static string FormatMac(byte[] bytes) =>
        string.Join(":", bytes.Select(b => b.ToString("X2")));

    private static string SuffixKey(string oid, int segments) =>
        string.Join('.', oid.Split('.').TakeLast(segments));

    private static string MapIfStatus(string code) => code switch
    {
        "1" => "up",
        "2" => "down",
        "3" => "testing",
        _ => "unknown"
    };
}
