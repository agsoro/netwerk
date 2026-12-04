using Netwerk.Core;
using Netwerk.Drivers;
using Xunit;

namespace Netwerk.Drivers.Tests;

public sealed class DriverTests
{
    [Fact]
    public void MikroTikCliProfile_ParsesSystemResourceAndVlansAndPing()
    {
        var profile = new MikroTikRouterOsCliProfile();
        var poll = new DevicePollResult { DeviceId = "d1" };

        profile.ParseIdentity("  name: CRS326-Core\n", poll);
        Assert.Equal("CRS326-Core", poll.ReportedName);

        profile.ParseSystemInfo("""
              uptime: 1w2d3h4m5s
              version: 7.16.2 (stable)
              free-memory: 128.0MiB
              total-memory: 256.0MiB
              cpu-load: 14%
              board-name: CRS326-24G-2S+
              temperature: 42C
            """, poll);

        Assert.Equal("7.16.2 (stable)", poll.FirmwareVersion);
        Assert.Equal("CRS326-24G-2S+", poll.Model);
        Assert.Equal(14, poll.CpuLoadPercent);
        Assert.Equal(50.0, poll.MemoryUsagePercent);
        Assert.Equal(42, poll.TemperatureCelsius);
        Assert.Equal(new TimeSpan(9, 3, 4, 5), poll.Uptime);

        var vlans = profile.ParseVlans(
            "d1",
            "CRS326",
            """
            0 bridge=bridge1 vlan-ids=10 tagged=sfp-sfpplus1,ether1 untagged=ether2 comment=MGMT
            1 bridge=bridge1 vlan-ids=20-21 tagged=sfp-sfpplus1 untagged=ether3 comment=LAN
            """,
            """
            0 bridge=bridge1 interface=ether2 pvid=10
            1 bridge=bridge1 interface=ether3 pvid=20
            """);

        Assert.Contains(vlans, v => v.VlanId == 10 && v.InterfaceName == "ether2" && !v.IsTagged && v.IsPvid);
        Assert.Contains(vlans, v => v.VlanId == 10 && v.InterfaceName == "sfp-sfpplus1" && v.IsTagged);
        Assert.Contains(vlans, v => v.VlanId == 21 && v.InterfaceName == "ether3" && !v.IsTagged);

        var ping = profile.ParsePingOutput("""
            SEQ HOST SIZE TTL TIME STATUS
              0 1.1.1.1 56 58 4ms210us
              1 1.1.1.1 56 58 4ms490us
                sent=2 received=2 packet-loss=0% min-rtt=4ms210us avg-rtt=4.35ms max-rtt=4ms490us
            """);

        Assert.True(ping.Success);
        Assert.Equal(0, ping.PacketLossPercent);
        Assert.Equal(4.35, ping.AvgLatencyMs);
    }

    [Fact]
    public void NetworkScanService_ExpandsCidrCorrectly()
    {
        var hosts = NetworkScanService.ExpandIpv4Cidr("192.168.88.0/30");
        Assert.Equal(["192.168.88.1", "192.168.88.2"], hosts);

        var single = NetworkScanService.ExpandIpv4Cidr("10.0.0.5/32");
        Assert.Equal(["10.0.0.5"], single);

        var p2p = NetworkScanService.ExpandIpv4Cidr("10.0.0.0/31");
        Assert.Equal(["10.0.0.0", "10.0.0.1"], p2p);
    }

