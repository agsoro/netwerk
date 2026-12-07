namespace Netwerk.Core;

public sealed class NetworkLocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string LocationType { get; set; } = "site"; // site | rack | room | proxmox-cluster | datacenter | building | branch | cloud
    public string? ParentLocation { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProxmoxGuestNic
{
    public string Name { get; set; } = string.Empty;
    public string? MacAddress { get; set; }
    public string? Bridge { get; set; }
    public int? VlanId { get; set; }
    public List<int> TrunkVlans { get; set; } = [];
    public string? IpAddress { get; set; }
    public bool LinkDown { get; set; }
}

public sealed class ProxmoxGuestInfo
{
    public int Vmid { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "qemu"; // qemu | lxc
    public string Node { get; set; } = string.Empty;
    public string Status { get; set; } = "unknown";
    public List<string> MacAddresses { get; set; } = [];
    public List<string> IpAddresses { get; set; } = [];
    public List<string> Bridges { get; set; } = [];
    public List<int> VlanIds { get; set; } = [];
    public List<ProxmoxGuestNic> Nics { get; set; } = [];
    public string? ConfigText { get; set; }
}

public sealed class DhcpHostEntry
{
    public string IpAddress { get; set; } = string.Empty;
    public string? MacAddress { get; set; }
    public string? Hostname { get; set; }
    public string? Description { get; set; }
    public string? InterfaceName { get; set; }
    public bool IsStatic { get; set; }
    public string Source { get; set; } = "dhcp"; // kea-reservation | kea-lease | isc-lease | dnsmasq-host | dnsmasq-lease | unbound-override
}

public sealed class ManagedDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int? SnmpPort { get; set; }
    public int? SshPort { get; set; }
    public string DriverType { get; set; } = "snmp+ssh"; // ping | snmp | ssh | snmp+ssh
    public string VendorProfile { get; set; } = "mikrotik-routeros"; // mikrotik-routeros | generic-posix
    public string? CredentialProfileId { get; set; }
    public string Site { get; set; } = "default";
    public List<string> Tags { get; set; } = [];
    public int? PollIntervalSeconds { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CredentialProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = "snmp+ssh"; // snmpv2c | snmpv3 | snmpv3+ssh | ssh | snmp+ssh | opnsense-api | proxmox-api
    public string? SnmpCommunity { get; set; }
    public string? SnmpUsername { get; set; }
    public string? SnmpAuthProtocol { get; set; } // SHA1 | SHA256 | SHA384 | SHA512 | MD5 | None
    public string? SnmpAuthPassword { get; set; }
    public string? SnmpPrivProtocol { get; set; } // AES128 | AES192 | AES256 | DES | None
    public string? SnmpPrivPassword { get; set; }
    public string? SshUsername { get; set; }
    public string? SshPassword { get; set; }
    public string? SshPrivateKeyPem { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class DeviceInterface
{
    public int IfIndex { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string AdminStatus { get; set; } = "unknown";
    public string OperStatus { get; set; } = "unknown";
    public long SpeedMbps { get; set; }
    public string? MacAddress { get; set; }
    public long InOctets { get; set; }
    public long OutOctets { get; set; }
    public long InErrors { get; set; }
    public long OutErrors { get; set; }
    public long InDiscards { get; set; }
    public long OutDiscards { get; set; }
    public double? RxBps { get; set; }
    public double? TxBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public string? Duplex { get; set; } // full | half | unknown
    public string? MediaType { get; set; } // copper | fiber | virtual | wireless | lag | unknown
    public string? LagGroup { get; set; }
    public string? BridgeName { get; set; }
    public int? Pvid { get; set; }
    public List<int> TaggedVlans { get; set; } = [];
    public List<int> UntaggedVlans { get; set; } = [];
}

public sealed class PortVlanMembership
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public int VlanId { get; set; }
    public string VlanName { get; set; } = string.Empty;
    public string InterfaceName { get; set; } = string.Empty;
    public string Mode { get; set; } = "access"; // access | trunk | hybrid
    public bool IsTagged { get; set; }
    public bool IsPvid { get; set; }
    public string? FrameTypes { get; set; } // admit-all | admit-only-vlan-tagged | admit-only-untagged-and-priority-tagged
    public bool? IngressFiltering { get; set; }
}

public sealed class NeighborLink
{
    public string LocalDeviceId { get; set; } = string.Empty;
    public string LocalInterface { get; set; } = string.Empty;
    public string RemoteSystemName { get; set; } = string.Empty;
    public string? RemoteDeviceId { get; set; }
    public string RemoteInterface { get; set; } = string.Empty;
    public string Protocol { get; set; } = "lldp"; // lldp | cdp | mndp | fdb | manual
    public string? RemoteAddress { get; set; }
    public string? RemoteMac { get; set; }
    public int? VlanId { get; set; }
}

public sealed class MacTableEntry
{
    public string MacAddress { get; set; } = string.Empty;
    public string InterfaceName { get; set; } = string.Empty;
    public int? VlanId { get; set; }
    public bool IsLocal { get; set; }
}

public sealed class ArpEntry
{
    public string IpAddress { get; set; } = string.Empty;
    public string MacAddress { get; set; } = string.Empty;
    public string? InterfaceName { get; set; }
}

public sealed class InterfaceIpAddress
{
    public string IpAddress { get; set; } = string.Empty;
    public int PrefixLength { get; set; } = 24;
    public string NetworkCidr { get; set; } = string.Empty;
    public string InterfaceName { get; set; } = string.Empty;
    public int? VlanId { get; set; }
    public string? Comment { get; set; }
}

public sealed class ManualTopologyLink
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string SourceDeviceId { get; set; } = string.Empty;
    public string SourceInterface { get; set; } = string.Empty;
    public string TargetDeviceId { get; set; } = string.Empty;
    public string TargetInterface { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string? CableType { get; set; } // copper | fiber | virtual | wireless | manual
    public string? CableColor { get; set; }
}

public sealed class TopologyNodePosition
{
    public string NodeId { get; set; } = string.Empty;
    public string ViewKey { get; set; } = "default";
    public double X { get; set; }
    public double Y { get; set; }
    public bool Pinned { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RouteEntry
{
    public string DestinationCidr { get; set; } = string.Empty;
    public string? Gateway { get; set; }
    public string? InterfaceName { get; set; }
    public int? Metric { get; set; }
    public string Protocol { get; set; } = "static"; // static | connected | bgp | ospf | dhcp | unknown
    public bool IsDefault { get; set; }
}

public sealed class NetworkTestDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string TestType { get; set; } = "ping"; // ping | traceroute | tcp | dns | ssh-ping
    public string Source { get; set; } = "host"; // "host" or deviceId
    public string Target { get; set; } = string.Empty;
    public int? Port { get; set; }
    public int IntervalSeconds { get; set; } = 60;
    public int TimeoutMs { get; set; } = 3000;
    public double? MaxLatencyMs { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class NetworkTestResult
{
    public long Id { get; set; }
    public string? TestId { get; set; }
    public string TestName { get; set; } = string.Empty;
    public string TestType { get; set; } = string.Empty;
    public string Source { get; set; } = "host";
    public string Target { get; set; } = string.Empty;
    public bool Success { get; set; }
    public double LatencyMs { get; set; }
    public double PacketLossPercent { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? RawOutput { get; set; }
    public DateTimeOffset ExecutedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConfigSnapshot
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string ConfigType { get; set; } = "os"; // os | hw
    public string Sha256 { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string TriggeredBy { get; set; } = "scheduler";
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConfigDiffLine
{
    public string Kind { get; set; } = "unchanged"; // unchanged | added | removed
    public int? LeftLineNumber { get; set; }
    public int? RightLineNumber { get; set; }
    public string LeftText { get; set; } = string.Empty;
    public string RightText { get; set; } = string.Empty;
}

public static class AlarmStates
{
    public const string ActiveUnack = "ACTIVE_UNACK";
    public const string ActiveAck = "ACTIVE_ACK";
    public const string Cleared = "CLEARED";
}

public sealed class AlarmRecord
{
    public long Id { get; set; }
    public string Originator { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Severity { get; set; } = "warning"; // info | warning | critical
    public string State { get; set; } = AlarmStates.ActiveUnack;
    public string Message { get; set; } = string.Empty;
    public string? AcknowledgedBy { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ClearedAt { get; set; }
}

public sealed class AuditLogEntry
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string Actor { get; set; } = "system";
    public string Action { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public bool Success { get; set; } = true;
}

public sealed class DashboardWidget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Type { get; set; } = "kpi";
    public string Title { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 4;
    public int H { get; set; } = 2;
    public Dictionary<string, string> Settings { get; set; } = [];
}

public sealed class DashboardLayout
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Main Overview";
    public List<DashboardWidget> Widgets { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
