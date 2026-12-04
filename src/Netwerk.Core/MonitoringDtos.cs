namespace Netwerk.Core;

public sealed class DeviceRuntimeState
{
    public ManagedDevice Device { get; set; } = new();
    public bool IsOnline { get; set; }
    public double LatencyMs { get; set; }
    public string? SysDescr { get; set; }
    public string? Model { get; set; }
    public string? FirmwareVersion { get; set; }
    public long? UptimeSeconds { get; set; }
    public double? CpuLoadPercent { get; set; }
    public double? MemoryUsagePercent { get; set; }
    public double? TemperatureCelsius { get; set; }
    public int InterfaceCount { get; set; }
    public int InterfacesUp { get; set; }
    public int VlanCount { get; set; }
    public DateTimeOffset? LastPolledAt { get; set; }
    public string? LastError { get; set; }
    public List<DeviceInterface> Interfaces { get; set; } = [];
    public List<PortVlanMembership> Vlans { get; set; } = [];
    public List<NeighborLink> Neighbors { get; set; } = [];
    public List<MacTableEntry> MacTable { get; set; } = [];
    public List<ArpEntry> ArpTable { get; set; } = [];
    public List<InterfaceIpAddress> IpAddresses { get; set; } = [];
    public List<ProxmoxGuestInfo> ProxmoxGuests { get; set; } = [];
    public List<DhcpHostEntry> DhcpHosts { get; set; } = [];
    public List<RouteEntry> Routes { get; set; } = [];
    public Dictionary<string, string> ExtendedProperties { get; set; } = [];
}

public sealed class DeviceSummaryDto
{
    public ManagedDevice Device { get; set; } = new();
    public bool IsOnline { get; set; }
    public double LatencyMs { get; set; }
    public string? SysDescr { get; set; }
    public string? Model { get; set; }
    public string? FirmwareVersion { get; set; }
    public long? UptimeSeconds { get; set; }
    public double? CpuLoadPercent { get; set; }
    public double? MemoryUsagePercent { get; set; }
    public double? TemperatureCelsius { get; set; }
    public int InterfaceCount { get; set; }
    public int InterfacesUp { get; set; }
    public int VlanCount { get; set; }
    public double TotalRxBps { get; set; }
    public double TotalTxBps { get; set; }
    public DateTimeOffset? LastPolledAt { get; set; }
    public string? LastError { get; set; }
}

public sealed class DetectedNetworkDto
{
    public string Cidr { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int? VlanId { get; set; }
    public string Source { get; set; } = "device"; // device | inferred
    public List<string> Gateways { get; set; } = [];
    public List<string> DeviceNames { get; set; } = [];
    public List<string> Interfaces { get; set; } = [];
    public int ActiveHostCount { get; set; }
    public List<string> ActiveHosts { get; set; } = [];
    public List<PortVlanMembership> VlanMemberships { get; set; } = [];
}

public sealed class NetworksOverviewDto
{
    public List<DetectedNetworkDto> Networks { get; set; } = [];
    public List<VlanMatrixRow> Vlans { get; set; } = [];
}

public sealed class VlanMatrixRow
{
    public int VlanId { get; set; }
    public string VlanName { get; set; } = string.Empty;
    public int DeviceCount { get; set; }
    public int PortCount { get; set; }
    public List<PortVlanMembership> Memberships { get; set; } = [];
}

public sealed class TopologyGraphDto
{
    public List<TopologyNodeDto> Nodes { get; set; } = [];
    public List<TopologyEdgeDto> Edges { get; set; } = [];
    public List<TopologyVlanSummaryDto> AvailableVlans { get; set; } = [];
    public List<TopologySiteClusterDto> SiteClusters { get; set; } = [];
    public int TotalDeviceCount { get; set; }
    public int HiddenHostCount { get; set; }
}

public sealed class TopologySiteClusterDto
{
    public string Site { get; set; } = string.Empty;
    public string LocationType { get; set; } = "site";
    public string? ParentLocation { get; set; }
    public int DeviceCount { get; set; }
    public int OnlineCount { get; set; }
    public int AlarmCount { get; set; }
    public List<int> VlanIds { get; set; } = [];
    public List<string> NodeIds { get; set; } = [];
}

public sealed class TopologyVlanSummaryDto
{
    public int VlanId { get; set; }
    public string VlanName { get; set; } = string.Empty;
    public int NodeCount { get; set; }
    public int LinkCount { get; set; }
}

public sealed class TopologyPortDto
{
    public string Name { get; set; } = string.Empty;
    public string AdminStatus { get; set; } = "unknown";
    public string OperStatus { get; set; } = "unknown";
    public long SpeedMbps { get; set; }
    public string Mode { get; set; } = "routed"; // access | trunk | hybrid | routed
    public int? Pvid { get; set; }
    public string? FrameTypes { get; set; }
    public bool? IngressFiltering { get; set; }
    public List<int> TaggedVlans { get; set; } = [];
    public List<int> UntaggedVlans { get; set; } = [];
    public string? ConnectedToNodeId { get; set; }
    public string? ConnectedToLabel { get; set; }
    public string? ConnectedToInterface { get; set; }
    public string? LinkProtocol { get; set; }
    public string? CableType { get; set; } // copper | fiber | lag | virtual | wireless | manual
    public string? MediaType { get; set; }
    public string? Duplex { get; set; }
    public double? RxBps { get; set; }
    public double? TxBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public long InErrors { get; set; }
    public long OutErrors { get; set; }
    public List<string> AdditionalPeers { get; set; } = [];
    public List<string> LearnedMacs { get; set; } = [];
}

public sealed class TopologyNodeDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string VendorProfile { get; set; } = string.Empty;
    public string? Model { get; set; }
    public bool IsOnline { get; set; }
    public bool IsManaged { get; set; } = true;
    public int InterfaceCount { get; set; }
    public int InterfacesUp { get; set; }
    public List<int> VlanIds { get; set; } = [];
    public List<string> IpAddresses { get; set; } = [];
    public List<string> MacAddresses { get; set; } = [];
    public List<TopologyPortDto> Ports { get; set; } = [];
}