    [Fact]
    public void CliProfiles_SanitizeTargetsAndClassifyVlanModesAndParsePosixPing()
    {
        var posix = new GenericPosixCliProfile();
        var cmd = posix.BuildPingCommand("1.1.1.1; rm -rf /", 3);
        Assert.Equal("ping -c 3 1.1.1.1rm-rf", cmd);
        Assert.DoesNotContain(";", cmd);
        Assert.Throws<ArgumentException>(() => posix.BuildPingCommand(";; &&", 3));

        var posixPing = posix.ParsePingOutput("""
            PING 1.1.1.1 (1.1.1.1) 56(84) bytes of data.
            64 bytes from 1.1.1.1: icmp_seq=1 ttl=58 time=12.4 ms
            --- 1.1.1.1 ping statistics ---
            3 packets transmitted, 3 received, 0% packet loss, time 2002ms
            rtt min/avg/max/mdev = 11.100/12.350/13.900/0.912 ms
            """);
        Assert.True(posixPing.Success);
        Assert.Equal(12.35, posixPing.AvgLatencyMs);
        Assert.Equal(0, posixPing.PacketLossPercent);

        var mt = new MikroTikRouterOsCliProfile();
        var vlans = mt.ParseVlans(
            "d1",
            "CRS326",
            """
            0 bridge=bridge1 vlan-ids=10 tagged=sfp1,ether5 untagged=ether2
            1 bridge=bridge1 vlan-ids=20 tagged=sfp1 untagged=ether5
            """,
            """
            0 bridge=bridge1 interface=sfp1 pvid=1
            1 bridge=bridge1 interface=ether2 pvid=10
            2 bridge=bridge1 interface=ether5 pvid=20
            """);

        Assert.Equal("trunk", vlans.First(v => v.InterfaceName == "sfp1" && v.VlanId == 10).Mode);
        Assert.Equal("access", vlans.First(v => v.InterfaceName == "ether2" && v.VlanId == 10).Mode);
        Assert.Equal("hybrid", vlans.First(v => v.InterfaceName == "ether5" && v.VlanId == 10).Mode);
    }

    [Fact]
    public void MikroTikCliProfile_ParsesNeighborsMacTableArpAndSnmpPortBitmask()
    {
        var mt = new MikroTikRouterOsCliProfile();

        var neighbors = mt.ParseNeighbors("d1", """
            0 interface=bridge1,sfp-sfpplus1 address=192.168.88.2 mac-address=AA:BB:CC:11:22:33 identity="CRS326 Core" interface-name=sfp-sfpplus1 discovered-by=cdp,lldp,mndp
            """);
        var n = Assert.Single(neighbors);
        Assert.Equal("sfp-sfpplus1", n.LocalInterface);
        Assert.Equal("CRS326 Core", n.RemoteSystemName);
        Assert.Equal("192.168.88.2", n.RemoteAddress);
        Assert.Equal("AA:BB:CC:11:22:33", n.RemoteMac);
        Assert.Equal("lldp", n.Protocol);

        var macs = mt.ParseMacTable("""
            0 D L mac-address=AA:BB:CC:00:00:01 on-interface=bridge1 bridge=bridge1 local=yes
            1 D   mac-address=DE:AD:BE:EF:00:42 on-interface=ether4 bridge=bridge1 vid=20 local=no
            """);
        Assert.Equal(2, macs.Count);
        Assert.True(macs[0].IsLocal);
        Assert.False(macs[1].IsLocal);
        Assert.Equal("ether4", macs[1].InterfaceName);
        Assert.Equal(20, macs[1].VlanId);

        var arps = mt.ParseArpTable("""
            0 DC address=192.168.20.42 mac-address=de:ad:be:ef:00:42 interface=vlan20
            """);
        var arp = Assert.Single(arps);
        Assert.Equal("192.168.20.42", arp.IpAddress);
        Assert.Equal("DE:AD:BE:EF:00:42", arp.MacAddress);

        // RFC 4363 PortList bitmask: 0xA0 = 1010_0000 -> ports 1 and 3; second byte 0x01 -> port 16
        var ports = SnmpDriver.DecodePortListBitmask([0xA0, 0x01]);
        Assert.Contains(1, ports);
        Assert.Contains(3, ports);
        Assert.Contains(16, ports);
        Assert.Equal(3, ports.Count);

        var ips = mt.ParseIpAddresses("""
            0 address=192.168.10.1/24 network=192.168.10.0 interface=vlan10 comment="Management"
            1 address=127.0.0.1/8 network=127.0.0.0 interface=lo
            """);
        var ip = Assert.Single(ips);
        Assert.Equal("192.168.10.1", ip.IpAddress);
        Assert.Equal("192.168.10.0/24", ip.NetworkCidr);
        Assert.Equal(10, ip.VlanId);
        Assert.Equal("Management", ip.Comment);
    }

