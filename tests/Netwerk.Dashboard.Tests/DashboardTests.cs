using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Netwerk.Core;
using Netwerk.Dashboard;
using Netwerk.Dashboard.Controllers;
using Netwerk.Dashboard.Services;
using Netwerk.Drivers;
using Netwerk.Storage;
using Xunit;

namespace Netwerk.Dashboard.Tests;

public sealed class DashboardTests : IDisposable
{
    private readonly string _tempDir;

    public DashboardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "netwerk-dash-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup
        }
    }

    [Fact]
    public void DashboardAuth_ValidatesTrustedProxyCidrAndRbac()
    {
        var cfg = new NetwerkConfig();
        cfg.Server.Auth.TrustedProxies = ["10.0.0.0/8", "172.16.0.1/32"];
        cfg.Server.Rights.Enabled = true;

        var auth = new DashboardAuth(cfg);

        Assert.True(auth.IsTrustedProxy(IPAddress.Parse("10.1.2.3")));
        Assert.True(auth.IsTrustedProxy(IPAddress.Parse("::ffff:10.1.2.3")));
        Assert.True(auth.IsTrustedProxy(IPAddress.Parse("172.16.0.1")));
        Assert.False(auth.IsTrustedProxy(IPAddress.Parse("192.168.1.5")));

        var viewerCtx = new DefaultHttpContext();
        viewerCtx.Request.Headers["Remote-User"] = "alice";
        viewerCtx.Request.Headers["Remote-Groups"] = "users,viewers";
        var viewer = auth.ResolveIdentity(viewerCtx);
        Assert.True(viewer.Permissions["canView"]);
        Assert.False(viewer.Permissions["canEditConfig"]);
        Assert.False(viewer.Permissions["canManageInventory"]);

        var adminCtx = new DefaultHttpContext();
        adminCtx.Request.Headers["Remote-User"] = "bob";
        adminCtx.Request.Headers["Remote-Groups"] = "admins,users";
        var admin = auth.ResolveIdentity(adminCtx);
        Assert.True(admin.Permissions["canEditConfig"]);
        Assert.True(admin.Permissions["canManageInventory"]);
        Assert.True(admin.Permissions["canRunTests"]);
    }

    [Fact]
    public void DashboardDataService_AggregatesVlansAndTopology()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv.db"), new PassThroughSecretProtector());
        var d1 = inv.UpsertDevice(new ManagedDevice { Id = "d1", Name = "CRS326", Host = "10.0.0.1" });
        var d2 = inv.UpsertDevice(new ManagedDevice { Id = "d2", Name = "RB5009", Host = "10.0.0.2" });

        inv.SaveDeviceSnapshot(
            d1.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up" }],
            [new PortVlanMembership { DeviceId = d1.Id, DeviceName = d1.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }],
            [new NeighborLink { LocalDeviceId = d1.Id, LocalInterface = "sfp-sfpplus1", RemoteSystemName = "RB5009", RemoteInterface = "sfp-sfpplus1", Protocol = "lldp" }]);

        inv.SaveDeviceSnapshot(
            d2.Id,
            [],
            [new PortVlanMembership { DeviceId = d2.Id, DeviceName = d2.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "ether2", IsTagged = false, IsPvid = true, Mode = "access" }],
            [new NeighborLink { LocalDeviceId = d2.Id, LocalInterface = "sfp-sfpplus1", RemoteSystemName = "CRS326", RemoteInterface = "sfp-sfpplus1", Protocol = "lldp" }]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups.db")),
            new TestStore(Path.Combine(_tempDir, "tests.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var matrix = svc.GetVlanMatrix();
        var vlan10 = Assert.Single(matrix);
        Assert.Equal(10, vlan10.VlanId);
        Assert.Equal(2, vlan10.DeviceCount);
        Assert.Equal(2, vlan10.PortCount);

        var topo = svc.GetTopologyGraph();
        Assert.Equal(2, topo.Nodes.Count);
        var edge = Assert.Single(topo.Edges);
        Assert.Equal("d1", edge.Source);
        Assert.Equal("d2", edge.Target);
        Assert.Contains(10, edge.Vlans);
        Assert.Equal("trunk", edge.SourcePortMode);

        var d1Node = topo.Nodes.Single(n => n.Id == "d1");
        var sfpPort = d1Node.Ports.Single(p => p.Name == "sfp-sfpplus1");
        Assert.Equal("RB5009", sfpPort.ConnectedToLabel);
        Assert.Equal("sfp-sfpplus1", sfpPort.ConnectedToInterface);
        Assert.Contains(10, sfpPort.TaggedVlans);
        Assert.Contains(topo.AvailableVlans, v => v.VlanId == 10 && v.LinkCount == 1);
    }

    [Fact]
    public void DashboardDataService_CorrelatesFdbHostsWithFleetArpAndSuppressesUplinks()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv2.db"), new PassThroughSecretProtector());
        var router = inv.UpsertDevice(new ManagedDevice { Id = "r1", Name = "RB5009", Host = "10.0.0.1" });
        var sw = inv.UpsertDevice(new ManagedDevice { Id = "s1", Name = "CRS326", Host = "10.0.0.2" });

        inv.SaveDeviceSnapshot(
            router.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp1", OperStatus = "up", AdminStatus = "up" }],
            [],
            [new NeighborLink { LocalDeviceId = router.Id, LocalInterface = "sfp1", RemoteSystemName = "CRS326", RemoteInterface = "sfp1", Protocol = "lldp" }]);

        inv.SaveDeviceSnapshot(
            sw.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "sfp1", OperStatus = "up", AdminStatus = "up" },
                new DeviceInterface { IfIndex = 4, Name = "ether4", OperStatus = "up", AdminStatus = "up", Pvid = 20, UntaggedVlans = [20] }
            ],
            [new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 20, VlanName = "LAN", InterfaceName = "ether4", IsTagged = false, IsPvid = true, Mode = "access" }],
            []);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms2.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups2.db")),
            new TestStore(Path.Combine(_tempDir, "tests2.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit2.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards2.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        // Router has ARP entries for two MACs on the same device IP; switch sees both on ether4.
        svc.GetDeviceState(router.Id)!.ArpTable =
        [
            new ArpEntry { IpAddress = "10.0.20.42", MacAddress = "DE:AD:BE:EF:00:42", InterfaceName = "vlan20" },
            new ArpEntry { IpAddress = "10.0.20.42", MacAddress = "DE:AD:BE:EF:00:43", InterfaceName = "vlan20" }
        ];
        svc.GetDeviceState(router.Id)!.MacTable = [new MacTableEntry { MacAddress = "DE:AD:BE:EF:00:42", InterfaceName = "sfp1", VlanId = 20, IsLocal = false }];
        svc.GetDeviceState(sw.Id)!.MacTable =
        [
            new MacTableEntry { MacAddress = "DE:AD:BE:EF:00:42", InterfaceName = "ether4", VlanId = 20, IsLocal = false },
            new MacTableEntry { MacAddress = "DE:AD:BE:EF:00:43", InterfaceName = "ether4", VlanId = 20, IsLocal = false },
            new MacTableEntry { MacAddress = "AA:BB:CC:DD:EE:02", InterfaceName = "ether4", VlanId = 20, IsLocal = false },
            new MacTableEntry { MacAddress = "AA:BB:CC:DD:EE:01", InterfaceName = "ether4", VlanId = 20, IsLocal = false }
        ];

        var topo = svc.GetTopologyGraph();
        var fdbEdge = Assert.Single(topo.Edges, e => e.Protocol == "fdb");
        Assert.Equal("s1", fdbEdge.Source);
        Assert.Equal("ether4", fdbEdge.SourceInterface);
        Assert.Contains(20, fdbEdge.Vlans);

        // Resolved IP host stays as its own box
        var hostNode = topo.Nodes.Single(n => n.Id == fdbEdge.Target);
        Assert.Equal("10.0.20.42", hostNode.Label);
        Assert.Equal(2, hostNode.MacAddresses.Count);
        Assert.Contains("DE:AD:BE:EF:00:42", hostNode.MacAddresses);
        Assert.Contains("DE:AD:BE:EF:00:43", hostNode.MacAddresses);

        // Unresolved L2-only MACs do NOT create a "Device on ..." box; they are recorded as LearnedMacs on the switch port
        Assert.DoesNotContain(topo.Nodes, n => n.Id.StartsWith("host-port:", StringComparison.OrdinalIgnoreCase) || n.Label.StartsWith("Device on ", StringComparison.OrdinalIgnoreCase));
        var swNode = topo.Nodes.Single(n => n.Id == sw.Id);
        var ether4 = swNode.Ports.Single(p => p.Name == "ether4");
        Assert.Equal(["AA:BB:CC:DD:EE:01", "AA:BB:CC:DD:EE:02"], ether4.LearnedMacs);

        // Networks overview should include router-configured subnet linked to VLAN 20 + active host count, plus inferred /24 for 10.0.0.x
        svc.GetDeviceState(router.Id)!.IpAddresses =
        [
            new InterfaceIpAddress { IpAddress = "10.0.20.1", PrefixLength = 24, NetworkCidr = "10.0.20.0/24", InterfaceName = "vlan20", VlanId = 20, Comment = "LAN Subnet" }
        ];
        var overview = svc.GetNetworksOverview();
        var vlan20Net = overview.Networks.Single(n => n.Cidr == "10.0.20.0/24");
        Assert.Equal(20, vlan20Net.VlanId);
        Assert.Equal("LAN Subnet", vlan20Net.Name);
        Assert.Contains("10.0.20.42", vlan20Net.ActiveHosts);
        Assert.NotEmpty(vlan20Net.VlanMemberships);
        Assert.Contains(overview.Networks, n => n.Cidr == "10.0.0.0/24" && n.Source == "inferred");

        // Verify OPNsense VLAN name takes priority over generic "VLAN 20" from a switch
        var fw = inv.UpsertDevice(new ManagedDevice { Id = "fw1", Name = "OPNsense", Host = "10.0.0.254", DriverType = "opnsense-api", VendorProfile = "opnsense" });
        svc.GetDeviceState(fw.Id)!.Vlans =
        [
            new PortVlanMembership { DeviceId = fw.Id, DeviceName = fw.Name, VlanId = 20, VlanName = "Corporate LAN", InterfaceName = "igb1", IsTagged = true }
        ];
        Assert.Equal("Corporate LAN", svc.GetVlanMatrix().Single(v => v.VlanId == 20).VlanName);
        Assert.Equal("Corporate LAN", svc.GetTopologyGraph().AvailableVlans.Single(v => v.VlanId == 20).VlanName);

        // Auto-crawl subnet selection must strictly allow RFC 1918 private networks and reject public CIDRs.
        Assert.True(NetworkScanService.IsPrivateIpv4Cidr("192.168.88.0/24"));
        Assert.True(NetworkScanService.IsPrivateIpv4Cidr("10.0.20.0/24"));
        Assert.True(NetworkScanService.IsPrivateIpv4Cidr("172.16.5.0/24"));
        Assert.False(NetworkScanService.IsPrivateIpv4Cidr("8.8.8.0/24"));
        Assert.False(NetworkScanService.IsPrivateIpv4Cidr("172.32.0.0/24"));

        var crawlSubnets = svc.CollectKnownPrivateSubnets(["10.0.20.0/24", "8.8.8.0/24", "192.168.88.0/16"]);
        Assert.Contains("10.0.20.0/24", crawlSubnets);
        Assert.Contains("192.168.88.0/24", crawlSubnets); // capped from /16 to /24
        Assert.DoesNotContain("8.8.8.0/24", crawlSubnets);
    }

    [Fact]
    public void DashboardDataService_AuthPermissionDenied_NoAlarmForRegularHostsAndWarningForInfra()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var alarms = new AlarmStore(Path.Combine(_tempDir, "alarms3.db"));
        var inv = new InventoryStore(Path.Combine(_tempDir, "inv3.db"), new PassThroughSecretProtector());
        var regularHost = inv.UpsertDevice(new ManagedDevice
        {
            Id = "h1",
            Name = "host-192.168.1.50",
            Host = "192.168.1.50",
            DriverType = "ssh",
            VendorProfile = "generic-posix",
            Tags = ["auto-crawled"]
        });
        var managedSwitch = inv.UpsertDevice(new ManagedDevice
        {
            Id = "sw1",
            Name = "CRS326",
            Host = "192.168.1.2",
            DriverType = "ssh",
            VendorProfile = "mikrotik-routeros",
            Tags = ["mikrotik", "switch"]
        });

        var svc = new DashboardDataService(
            cfg,
            inv,
            alarms,
            new ConfigBackupStore(Path.Combine(_tempDir, "backups3.db")),
            new TestStore(Path.Combine(_tempDir, "tests3.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit3.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards3.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        Assert.True(DashboardDataService.IsRegularHost(regularHost));
        Assert.False(DashboardDataService.IsRegularHost(managedSwitch));
        Assert.True(DashboardDataService.IsAuthFailure("SSH authentication failed: Permission denied (password)."));

        // Pre-seed an old stale critical device_down alarm on the regular host to verify it auto-clears.
        alarms.Raise($"{regularHost.Name} ({regularHost.Id})", "device_down", "critical", "old stale alarm");

        // Regular host with Permission denied (password) -> NO alarm (not critical, not even warning)
        svc.EvaluateAlarms(regularHost, new DeviceRuntimeState
        {
            Device = regularHost,
            IsOnline = true,
            LastError = "SSH authentication failed: Permission denied (password).",
            ExtendedProperties = new Dictionary<string, string> { ["authStatus"] = "permission_denied" }
        }, null);
        Assert.Empty(alarms.GetAlarms(includeCleared: false));

        // Managed switch with Permission denied (password) -> warning auth_failed (NOT critical device_down)
        svc.EvaluateAlarms(managedSwitch, new DeviceRuntimeState
        {
            Device = managedSwitch,
            IsOnline = true,
            LastError = "SSH authentication failed: Permission denied (password).",
            ExtendedProperties = new Dictionary<string, string> { ["authStatus"] = "permission_denied" }
        }, null);
        var active = Assert.Single(alarms.GetAlarms(includeCleared: false));
        Assert.Equal("auth_failed", active.Type);
        Assert.Equal("warning", active.Severity);
    }

    [Fact]
    public void DashboardDataService_FirmwareOverview_AggregatesUpdatesAndDetectsFleetDrift()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv4.db"), new PassThroughSecretProtector());
        var fw = inv.UpsertDevice(new ManagedDevice { Id = "fw1", Name = "OPNsense", Host = "10.0.0.1", DriverType = "opnsense-api", VendorProfile = "opnsense" });
        var pve = inv.UpsertDevice(new ManagedDevice { Id = "pve1", Name = "pve-01", Host = "10.0.0.2", DriverType = "proxmox-api", VendorProfile = "proxmox" });
        var apNew = inv.UpsertDevice(new ManagedDevice { Id = "ap1", Name = "AP-Office", Host = "10.0.0.10", DriverType = "snmp", VendorProfile = "zyxel-ap" });
        var apOld = inv.UpsertDevice(new ManagedDevice { Id = "ap2", Name = "AP-Warehouse", Host = "10.0.0.11", DriverType = "snmp", VendorProfile = "zyxel-ap" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms4.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups4.db")),
            new TestStore(Path.Combine(_tempDir, "tests4.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit4.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards4.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var fwPoll = new DevicePollResult { DeviceId = fw.Id, IsOnline = true };
        OpnsenseApiDriver.ParseFirmwareStatus("""
        {
          "product_version": "24.7.8",
          "status": "update",
          "needs_reboot": "0",
          "upgrade_packages": [
            { "name": "opnsense", "current_version": "24.7.8", "new_version": "24.7.10" },
            { "name": "openssl", "current_version": "3.0.14", "new_version": "3.0.15" }
          ]
        }
        """, fwPoll);
        svc.GetDeviceState(fw.Id)!.IsOnline = true;
        svc.GetDeviceState(fw.Id)!.Model = "OPNsense Firewall";
        svc.GetDeviceState(fw.Id)!.FirmwareVersion = fwPoll.FirmwareVersion;
        svc.GetDeviceState(fw.Id)!.ExtendedProperties = fwPoll.ExtendedProperties;

        var pvePoll = new DevicePollResult { DeviceId = pve.Id, IsOnline = true };
        ProxmoxApiDriver.ParseAptUpdates("""
        {
          "data": [
            { "Package": "pve-manager", "OldVersion": "8.2.4", "Version": "8.2.7" }
          ]
        }
        """, pvePoll);
        svc.GetDeviceState(pve.Id)!.IsOnline = true;
        svc.GetDeviceState(pve.Id)!.Model = "Proxmox VE";
        svc.GetDeviceState(pve.Id)!.FirmwareVersion = "8.2.4";
        svc.GetDeviceState(pve.Id)!.ExtendedProperties = pvePoll.ExtendedProperties;

        // Two Zyxel NWA110AX APs on different firmware versions -> apOld should show fleet-drift
        svc.GetDeviceState(apNew.Id)!.IsOnline = true;
        svc.GetDeviceState(apNew.Id)!.Model = "NWA110AX";
        svc.GetDeviceState(apNew.Id)!.FirmwareVersion = "6.60(ABTD.2)";

        svc.GetDeviceState(apOld.Id)!.IsOnline = true;
        svc.GetDeviceState(apOld.Id)!.Model = "NWA110AX";
        svc.GetDeviceState(apOld.Id)!.FirmwareVersion = "6.50(ABTD.0)";

        var overview = svc.GetFirmwareOverview();
        Assert.Equal(4, overview.TotalDevices);
        Assert.Equal(2, overview.UpdatesAvailableCount);
        Assert.Equal(1, overview.FleetDriftCount);
        Assert.Equal(4, overview.TotalPendingUpdates); // 2 OPNsense + 1 Proxmox + 1 fleet-drift AP

        var fwRow = overview.Devices.Single(d => d.DeviceId == fw.Id);
        Assert.Equal("update-available", fwRow.UpdateStatus);
        Assert.Equal("24.7.10", fwRow.LatestVersion);
        Assert.Equal(2, fwRow.PendingItems.Count);

        var apOldRow = overview.Devices.Single(d => d.DeviceId == apOld.Id);
        Assert.True(apOldRow.HasFleetDrift);
        Assert.Equal("fleet-drift", apOldRow.UpdateStatus);
        Assert.Equal("6.60(ABTD.2)", apOldRow.FleetNewestVersion);
    }

    [Fact]
    public void DashboardDataService_HierarchyOverview_BuildsLocationDeviceBridgeInterfaceVlanIpTree()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv5.db"), new PassThroughSecretProtector());
        var sw = inv.UpsertDevice(new ManagedDevice
        {
            Id = "sw-hq",
            Name = "CRS326-HQ",
            Host = "10.10.0.2",
            Site = "HQ-Rack1",
            DriverType = "snmp+ssh",
            VendorProfile = "mikrotik-routeros"
        });

        inv.SaveDeviceSnapshot(
            sw.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "bridge1", OperStatus = "up", AdminStatus = "up", MacAddress = "AA:BB:CC:DD:EE:01" },
                new DeviceInterface { IfIndex = 2, Name = "ether2", OperStatus = "up", AdminStatus = "up", MacAddress = "AA:BB:CC:DD:EE:02", Pvid = 20, UntaggedVlans = [20] }
            ],
            [
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 20, VlanName = "Office", InterfaceName = "ether2", IsTagged = false, IsPvid = true, Mode = "access" }
            ],
            []);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms5.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups5.db")),
            new TestStore(Path.Combine(_tempDir, "tests5.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit5.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards5.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        svc.GetDeviceState(sw.Id)!.IsOnline = true;
        svc.GetDeviceState(sw.Id)!.IpAddresses =
        [
            new InterfaceIpAddress { IpAddress = "10.10.20.1", PrefixLength = 24, NetworkCidr = "10.10.20.0/24", InterfaceName = "bridge1", VlanId = 20 }
        ];

        inv.UpsertLocation(new NetworkLocation
        {
            Name = "PVE-Prod",
            LocationType = "proxmox-cluster",
            ParentLocation = "HQ-Rack1",
            Description = "3-node Proxmox HA cluster"
        });

        var hier = svc.GetHierarchyOverview();
        Assert.Equal(2, hier.Locations.Count);
        var loc = hier.Locations.Single(l => l.Name == "HQ-Rack1");
        Assert.Equal("rack", loc.LocationType);
        Assert.Equal(1, loc.DeviceCount);
        Assert.Equal(1, loc.BridgeCount);
        Assert.Equal(2, loc.InterfaceCount);
        Assert.Contains(20, loc.VlanIds);

        var pveCluster = hier.Locations.Single(l => l.Name == "PVE-Prod");
        Assert.Equal("proxmox-cluster", pveCluster.LocationType);
        Assert.Equal("HQ-Rack1", pveCluster.ParentLocation);

        var eth2 = hier.Interfaces.Single(i => i.Name == "ether2");
        Assert.Equal("bridge1", eth2.BridgeName);
        Assert.Equal("AA:BB:CC:DD:EE:02", eth2.MacAddress);
        Assert.Equal(20, eth2.Pvid);

        var ip = hier.Ips.Single(i => i.IpAddress == "10.10.20.1");
        Assert.Equal("HQ-Rack1", ip.Site);
        Assert.Equal("bridge1", ip.InterfaceName);
        Assert.Equal(20, ip.VlanId);
        Assert.Equal("Office", ip.VlanName);
    }

    [Fact]
    public void DashboardDataService_ProxmoxVmDetection_MatchesByMacAndParsesConfig()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv6.db"), new PassThroughSecretProtector());
        var pve = inv.UpsertDevice(new ManagedDevice { Id = "pve-1", Name = "pve-node1", Host = "10.0.0.10", Site = "PVE-Cluster", DriverType = "proxmox-api", VendorProfile = "proxmox" });
        var vmDev = inv.UpsertDevice(new ManagedDevice { Id = "vm-app", Name = "app-srv01", Host = "10.0.20.55", Site = "auto-discovered", DriverType = "ping", VendorProfile = "generic-posix" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms6.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups6.db")),
            new TestStore(Path.Combine(_tempDir, "tests6.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit6.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards6.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var guest = new ProxmoxGuestInfo { Vmid = 101, Name = "app-srv01", Type = "qemu", Node = "pve1", Status = "running" };
        ProxmoxApiDriver.ParseGuestConfig("""
        {
          "data": {
            "cores": 4,
            "memory": 8192,
            "digest": "volatile-should-be-skipped",
            "net0": "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,tag=20"
          }
        }
        """, guest);

        Assert.Contains("BC:24:11:AA:BB:CC", guest.MacAddresses);
        Assert.Contains("vmbr0", guest.Bridges);
        Assert.Contains(20, guest.VlanIds);
        Assert.DoesNotContain("digest", guest.ConfigText!);
        Assert.Contains("cores: 4", guest.ConfigText!);

        svc.GetDeviceState(pve.Id)!.ProxmoxGuests = [guest];
        svc.GetDeviceState(pve.Id)!.ArpTable = [new ArpEntry { IpAddress = "10.0.20.55", MacAddress = "BC:24:11:AA:BB:CC", InterfaceName = "vmbr0" }];

        svc.CorrelateProxmoxVms();

        var vmState = svc.GetDeviceState(vmDev.Id)!;
        Assert.Equal("true", vmState.ExtendedProperties["isVirtualMachine"]);
        Assert.Equal("qemu", vmState.ExtendedProperties["vmType"]);
        Assert.Equal("101", vmState.ExtendedProperties["proxmoxVmid"]);
        Assert.Equal(pve.Id, vmState.ExtendedProperties["proxmoxHostId"]);
        Assert.Equal("PVE-Cluster", vmState.ExtendedProperties["proxmoxCluster"]);
        Assert.Equal("vmbr0", vmState.ExtendedProperties["proxmoxBridge"]);
        Assert.Equal("20", vmState.ExtendedProperties["proxmoxVlan"]);
        // VM's location must be automatically updated from "auto-discovered" to the Proxmox cluster and persisted with type "proxmox-cluster"
        Assert.Equal("PVE-Cluster", inv.GetDevice(vmDev.Id)!.Site);
        Assert.Contains(inv.GetLocations(), l => l.Name == "PVE-Cluster" && l.LocationType == "proxmox-cluster");
        // VM's virtual NIC (bridge, MAC) and VLAN must be synthesized from Proxmox VM config
        var vmNic = Assert.Single(vmState.Interfaces);
        Assert.Equal("net0", vmNic.Name);
        Assert.Equal("vmbr0", vmNic.BridgeName);
        Assert.Equal("BC:24:11:AA:BB:CC", vmNic.MacAddress);
        Assert.Equal(20, vmNic.Pvid);
        var vmVlan = Assert.Single(vmState.Vlans);
        Assert.Equal(20, vmVlan.VlanId);
        Assert.Equal("net0", vmVlan.InterfaceName);

        // Proxmox VM interfaces must also appear integrated under the Proxmox host's bridge in HierarchyOverview
        var hier = svc.GetHierarchyOverview();
        var pveVmPort = hier.Interfaces.Single(i => i.DeviceId == pve.Id && i.Name == "app-srv01/net0");
        Assert.Equal("vmbr0", pveVmPort.BridgeName);
        Assert.Equal("BC:24:11:AA:BB:CC", pveVmPort.MacAddress);
        Assert.Equal(20, pveVmPort.Pvid);
        Assert.Equal(vmDev.Id, pveVmPort.ConnectedToDeviceId);

        // Unmatched Proxmox VM (e.g. "agsoro" not yet in inventory) must be auto-created as a ManagedDevice in the Proxmox cluster
        var unmatchedGuest = new ProxmoxGuestInfo
        {
            Vmid = 105,
            Name = "agsoro",
            Type = "qemu",
            Node = "pve1",
            Status = "running",
            MacAddresses = ["BC:24:11:99:88:77"],
            Bridges = ["vmbr0"],
            VlanIds = [30],
            Nics = [new ProxmoxGuestNic { Name = "net0", MacAddress = "BC:24:11:99:88:77", Bridge = "vmbr0", VlanId = 30 }]
        };
        svc.GetDeviceState(pve.Id)!.ProxmoxGuests.Add(unmatchedGuest);
        svc.CorrelateProxmoxVms();

        var agsoro = inv.GetDevices().Single(d => d.Name == "agsoro");
        Assert.Equal("PVE-Cluster", agsoro.Site);
        Assert.Contains("proxmox-vm", agsoro.Tags);
        var agsoroState = svc.GetDeviceState(agsoro.Id)!;
        Assert.Equal("true", agsoroState.ExtendedProperties["isVirtualMachine"]);
        Assert.Equal("105", agsoroState.ExtendedProperties["proxmoxVmid"]);
        Assert.Single(agsoroState.Vlans, v => v.VlanId == 30);

        // Deleting net0 from agsoro in Proxmox must prune the NIC, its VLAN, and its proxmox-bridge link
        unmatchedGuest.Nics.Clear();
        unmatchedGuest.MacAddresses.Clear();
        unmatchedGuest.VlanIds.Clear();
        svc.CorrelateProxmoxVms();
        Assert.Empty(agsoroState.Interfaces);
        Assert.Empty(agsoroState.Vlans);
        Assert.DoesNotContain(svc.GetDeviceState(pve.Id)!.Neighbors, n => n.RemoteDeviceId == agsoro.Id);
    }

    [Fact]
    public void DashboardDataService_OpnsenseDhcpEnrichment_UpgradesGenericNamesAndEnrichesHierarchy()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv7.db"), new PassThroughSecretProtector());
        var fw = inv.UpsertDevice(new ManagedDevice { Id = "fw-opn", Name = "OPNsense-GW", Host = "10.0.20.1", Site = "HQ", DriverType = "opnsense-api", VendorProfile = "opnsense" });
        var genericHost = inv.UpsertDevice(new ManagedDevice { Id = "h-nas", Name = "host-10.0.20.77", Host = "10.0.20.77", Site = "HQ", DriverType = "ping", VendorProfile = "generic-posix", Notes = "Auto-crawled from 10.0.20.0/24" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms7.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups7.db")),
            new TestStore(Path.Combine(_tempDir, "tests7.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit7.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards7.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var kea = OpnsenseApiDriver.ParseDhcpRows("""
        {
          "rows": [
            { "ip_address": "10.0.20.77", "hw_address": "00:11:32:AA:BB:CC", "hostname": "synology-nas", "description": "Primary NAS" },
            { "ip_address": "10.0.20.88", "hw_address": "00:11:32:DD:EE:FF", "hostname": "office-printer", "description": "HP LaserJet" }
          ]
        }
        """, "kea-reservation", isStaticDefault: true);

        svc.GetDeviceState(fw.Id)!.DhcpHosts = kea;
        svc.EnrichInventoryFromDhcpHosts();

        // Generic auto-crawled device name & notes must be upgraded in SQLite inventory
        var updated = inv.GetDevice(genericHost.Id)!;
        Assert.Equal("synology-nas", updated.Name);
        Assert.Equal("Primary NAS", updated.Notes);

        var st = svc.GetDeviceState(genericHost.Id)!;
        Assert.Equal("Static Reservation", st.ExtendedProperties["dhcpType"]);
        Assert.Equal("OPNsense-GW", st.ExtendedProperties["dhcpServer"]);

        // Unmanaged static reservation should also appear with its real hostname in Hierarchy IPs
        var hier = svc.GetHierarchyOverview();
        var printerIp = hier.Ips.Single(i => i.IpAddress == "10.0.20.88");
        Assert.Equal("office-printer", printerIp.DeviceName);
        Assert.Equal("kea-reservation", printerIp.Source);

        // Secondary IP of the firewall (e.g. host-10.10.10.1) must be automatically merged/removed as a duplicate host
        var dupHost = inv.UpsertDevice(new ManagedDevice { Id = "dup-fw-vlan10", Name = "host-10.10.10.1", Host = "10.10.10.1", Site = "auto-discovered", DriverType = "ping", VendorProfile = "generic-posix", Tags = ["auto-crawled"] });
        svc.GetDeviceState(fw.Id)!.IpAddresses =
        [
            new InterfaceIpAddress { IpAddress = "10.0.20.1", PrefixLength = 24, NetworkCidr = "10.0.20.0/24", InterfaceName = "vtnet0" },
            new InterfaceIpAddress { IpAddress = "10.10.10.1", PrefixLength = 24, NetworkCidr = "10.10.10.0/24", InterfaceName = "vlan10", VlanId = 10 }
        ];
        var mergedCount = svc.DeduplicateSecondaryIpDevices();
        Assert.Equal(1, mergedCount);
        Assert.Null(inv.GetDevice(dupHost.Id));
    }

    [Fact]
    public void ConfigBackupStore_TracksOsAndHwConfigsIndependentlyPerDevice()
    {
        var store = new ConfigBackupStore(Path.Combine(_tempDir, "backups-hw-os.db"));

        var (os1, os1Changed) = store.SaveBackupIfChanged("fw-vm", "OPNsense-VM", "<opnsense><version>24.7</version></opnsense>", "scheduler", configType: "os");
        var (hw1, hw1Changed) = store.SaveBackupIfChanged("fw-vm", "OPNsense-VM", "cores: 4\nmemory: 4096\nnet0: virtio=AA:BB:CC:DD:EE:FF,bridge=vmbr0,tag=10", "proxmox:pve1", configType: "hw");

        Assert.True(os1Changed);
        Assert.True(hw1Changed);
        Assert.Equal("os", os1.ConfigType);
        Assert.Equal("hw", hw1.ConfigType);

        // Re-saving unchanged OS or HW config must deduplicate independently without colliding
        var (_, osDupChanged) = store.SaveBackupIfChanged("fw-vm", "OPNsense-VM", "<opnsense><version>24.7</version></opnsense>", "scheduler", configType: "os");
        var (_, hwDupChanged) = store.SaveBackupIfChanged("fw-vm", "OPNsense-VM", "cores: 4\nmemory: 4096\nnet0: virtio=AA:BB:CC:DD:EE:FF,bridge=vmbr0,tag=10", "proxmox:pve1", configType: "hw");
        Assert.False(osDupChanged);
        Assert.False(hwDupChanged);

        Assert.Equal(2, store.GetBackups("fw-vm").Count);
        Assert.Single(store.GetBackups("fw-vm", configType: "os"));
        Assert.Single(store.GetBackups("fw-vm", configType: "hw"));
    }

    [Fact]
    public void DashboardDataService_ConnectsWirelessHostsToAccessPoints()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-ap.db"), new PassThroughSecretProtector());
        var router = inv.UpsertDevice(new ManagedDevice { Id = "r1", Name = "OPNsense", Host = "10.0.0.1", VendorProfile = "opnsense" });
        var sw = inv.UpsertDevice(new ManagedDevice { Id = "s1", Name = "CRS326", Host = "10.0.0.2", VendorProfile = "mikrotik" });
        var leafAp = inv.UpsertDevice(new ManagedDevice { Id = "ap1", Name = "NWA50AX", Host = "10.0.0.10", VendorProfile = "zyxel-ap", Tags = ["ap"] });
        var capAp = inv.UpsertDevice(new ManagedDevice { Id = "ap2", Name = "cAP-ax", Host = "10.0.0.11", VendorProfile = "mikrotik", Tags = ["ap"] });
        var managedWirelessHost = inv.UpsertDevice(new ManagedDevice { Id = "h1", Name = "WorkLaptop", Host = "10.0.20.100", DriverType = "ping", VendorProfile = "generic-posix" });
        var capManagedHost = inv.UpsertDevice(new ManagedDevice { Id = "h2", Name = "Tablet", Host = "10.0.20.200", DriverType = "ping", VendorProfile = "generic-posix" });

        inv.SaveDeviceSnapshot(
            sw.Id,
            [
                new DeviceInterface { IfIndex = 5, Name = "ether5", OperStatus = "up", AdminStatus = "up", TaggedVlans = [1, 2, 10, 20] },
                new DeviceInterface { IfIndex = 6, Name = "ether6", OperStatus = "up", AdminStatus = "up" }
            ],
            [],
            [
                new NeighborLink { LocalDeviceId = sw.Id, LocalInterface = "ether6", RemoteSystemName = capAp.Name, RemoteInterface = "ether1", Protocol = "lldp" }
            ]);

        inv.SaveDeviceSnapshot(
            capAp.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "ether1", OperStatus = "up", AdminStatus = "up" },
                new DeviceInterface { IfIndex = 2, Name = "wifi1", OperStatus = "up", AdminStatus = "up" }
            ],
            [],
            []);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-ap.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-ap.db")),
            new TestStore(Path.Combine(_tempDir, "tests-ap.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-ap.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-ap.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        // Scenario 1: Leaf Zyxel AP has no MacTable of its own; switch sees AP mgmt MAC (VLAN 1) + wireless clients on ether5 (trunk with VLANs 1,2,10,20).
        var routerArp = new List<ArpEntry>
        {
            new() { IpAddress = "10.0.0.10", MacAddress = "00:11:22:33:44:10", InterfaceName = "vlan1" },
            new() { IpAddress = "10.0.20.99", MacAddress = "11:22:33:44:55:99", InterfaceName = "vlan20" },
            new() { IpAddress = "10.0.20.100", MacAddress = "11:22:33:44:55:AA", InterfaceName = "vlan20" },
            new() { IpAddress = "10.0.20.200", MacAddress = "22:33:44:55:66:00", InterfaceName = "vlan20" }
        };
        var swMacs = new List<MacTableEntry>
        {
            new() { MacAddress = "00:11:22:33:44:10", InterfaceName = "ether5", VlanId = 1, IsLocal = false },
            new() { MacAddress = "11:22:33:44:55:99", InterfaceName = "ether5", VlanId = 20, IsLocal = false },
            new() { MacAddress = "11:22:33:44:55:AA", InterfaceName = "ether5", VlanId = 20, IsLocal = false }
        };

        // Scenario 2: cAP-ax has 15 clients on wifi1 (> 12 switch cutoff), including 1 managed host + 14 unmanaged hosts.
        var capMacs = new List<MacTableEntry>
        {
            new() { MacAddress = "22:33:44:55:66:00", InterfaceName = "wifi1", VlanId = 20, IsLocal = false }
        };
        for (var i = 1; i <= 14; i++)
        {
            var mac = $"22:33:44:55:66:{i:X2}";
            routerArp.Add(new ArpEntry { IpAddress = $"10.0.20.{200 + i}", MacAddress = mac, InterfaceName = "vlan20" });
            capMacs.Add(new MacTableEntry { MacAddress = mac, InterfaceName = "wifi1", VlanId = 20, IsLocal = false });
            swMacs.Add(new MacTableEntry { MacAddress = mac, InterfaceName = "ether6", VlanId = 20, IsLocal = false });
        }

        svc.GetDeviceState(router.Id)!.ArpTable = routerArp;
        svc.GetDeviceState(sw.Id)!.MacTable = swMacs;
        svc.GetDeviceState(capAp.Id)!.MacTable = capMacs;

        var topo = svc.GetTopologyGraph();

        // Switch->AP FDB trunk link must preserve all configured trunk VLANs [1,2,10,20], not collapse to [1].
        var swToApEdge = topo.Edges.Single(e => e.Source == sw.Id && e.SourceInterface == "ether5" && e.Target == leafAp.Id);
        Assert.Equal([1, 2, 10, 20], swToApEdge.Vlans);

        // Both the unmanaged and managed hosts behind leafAp must connect to ap1 (not dropped by ether5 uplink).
        Assert.Contains(topo.Edges, e => e.Source == leafAp.Id && e.Target == "host-ip:10.0.20.99");
        Assert.Contains(topo.Edges, e => e.Source == leafAp.Id && e.Target == managedWirelessHost.Id);

        // All 15 clients on capAp:wifi1 (1 managed + 14 unmanaged) must connect to ap2:wifi1.
        Assert.Contains(topo.Edges, e => e.Source == capAp.Id && e.SourceInterface == "wifi1" && e.Target == capManagedHost.Id);
        var capUnmanagedEdges = topo.Edges.Where(e => e.Source == capAp.Id && e.SourceInterface == "wifi1" && e.Target.StartsWith("host-ip:10.0.20.2", StringComparison.Ordinal)).ToList();
        Assert.Equal(14, capUnmanagedEdges.Count);
    }

    [Fact]
    public void DashboardDataService_ClearAllDevices_RemovesDevicesSnapshotsAndLinksButKeepsCredentials()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-clear.db"), new PassThroughSecretProtector());
        var cred = inv.UpsertCredentialProfile(new CredentialProfile { Name = "lab-creds", Protocol = "snmp+ssh", SnmpCommunity = "public" });
        var d1 = inv.UpsertDevice(new ManagedDevice { Id = "d1", Name = "SW1", Host = "10.0.0.1", CredentialProfileId = cred.Id });
        var d2 = inv.UpsertDevice(new ManagedDevice { Id = "d2", Name = "SW2", Host = "10.0.0.2", CredentialProfileId = cred.Id });
        inv.SaveDeviceSnapshot(d1.Id, [new DeviceInterface { IfIndex = 1, Name = "ether1", OperStatus = "up", AdminStatus = "up" }], [], []);
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = d1.Id, SourceInterface = "ether1", TargetDeviceId = d2.Id, TargetInterface = "ether1" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-clear.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-clear.db")),
            new TestStore(Path.Combine(_tempDir, "tests-clear.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-clear.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-clear.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        Assert.Equal(2, svc.GetDeviceStates().Count);
        Assert.Single(inv.GetManualTopologyLinks());

        var (devicesRemoved, linksRemoved) = svc.ClearAllDevices();
        Assert.Equal(2, devicesRemoved);
        Assert.Equal(1, linksRemoved);
        Assert.Empty(inv.GetDevices());
        Assert.Empty(inv.GetManualTopologyLinks());
        Assert.Empty(svc.GetDeviceStates());
        Assert.Empty(svc.GetTopologyGraph().Nodes);
        Assert.Empty(svc.GetTopologyGraph().Edges);
        Assert.Single(inv.GetCredentialProfiles());
    }

    [Fact]
    public void DashboardDataService_IcmpDevicesPollOnStartupThenEvery30Minutes()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;
        Assert.Equal(30, cfg.Polling.IcmpPollIntervalMinutes);

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-icmp.db"), new PassThroughSecretProtector());
        var pingHost = inv.UpsertDevice(new ManagedDevice { Id = "p1", Name = "Printer", Host = "10.0.0.50", DriverType = "ping" });
        var snmpSwitch = inv.UpsertDevice(new ManagedDevice { Id = "s1", Name = "Switch", Host = "10.0.0.2", DriverType = "snmp" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-icmp.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-icmp.db")),
            new TestStore(Path.Combine(_tempDir, "tests-icmp.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-icmp.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-icmp.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var t0 = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        // Initial startup: both ping and snmp devices should be polled immediately.
        Assert.True(svc.ShouldPollDevice(pingHost, t0));
        Assert.True(svc.ShouldPollDevice(snmpSwitch, t0));

        // After initial poll: pingHost is skipped until 30 minutes elapse; snmpSwitch polls on normal tick.
        svc.GetDeviceState(pingHost.Id)!.LastPolledAt = t0;
        svc.GetDeviceState(snmpSwitch.Id)!.LastPolledAt = t0;

        Assert.False(svc.ShouldPollDevice(pingHost, t0.AddMinutes(1)));
        Assert.False(svc.ShouldPollDevice(pingHost, t0.AddMinutes(29)));
        Assert.True(svc.ShouldPollDevice(pingHost, t0.AddMinutes(30)));
        Assert.True(svc.ShouldPollDevice(snmpSwitch, t0.AddSeconds(30)));
    }

    [Fact]
    public void DashboardDataService_TracesAtoBPath_WithCablingTypesVlanContinuityClusteringAndSearch()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;
        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-path.db"), new PassThroughSecretProtector());
        var pve = inv.UpsertDevice(new ManagedDevice { Id = "pve1", Name = "pve-01", Host = "10.0.1.10", Site = "Rack-A", DriverType = "proxmox-api", VendorProfile = "proxmox-ve" });
        var sw = inv.UpsertDevice(new ManagedDevice { Id = "sw1", Name = "sw-rack2", Host = "10.0.1.2", Site = "Rack-A", DriverType = "snmp+ssh", VendorProfile = "mikrotik-routeros" });
        var fw = inv.UpsertDevice(new ManagedDevice { Id = "fw1", Name = "core-fw", Host = "10.0.1.1", Site = "Core", DriverType = "opnsense-api", VendorProfile = "opnsense" });

        inv.AddManualTopologyLink(new ManualTopologyLink
        {
            SourceDeviceId = pve.Id,
            SourceInterface = "ens1f0",
            TargetDeviceId = sw.Id,
            TargetInterface = "sfp-sfpplus1",
            CableType = "fiber"
        });
        inv.AddManualTopologyLink(new ManualTopologyLink
        {
            SourceDeviceId = sw.Id,
            SourceInterface = "sfp-sfpplus24",
            TargetDeviceId = fw.Id,
            TargetInterface = "ix0",
            CableType = "fiber"
        });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-path.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-path.db")),
            new TestStore(Path.Combine(_tempDir, "tests-path.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-path.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-path.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        svc.GetDeviceState(pve.Id)!.Interfaces =
        [
            new DeviceInterface { Name = "ens1f0", OperStatus = "up", SpeedMbps = 10000, TaggedVlans = [20, 30], MediaType = "fiber" }
        ];
        svc.GetDeviceState(sw.Id)!.Interfaces =
        [
            new DeviceInterface { Name = "sfp-sfpplus1", OperStatus = "up", SpeedMbps = 10000, TaggedVlans = [20, 30], MediaType = "fiber" },
            new DeviceInterface { Name = "sfp-sfpplus24", OperStatus = "up", SpeedMbps = 10000, TaggedVlans = [20], MediaType = "fiber" }
        ];
        svc.GetDeviceState(fw.Id)!.Interfaces =
        [
            new DeviceInterface { Name = "ix0", OperStatus = "up", SpeedMbps = 10000, TaggedVlans = [20], MediaType = "fiber" }
        ];

        var trace = svc.TraceTopologyPath("pve-01", "10.0.1.1");
        Assert.NotNull(trace.FromNode);
        Assert.NotNull(trace.ToNode);
        Assert.NotEmpty(trace.Paths);
        var path = trace.Paths[0];
        Assert.Equal(2, path.Hops.Count);
        Assert.Equal("ens1f0", path.Hops[0].EgressPort);
        Assert.Equal("sfp-sfpplus1", path.Hops[0].IngressPort);
        Assert.Equal("fiber", path.Hops[0].CableType);
        Assert.Contains(20, path.EndToEndVlans);
        Assert.Contains(path.DroppedVlans, d => d.VlanId == 30);
        Assert.True(trace.PathNodes.Count >= 3);

        // Site clustering collapses Rack-A and Core into cluster nodes with an aggregated inter-site trunk edge
        var clustered = svc.GetTopologyGraph(clusterSites: true);
        Assert.Equal(2, clustered.SiteClusters.Count);
        Assert.Contains(clustered.Edges, e => e.IsAggregated);

        // Global search finds device by name and IP
        var search = svc.SearchFleet("core-fw");
        Assert.Contains(search.Items, i => i.Kind == "device" && i.Id == fw.Id);
    }

    [Fact]
    public async Task ApiController_TelemetryTagFiltering_ConfigMaskingAndValidation_ModuleGate_SseAndLinks()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;
        cfg.InfluxDb.Token = "super-secret-influx-token";

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-api.db"), new PassThroughSecretProtector());
        var telemetry = new TelemetryStore(cfg.InfluxDb);
        var sse = new SseHub();
        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-api.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-api.db")),
            new TestStore(Path.Combine(_tempDir, "tests-api.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-api.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-api.json")),
            telemetry,
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            sse);

        var controller = new ApiController(svc, new DashboardAuth(cfg), cfg, new ConfigPathHolder(string.Empty))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // 1. Telemetry tag filtering happens before applying limit
        var t0 = DateTimeOffset.UtcNow;
        var points = new List<TelemetryPointDto>();
        for (var i = 0; i < 5; i++)
        {
            points.Add(new TelemetryPointDto { Timestamp = t0.AddSeconds(i * 2), Measurement = "interface_traffic", DeviceId = "dev1", Tag = "ether1", Field = "rx_bps", Value = 100 + i });
            points.Add(new TelemetryPointDto { Timestamp = t0.AddSeconds(i * 2 + 1), Measurement = "interface_traffic", DeviceId = "dev1", Tag = "ether2", Field = "rx_bps", Value = 200 + i });
        }
        await telemetry.WritePointsAsync(points);

        var telAction = await controller.GetTelemetry(deviceId: "dev1", measurement: "interface_traffic", field: "rx_bps", tag: "ether1", limit: 3);
        var telOk = Assert.IsType<OkObjectResult>(telAction.Result);
        var telPoints = Assert.IsAssignableFrom<IReadOnlyList<TelemetryPointDto>>(telOk.Value);
        Assert.Equal(3, telPoints.Count);
        Assert.All(telPoints, p => Assert.Equal("ether1", p.Tag));
        Assert.Equal([102.0, 103.0, 104.0], telPoints.Select(p => p.Value).ToArray());

        // 2. TriggerBackup enforces Modules.Backups gate (403)
        cfg.Modules.Backups = false;
        var backupResult = await controller.TriggerBackup("dev1", CancellationToken.None);
        var backupForbidden = Assert.IsType<ObjectResult>(backupResult);
        Assert.Equal(StatusCodes.Status403Forbidden, backupForbidden.StatusCode);
        cfg.Modules.Backups = true;

        // 3. GetConfig masks InfluxDb.Token without mutating backing config; UpdateConfig preserves secret & returns both error + errors on invalid config
        var getCfgOk = Assert.IsType<OkObjectResult>(controller.GetConfig().Result);
        var returnedCfg = Assert.IsType<NetwerkConfig>(getCfgOk.Value);
        Assert.Equal(string.Empty, returnedCfg.InfluxDb.Token);
        Assert.Equal("super-secret-influx-token", cfg.InfluxDb.Token);

        var invalidCfg = new NetwerkConfig();
        invalidCfg.Polling.DefaultPollIntervalSeconds = 1; // invalid (< 5)
        var badCfgResult = Assert.IsType<BadRequestObjectResult>(controller.UpdateConfig(invalidCfg));
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(badCfgResult.Value)))
        {
            Assert.True(doc.RootElement.TryGetProperty("error", out var errProp));
            Assert.False(string.IsNullOrWhiteSpace(errProp.GetString()));
            Assert.True(doc.RootElement.TryGetProperty("errors", out var errsProp));
            Assert.True(errsProp.GetArrayLength() >= 1);
        }

        var validUpdate = new NetwerkConfig();
        validUpdate.InfluxDb.Enabled = false;
        validUpdate.InfluxDb.Token = string.Empty;
        var updateOk = Assert.IsType<OkObjectResult>(controller.UpdateConfig(validUpdate));
        var updatedDto = Assert.IsType<NetwerkConfig>(updateOk.Value);
        Assert.Equal(string.Empty, updatedDto.InfluxDb.Token);
        Assert.Equal("super-secret-influx-token", cfg.InfluxDb.Token);

        // 4. POST devices and DELETE devices/{id} broadcast SSE "device" events
        var (subId, reader) = sse.Subscribe();
        try
        {
            var upsertAction = controller.CreateOrUpdateDevice(new ManagedDevice { Id = "dev-sse", Name = "SSE-Switch", Host = "10.0.0.99" });
            Assert.IsType<OkObjectResult>(upsertAction.Result);
            Assert.True(reader.TryRead(out var upsertMsg));
            Assert.Contains("event: device", upsertMsg);
            Assert.Contains("dev-sse", upsertMsg);

            var deleteAction = controller.DeleteDevice("dev-sse");
            Assert.IsType<OkObjectResult>(deleteAction);
            Assert.True(reader.TryRead(out var deleteMsg));
            Assert.Contains("event: device", deleteMsg);
            Assert.Contains("dev-sse", deleteMsg);
        }
        finally
        {
            sse.Unsubscribe(subId);
        }

        // 5. POST topology/links validates non-empty source/target device IDs
        var badLink1 = controller.AddTopologyLink(new ManualTopologyLink { SourceDeviceId = "", TargetDeviceId = "d2" });
        Assert.IsType<BadRequestObjectResult>(badLink1.Result);
        var badLink2 = controller.AddTopologyLink(new ManualTopologyLink { SourceDeviceId = "d1", TargetDeviceId = "   " });
        Assert.IsType<BadRequestObjectResult>(badLink2.Result);
    }

    [Fact]
    public async Task DashboardDataService_PausesAutomaticLoginPollingAfterAuthFailure()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;
        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-authblock.db"), new PassThroughSecretProtector());
        var cred = inv.UpsertCredentialProfile(new CredentialProfile
        {
            Id = "cred-ssh-1",
            Name = "SSH Cred",
            Protocol = "ssh",
            SshUsername = "admin"
            // Intentionally no password or key
        });
        var sshHost = inv.UpsertDevice(new ManagedDevice
        {
            Id = "ssh-host-1",
            Name = "linux-srv",
            Host = "192.0.2.50",
            DriverType = "ssh",
            VendorProfile = "generic-posix",
            CredentialProfileId = cred.Id
        });
        var compositeSwitch = inv.UpsertDevice(new ManagedDevice
        {
            Id = "sw-combo-1",
            Name = "CRS326",
            Host = "192.0.2.51",
            DriverType = "snmp+ssh",
            VendorProfile = "mikrotik-routeros",
            CredentialProfileId = cred.Id
        });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-authblock.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-authblock.db")),
            new TestStore(Path.Combine(_tempDir, "tests-authblock.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-authblock.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-authblock.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var now = DateTimeOffset.UtcNow;
        Assert.True(svc.ShouldPollDevice(sshHost, now));

        // First poll skips SSH (no credentials) and trips the auth-block circuit breaker
        var state = await svc.PollDeviceAsync(sshHost.Id, CancellationToken.None);
        Assert.NotNull(state);
        Assert.True(svc.IsAuthBlocked(sshHost.Id));
        Assert.Equal("true", state!.ExtendedProperties["authPaused"]);

        // Subsequent automatic poll cycles MUST skip this device completely (no fail2ban retries)
        Assert.False(svc.ShouldPollDevice(sshHost, now.AddMinutes(5)));

        // snmp+ssh devices still allow SNMP polling even when SSH is auth-blocked
        svc.MarkAuthBlocked(compositeSwitch.Id);
        Assert.True(svc.ShouldPollDevice(compositeSwitch, now.AddMinutes(5)));

        // Updating the credential profile clears the auth block so polling can resume
        svc.ClearAuthBlocksForCredential(cred.Id);
        Assert.False(svc.IsAuthBlocked(sshHost.Id));
        Assert.False(svc.IsAuthBlocked(compositeSwitch.Id));
        Assert.True(svc.ShouldPollDevice(sshHost, now.AddMinutes(6)));
    }

    [Fact]
    public void DashboardDataService_MergesReciprocalABAndBANeighborEdgesEvenWithMismatchedRemoteInterfaceNames()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-dedupe-ab.db"), new PassThroughSecretProtector());
        var router = inv.UpsertDevice(new ManagedDevice { Id = "r20", Name = "Router-P1-20", Host = "10.192.10.20" });
        var floor = inv.UpsertDevice(new ManagedDevice { Id = "sw25", Name = "Floor-P2-25", Host = "10.192.10.25" });

        // Router reports Floor with a non-matching remote interface ("g24" / "unknown"),
        // while Floor reports Router with a bridge-prefixed remote interface ("bridge/sfp-sfpplus1").
        inv.SaveDeviceSnapshot(
            router.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up", TaggedVlans = [10, 20, 30] }],
            [
                new PortVlanMembership { DeviceId = router.Id, DeviceName = router.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = router.Id, DeviceName = router.Name, VlanId = 20, VlanName = "LAN", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }
            ],
            [
                new NeighborLink { LocalDeviceId = router.Id, LocalInterface = "sfp-sfpplus1", RemoteSystemName = "Floor-P2-25", RemoteAddress = "10.192.10.25", RemoteInterface = "g24", Protocol = "lldp" }
            ]);

        inv.SaveDeviceSnapshot(
            floor.Id,
            [new DeviceInterface { IfIndex = 24, Name = "ether24", OperStatus = "up", AdminStatus = "up", TaggedVlans = [10, 40] }],
            [
                new PortVlanMembership { DeviceId = floor.Id, DeviceName = floor.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "ether24", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = floor.Id, DeviceName = floor.Name, VlanId = 40, VlanName = "GUEST", InterfaceName = "ether24", IsTagged = true, Mode = "trunk" }
            ],
            [
                new NeighborLink { LocalDeviceId = floor.Id, LocalInterface = "ether24", RemoteSystemName = "Router-P1-20", RemoteAddress = "10.192.10.20", RemoteInterface = "bridge/sfp-sfpplus1", Protocol = "mndp" }
            ]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-dedupe-ab.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-dedupe-ab.db")),
            new TestStore(Path.Combine(_tempDir, "tests-dedupe-ab.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-dedupe-ab.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-dedupe-ab.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var topo = svc.GetTopologyGraph();
        var edge = Assert.Single(topo.Edges);
        Assert.Equal("lldp", edge.Protocol);
        Assert.Contains(10, edge.Vlans);
        Assert.Contains(20, edge.Vlans);
        Assert.Contains(40, edge.Vlans);

        // Both ends should resolve to the real authoritative interfaces (not "g24" or "bridge/sfp-sfpplus1")
        var endpoints = new[] { $"{edge.Source}:{edge.SourceInterface}", $"{edge.Target}:{edge.TargetInterface}" };
        Assert.Contains("r20:sfp-sfpplus1", endpoints);
        Assert.Contains("sw25:ether24", endpoints);
    }

    [Fact]
    public void DashboardDataService_DoesNotLeakSwitchTrunkVlansOrDuplicateFdbLinksToProxmoxVms()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-pve-fdb.db"), new PassThroughSecretProtector());
        var sw = inv.UpsertDevice(new ManagedDevice { Id = "sw15", Name = "Floor-P1-15", Host = "10.192.10.15", DriverType = "snmp+ssh", VendorProfile = "mikrotik-routeros" });
        var pve = inv.UpsertDevice(new ManagedDevice { Id = "pve10", Name = "pve-10", Host = "10.192.10.10", DriverType = "proxmox-api", VendorProfile = "proxmox" });
        var vm = inv.UpsertDevice(new ManagedDevice { Id = "vm-nvr", Name = "nvr.lalatec", Host = "10.192.30.60", DriverType = "ping", VendorProfile = "generic-posix" });
        var standaloneHost = inv.UpsertDevice(new ManagedDevice { Id = "host-tool", Name = "standalone-host", Host = "10.192.30.70", DriverType = "ping", VendorProfile = "generic-posix" });

        // Switch trunk port carries VLAN 2 (WAN) + VLAN 10 + VLAN 30, and sees both MACs in FDB on VLAN 30
        inv.SaveDeviceSnapshot(
            sw.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up", TaggedVlans = [2, 10, 30] }],
            [
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 2, VlanName = "WAN", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 30, VlanName = "SERVERS", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }
            ],
            [],
            macTable:
            [
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:60", InterfaceName = "sfp-sfpplus1", VlanId = 30, IsLocal = false },
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:70", InterfaceName = "sfp-sfpplus1", VlanId = 30, IsLocal = false }
            ],
            arpTable:
            [
                new ArpEntry { IpAddress = "10.192.30.60", MacAddress = "AA:BB:CC:00:00:60", InterfaceName = "vlan30" },
                new ArpEntry { IpAddress = "10.192.30.70", MacAddress = "AA:BB:CC:00:00:70", InterfaceName = "vlan30" }
            ]);

        // Proxmox host wires vm-nvr via proxmox-bridge on VLAN 30 (NOT VLAN 2)
        inv.SaveDeviceSnapshot(
            pve.Id,
            [new DeviceInterface { IfIndex = 1, Name = "vmbr0", OperStatus = "up", AdminStatus = "up" }],
            [],
            [
                new NeighborLink { LocalDeviceId = pve.Id, LocalInterface = "vmbr0", RemoteDeviceId = vm.Id, RemoteSystemName = vm.Name, RemoteInterface = "net0", RemoteMac = "AA:BB:CC:00:00:60", Protocol = "proxmox-bridge", VlanId = 30 }
            ]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-pve-fdb.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-pve-fdb.db")),
            new TestStore(Path.Combine(_tempDir, "tests-pve-fdb.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-pve-fdb.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-pve-fdb.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var vmState = svc.GetDeviceState(vm.Id)!;
        vmState.ExtendedProperties["isVirtualMachine"] = "true";
        vmState.ExtendedProperties["proxmoxHostId"] = pve.Id;

        var topo = svc.GetTopologyGraph();

        // 1. Proxmox VM must ONLY be linked to its Proxmox host (VLAN 30), never directly to Floor-P1-15 via FDB
        var vmEdges = topo.Edges.Where(e => e.Source == vm.Id || e.Target == vm.Id).ToList();
        var vmEdge = Assert.Single(vmEdges);
        Assert.Equal(pve.Id, vmEdge.Source);
        Assert.Equal([30], vmEdge.Vlans);
        Assert.DoesNotContain(2, vmEdge.Vlans);

        // 2. Standalone host learned on switch trunk port via FDB must ONLY get its FDB VLAN (30), never WAN VLAN 2
        var hostEdge = Assert.Single(topo.Edges, e => e.Source == standaloneHost.Id || e.Target == standaloneHost.Id);
        Assert.Equal([30], hostEdge.Vlans);
        Assert.DoesNotContain(2, hostEdge.Vlans);
    }

    [Fact]
    public void DashboardDataService_IgnoresVlanSviMndpNeighborMeshAndTracesDirectPhysicalVlanPath()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-svi-mndp.db"), new PassThroughSecretProtector());
        var swB2 = inv.UpsertDevice(new ManagedDevice { Id = "sw-b2", Name = "Floor-B2-22", Host = "10.192.10.22", VendorProfile = "mikrotik-routeros" });
        var swP1 = inv.UpsertDevice(new ManagedDevice { Id = "sw-p1", Name = "Floor-P1-15", Host = "10.192.10.15", VendorProfile = "mikrotik-routeros" });
        var ap32 = inv.UpsertDevice(new ManagedDevice { Id = "ap-32", Name = "AP-32", Host = "10.192.10.32", VendorProfile = "mikrotik-routeros" });

        // Floor-B2-22 has a direct physical SFP+ link to Floor-P1-15 carrying VLAN 40,
        // PLUS a bogus MNDP sighting of AP-32 over VLAN10-MANAGEMENT.
        inv.SaveDeviceSnapshot(
            swB2.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 10000, MediaType = "fiber", TaggedVlans = [10, 40] },
                new DeviceInterface { IfIndex = 2, Name = "VLAN10-MANAGEMENT", OperStatus = "up", AdminStatus = "up", MediaType = "virtual" }
            ],
            [
                new PortVlanMembership { DeviceId = swB2.Id, DeviceName = swB2.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = swB2.Id, DeviceName = swB2.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }
            ],
            [
                new NeighborLink { LocalDeviceId = swB2.Id, LocalInterface = "sfp-sfpplus1", RemoteSystemName = "Floor-P1-15", RemoteInterface = "sfp-sfpplus2", Protocol = "lldp" },
                new NeighborLink { LocalDeviceId = swB2.Id, LocalInterface = "VLAN10-MANAGEMENT", RemoteSystemName = "AP-32", RemoteInterface = "VLAN10-MANAGEMENT", Protocol = "mndp" }
            ]);

        inv.SaveDeviceSnapshot(
            swP1.Id,
            [
                new DeviceInterface { IfIndex = 2, Name = "sfp-sfpplus2", OperStatus = "up", AdminStatus = "up", SpeedMbps = 10000, MediaType = "fiber", TaggedVlans = [10, 40] },
                new DeviceInterface { IfIndex = 14, Name = "ether14-AP1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 1000, MediaType = "copper", TaggedVlans = [10, 200] }
            ],
            [
                new PortVlanMembership { DeviceId = swP1.Id, DeviceName = swP1.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus2", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = swP1.Id, DeviceName = swP1.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus2", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = swP1.Id, DeviceName = swP1.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "ether14-AP1", IsTagged = true, Mode = "trunk" }
            ],
            [
                new NeighborLink { LocalDeviceId = swP1.Id, LocalInterface = "sfp-sfpplus2", RemoteSystemName = "Floor-B2-22", RemoteInterface = "sfp-sfpplus1", Protocol = "lldp" },
                new NeighborLink { LocalDeviceId = swP1.Id, LocalInterface = "ether14-AP1", RemoteSystemName = "AP-32", RemoteInterface = "ether1", Protocol = "lldp" }
            ]);

        inv.SaveDeviceSnapshot(
            ap32.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "ether1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 1000, MediaType = "copper", TaggedVlans = [10, 200] },
                new DeviceInterface { IfIndex = 2, Name = "VLAN10-MANAGEMENT", OperStatus = "up", AdminStatus = "up", MediaType = "virtual" }
            ],
            [
                new PortVlanMembership { DeviceId = ap32.Id, DeviceName = ap32.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "ether1", IsTagged = true, Mode = "trunk" }
            ],
            [
                new NeighborLink { LocalDeviceId = ap32.Id, LocalInterface = "ether1", RemoteSystemName = "Floor-P1-15", RemoteInterface = "ether14-AP1", Protocol = "lldp" },
                new NeighborLink { LocalDeviceId = ap32.Id, LocalInterface = "VLAN10-MANAGEMENT", RemoteSystemName = "Floor-B2-22", RemoteInterface = "VLAN10-MANAGEMENT", Protocol = "mndp" }
            ]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-svi-mndp.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-svi-mndp.db")),
            new TestStore(Path.Combine(_tempDir, "tests-svi-mndp.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-svi-mndp.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-svi-mndp.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var topo = svc.GetTopologyGraph();
        // No bogus VLAN10-MANAGEMENT virtual edge should exist between Floor-B2-22 and AP-32
        Assert.DoesNotContain(topo.Edges, e =>
            e.SourceInterface.Equals("VLAN10-MANAGEMENT", StringComparison.OrdinalIgnoreCase) ||
            e.TargetInterface.Equals("VLAN10-MANAGEMENT", StringComparison.OrdinalIgnoreCase));

        // Tracing Floor-B2-22 -> Floor-P1-15 on VLAN 40 takes the direct 1-hop physical SFP+ trunk
        var trace = svc.TraceTopologyPath("Floor-B2-22", "Floor-P1-15", vlanId: 40);
        var best = Assert.Single(trace.Paths);
        Assert.Equal(["sw-b2", "sw-p1"], best.NodeIds);
        Assert.Contains(40, best.EndToEndVlans);
        Assert.False(best.HasVlanMismatch);
    }

    [Fact]
    public void DashboardDataService_FdbConnectsSwitchesDirectlyOverSfpInsteadOfRoutingThroughAccessPoint()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-ap-fdb.db"), new PassThroughSecretProtector());
        var swB2 = inv.UpsertDevice(new ManagedDevice { Id = "sw-b2", Name = "Floor-B2-22", Host = "10.192.10.22", VendorProfile = "mikrotik-routeros" });
        var swP1 = inv.UpsertDevice(new ManagedDevice { Id = "sw-p1", Name = "Floor-P1-15", Host = "10.192.10.15", VendorProfile = "mikrotik-routeros" });
        var ap31 = inv.UpsertDevice(new ManagedDevice { Id = "ap-31", Name = "AP-31", Host = "10.192.10.31", VendorProfile = "mikrotik-routeros" });

        // Switches have NO LLDP entries (only FDB MAC tables), while AP-31 sees both switches' MACs on its wired ether1 uplink.
        inv.SaveDeviceSnapshot(
            swB2.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 10000, MacAddress = "AA:BB:CC:00:00:22", MediaType = "fiber", TaggedVlans = [10, 40] }],
            [new PortVlanMembership { DeviceId = swB2.Id, DeviceName = swB2.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }],
            [],
            macTable:
            [
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:15", InterfaceName = "sfp-sfpplus1", VlanId = 10, IsLocal = false },
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:31", InterfaceName = "sfp-sfpplus1", VlanId = 10, IsLocal = false }
            ]);

        inv.SaveDeviceSnapshot(
            swP1.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus2", OperStatus = "up", AdminStatus = "up", SpeedMbps = 10000, MacAddress = "AA:BB:CC:00:00:15", MediaType = "fiber", TaggedVlans = [10, 40] },
                new DeviceInterface { IfIndex = 14, Name = "ether14-AP1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 1000, MediaType = "copper", TaggedVlans = [10, 200] }
            ],
            [new PortVlanMembership { DeviceId = swP1.Id, DeviceName = swP1.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus2", IsTagged = true, Mode = "trunk" }],
            [],
            macTable:
            [
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:22", InterfaceName = "sfp-sfpplus2", VlanId = 10, IsLocal = false },
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:31", InterfaceName = "ether14-AP1", VlanId = 10, IsLocal = false }
            ]);

        inv.SaveDeviceSnapshot(
            ap31.Id,
            [
                new DeviceInterface { IfIndex = 1, Name = "ether1", OperStatus = "up", AdminStatus = "up", SpeedMbps = 1000, MacAddress = "AA:BB:CC:00:00:31", MediaType = "copper" },
                new DeviceInterface { IfIndex = 2, Name = "wifi1", OperStatus = "up", AdminStatus = "up", MediaType = "wireless" }
            ],
            [],
            [],
            macTable:
            [
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:22", InterfaceName = "ether1", VlanId = 10, IsLocal = false },
                new MacTableEntry { MacAddress = "AA:BB:CC:00:00:15", InterfaceName = "ether1", VlanId = 10, IsLocal = false }
            ]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-ap-fdb.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-ap-fdb.db")),
            new TestStore(Path.Combine(_tempDir, "tests-ap-fdb.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-ap-fdb.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-ap-fdb.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var topo = svc.GetTopologyGraph();

        // Floor-B2-22 and Floor-P1-15 MUST be directly linked via their real SFP+ fiber ports (NOT via AP-31!)
        var directEdge = Assert.Single(topo.Edges, e =>
            (e.Source == swB2.Id && e.Target == swP1.Id) ||
            (e.Source == swP1.Id && e.Target == swB2.Id));
        Assert.Equal("fiber", directEdge.CableType);
        Assert.Contains(40, directEdge.Vlans);
        var directEps = new[] { $"{directEdge.Source}:{directEdge.SourceInterface}", $"{directEdge.Target}:{directEdge.TargetInterface}" };
        Assert.Contains("sw-b2:sfp-sfpplus1", directEps);
        Assert.Contains("sw-p1:sfp-sfpplus2", directEps);

        // AP-31 must NOT have an FDB edge claiming Floor-B2-22
        Assert.DoesNotContain(topo.Edges, e =>
            (e.Source == ap31.Id && e.Target == swB2.Id) ||
            (e.Source == swB2.Id && e.Target == ap31.Id));
    }

    [Fact]
    public void DashboardDataService_NeverUsesRegularVmOrHostAsIntermediateTransitHop()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-vm-transit.db"), new PassThroughSecretProtector());
        var swB2 = inv.UpsertDevice(new ManagedDevice { Id = "sw-b2", Name = "Floor-B2-22", Host = "10.192.10.22", VendorProfile = "mikrotik-routeros" });
        var swP1 = inv.UpsertDevice(new ManagedDevice { Id = "sw-p1", Name = "Floor-P1-15", Host = "10.192.10.15", VendorProfile = "mikrotik-routeros" });
        var vmTool2 = inv.UpsertDevice(new ManagedDevice { Id = "vm-tool2", Name = "tool2.lalatec", Host = "10.192.30.53", DriverType = "ping", VendorProfile = "generic-posix" });

        // Even if manual/dual-homed links connect a regular VM to both switches, path tracing MUST NOT transit through the VM.
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = swB2.Id, SourceInterface = "sfp-sfpplus1", TargetDeviceId = vmTool2.Id, TargetInterface = "net0" });
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = vmTool2.Id, SourceInterface = "net1", TargetDeviceId = swP1.Id, TargetInterface = "sfp-sfpplus1" });
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = swB2.Id, SourceInterface = "sfp-sfpplus2", TargetDeviceId = swP1.Id, TargetInterface = "sfp-sfpplus2" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-vm-transit.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-vm-transit.db")),
            new TestStore(Path.Combine(_tempDir, "tests-vm-transit.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-vm-transit.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-vm-transit.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var trace = svc.TraceTopologyPath("Floor-B2-22", "Floor-P1-15", maxPaths: 3);
        var onlyPath = Assert.Single(trace.Paths);
        Assert.Equal(["sw-b2", "sw-p1"], onlyPath.NodeIds);
        Assert.DoesNotContain(trace.Paths, p => p.NodeIds.Contains(vmTool2.Id));
    }

    [Fact]
    public void DashboardDataService_NeverHairpinsThroughCapsmanVmSinglePort()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-capsman.db"), new PassThroughSecretProtector());
        var r20 = inv.UpsertDevice(new ManagedDevice { Id = "r20", Name = "Router-P1-20", Host = "10.192.10.20", VendorProfile = "mikrotik-routeros" });
        var sw15 = inv.UpsertDevice(new ManagedDevice { Id = "sw15", Name = "Floor-P1-15", Host = "10.192.10.15", VendorProfile = "mikrotik-routeros" });
        var capsman = inv.UpsertDevice(new ManagedDevice { Id = "vm-capsman", Name = "Capsman", Host = "10.192.10.35", VendorProfile = "mikrotik-routeros" });

        // Even if two links hit Capsman's single ether1 port, path tracing must never hairpin ether1 -> ether1
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = r20.Id, SourceInterface = "sfp-sfpplus22", TargetDeviceId = capsman.Id, TargetInterface = "ether1" });
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = capsman.Id, SourceInterface = "ether1", TargetDeviceId = sw15.Id, TargetInterface = "sfp-sfpplus1" });
        inv.AddManualTopologyLink(new ManualTopologyLink { SourceDeviceId = r20.Id, SourceInterface = "sfp-sfpplus1", TargetDeviceId = sw15.Id, TargetInterface = "sfp-sfpplus2" });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-capsman.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-capsman.db")),
            new TestStore(Path.Combine(_tempDir, "tests-capsman.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-capsman.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-capsman.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        svc.GetDeviceState(capsman.Id)!.ExtendedProperties["isVirtualMachine"] = "true";

        var trace = svc.TraceTopologyPath("Router-P1-20", "Floor-P1-15", maxPaths: 3);
        var onlyPath = Assert.Single(trace.Paths);
        Assert.Equal(["r20", "sw15"], onlyPath.NodeIds);
        Assert.DoesNotContain(trace.Paths, p => p.NodeIds.Contains(capsman.Id));
    }

    [Fact]
    public void DashboardDataService_AsymmetricTrunkPruningIsNotFlaggedAsVlanMismatch()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-pruned-trunk.db"), new PassThroughSecretProtector());
        var swB2 = inv.UpsertDevice(new ManagedDevice { Id = "sw-b2", Name = "Floor-B2-22", Host = "10.192.10.22", VendorProfile = "mikrotik-routeros" });
        var r20 = inv.UpsertDevice(new ManagedDevice { Id = "r20", Name = "Router-P1-20", Host = "10.192.10.20", VendorProfile = "mikrotik-routeros" });

        // Floor-B2-22 only needs VLANs 10 & 40; Router-P1-20 carries a superset {2, 10, 20, 30, 40}.
        inv.SaveDeviceSnapshot(
            swB2.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1", OperStatus = "up", AdminStatus = "up", TaggedVlans = [10, 40] }],
            [
                new PortVlanMembership { DeviceId = swB2.Id, DeviceName = swB2.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = swB2.Id, DeviceName = swB2.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus1", IsTagged = true, Mode = "trunk" }
            ],
            [new NeighborLink { LocalDeviceId = swB2.Id, LocalInterface = "sfp-sfpplus1", RemoteSystemName = "Router-P1-20", RemoteInterface = "sfp-sfpplus19", Protocol = "lldp" }]);

        inv.SaveDeviceSnapshot(
            r20.Id,
            [new DeviceInterface { IfIndex = 19, Name = "sfp-sfpplus19", OperStatus = "up", AdminStatus = "up", TaggedVlans = [2, 10, 20, 30, 40] }],
            [
                new PortVlanMembership { DeviceId = r20.Id, DeviceName = r20.Name, VlanId = 2, VlanName = "WAN", InterfaceName = "sfp-sfpplus19", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = r20.Id, DeviceName = r20.Name, VlanId = 10, VlanName = "MGMT", InterfaceName = "sfp-sfpplus19", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = r20.Id, DeviceName = r20.Name, VlanId = 20, VlanName = "LAN", InterfaceName = "sfp-sfpplus19", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = r20.Id, DeviceName = r20.Name, VlanId = 30, VlanName = "SRV", InterfaceName = "sfp-sfpplus19", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = r20.Id, DeviceName = r20.Name, VlanId = 40, VlanName = "ACCESS", InterfaceName = "sfp-sfpplus19", IsTagged = true, Mode = "trunk" }
            ],
            [new NeighborLink { LocalDeviceId = r20.Id, LocalInterface = "sfp-sfpplus19", RemoteSystemName = "Floor-B2-22", RemoteInterface = "sfp-sfpplus1", Protocol = "lldp" }]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-pruned-trunk.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-pruned-trunk.db")),
            new TestStore(Path.Combine(_tempDir, "tests-pruned-trunk.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-pruned-trunk.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-pruned-trunk.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var topo = svc.GetTopologyGraph();
        var edge = Assert.Single(topo.Edges);
        Assert.False(edge.VlanMismatch);

        // Tracing VLAN 40 succeeds with no mismatch
        var trace40 = svc.TraceTopologyPath("Floor-B2-22", "Router-P1-20", vlanId: 40);
        var path40 = Assert.Single(trace40.Paths);
        Assert.False(path40.HasVlanMismatch);
        Assert.Contains(40, path40.EndToEndVlans);

        // Tracing VLAN 30 (which IS missing on Floor-B2-22) DOES report a mismatch on that hop
        var trace30 = svc.TraceTopologyPath("Floor-B2-22", "Router-P1-20", vlanId: 30);
        var path30 = Assert.Single(trace30.Paths);
        Assert.True(path30.HasVlanMismatch);
    }

    [Fact]
    public void ProxmoxMultiVlanVm_DeduplicatesDuplicateHostsAndDoesNotInheritSwitchTrunkVlans()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-pve-multivlan.db"), new PassThroughSecretProtector());
        var pve = inv.UpsertDevice(new ManagedDevice
        {
            Id = "pve-main",
            Name = "proxmox-10.192.10.10",
            Host = "10.192.10.10",
            Site = "proxmox-10.192.10.10",
            DriverType = "proxmox-api",
            VendorProfile = "proxmox",
            Tags = ["proxmox"]
        });

        var sw = inv.UpsertDevice(new ManagedDevice
        {
            Id = "sw-floor",
            Name = "Floor-P1-15",
            Host = "10.192.10.15",
            Site = "auto-discovered",
            DriverType = "snmp+ssh",
            VendorProfile = "mikrotik-routeros",
            Tags = ["switch", "mikrotik"]
        });

        // Simulate 6 duplicate auto-crawled ping devices created across 6 VLANs for the same VM "tool2"
        var dupIps = new[]
        {
            ("dup-v10", "tool2", "10.192.10.233"),
            ("dup-v20", "tool2", "10.192.20.239"),
            ("dup-v30", "tool2.lalatec", "10.192.30.53"),
            ("dup-v40", "tool2", "10.192.40.233"),
            ("dup-v50", "tool2", "10.192.50.222"),
            ("dup-v60", "tool2", "10.192.60.225")
        };
        foreach (var (id, name, ip) in dupIps)
        {
            inv.UpsertDevice(new ManagedDevice
            {
                Id = id,
                Name = name,
                Host = ip,
                Site = "proxmox-10.192.10.10",
                DriverType = "ping",
                VendorProfile = "generic-posix",
                Tags = ["auto-crawled"]
            });
        }

        inv.SaveDeviceSnapshot(
            pve.Id,
            [new DeviceInterface { IfIndex = 1, Name = "vmbr0", OperStatus = "up", AdminStatus = "up" }],
            [],
            []);

        inv.SaveDeviceSnapshot(
            sw.Id,
            [new DeviceInterface { IfIndex = 1, Name = "sfp-sfpplus1-Router-P1-20", OperStatus = "up", AdminStatus = "up", TaggedVlans = [10, 20, 30, 40, 50, 60, 1132] }],
            [
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 10, VlanName = "V10", InterfaceName = "sfp-sfpplus1-Router-P1-20", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 30, VlanName = "V30", InterfaceName = "sfp-sfpplus1-Router-P1-20", IsTagged = true, Mode = "trunk" },
                new PortVlanMembership { DeviceId = sw.Id, DeviceName = sw.Name, VlanId = 1132, VlanName = "V1132", InterfaceName = "sfp-sfpplus1-Router-P1-20", IsTagged = true, Mode = "trunk" }
            ],
            [],
            macTable:
            [
                new MacTableEntry { MacAddress = "BC:24:11:B7:7E:1E", InterfaceName = "sfp-sfpplus1-Router-P1-20", VlanId = 30 }
            ],
            arpTable:
            [
                new ArpEntry { IpAddress = "10.192.10.233", MacAddress = "BC:24:11:52:DA:BE", InterfaceName = "vlan10" },
                new ArpEntry { IpAddress = "10.192.20.239", MacAddress = "BC:24:11:39:95:20", InterfaceName = "vlan20" },
                new ArpEntry { IpAddress = "10.192.30.53", MacAddress = "BC:24:11:B7:7E:1E", InterfaceName = "vlan30" },
                new ArpEntry { IpAddress = "10.192.40.233", MacAddress = "BC:24:11:EF:63:55", InterfaceName = "vlan40" },
                new ArpEntry { IpAddress = "10.192.50.222", MacAddress = "BC:24:11:F1:58:66", InterfaceName = "vlan50" },
                new ArpEntry { IpAddress = "10.192.60.225", MacAddress = "BC:24:11:30:DF:C4", InterfaceName = "vlan60" }
            ]);

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-pve-multivlan.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-pve-multivlan.db")),
            new TestStore(Path.Combine(_tempDir, "tests-pve-multivlan.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-pve-multivlan.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-pve-multivlan.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        var guest = new ProxmoxGuestInfo { Vmid = 109, Name = "tool2", Type = "qemu", Node = "lalapx1", Status = "running" };
        ProxmoxApiDriver.ParseGuestConfig("""
        {
          "data": {
            "net0": "virtio=BC:24:11:52:DA:BE,bridge=vmbr0,firewall=1,tag=10",
            "net1": "virtio=BC:24:11:B7:7E:1E,bridge=vmbr0,firewall=1,tag=30",
            "net2": "virtio=BC:24:11:F1:58:66,bridge=vmbr0,firewall=1,tag=50",
            "net3": "virtio=BC:24:11:4B:8D:B3,bridge=vmbr0,firewall=1,link_down=1,tag=200",
            "net4": "virtio=BC:24:11:39:95:20,bridge=vmbr0,firewall=1,tag=20",
            "net5": "virtio=BC:24:11:EF:63:55,bridge=vmbr0,firewall=1,tag=40",
            "net8": "virtio=BC:24:11:30:DF:C4,bridge=vmbr0,firewall=1,tag=60"
          }
        }
        """, guest);

        svc.GetDeviceState(pve.Id)!.ProxmoxGuests = [guest];
        svc.PostProcessPollCycle();

        // All 6 duplicate tool2 devices must be merged into a single VM device in inventory
        var tool2Devices = inv.GetDevices()
            .Where(d => d.Name.StartsWith("tool2", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var singleVm = Assert.Single(tool2Devices);

        var vmState = svc.GetDeviceState(singleVm.Id)!;
        // All 6 VLAN IPs must be owned by the single surviving VM device
        foreach (var (_, _, ip) in dupIps)
        {
            Assert.Contains(vmState.IpAddresses, x => x.IpAddress == ip);
        }

        // link_down=1 NIC (net3) must be marked down while active NICs are up
        var net3 = vmState.Interfaces.Single(i => i.Name == "net3");
        Assert.Equal("down", net3.AdminStatus);
        Assert.Equal("down", net3.OperStatus);
        Assert.Equal(6, vmState.InterfacesUp);
        Assert.Equal(7, vmState.InterfaceCount);

        // In Topology, tool2 must be wired via proxmox-bridge (not FDB uplink to Floor-P1-15) and must NOT inherit VLAN 1132
        var topo = svc.GetTopologyGraph();
        Assert.DoesNotContain(topo.Edges, e =>
            (e.Source == sw.Id && e.Target == singleVm.Id) ||
            (e.Source == singleVm.Id && e.Target == sw.Id));
        var vmEdges = topo.Edges.Where(e => e.Source == singleVm.Id || e.Target == singleVm.Id).ToList();
        Assert.NotEmpty(vmEdges);
        Assert.All(vmEdges, e => Assert.DoesNotContain(1132, e.Vlans));
    }

    [Fact]
    public void DeduplicateSecondaryIpDevices_DoesNotMutuallyDeleteSymmetricDuplicates()
    {
        var cfg = new NetwerkConfig();
        cfg.InfluxDb.Enabled = false;

        var inv = new InventoryStore(Path.Combine(_tempDir, "inv-sym-dup.db"), new PassThroughSecretProtector());
        var d1 = inv.UpsertDevice(new ManagedDevice { Id = "vm-a", Name = "app1", Host = "10.10.10.5", DriverType = "ping", VendorProfile = "generic-posix", Tags = ["auto-crawled"] });
        var d2 = inv.UpsertDevice(new ManagedDevice { Id = "vm-b", Name = "app1", Host = "10.10.20.5", DriverType = "ping", VendorProfile = "generic-posix", Tags = ["auto-crawled"] });

        var svc = new DashboardDataService(
            cfg,
            inv,
            new AlarmStore(Path.Combine(_tempDir, "alarms-sym-dup.db")),
            new ConfigBackupStore(Path.Combine(_tempDir, "backups-sym-dup.db")),
            new TestStore(Path.Combine(_tempDir, "tests-sym-dup.db")),
            new AuditLogStore(Path.Combine(_tempDir, "audit-sym-dup.db")),
            new DashboardStore(Path.Combine(_tempDir, "dashboards-sym-dup.json")),
            new TelemetryStore(cfg.InfluxDb),
            new DeviceDriverFactory(),
            new HostDiagnosticRunner(),
            new NetworkScanService(),
            new SseHub());

        // Both symmetric duplicates list each other's IP
        List<InterfaceIpAddress> sharedIps =
        [
            new InterfaceIpAddress { IpAddress = "10.10.10.5", PrefixLength = 24, NetworkCidr = "10.10.10.0/24", InterfaceName = "net0" },
            new InterfaceIpAddress { IpAddress = "10.10.20.5", PrefixLength = 24, NetworkCidr = "10.10.20.0/24", InterfaceName = "net1" }
        ];
        svc.GetDeviceState(d1.Id)!.IpAddresses = [.. sharedIps];
        svc.GetDeviceState(d2.Id)!.IpAddresses = [.. sharedIps];

        var merged = svc.DeduplicateSecondaryIpDevices();
        Assert.Equal(1, merged);
        Assert.Single(inv.GetDevices());
    }
}
