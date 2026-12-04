using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed partial class NetworkScanService
{
    private static readonly ObjectIdentifier OidSysDescr = new("1.3.6.1.2.1.1.1.0");
    private static readonly ObjectIdentifier OidSysName = new("1.3.6.1.2.1.1.5.0");

    [GeneratedRegex(@"<title[^>]*>\s*([^<]+?)\s*</title>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTitleRegex();

    [GeneratedRegex(@"\b(NWA\d+[A-Za-z0-9\-]*|WAX\d+[A-Za-z0-9\-]*|WBE\d+[A-Za-z0-9\-]*|WAC\d+[A-Za-z0-9\-]*|NAP\d+[A-Za-z0-9\-]*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ZyxelApModelRegex();

    [GeneratedRegex(@"<(?:\w+:)?Name>\s*([^<]+?)\s*</(?:\w+:)?Name>", RegexOptions.IgnoreCase)]
    private static partial Regex FritzNameXmlRegex();

    [GeneratedRegex(@"<(?:\w+:)?Version>\s*([^<]+?)\s*</(?:\w+:)?Version>", RegexOptions.IgnoreCase)]
    private static partial Regex FritzVersionXmlRegex();

    [GeneratedRegex(@"\b(FRITZ!(?:Box|Repeater|Powerline)[^<\r\n""']{0,40})", RegexOptions.IgnoreCase)]
    private static partial Regex FritzModelTextRegex();

    public async Task<IReadOnlyList<DiscoveredHostDto>> ScanCidrAsync(
        string cidr,
        ISet<string> existingHosts,
        CancellationToken cancellationToken,
        string? snmpCommunity = "public")
    {
        var ips = ExpandIpv4Cidr(cidr, maxHosts: 254);
        var results = new List<DiscoveredHostDto>();
        var gate = new SemaphoreSlim(32);
        var lockObj = new Lock();

        var tasks = ips.Select(async ip =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var host = await ProbeHostAsync(ip, existingHosts.Contains(ip), snmpCommunity, cancellationToken);
                if (host is not null)
                {
                    lock (lockObj)
                    {
                        results.Add(host);
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        return results.OrderBy(r => Version.TryParse(r.IpAddress, out var v) ? v : new Version(0, 0, 0, 0)).ToList();
    }

    private static async Task<DiscoveredHostDto?> ProbeHostAsync(
        string ip,
        bool alreadyManaged,
        string? snmpCommunity,
        CancellationToken ct)
    {
        var pingTask = ProbePingAsync(ip, 450, ct);
        var sshTask = ProbeTcpAsync(ip, 22, 400, ct);
        var winBoxTask = ProbeTcpAsync(ip, 8291, 400, ct);
        var http80Task = ProbeTcpAsync(ip, 80, 400, ct);
        var https443Task = ProbeTcpAsync(ip, 443, 400, ct);
        var https8443Task = ProbeTcpAsync(ip, 8443, 400, ct);
        var pve8006Task = ProbeTcpAsync(ip, 8006, 400, ct);
        var snmpTask = ProbeSnmpSysDescrAsync(ip, snmpCommunity, 600, ct);

        await Task.WhenAll(pingTask, sshTask, winBoxTask, http80Task, https443Task, https8443Task, pve8006Task, snmpTask);

        var (pingOk, rtt) = pingTask.Result;
        var sshOpen = sshTask.Result;
        var winBoxOpen = winBoxTask.Result;
        var http80Open = http80Task.Result;
        var https443Open = https443Task.Result;
        var https8443Open = https8443Task.Result;
        var pve8006Open = pve8006Task.Result;
        var (snmpOpen, sysDescr, sysName) = snmpTask.Result;

        if (!pingOk && !sshOpen && !winBoxOpen && !http80Open && !https443Open && !https8443Open && !pve8006Open && !snmpOpen)
        {
            return null;
        }

        int? httpsPort = pve8006Open ? 8006 : (https443Open ? 443 : (https8443Open ? 8443 : null));
        var proxmoxDetected = pve8006Open && await ProbeProxmoxHttpsAsync(ip, 8006, 700, ct);
        var opnsenseDetected = !proxmoxDetected && (sysDescr?.Contains("OPNsense", StringComparison.OrdinalIgnoreCase) ?? false);
        var zyxelWebDetected = false;
        var netgearWebDetected = false;
        var fritzBoxWebDetected = false;
        string? webDetectedModel = null;

        if (!proxmoxDetected && (https443Open || https8443Open || http80Open))
        {
            var webScheme = (https443Open || https8443Open) ? "https" : "http";
            var webPort = https443Open ? 443 : (https8443Open ? 8443 : 80);
            var (serverHeader, webBody) = await ProbeWebBannerAsync(ip, webScheme, webPort, 900, ct);

            if (!opnsenseDetected && (https443Open || https8443Open))
            {
                if ((serverHeader?.Contains("OPNsense", StringComparison.OrdinalIgnoreCase) ?? false) ||
                    IsOpnsenseFingerprint(webBody))
                {
                    opnsenseDetected = true;
                    httpsPort = webPort;
                }
            }

            if (!opnsenseDetected && IsZyxelFingerprint(webBody, serverHeader))
            {
                zyxelWebDetected = true;
                webDetectedModel = ExtractZyxelModelFromHtml(webBody);
                if (string.IsNullOrWhiteSpace(sysDescr))
                {
                    sysDescr = !string.IsNullOrWhiteSpace(webDetectedModel)
                        ? $"Zyxel {webDetectedModel}"
                        : "Zyxel Access Point";
                }
            }
            else if (!opnsenseDetected &&
                     ((serverHeader?.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) ?? false) ||
                      (webBody?.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) ?? false) ||
                      (webBody?.Contains("ProSAFE", StringComparison.OrdinalIgnoreCase) ?? false)))
            {
                netgearWebDetected = true;
            }
            else if (!opnsenseDetected && !winBoxOpen)
            {
                var fritzByBanner = IsFritzBoxFingerprint(webBody, serverHeader);
                var fritzInfo = await ProbeFritzBoxInfoAsync(ip, http80Open ? "http" : webScheme, http80Open ? 80 : webPort, 700, ct);
                if (fritzInfo.Detected || fritzByBanner)
                {
                    fritzBoxWebDetected = true;
                    webDetectedModel = fritzInfo.Model ?? ExtractFritzModelFromHtml(webBody);
                    if (string.IsNullOrWhiteSpace(sysDescr))
                    {
                        var baseName = !string.IsNullOrWhiteSpace(webDetectedModel) ? webDetectedModel : "AVM FRITZ!Box";
                        sysDescr = !string.IsNullOrWhiteSpace(fritzInfo.FirmwareVersion)
                            ? $"{baseName} (FRITZ!OS {fritzInfo.FirmwareVersion})"
                            : baseName;
                    }
                }
            }
        }

        string? hostname = null;
        try
        {
            var entry = await Dns.GetHostEntryAsync(ip, ct);
            if (!string.Equals(entry.HostName, ip, StringComparison.OrdinalIgnoreCase))
            {
                hostname = entry.HostName;
            }
        }
        catch
        {
            // Optional reverse DNS
        }

        if (!string.IsNullOrWhiteSpace(sysName) &&
            (string.IsNullOrWhiteSpace(hostname) ||
             !sysName.Equals("MikroTik", StringComparison.OrdinalIgnoreCase)))
        {
            hostname = sysName;
        }

        var isMikroTik = !opnsenseDetected && !proxmoxDetected && (
                         winBoxOpen ||
                         (sysDescr?.Contains("RouterOS", StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (sysDescr?.Contains("MikroTik", StringComparison.OrdinalIgnoreCase) ?? false));

        var isNetgear = !opnsenseDetected && !proxmoxDetected && !isMikroTik && (
                        netgearWebDetected ||
                        (sysDescr?.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (sysDescr?.Contains("ProSAFE", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (hostname?.Contains("netgear", StringComparison.OrdinalIgnoreCase) ?? false));

        var isZyxelAp = !opnsenseDetected && !proxmoxDetected && !isMikroTik && !isNetgear && (
                        zyxelWebDetected ||
                        (sysDescr?.Contains("ZyXEL", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (sysDescr?.Contains("NWA", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (sysDescr?.Contains("WAX", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (sysDescr?.Contains("WBE", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (hostname?.Contains("zyxel", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (hostname?.Contains("nwa", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (hostname?.Contains("wax", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (hostname?.Contains("wbe", StringComparison.OrdinalIgnoreCase) ?? false));

        var isFritzBox = !opnsenseDetected && !proxmoxDetected && !isMikroTik && !isNetgear && !isZyxelAp && (
                         fritzBoxWebDetected ||
                         (sysDescr?.Contains("FRITZ!", StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (hostname?.Contains("fritz", StringComparison.OrdinalIgnoreCase) ?? false));

        var suggestedVendor = proxmoxDetected
            ? "proxmox"
            : opnsenseDetected
                ? "opnsense"
                : isFritzBox
                    ? "avm-fritzbox"
                    : isZyxelAp
                        ? "zyxel-ap"
                        : isNetgear
                            ? "netgear"
                            : isMikroTik
                                ? "mikrotik-routeros"
                                : "generic-posix";

        var suggestedDriver = ResolveSuggestedDriver(proxmoxDetected, opnsenseDetected, suggestedVendor, snmpOpen, sshOpen);

        return new DiscoveredHostDto
        {
            IpAddress = ip,
            PingReachable = pingOk,
            LatencyMs = rtt,
            SshOpen = sshOpen,
            SnmpOpen = snmpOpen,
            WinBoxOpen = winBoxOpen,
            OpnsenseDetected = opnsenseDetected,
            ProxmoxDetected = proxmoxDetected,
            HttpsPort = httpsPort,
            SysDescr = sysDescr,
            Hostname = hostname,
            SuggestedDriver = suggestedDriver,
            SuggestedVendor = suggestedVendor,
            AlreadyManaged = alreadyManaged
        };
    }

    public static string ResolveSuggestedDriver(
        bool proxmoxDetected,
        bool opnsenseDetected,
        string suggestedVendor,
        bool snmpOpen,
        bool sshOpen)
    {
        if (proxmoxDetected)
        {
            return "proxmox-api";
        }

        if (opnsenseDetected)
        {
            return "opnsense-api";
        }

        // Do not auto-assign SSH polling to unidentified/generic hosts (prevents fail2ban lockouts on regular servers/VMs).
        var isKnownSshVendor = suggestedVendor.Equals("mikrotik-routeros", StringComparison.OrdinalIgnoreCase) ||
                               suggestedVendor.Equals("netgear", StringComparison.OrdinalIgnoreCase) ||
                               suggestedVendor.Equals("zyxel-ap", StringComparison.OrdinalIgnoreCase);
        if (!isKnownSshVendor)
        {
            return snmpOpen ? "snmp" : "ping";
        }

        return (snmpOpen, sshOpen) switch
        {
            (true, true) => "snmp+ssh",
            (true, false) => "snmp",
            (false, true) => "ssh",
            _ => "ping"
        };
    }

    private static async Task<(bool Ok, double RttMs)> ProbePingAsync(string ip, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken: ct);
            return reply.Status == IPStatus.Success ? (true, reply.RoundtripTime) : (false, 0);
        }
        catch
        {
            return (false, 0);
        }
    }

    internal static async Task<(string? ServerHeader, string? Body)> ProbeWebBannerAsync(
        string ip,
        string scheme,
        int port,
        int timeoutMs,
        CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                AllowAutoRedirect = true
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(timeoutMs)
            };

            var url = (scheme == "https" && port == 443) || (scheme == "http" && port == 80)
                ? $"{scheme}://{ip}/"
                : $"{scheme}://{ip}:{port}/";

            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var serverHeader = resp.Headers.Server.ToString();
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (body.Length > 16384)
            {
                body = body[..16384];
            }

            return (string.IsNullOrWhiteSpace(serverHeader) ? null : serverHeader, body);
        }
        catch
        {
            return (null, null);
        }
    }

    public static bool IsZyxelFingerprint(string? htmlOrBody, string? serverHeader = null)
    {
        if (!string.IsNullOrWhiteSpace(serverHeader) &&
            serverHeader.Contains("ZyXEL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return false;
        }

        if (htmlOrBody.Contains("ZyXEL", StringComparison.OrdinalIgnoreCase) ||
            htmlOrBody.Contains("ext-js/web-pages/login", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ZyxelApModelRegex().IsMatch(htmlOrBody);
    }

    public static string? ExtractZyxelModelFromHtml(string? htmlOrBody)
    {
        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return null;
        }

        var titleMatch = HtmlTitleRegex().Match(htmlOrBody);
        if (titleMatch.Success)
        {
            var title = titleMatch.Groups[1].Value.Trim();
            var modelInTitle = ZyxelApModelRegex().Match(title);
            if (modelInTitle.Success)
            {
                return modelInTitle.Groups[1].Value;
            }
        }

        var bodyMatch = ZyxelApModelRegex().Match(htmlOrBody);
        return bodyMatch.Success ? bodyMatch.Groups[1].Value : null;
    }

    public static bool IsFritzBoxFingerprint(string? htmlOrBody, string? serverHeader = null)
    {
        if (!string.IsNullOrWhiteSpace(serverHeader) &&
            (serverHeader.Contains("AVM", StringComparison.OrdinalIgnoreCase) ||
             serverHeader.Contains("FRITZ", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return false;
        }

        return htmlOrBody.Contains("FRITZ!Box", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("FRITZ!Repeater", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("FRITZ!OS", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("login_sid.lua", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("jason.avm.de", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ExtractFritzModelFromHtml(string? htmlOrBody)
    {
        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return null;
        }

        var match = FritzModelTextRegex().Match(htmlOrBody);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    public static (bool Detected, string? Model, string? FirmwareVersion) ParseFritzBoxInfoXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return (false, null, null);
        }

        if (!xml.Contains("BoxInfo", StringComparison.OrdinalIgnoreCase) &&
            !xml.Contains("jason.avm.de", StringComparison.OrdinalIgnoreCase) &&
            !xml.Contains("FRITZ!", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, null);
        }

        var nameMatch = FritzNameXmlRegex().Match(xml);
        var verMatch = FritzVersionXmlRegex().Match(xml);
        var model = nameMatch.Success ? nameMatch.Groups[1].Value.Trim() : null;
        string? fw = null;
        if (verMatch.Success)
        {
            var rawVer = verMatch.Groups[1].Value.Trim();
            // AVM encodes FRITZ!OS versions as "<hw>.<major>.<minor>" (e.g. "259.07.81" -> "7.81")
            var parts = rawVer.Split('.');
            if (parts.Length == 3 && int.TryParse(parts[1], out var major))
            {
                fw = $"{major}.{parts[2]}";
            }
            else
            {
                fw = rawVer;
            }
        }

        return (true, model, fw);
    }

    internal static async Task<(bool Detected, string? Model, string? FirmwareVersion)> ProbeFritzBoxInfoAsync(
        string ip,
        string scheme,
        int port,
        int timeoutMs,
        CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                AllowAutoRedirect = true
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(timeoutMs)
            };

            var baseUrl = (scheme == "https" && port == 443) || (scheme == "http" && port == 80)
                ? $"{scheme}://{ip}"
                : $"{scheme}://{ip}:{port}";

            using var resp = await client.GetAsync($"{baseUrl}/jason_boxinfo.xml", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, null);
            }

            var xml = await resp.Content.ReadAsStringAsync(ct);
            return ParseFritzBoxInfoXml(xml);
        }
        catch
        {
            return (false, null, null);
        }
    }

    public static bool IsOpnsenseFingerprint(string? htmlOrBody)
    {
        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return false;
        }

        return htmlOrBody.Contains("OPNsense", StringComparison.OrdinalIgnoreCase) &&
               (htmlOrBody.Contains("ui/themes/opnsense", StringComparison.OrdinalIgnoreCase) ||
                htmlOrBody.Contains("Login | OPNsense", StringComparison.OrdinalIgnoreCase) ||
                htmlOrBody.Contains("opnsense_theme", StringComparison.OrdinalIgnoreCase) ||
                htmlOrBody.Contains("Deciso", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<bool> ProbeProxmoxHttpsAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                AllowAutoRedirect = true
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(timeoutMs)
            };

            using var resp = await client.GetAsync($"https://{ip}:{port}/", HttpCompletionOption.ResponseHeadersRead, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            return IsProxmoxFingerprint(body);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsProxmoxFingerprint(string? htmlOrBody)
    {
        if (string.IsNullOrWhiteSpace(htmlOrBody))
        {
            return false;
        }

        return htmlOrBody.Contains("Proxmox Virtual Environment", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("pve2/css/ext6-pve", StringComparison.OrdinalIgnoreCase) ||
               htmlOrBody.Contains("Proxmox.Setup", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> ProbeTcpAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(ip, port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(bool Open, string? SysDescr, string? SysName)> ProbeSnmpSysDescrAsync(
        string ip,
        string? community,
        int timeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(community))
        {
            return (false, null, null);
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var ep = new IPEndPoint(IPAddress.Parse(ip), 161);
            var res = await Messenger.GetAsync(
                VersionCode.V2,
                ep,
                new OctetString(community),
                [new Variable(OidSysDescr), new Variable(OidSysName)],
                cts.Token);
            var descr = res.FirstOrDefault(v => v.Id == OidSysDescr && v.Data is OctetString)?.Data.ToString();
            var sysName = res.FirstOrDefault(v => v.Id == OidSysName && v.Data is OctetString)?.Data.ToString()?.Trim();
            return (true, string.IsNullOrWhiteSpace(descr) ? null : descr, string.IsNullOrWhiteSpace(sysName) ? null : sysName);
        }
        catch
        {
            return (false, null, null);
        }
    }

    public static IReadOnlyList<string> ExpandIpv4Cidr(string cidr, int maxHosts = 254)
    {
        var parts = cidr.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            !int.TryParse(parts[1], out var prefix) ||
            prefix is < 16 or > 32)
        {
            throw new ArgumentException("CIDR must be a valid IPv4 subnet between /16 and /32 (e.g. 192.168.88.0/24).");
        }

        var bytes = ip.GetAddressBytes();
        uint addr = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        uint network = addr & mask;
        uint broadcast = network | ~mask;

        if (prefix == 32)
        {
            return [ip.ToString()];
        }

        if (prefix == 31)
        {
            return
            [
                new IPAddress([(byte)(network >> 24), (byte)(network >> 16), (byte)(network >> 8), (byte)network]).ToString(),
                new IPAddress([(byte)(broadcast >> 24), (byte)(broadcast >> 16), (byte)(broadcast >> 8), (byte)broadcast]).ToString()
            ];
        }

        var list = new List<string>();
        for (uint cur = network + 1; cur < broadcast && list.Count < maxHosts; cur++)
        {
            list.Add(new IPAddress([(byte)(cur >> 24), (byte)(cur >> 16), (byte)(cur >> 8), (byte)cur]).ToString());
        }

        return list;
    }

    public static bool IsPrivateIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = ip.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] is >= 16 and <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    public static bool IsPrivateIpv4Cidr(string cidr)
    {
        var parts = (cidr ?? string.Empty).Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var ip) ||
            !int.TryParse(parts[1], out var prefix) ||
            prefix is < 16 or > 32)
        {
            return false;
        }

        return IsPrivateIpv4(ip);
    }

    public static IReadOnlyList<string> GetLocalPrivateSubnets()
    {
        var cidrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!IsPrivateIpv4(ua.Address))
                    {
                        continue;
                    }

                    // Cap scans to /24 so local /16 or /8 interfaces stay fast and bounded
                    var prefix = Math.Clamp(ua.PrefixLength, 24, 30);
                    if (MikroTikRouterOsCliProfile.TryParseIpv4Cidr($"{ua.Address}/{prefix}", out _, out _, out var cidr))
                    {
                        cidrs.Add(cidr);
                    }
                }
            }
        }
        catch
        {
            // Ignore interface enumeration errors in restricted environments
        }

        return cidrs.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