    [Fact]
    public void OpnsenseDrivers_ParseApiInsightsAndFreeBsdCliOutputs()
    {
        var dev = new ManagedDevice { Id = "fw1", Name = "OPNsense-Edge", Host = "192.168.1.1", DriverType = "opnsense-api", VendorProfile = "opnsense" };
        var poll = new DevicePollResult { DeviceId = dev.Id };

        OpnsenseApiDriver.ParseFirmwareStatus("""
            {"status":"ok","product":{"product_name":"OPNsense","product_version":"24.7.9"},"needs_reboot":"0"}
            """, poll);
        OpnsenseApiDriver.ParseGatewayStatus("""
            {"items":[{"name":"WAN_DHCP","status_translated":"Online","delay":"8.4 ms","loss":"0.0 %"},{"name":"WG_BACKUP","status_translated":"Offline","delay":"~","loss":"100.0 %"}]}
            """, poll);
        OpnsenseApiDriver.ParsePfStatistics("""
            {"info":{"current-entries":"4821"}}
            """, poll);
        OpnsenseApiDriver.ParseInterfaceConfig(
            dev,
            """
            {
              "igb1_vlan20": {
                "status": "active",
                "macaddr": "00:11:22:33:44:55",
                "description": "LAN_VLAN20",
                "media": "1000baseT",
                "vlan": {"tag": "20", "parent": "igb1"},
                "ipv4": [{"ipaddr": "10.0.20.1", "subnetbits": "24"}]
              }
            }
            """,
            """
            {"statistics":{"igb1_vlan20":{"device":"igb1_vlan20","bytes received":"123456","bytes transmitted":"654321","input errors":"0","output errors":"0"}}}
            """,
            poll);

        Assert.Equal("24.7.9", poll.FirmwareVersion);
        Assert.Equal("OPNsense Firewall", poll.Model);
        Assert.Equal("No", poll.ExtendedProperties["rebootRequired"]);
        Assert.Equal("1", poll.ExtendedProperties["gatewaysDown"]);
        Assert.Contains("WAN_DHCP: Online", poll.ExtendedProperties["gateways"]);
        Assert.Equal("4821", poll.ExtendedProperties["pfStates"]);
        Assert.Single(poll.Interfaces);
        Assert.Equal(1000, poll.Interfaces[0].SpeedMbps);
        Assert.Equal(123456, poll.Interfaces[0].InOctets);
        Assert.Contains(poll.Vlans, v => v.VlanId == 20 && v.InterfaceName == "igb1");
        Assert.Contains(poll.IpAddresses, a => a.NetworkCidr == "10.0.20.0/24" && a.VlanId == 20);

        OpnsenseApiDriver.ApplyVlanSettingsNames(dev, """
            {"rows":[{"tag":"20","if":"igb1","descr":"IoT Network"},{"tag":"30","if":"igb1","descr":"Guest WiFi"}]}
            """, poll);
        Assert.Contains(poll.Vlans, v => v.VlanId == 20 && v.VlanName == "IoT Network");
        Assert.Contains(poll.Vlans, v => v.VlanId == 30 && v.VlanName == "Guest WiFi");

        var mtProfile = new MikroTikRouterOsCliProfile();
        var mtVlanNames = mtProfile.ParseVlanNames("""
            0 name=vlan10-mgmt vlan-id=10 interface=bridge1 comment="Management"
            1 name=vlan40-servers vlan-id=40 interface=bridge1
            """);
        Assert.Equal("Management", mtVlanNames[10]);
        Assert.Equal("vlan40-servers", mtVlanNames[40]);

        var arp = OpnsenseApiDriver.ParseArpJson("""
            [{"ip":"10.0.20.50","mac":"aa:bb:cc:dd:ee:ff","intf":"igb1_vlan20"}]
            """);
        Assert.Single(arp);
        Assert.Equal("AA:BB:CC:DD:EE:FF", arp[0].MacAddress);

        var cli = new OpnsenseCliProfile();
        var cliArp = cli.ParseArpTable("? (10.0.20.55) at 11:22:33:44:55:66 on igb1_vlan20 expires in 1190 seconds [ethernet]");
        Assert.Single(cliArp);
        Assert.Equal("10.0.20.55", cliArp[0].IpAddress);

        var factory = new DeviceDriverFactory();
        var apiDriver = factory.CreateDriver("opnsense-api", "opnsense");
        Assert.Equal("opnsense-api", apiDriver.DriverName);
        Assert.True(apiDriver.GetCapabilities().SupportsConfigBackup);

        Assert.True(NetworkScanService.IsOpnsenseFingerprint("<html><head><title>Login | OPNsense</title><link href='/ui/themes/opnsense/build/css/main.css'></head></html>"));
        Assert.False(NetworkScanService.IsOpnsenseFingerprint("<html><head><title>Nginx Welcome</title></head></html>"));
    }