public sealed class TopologyEdgeDto
{
    public string Id { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string SourceInterface { get; set; } = string.Empty;
    public string TargetInterface { get; set; } = string.Empty;
    public string Protocol { get; set; } = "lldp";
    public string CableType { get; set; } = "copper"; // copper | fiber | lag | virtual | wireless | manual
    public string? CableColor { get; set; }
    public string? Label { get; set; }
    public string? SourcePortMode { get; set; }
    public string? TargetPortMode { get; set; }
    public int? SourcePvid { get; set; }
    public int? TargetPvid { get; set; }
    public List<int> SourceTaggedVlans { get; set; } = [];
    public List<int> SourceUntaggedVlans { get; set; } = [];
    public List<int> TargetTaggedVlans { get; set; } = [];
    public List<int> TargetUntaggedVlans { get; set; } = [];
    public List<int> SourceVlans { get; set; } = [];
    public List<int> TargetVlans { get; set; } = [];
    public List<int> Vlans { get; set; } = [];
    public bool VlanMismatch { get; set; }
    public string? VlanMismatchReason { get; set; }
    public long? SpeedMbps { get; set; }
    public string? OperStatus { get; set; }
    public double? RxBps { get; set; }
    public double? TxBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public long ErrorCount { get; set; }
    public bool IsAggregated { get; set; }
    public int AggregatedLinkCount { get; set; } = 1;
}

public sealed class TopologyPathHopDto
{
    public int HopIndex { get; set; }
    public string FromNodeId { get; set; } = string.Empty;
    public string FromLabel { get; set; } = string.Empty;
    public string FromSite { get; set; } = string.Empty;
    public string FromVendorProfile { get; set; } = string.Empty;
    public string? FromModel { get; set; }
    public string EgressPort { get; set; } = string.Empty;
    public string ToNodeId { get; set; } = string.Empty;
    public string ToLabel { get; set; } = string.Empty;
    public string ToSite { get; set; } = string.Empty;
    public string ToVendorProfile { get; set; } = string.Empty;
    public string? ToModel { get; set; }
    public string IngressPort { get; set; } = string.Empty;
    public string EdgeId { get; set; } = string.Empty;
    public string Protocol { get; set; } = "lldp";
    public string CableType { get; set; } = "copper";
    public string? CableLabel { get; set; }
    public long? SpeedMbps { get; set; }
    public string? OperStatus { get; set; }
    public double? RxBps { get; set; }
    public double? TxBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public long ErrorCount { get; set; }
    public int? EgressPvid { get; set; }
    public int? IngressPvid { get; set; }
    public List<int> EgressTaggedVlans { get; set; } = [];
    public List<int> EgressUntaggedVlans { get; set; } = [];
    public List<int> IngressTaggedVlans { get; set; } = [];
    public List<int> IngressUntaggedVlans { get; set; } = [];
    public List<int> SharedVlans { get; set; } = [];
    public bool VlanMismatch { get; set; }
    public string? VlanMismatchReason { get; set; }
    public bool IsL3Transition { get; set; }
    public string? GatewayIp { get; set; }
}

public sealed class TopologyPathDroppedVlanDto
{
    public int VlanId { get; set; }
    public string VlanName { get; set; } = string.Empty;
    public int DroppedAtHopIndex { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class TopologyPathDto
{
    public int PathIndex { get; set; }
    public List<string> NodeIds { get; set; } = [];
    public List<string> EdgeIds { get; set; } = [];
    public List<TopologyPathHopDto> Hops { get; set; } = [];
    public List<int> EndToEndVlans { get; set; } = [];
    public List<TopologyPathDroppedVlanDto> DroppedVlans { get; set; } = [];
    public int? BottleneckHopIndex { get; set; }
    public long? MinSpeedMbps { get; set; }
    public double? MaxUtilizationPercent { get; set; }
    public bool HasDownHop { get; set; }
    public bool HasVlanMismatch { get; set; }
}

public sealed class TopologyPathResponseDto
{
    public string FromQuery { get; set; } = string.Empty;
    public string ToQuery { get; set; } = string.Empty;
    public TopologyNodeDto? FromNode { get; set; }
    public TopologyNodeDto? ToNode { get; set; }
    public int? FilterVlanId { get; set; }
    public List<TopologyPathDto> Paths { get; set; } = [];
    public List<TopologyNodeDto> PathNodes { get; set; } = [];
    public string? Message { get; set; }
}

public sealed class HeartbeatDto
{
    public string Version { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public long UptimeSeconds { get; set; }
    public int ManagedDevices { get; set; }
    public int OnlineDevices { get; set; }
    public int ActiveAlarms { get; set; }
    public int TotalBackups { get; set; }
    public int ScheduledTests { get; set; }
    public long TotalPolls { get; set; }
    public DateTimeOffset? LastPollCycleAt { get; set; }
    public long LastPollDurationMs { get; set; }
    public int PollConcurrency { get; set; }
    public int PollErrorCount { get; set; }
    public bool ConfigRestartRequired { get; set; }
    public bool InfluxDbEnabled { get; set; }
    public bool InfluxDbHealthy { get; set; }
    public string SqliteStatus { get; set; } = "ok";
}

public sealed class UserIdentityDto
{
    public string User { get; set; } = "anonymous";
    public string Name { get; set; } = "Anonymous";
    public string Email { get; set; } = string.Empty;
    public List<string> Groups { get; set; } = [];
    public Dictionary<string, bool> Permissions { get; set; } = [];
    public ModulesConfig Modules { get; set; } = new();
}

public sealed class DiscoveredHostDto
{
    public string IpAddress { get; set; } = string.Empty;
    public bool PingReachable { get; set; }
    public double LatencyMs { get; set; }
    public bool SshOpen { get; set; }
    public bool SnmpOpen { get; set; }
    public bool WinBoxOpen { get; set; }
    public bool OpnsenseDetected { get; set; }
    public bool ProxmoxDetected { get; set; }
    public int? HttpsPort { get; set; }
    public string? SysDescr { get; set; }
    public string? Hostname { get; set; }
    public string SuggestedDriver { get; set; } = "ping";
    public string SuggestedVendor { get; set; } = "mikrotik-routeros";
    public bool AlreadyManaged { get; set; }
}

public sealed class AutoCrawlResultDto
{
    public List<string> SubnetsScanned { get; set; } = [];
    public int HostsDiscovered { get; set; }
    public int DevicesAdded { get; set; }
    public int DevicesPolled { get; set; }
    public List<string> AddedDeviceNames { get; set; } = [];
    public DateTimeOffset CompletedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class TelemetryPointDto
{
    public DateTimeOffset Timestamp { get; set; }
    public string Measurement { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string Field { get; set; } = string.Empty;
    public double Value { get; set; }
    public string? Tag { get; set; }
}

public sealed class CredentialProfileSummaryDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string? SnmpUsername { get; set; }
    public string? SnmpAuthProtocol { get; set; }
    public string? SnmpPrivProtocol { get; set; }
    public string? SshUsername { get; set; }
    public bool HasSnmpCommunity { get; set; }
    public bool HasSnmpAuthPassword { get; set; }
    public bool HasSnmpPrivPassword { get; set; }
    public bool HasSshPassword { get; set; }
    public bool HasSshPrivateKey { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FirmwareDeviceRowDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string VendorProfile { get; set; } = string.Empty;
    public string DriverType { get; set; } = string.Empty;
    public string? Model { get; set; }
    public bool IsOnline { get; set; }
    public string? CurrentVersion { get; set; }
    public string? LatestVersion { get; set; }
    public string UpdateStatus { get; set; } = "unknown"; // up-to-date | update-available | reboot-required | fleet-drift | unknown
    public int UpdatesAvailable { get; set; }
    public bool RebootRequired { get; set; }
    public string? Channel { get; set; }
    public string? Summary { get; set; }
    public List<string> PendingItems { get; set; } = [];
    public string? FleetNewestVersion { get; set; }
    public bool HasFleetDrift { get; set; }
    public DateTimeOffset? LastPolledAt { get; set; }
}

public sealed class FirmwareOverviewDto
{
    public int TotalDevices { get; set; }
    public int UpToDateCount { get; set; }
    public int UpdatesAvailableCount { get; set; }
    public int RebootRequiredCount { get; set; }
    public int FleetDriftCount { get; set; }
    public int UnknownCount { get; set; }
    public int TotalPendingUpdates { get; set; }
    public List<FirmwareDeviceRowDto> Devices { get; set; } = [];
}

public sealed class LocationSummaryDto
{
    public string? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string LocationType { get; set; } = "site";
    public string? ParentLocation { get; set; }
    public string? Description { get; set; }
    public int DeviceCount { get; set; }
    public int OnlineDevices { get; set; }
    public int BridgeCount { get; set; }
    public int InterfaceCount { get; set; }
    public int VlanCount { get; set; }
    public int NetworkCount { get; set; }
    public int IpCount { get; set; }
    public List<int> VlanIds { get; set; } = [];
    public List<string> NetworkCidrs { get; set; } = [];
    public List<string> DeviceIds { get; set; } = [];
}

public sealed class HierarchyInterfaceDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string VendorProfile { get; set; } = string.Empty;
    public string? Model { get; set; }
    public bool DeviceOnline { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? BridgeName { get; set; }
    public bool IsBridge { get; set; }
    public string? MacAddress { get; set; }
    public string AdminStatus { get; set; } = "unknown";
    public string OperStatus { get; set; } = "unknown";
    public long SpeedMbps { get; set; }
    public long InOctets { get; set; }
    public long OutOctets { get; set; }
    public long InErrors { get; set; }
    public long OutErrors { get; set; }
    public long InDiscards { get; set; }
    public long OutDiscards { get; set; }
    public double? RxBps { get; set; }
    public double? TxBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public string? Duplex { get; set; }
    public string? MediaType { get; set; }
    public string? CableType { get; set; }
    public string Mode { get; set; } = "routed";
    public int? Pvid { get; set; }
    public List<int> TaggedVlans { get; set; } = [];
    public List<int> UntaggedVlans { get; set; } = [];
    public string? FrameTypes { get; set; }
    public bool? IngressFiltering { get; set; }
    public List<string> IpAddresses { get; set; } = [];
    public string? ConnectedToDeviceId { get; set; }
    public string? ConnectedToLabel { get; set; }
    public string? ConnectedToInterface { get; set; }
    public string? LinkProtocol { get; set; }
    public List<string> FdbMacs { get; set; } = [];
}

public sealed class HierarchyIpDto
{
    public string IpAddress { get; set; } = string.Empty;
    public int? PrefixLength { get; set; }
    public string? NetworkCidr { get; set; }
    public string? DeviceId { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string? VendorProfile { get; set; }
    public string? BridgeName { get; set; }
    public string? InterfaceName { get; set; }
    public int? VlanId { get; set; }
    public string? VlanName { get; set; }
    public List<string> MacAddresses { get; set; } = [];
    public string Source { get; set; } = "device"; // device | management | arp
    public bool IsOnline { get; set; }
}

public sealed class HierarchyOverviewDto
{
    public List<LocationSummaryDto> Locations { get; set; } = [];
    public List<HierarchyInterfaceDto> Interfaces { get; set; } = [];
    public List<HierarchyIpDto> Ips { get; set; } = [];
    public int TotalInterfaces { get; set; }
    public int TotalIps { get; set; }
}

public sealed class GlobalSearchItemDto
{
    public string Kind { get; set; } = "device"; // device | ip | mac | vlan | network | interface | alarm | location
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Href { get; set; } = string.Empty;
    public string? DeviceId { get; set; }
    public string? Site { get; set; }
    public bool? IsOnline { get; set; }
}

public sealed class GlobalSearchResultDto
{
    public string Query { get; set; } = string.Empty;
    public List<GlobalSearchItemDto> Items { get; set; } = [];
}

public sealed class PagedResultDto<T>
{
    public List<T> Items { get; set; } = [];
    public int TotalCount { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}
