namespace Netwerk.Core;

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}

public sealed class PassThroughSecretProtector : ISecretProtector
{
    public string Protect(string plaintext) => plaintext;
    public string Unprotect(string protectedText) => protectedText;
}

public sealed record DriverCapabilities(
    bool SupportsPolling,
    bool SupportsInterfaces,
    bool SupportsVlans,
    bool SupportsNeighbors,
    bool SupportsConfigBackup,
    bool SupportsDiagnostics,
    bool SupportsWriteBack);

public sealed class DevicePollResult
{
    public string DeviceId { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
    public double LatencyMs { get; set; }
    public string? ReportedName { get; set; }
    public string? SysDescr { get; set; }
    public string? Model { get; set; }
    public string? FirmwareVersion { get; set; }
    public TimeSpan? Uptime { get; set; }
    public double? CpuLoadPercent { get; set; }
    public double? MemoryUsagePercent { get; set; }
    public double? TemperatureCelsius { get; set; }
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
    public string? Error { get; set; }
    public DateTimeOffset PolledAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record DiagnosticRequest(
    string TestType,
    string Target,
    int? Port = null,
    int Count = 4,
    int TimeoutMs = 3000);

public sealed class DeviceChangeRequest
{
    public string Operation { get; set; } = string.Empty; // set-port-state | set-vlan | set-poe | reboot
    public string TargetInterface { get; set; } = string.Empty;
    public Dictionary<string, string> Parameters { get; set; } = [];
}

public sealed record DeviceChangeResult(bool Success, string Message);

public interface INetworkDeviceDriver
{
    string DriverName { get; }
    bool IsBusy { get; }
    DriverCapabilities GetCapabilities();
    Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken);
}

public interface IConfigBackupDriver
{
    Task<string> ExportRunningConfigAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken);
    Task<DeviceChangeResult> RestoreConfigAsync(ManagedDevice device, CredentialProfile? credentials, string configContent, CancellationToken cancellationToken);
}

public interface INetworkDiagnosticDriver
{
    Task<NetworkTestResult> RunDiagnosticAsync(ManagedDevice device, CredentialProfile? credentials, DiagnosticRequest request, CancellationToken cancellationToken);
}

public interface INetworkDeviceWriter
{
    Task<DeviceChangeResult> ApplyChangeAsync(ManagedDevice device, CredentialProfile? credentials, DeviceChangeRequest request, CancellationToken cancellationToken);
}