    [Fact]
    public void MikroTikCliProfile_RespectsFrameTypesIngressFilteringAndDynamicPvid()
    {
        var mt = new MikroTikRouterOsCliProfile();
        var vlans = mt.ParseVlans(
            "d1",
            "CRS326",
            """
            0 bridge=bridge1 vlan-ids=10 tagged=sfp1 current-untagged=ether2 comment=MGMT
            1 bridge=bridge1 vlan-ids=20 tagged=sfp1,ether5 untagged=ether5 comment=LAN
            """,
            """
            0 bridge=bridge1 interface=sfp1 pvid=1 frame-types=admit-only-vlan-tagged ingress-filtering=yes
            1 bridge=bridge1 interface=ether2 pvid=10 frame-types=admit-only-untagged-and-priority-tagged ingress-filtering=yes
            2 bridge=bridge1 interface=ether3 pvid=30 frame-types=admit-only-untagged-and-priority-tagged ingress-filtering=no
            3 bridge=bridge1 interface=ether5 pvid=20 frame-types=admit-all ingress-filtering=yes
            """);

        // sfp1 is tagged-only trunk
        var sfp1 = vlans.First(v => v.InterfaceName == "sfp1" && v.VlanId == 10);
        Assert.Equal("trunk", sfp1.Mode);
        Assert.Equal("admit-only-vlan-tagged", sfp1.FrameTypes);
        Assert.True(sfp1.IngressFiltering);
        Assert.DoesNotContain(vlans, v => v.InterfaceName == "sfp1" && !v.IsTagged);

        // ether2 is forced untagged (dynamic via current-untagged)
        var ether2 = vlans.Single(v => v.InterfaceName == "ether2");
        Assert.Equal("access", ether2.Mode);
        Assert.False(ether2.IsTagged);
        Assert.True(ether2.IsPvid);
        Assert.Equal("admit-only-untagged-and-priority-tagged", ether2.FrameTypes);

        // ether3 is forced untagged PVID=30 even without an explicit /interface/bridge/vlan row
        var ether3 = vlans.Single(v => v.InterfaceName == "ether3");
        Assert.Equal(30, ether3.VlanId);
        Assert.Equal("access", ether3.Mode);
        Assert.False(ether3.IngressFiltering);

        // ether5 admits all with both tagged + untagged -> hybrid
        var ether5 = vlans.First(v => v.InterfaceName == "ether5" && v.IsTagged);
        Assert.Equal("hybrid", ether5.Mode);
        Assert.Equal("admit-all", ether5.FrameTypes);
    }

