using System.Text.Json.Serialization;

namespace Netwerk.Core;

public sealed class NetwerkConfig
{
    public ServerConfig Server { get; set; } = new();
    public ModulesConfig Modules { get; set; } = new();
    public PollingConfig Polling { get; set; } = new();
    public InfluxDbConfig InfluxDb { get; set; } = new();
    public TestingSeedConfig TestingSeed { get; set; } = new();
}

public sealed class ServerConfig
{
    public int Port { get; set; } = 5000;
    public string BasePath { get; set; } = "/ntwk";
    public string DataDirectory { get; set; } = "data";
    public AuthConfig Auth { get; set; } = new();
    public RightsConfig Rights { get; set; } = new();
}

public sealed class AuthConfig
{
    public List<string> TrustedProxies { get; set; } = ["127.0.0.1/32", "::1/128"];
}

public sealed class RightsConfig
{
    public bool Enabled { get; set; }
    public List<string> AdminGroups { get; set; } = ["admins"];
    public List<string> OperatorGroups { get; set; } = ["operators", "admins"];
    public List<string> ViewerGroups { get; set; } = ["viewers", "users", "operators", "admins"];
}

public sealed class ModulesConfig
{
    public bool Dashboards { get; set; } = true;
    public bool Devices { get; set; } = true;
    public bool Vlans { get; set; } = true;
    public bool Tests { get; set; } = true;
    public bool Topology { get; set; } = true;
    public bool Backups { get; set; } = true;
    public bool Alarms { get; set; } = true;
    public bool Logs { get; set; } = true;
    public bool Heartbeat { get; set; } = true;
    public bool Discovery { get; set; } = true;
    public bool Terminal { get; set; }
}

public sealed class PollingConfig
{
    public int DefaultPollIntervalSeconds { get; set; } = 30;
    public int MaxConcurrency { get; set; } = 32;
    public int IcmpPollIntervalMinutes { get; set; } = 30;
    public int BackupIntervalMinutes { get; set; } = 1440;
    public int TestSchedulerTickSeconds { get; set; } = 10;
    public double HighCpuThresholdPercent { get; set; } = 85.0;
    public double HighTempThresholdCelsius { get; set; } = 70.0;
    public bool AutoCrawlEnabled { get; set; }
    public int AutoCrawlIntervalMinutes { get; set; } = 60;
}

public sealed class InfluxDbConfig
{
    public bool Enabled { get; set; } = true;
    public string Url { get; set; } = "http://localhost:8086";
    public string Org { get; set; } = "netwerk";
    public string Bucket { get; set; } = "netwerk_metrics";
    public string Token { get; set; } = string.Empty;
    public int BatchSize { get; set; } = 50;
    public int FlushIntervalSeconds { get; set; } = 5;
}

public sealed class TestingSeedConfig
{
    public bool Enabled { get; set; }
    public string SnmpSimHost { get; set; } = "snmp-sim";
    public int SnmpSimPort { get; set; } = 1161;
    public string SshSimHost { get; set; } = "ssh-sim";
    public int SshSimPort { get; set; } = 2222;
}