    [Fact]
    public void ProxmoxApiDriver_ParsesInsightsNetworksGuestsAndFingerprint()
    {
        var dev = new ManagedDevice { Id = "pve1", Name = "pve-node1", Host = "192.168.10.10", DriverType = "proxmox-api", VendorProfile = "proxmox" };
        var poll = new DevicePollResult { DeviceId = dev.Id };

        ProxmoxApiDriver.ParseVersion("""{"data":{"version":"8.3.2","release":"8.3"}}""", poll);
        var node = ProxmoxApiDriver.ParseNodes(dev, """
            {"data":[{"node":"pve-node1","status":"online","cpu":0.245,"mem":8589934592,"maxmem":34359738368,"uptime":86400}]}
            """, poll);
        ProxmoxApiDriver.ParseNodeNetwork(dev, """
            {"data":[
              {"iface":"vmbr0","type":"bridge","active":1,"bridge_ports":"eno1","cidr":"192.168.10.10/24","comments":"Management"},
              {"iface":"vmbr0.20","type":"vlan","active":1,"vlan-id":"20","vlan-raw-device":"vmbr0","cidr":"192.168.20.10/24","comments":"Servers"}
            ]}
            """, poll);
        ProxmoxApiDriver.ParseGuests("""{"data":[{"vmid":100,"status":"running"},{"vmid":101,"status":"stopped"}]}""", "vmsRunning", poll);
        ProxmoxApiDriver.ParseGuests("""{"data":[{"vmid":200,"status":"running"}]}""", "lxcsRunning", poll);
        ProxmoxApiDriver.ParseStorage("""{"data":[{"storage":"local-zfs","used_fraction":0.42}]}""", poll);

        Assert.Equal("pve-node1", node);
        Assert.Equal("8.3.2", poll.FirmwareVersion);
        Assert.Equal(24.5, poll.CpuLoadPercent);
        Assert.Equal(25.0, poll.MemoryUsagePercent);
        Assert.Equal(TimeSpan.FromDays(1), poll.Uptime);
        Assert.Equal("1 / 2 running", poll.ExtendedProperties["vmsRunning"]);
        Assert.Equal("1 / 1 running", poll.ExtendedProperties["lxcsRunning"]);
        Assert.Contains("local-zfs: 42%", poll.ExtendedProperties["storage"]);
        Assert.Equal(2, poll.Interfaces.Count);
        Assert.Contains(poll.IpAddresses, a => a.NetworkCidr == "192.168.20.0/24" && a.VlanId == 20);
        Assert.Contains(poll.Vlans, v => v.VlanId == 20 && v.VlanName == "Servers" && v.InterfaceName == "vmbr0");

        var factory = new DeviceDriverFactory();
        var drv = factory.CreateDriver("proxmox-api", "proxmox");
        Assert.Equal("proxmox-api", drv.DriverName);
        Assert.True(drv.GetCapabilities().SupportsConfigBackup);

        Assert.True(NetworkScanService.IsProxmoxFingerprint("<html><title>pve - Proxmox Virtual Environment</title></html>"));
        Assert.False(NetworkScanService.IsProxmoxFingerprint("<html><title>Apache2</title></html>"));
    }

    [Fact]
    public void NetgearSupport_ParsesSysDescrAndCliVersion()
    {
        var snmpPoll = new DevicePollResult
        {
            DeviceId = "ng1",
            SysDescr = "GS724Tv4 ProSAFE 24-port Gigabit Ethernet Smart Switch, 6.3.1.43, B1.0.0.4"
        };
        SnmpDriver.ParseVendorSysDescr(snmpPoll);
        Assert.Equal("Netgear GS724Tv4", snmpPoll.Model);
        Assert.Equal("6.3.1.43", snmpPoll.FirmwareVersion);

        var cli = new NetgearCliProfile();
        var cliPoll = new DevicePollResult { DeviceId = "ng2" };
        cli.ParseSystemInfo("""
            Machine Model.................................. M4300-24X24F
            Software Version............................... 12.0.17.13
            """, cliPoll);
        Assert.Equal("Netgear M4300-24X24F", cliPoll.Model);
        Assert.Equal("12.0.17.13", cliPoll.FirmwareVersion);
        Assert.Equal("show running-config", cli.ExportConfigCommand);
        Assert.Equal("netgear", DeviceDriverFactory.ResolveProfile("netgear").ProfileName);
    }

    [Fact]
    public void ZyxelApSupport_ParsesSysDescrAndCliVersion()
    {
        var snmpPoll = new DevicePollResult
        {
            DeviceId = "ap1",
            SysDescr = "ZyXEL NWA210AX V6.60(ABTD.2) Access Point"
        };
        SnmpDriver.ParseVendorSysDescr(snmpPoll);
        Assert.Equal("Zyxel NWA210AX", snmpPoll.Model);
        Assert.Equal("6.60(ABTD.2)", snmpPoll.FirmwareVersion);

        var cli = new ZyxelApCliProfile();
        var cliPoll = new DevicePollResult { DeviceId = "ap2" };
        cli.ParseSystemInfo("""
            Model Name: WAX610D
            Firmware Version: V6.70(ABTE.1)
            System Uptime: 3 days, 4:15:20
            """, cliPoll);
        Assert.Equal("Zyxel WAX610D", cliPoll.Model);
        Assert.Equal("V6.70(ABTE.1)", cliPoll.FirmwareVersion);
        Assert.Equal(new TimeSpan(3, 4, 15, 20), cliPoll.Uptime);
        Assert.Equal("zyxel-ap", DeviceDriverFactory.ResolveProfile("zyxel-ap").ProfileName);
        Assert.True(cli.PreferInteractiveShell);

        cli.ParseExtraTelemetry("""
            CPU utilization: 14.5%
            Memory usage: 48%
            SSID: Office-5G
            SSID: Guest-WiFi
            aa:bb:cc:dd:ee:01  wlan-1-1  -58 dBm
            aa:bb:cc:dd:ee:02  wlan-1-1  -64 dBm
            """, cliPoll);
        Assert.Equal(14.5, cliPoll.CpuLoadPercent);
        Assert.Equal(48.0, cliPoll.MemoryUsagePercent);
        Assert.Equal("Office-5G, Guest-WiFi", cliPoll.ExtendedProperties["ssids"]);
        Assert.Equal("2", cliPoll.ExtendedProperties["wifiClients"]);

        var ifaces = cli.ParseInterfaces("""
            ge1   up   1000M/full   10:20:30:40:50:60   10.10.0.11/24
            wlan-1-1   up   866M   10:20:30:40:50:61
            """);
        Assert.Equal(2, ifaces.Count);
        Assert.Equal("ge1", ifaces[0].Name);
        Assert.Equal("up", ifaces[0].OperStatus);
        Assert.Equal(1000, ifaces[0].SpeedMbps);
        Assert.Equal("10:20:30:40:50:60", ifaces[0].MacAddress);

        var vlans = cli.ParseVlans("ap2", "WAX610D", "10 Corp ge1(T), wlan-1-1(U)", "");
        Assert.Equal(2, vlans.Count);
        Assert.Contains(vlans, v => v.VlanId == 10 && v.InterfaceName == "ge1" && v.IsTagged);
        Assert.Contains(vlans, v => v.VlanId == 10 && v.InterfaceName == "wlan-1-1" && !v.IsTagged);

        var neighbors = cli.ParseNeighbors("ap2", "ge1  CRS326-Core  ether5  10.10.0.9");
        Assert.Single(neighbors);
        Assert.Equal("CRS326-Core", neighbors[0].RemoteSystemName);
        Assert.Equal("ether5", neighbors[0].RemoteInterface);
        Assert.Equal("10.10.0.9", neighbors[0].RemoteAddress);

        var arp = cli.ParseArpTable("10.10.0.1   aa:bb:cc:11:22:33   ge1");
        Assert.Single(arp);
        Assert.Equal("10.10.0.1", arp[0].IpAddress);

        var ips = cli.ParseIpAddresses("ge1   10.10.0.11/24");
        Assert.Single(ips);
        Assert.Equal("10.10.0.11", ips[0].IpAddress);
        Assert.Equal("10.10.0.0/24", ips[0].NetworkCidr);

        const string nwaLoginHtml = """
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml">
            <head>
            <title>NWA1123ACv3</title>
            <script src="/ext-js/web-pages/login/images/jquery-3.5.1.min.js?v=211018012319"></script>
            </head></html>
            """;
        Assert.True(NetworkScanService.IsZyxelFingerprint(nwaLoginHtml));
        Assert.Equal("NWA1123ACv3", NetworkScanService.ExtractZyxelModelFromHtml(nwaLoginHtml));
        Assert.False(NetworkScanService.IsZyxelFingerprint("<html><title>Apache2 Default Page</title></html>"));
    }

    [Fact]
    public void DeviceDriverFactory_CreatesExpectedCompositeDriver()
    {
        var factory = new DeviceDriverFactory();
        var driver = factory.CreateDriver("snmp+ssh", "mikrotik-routeros");
        var caps = driver.GetCapabilities();

        Assert.True(caps.SupportsInterfaces);
        Assert.True(caps.SupportsVlans);
        Assert.True(caps.SupportsConfigBackup);
        Assert.True(caps.SupportsDiagnostics);
        Assert.False(caps.SupportsWriteBack);
    }

    [Fact]
    public void SnmpDriver_BuildsV3PrivacyProvidersAndDetectsVersion()
    {
        Assert.False(SnmpDriver.IsSnmpV3(null));
        Assert.False(SnmpDriver.IsSnmpV3(new CredentialProfile { Protocol = "snmpv2c", SnmpCommunity = "public" }));
        Assert.True(SnmpDriver.IsSnmpV3(new CredentialProfile { Protocol = "snmpv3", SnmpUsername = "monitor" }));
        Assert.True(SnmpDriver.IsSnmpV3(new CredentialProfile { Protocol = "snmpv3+ssh", SnmpUsername = "monitor" }));

        var noAuth = SnmpDriver.BuildV3PrivacyProvider(new CredentialProfile
        {
            Protocol = "snmpv3",
            SnmpUsername = "monitor",
            SnmpAuthProtocol = "None"
        });
        Assert.IsType<Lextm.SharpSnmpLib.Security.DefaultPrivacyProvider>(noAuth);

        var authNoPriv = SnmpDriver.BuildV3PrivacyProvider(new CredentialProfile
        {
            Protocol = "snmpv3",
            SnmpUsername = "monitor",
            SnmpAuthProtocol = "SHA256",
            SnmpAuthPassword = "auth-secret-password",
            SnmpPrivProtocol = "None"
        });
        Assert.IsType<Lextm.SharpSnmpLib.Security.DefaultPrivacyProvider>(authNoPriv);
        Assert.IsType<Lextm.SharpSnmpLib.Security.SHA256AuthenticationProvider>(authNoPriv.AuthenticationProvider);

        var authPriv = SnmpDriver.BuildV3PrivacyProvider(new CredentialProfile
        {
            Protocol = "snmpv3",
            SnmpUsername = "monitor",
            SnmpAuthProtocol = "SHA1",
            SnmpAuthPassword = "auth-secret-password",
            SnmpPrivProtocol = "AES128",
            SnmpPrivPassword = "priv-secret-password"
        });
        Assert.IsType<Lextm.SharpSnmpLib.Security.AESPrivacyProvider>(authPriv);
        Assert.IsType<Lextm.SharpSnmpLib.Security.SHA1AuthenticationProvider>(authPriv.AuthenticationProvider);

        var aes256 = SnmpDriver.BuildV3PrivacyProvider(new CredentialProfile
        {
            Protocol = "snmpv3",
            SnmpUsername = "monitor",
            SnmpAuthProtocol = "SHA512",
            SnmpAuthPassword = "auth-secret-password",
            SnmpPrivProtocol = "AES256",
            SnmpPrivPassword = "priv-secret-password"
        });
        Assert.IsType<Lextm.SharpSnmpLib.Security.AES256PrivacyProvider>(aes256);
        Assert.IsType<Lextm.SharpSnmpLib.Security.SHA512AuthenticationProvider>(aes256.AuthenticationProvider);
    }

    [Fact]
    public void NetworkScanService_DetectsFritzBoxFromXmlAndBanner()
    {
        const string xml = """
            <j:BoxInfo xmlns:j="http://jason.avm.de/updatecheck/">
              <j:Name>FRITZ!Box 7590 AX</j:Name>
              <j:HW>259</j:HW>
              <j:Version>259.07.81</j:Version>
              <j:OEM>avm</j:OEM>
            </j:BoxInfo>
            """;

        var (detected, model, fw) = NetworkScanService.ParseFritzBoxInfoXml(xml);
        Assert.True(detected);
        Assert.Equal("FRITZ!Box 7590 AX", model);
        Assert.Equal("7.81", fw);

        Assert.True(NetworkScanService.IsFritzBoxFingerprint("<html><title>FRITZ!Box</title><script src=\"/login_sid.lua\"></script></html>"));
        Assert.False(NetworkScanService.IsFritzBoxFingerprint("<html><title>Nginx Welcome</title></html>"));
        Assert.Equal("FRITZ!Repeater 3000 AX", NetworkScanService.ExtractFritzModelFromHtml("<title>FRITZ!Repeater 3000 AX</title>"));
    }

    [Fact]
    public async Task Drivers_SkipLoginAttemptsWhenCredentialsAreMissing()
    {
        var dev = new ManagedDevice { Id = "d-nocred", Name = "linux-box", Host = "192.0.2.10", DriverType = "ssh", VendorProfile = "generic-posix" };

        Assert.False(SshCliDriver.HasSshCredentials(null));
        Assert.False(SshCliDriver.HasSshCredentials(new CredentialProfile { Name = "empty", SshUsername = "admin" }));
        Assert.True(SshCliDriver.HasSshCredentials(new CredentialProfile { Name = "pw", SshUsername = "admin", SshPassword = "secret" }));
        Assert.True(SshCliDriver.HasSshCredentials(new CredentialProfile { Name = "key", SshUsername = "admin", SshPrivateKeyPem = "-----BEGIN OPENSSH PRIVATE KEY-----" }));

        var ssh = new SshCliDriver(new GenericPosixCliProfile());
        var sshRes = await ssh.PollAsync(dev, null, CancellationToken.None);
        Assert.False(sshRes.IsOnline);
        Assert.Equal("no_credentials", sshRes.ExtendedProperties["authStatus"]);

        var opn = new OpnsenseApiDriver();
        var opnRes = await opn.PollAsync(dev, null, CancellationToken.None);
        Assert.False(opnRes.IsOnline);
        Assert.Equal("no_credentials", opnRes.ExtendedProperties["authStatus"]);

        var pve = new ProxmoxApiDriver();
        var pveRes = await pve.PollAsync(dev, null, CancellationToken.None);
        Assert.False(pveRes.IsOnline);
        Assert.Equal("no_credentials", pveRes.ExtendedProperties["authStatus"]);
    }

    [Fact]
    public void NetworkScanService_DoesNotAutoAssignSshToGenericHosts()
    {
        // Generic Linux/POSIX hosts with port 22 open should NOT get SSH auto-assigned (fail2ban safety)
        Assert.Equal("ping", NetworkScanService.ResolveSuggestedDriver(false, false, "generic-posix", snmpOpen: false, sshOpen: true));
        Assert.Equal("snmp", NetworkScanService.ResolveSuggestedDriver(false, false, "generic-posix", snmpOpen: true, sshOpen: true));
        Assert.Equal("ping", NetworkScanService.ResolveSuggestedDriver(false, false, "avm-fritzbox", snmpOpen: false, sshOpen: true));

        // Known network equipment vendors still get SSH/SNMP+SSH suggested
        Assert.Equal("snmp+ssh", NetworkScanService.ResolveSuggestedDriver(false, false, "mikrotik-routeros", snmpOpen: true, sshOpen: true));
        Assert.Equal("ssh", NetworkScanService.ResolveSuggestedDriver(false, false, "mikrotik-routeros", snmpOpen: false, sshOpen: true));
        Assert.Equal("proxmox-api", NetworkScanService.ResolveSuggestedDriver(true, false, "proxmox", snmpOpen: false, sshOpen: true));
        Assert.Equal("opnsense-api", NetworkScanService.ResolveSuggestedDriver(false, true, "opnsense", snmpOpen: false, sshOpen: true));
    }
}
