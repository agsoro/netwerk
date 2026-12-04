using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed partial class OpnsenseApiDriver : INetworkDeviceDriver, IConfigBackupDriver, INetworkDiagnosticDriver
{
    public string DriverName => "opnsense-api";
    public bool IsBusy { get; private set; }

    public DriverCapabilities GetCapabilities() => new(
        SupportsPolling: true,
        SupportsInterfaces: true,
        SupportsVlans: true,
        SupportsNeighbors: false,
        SupportsConfigBackup: true,
        SupportsDiagnostics: true,
        SupportsWriteBack: false);

    public static bool HasApiCredentials(CredentialProfile? credentials) =>
        credentials is not null &&
        !string.IsNullOrWhiteSpace(credentials.SshUsername) &&
        !string.IsNullOrWhiteSpace(credentials.SshPassword);

    public async Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        if (!HasApiCredentials(credentials))
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = "OPNsense API polling skipped: no API key/secret configured for this device.",
                ExtendedProperties = new Dictionary<string, string>
                {
                    ["authStatus"] = "no_credentials"
                },
                PolledAt = DateTimeOffset.UtcNow
            };
        }

        IsBusy = true;
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = CreateHttpClient(device, credentials);

            var (fwJson, fwStatus, fwErr) = await GetJsonWithStatusAsync(client, "/api/core/firmware/status", cancellationToken);
            if (fwJson is null)
            {
                if (fwStatus is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    sw.Stop();
                    return new DevicePollResult
                    {
                        DeviceId = device.Id,
                        IsOnline = true,
                        LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                        Error = $"OPNsense API authentication failed ({(int)fwStatus}): check API key/secret.",
                        ExtendedProperties = new Dictionary<string, string>
                        {
                            ["authStatus"] = "permission_denied",
                            ["authError"] = fwErr ?? $"HTTP {(int)fwStatus}"
                        },
                        PolledAt = DateTimeOffset.UtcNow
                    };
                }

                // Fallback reachability check via systemInformation in case firmware endpoint is restricted
                var (sysCheck, sysStatus, sysErr) = await GetJsonWithStatusAsync(client, "/api/diagnostics/system/systemInformation", cancellationToken);
                if (sysCheck is null)
                {
                    if (sysStatus is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                    {
                        sw.Stop();
                        return new DevicePollResult
                        {
                            DeviceId = device.Id,
                            IsOnline = true,
                            LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                            Error = $"OPNsense API authentication failed ({(int)sysStatus}): check API key/secret.",
                            ExtendedProperties = new Dictionary<string, string>
                            {
                                ["authStatus"] = "permission_denied",
                                ["authError"] = sysErr ?? $"HTTP {(int)sysStatus}"
                            },
                            PolledAt = DateTimeOffset.UtcNow
                        };
                    }

                    return new DevicePollResult
                    {
                        DeviceId = device.Id,
                        IsOnline = false,
                        Error = $"OPNsense API unreachable ({sysErr ?? fwErr ?? "no response"}).",
                        PolledAt = DateTimeOffset.UtcNow
                    };
                }
            }

            sw.Stop();
            var result = new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = true,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Model = "OPNsense Firewall",
                PolledAt = DateTimeOffset.UtcNow
            };

            if (fwJson is not null)
            {
                ParseFirmwareStatus(fwJson, result);
            }

            var sysInfoTask = GetJsonSafeAsync(client, "/api/diagnostics/system/systemInformation", cancellationToken);
            var sysResTask = GetJsonSafeAsync(client, "/api/diagnostics/system/systemResources", cancellationToken);
            var tempTask = GetJsonSafeAsync(client, "/api/diagnostics/system/systemTemperature", cancellationToken);
            var gwTask = GetJsonSafeAsync(client, "/api/routes/gateway/status", cancellationToken);
            var pfTask = GetJsonSafeAsync(client, "/api/diagnostics/firewall/pf_statistics/info", cancellationToken);
            var ifCfgTask = GetJsonSafeAsync(client, "/api/diagnostics/interface/getInterfaceConfig", cancellationToken);
            var ifStatsTask = GetJsonSafeAsync(client, "/api/diagnostics/interface/getInterfaceStatistics", cancellationToken);
            var vlanSettingsTask = GetJsonSafeAsync(client, "/api/interfaces/vlan_settings/searchItem", cancellationToken);
            var arpTask = GetJsonSafeAsync(client, "/api/diagnostics/interface/getArp", cancellationToken);
            var keaResTask = GetJsonSafeAsync(client, "/api/kea/dhcpv4/searchReservation", cancellationToken);
            var keaLeasesTask = GetJsonSafeAsync(client, "/api/kea/leases4/search", cancellationToken);
            var iscLeasesTask = GetJsonSafeAsync(client, "/api/dhcpv4/leases/searchLease", cancellationToken);
            var dnsmasqHostsTask = GetJsonSafeAsync(client, "/api/dnsmasq/settings/searchHost", cancellationToken);
            var dnsmasqLeasesTask = GetJsonSafeAsync(client, "/api/dnsmasq/leases/search", cancellationToken);
            var unboundOverridesTask = GetJsonSafeAsync(client, "/api/unbound/settings/searchHostOverride", cancellationToken);

            await Task.WhenAll(
                sysInfoTask, sysResTask, tempTask, gwTask, pfTask, ifCfgTask, ifStatsTask, vlanSettingsTask, arpTask,
                keaResTask, keaLeasesTask, iscLeasesTask, dnsmasqHostsTask, dnsmasqLeasesTask, unboundOverridesTask);

            if (sysInfoTask.Result is not null) ParseSystemInfo(sysInfoTask.Result, result);
            if (sysResTask.Result is not null) ParseSystemResources(sysResTask.Result, result);
            if (tempTask.Result is not null) ParseTemperature(tempTask.Result, result);
            if (gwTask.Result is not null) ParseGatewayStatus(gwTask.Result, result);
            if (pfTask.Result is not null) ParsePfStatistics(pfTask.Result, result);
            if (ifCfgTask.Result is not null) ParseInterfaceConfig(device, ifCfgTask.Result, ifStatsTask.Result, result);
            if (vlanSettingsTask.Result is not null) ApplyVlanSettingsNames(device, vlanSettingsTask.Result, result);
            if (arpTask.Result is not null) result.ArpTable = ParseArpJson(arpTask.Result);

            var dhcpHosts = new List<DhcpHostEntry>();
            if (keaResTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(keaResTask.Result, "kea-reservation", isStaticDefault: true));
            if (dnsmasqHostsTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(dnsmasqHostsTask.Result, "dnsmasq-host", isStaticDefault: true));
            if (unboundOverridesTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(unboundOverridesTask.Result, "unbound-override", isStaticDefault: true));
            if (iscLeasesTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(iscLeasesTask.Result, "isc-lease", isStaticDefault: false));
            if (keaLeasesTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(keaLeasesTask.Result, "kea-lease", isStaticDefault: false));
            if (dnsmasqLeasesTask.Result is not null) dhcpHosts.AddRange(ParseDhcpRows(dnsmasqLeasesTask.Result, "dnsmasq-lease", isStaticDefault: false));

            result.DhcpHosts = DeduplicateDhcpHosts(dhcpHosts);
            if (result.DhcpHosts.Count > 0)
            {
                var staticCount = result.DhcpHosts.Count(h => h.IsStatic);
                result.ExtendedProperties["dhcpHosts"] = $"{result.DhcpHosts.Count} total ({staticCount} static)";
                // Merge MAC+IP pairs into ARP table so FDB correlation can resolve quiet static hosts too
                var seenArp = new HashSet<string>(result.ArpTable.Select(a => $"{a.IpAddress}|{a.MacAddress}"), StringComparer.OrdinalIgnoreCase);
                foreach (var h in result.DhcpHosts.Where(h => !string.IsNullOrWhiteSpace(h.MacAddress)))
                {
                    if (seenArp.Add($"{h.IpAddress}|{h.MacAddress}"))
                    {
                        result.ArpTable.Add(new ArpEntry
                        {
                            IpAddress = h.IpAddress,
                            MacAddress = h.MacAddress!,
                            InterfaceName = h.InterfaceName
                        });
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(result.SysDescr))
            {
                result.SysDescr = $"OPNsense {result.FirmwareVersion}".Trim();
            }

            return result;
        }
        catch (Exception ex)
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = $"OPNsense API poll failed: {ex.Message}",
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<string> ExportRunningConfigAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        using var client = CreateHttpClient(device, credentials);
        using var resp = await client.GetAsync("/api/core/backup/download/this", cancellationToken);
        resp.EnsureSuccessStatusCode();
        var xml = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(xml) || !xml.Contains("<opnsense", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("OPNsense did not return a valid config.xml document (verify API user has System: Backup privileges).");
        }

        return xml;
    }

    public Task<DeviceChangeResult> RestoreConfigAsync(ManagedDevice device, CredentialProfile? credentials, string configContent, CancellationToken cancellationToken) =>
        Task.FromResult(new DeviceChangeResult(false, "OPNsense config restore is disabled in v1 (read-only mode)."));

    public async Task<NetworkTestResult> RunDiagnosticAsync(ManagedDevice device, CredentialProfile? credentials, DiagnosticRequest request, CancellationToken cancellationToken)
    {
        // Use host diagnostic runner targeting the requested address if OPNsense ping API is unavailable,
        // or query OPNsense's diagnostics ping endpoint when available.
        var target = CliInputSanitizer.RequireSafeTarget(request.Target);
        var hostRunner = new HostDiagnosticRunner();
        var res = await hostRunner.RunAsync(request with { Target = target }, cancellationToken);
        res.Source = device.Id;
        res.TestName = $"{device.Name} -> {target}";
        return res;
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>
        {
            ["driver"] = DriverName,
            ["httpsPort"] = (device.SshPort ?? 443).ToString()
        });

    private static HttpClient CreateHttpClient(ManagedDevice device, CredentialProfile? credentials)
    {
        var port = device.SshPort is > 0 and <= 65535 ? device.SshPort.Value : 443;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://{device.Host}:{port}"),
            Timeout = TimeSpan.FromSeconds(10)
        };

        var apiKey = credentials?.SshUsername ?? string.Empty;
        var apiSecret = credentials?.SshPassword ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{apiKey}:{apiSecret}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        return client;
    }

    private static async Task<string?> GetJsonSafeAsync(HttpClient client, string path, CancellationToken ct)
    {
        var (body, _, _) = await GetJsonWithStatusAsync(client, path, ct);
        return body;
    }

    private static async Task<(string? Body, System.Net.HttpStatusCode? StatusCode, string? Error)> GetJsonWithStatusAsync(
        HttpClient client,
        string path,
        CancellationToken ct)
    {
        try
        {
            using var resp = await client.GetAsync(path, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, resp.StatusCode, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
            }

            return (await resp.Content.ReadAsStringAsync(ct), resp.StatusCode, null);
        }
        catch (Exception ex)
        {
            return (null, null, ex.Message);
        }
    }

    public static void ParseFirmwareStatus(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var product = root.TryGetProperty("product", out var prod) ? prod : root;
        if (TryGetString(product, "product_version", out var ver) || TryGetString(root, "product_version", out ver))
        {
            target.FirmwareVersion = ver;
        }

        if (TryGetString(product, "product_name", out var pname))
        {
            target.Model = $"{pname} Firewall";
        }

        if (TryGetString(root, "status", out var status))
        {
            target.ExtendedProperties["firmwareStatus"] = status;
        }

        if (TryGetString(root, "status_msg", out var msg))
        {
            target.ExtendedProperties["firmwareMessage"] = msg;
        }

        if (root.TryGetProperty("needs_reboot", out var reboot))
        {
            var needsReboot = reboot.ToString() is "1" or "true" or "True";
            target.ExtendedProperties["rebootRequired"] = needsReboot ? "Yes" : "No";
            target.ExtendedProperties["firmwareRebootRequired"] = needsReboot ? "Yes" : "No";
        }

        var pendingItems = new List<string>();
        foreach (var arrName in new[] { "upgrade_packages", "new_packages", "reinstall_packages" })
        {
            if (root.TryGetProperty(arrName, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var pkg in arr.EnumerateArray())
                {
                    var name = TryGetString(pkg, "name", out var n) ? n : null;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var cur = TryGetString(pkg, "current_version", out var cv) ? cv : null;
                    var nxt = TryGetString(pkg, "new_version", out var nv) ? nv : null;
                    if (name.Equals("opnsense", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(nxt))
                    {
                        target.ExtendedProperties["firmwareLatestVersion"] = nxt;
                    }

                    pendingItems.Add(!string.IsNullOrWhiteSpace(cur) && !string.IsNullOrWhiteSpace(nxt)
                        ? $"{name} {cur} → {nxt}"
                        : !string.IsNullOrWhiteSpace(nxt) ? $"{name} {nxt}" : name);
                }
            }
        }

        if (TryGetString(root, "upgrade_major_version", out var majorVer) && !string.IsNullOrWhiteSpace(majorVer))
        {
            target.ExtendedProperties["firmwareLatestVersion"] = majorVer;
            if (pendingItems.Count == 0)
            {
                pendingItems.Add($"OPNsense major upgrade → {majorVer}");
            }
        }

        var rawStatus = target.ExtendedProperties.GetValueOrDefault("firmwareStatus") ?? string.Empty;
        var needsRebootFlag = target.ExtendedProperties.GetValueOrDefault("firmwareRebootRequired") == "Yes";
        var hasUpdates = pendingItems.Count > 0 ||
                         rawStatus.Equals("update", StringComparison.OrdinalIgnoreCase) ||
                         rawStatus.Equals("upgrade", StringComparison.OrdinalIgnoreCase);

        target.ExtendedProperties["firmwareUpdatesCount"] = (hasUpdates ? Math.Max(1, pendingItems.Count) : 0).ToString();
        target.ExtendedProperties["firmwareUpdateStatus"] = needsRebootFlag
            ? "reboot-required"
            : hasUpdates
                ? "update-available"
                : rawStatus.Equals("none", StringComparison.OrdinalIgnoreCase) || rawStatus.Equals("ok", StringComparison.OrdinalIgnoreCase)
                    ? "up-to-date"
                    : "unknown";

        if (pendingItems.Count > 0)
        {
            target.ExtendedProperties["firmwarePendingItems"] = string.Join("\n", pendingItems.Take(20));
            target.ExtendedProperties["firmwareUpdateSummary"] = $"{pendingItems.Count} package update(s): " + string.Join(", ", pendingItems.Take(4));
        }
        else if (target.ExtendedProperties.TryGetValue("firmwareMessage", out var fwMsg) && !string.IsNullOrWhiteSpace(fwMsg))
        {
            target.ExtendedProperties["firmwareUpdateSummary"] = fwMsg;
        }
    }

    public static void ParseSystemInfo(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (TryGetString(root, "name", out var name) && !string.IsNullOrWhiteSpace(name))
        {
            target.SysDescr = $"{name} ({target.FirmwareVersion ?? "OPNsense"})";
        }

        if (TryGetString(root, "uptime", out var uptimeStr))
        {
            target.ExtendedProperties["uptimeText"] = uptimeStr;
        }
    }

    public static void ParseSystemResources(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("memory", out var mem))
        {
            if (TryGetDouble(mem, "used_frmt", out var pct) || TryGetDouble(mem, "used_percent", out pct))
            {
                target.MemoryUsagePercent = Math.Round(pct, 1);
            }
            else if (TryGetDouble(mem, "used", out var used) && TryGetDouble(mem, "total", out var total) && total > 0)
            {
                target.MemoryUsagePercent = Math.Round(used / total * 100.0, 1);
            }
        }
    }

    public static void ParseTemperature(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var temps = new List<double>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (TryGetDouble(item, "temperature", out var t) && t is > 0 and < 150)
            {
                temps.Add(t);
            }
        }

        if (temps.Count > 0)
        {
            target.TemperatureCelsius = Math.Round(temps.Max(), 1);
        }
    }

    public static void ParseGatewayStatus(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var summaries = new List<string>();
        var downCount = 0;

        foreach (var gw in items.EnumerateArray())
        {
            var name = TryGetString(gw, "name", out var n) ? n : "gw";
            var status = TryGetString(gw, "status_translated", out var st) ? st
                : (TryGetString(gw, "status", out var s2) ? s2 : "unknown");
            var delay = TryGetString(gw, "delay", out var d) ? d : "";
            var loss = TryGetString(gw, "loss", out var l) ? l : "";

            if (status.Contains("down", StringComparison.OrdinalIgnoreCase) || status.Contains("offline", StringComparison.OrdinalIgnoreCase))
            {
                downCount++;
            }

            var metrics = string.Join(", ", new[] { delay, loss }.Where(x => !string.IsNullOrWhiteSpace(x) && x != "~"));
            summaries.Add(string.IsNullOrWhiteSpace(metrics) ? $"{name}: {status}" : $"{name}: {status} ({metrics})");
        }

        if (summaries.Count > 0)
        {
            target.ExtendedProperties["gateways"] = string.Join(" | ", summaries);
            target.ExtendedProperties["gatewaysDown"] = downCount.ToString(CultureInfo.InvariantCulture);
        }
    }

    public static void ParsePfStatistics(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            if (TryGetString(info, "current-entries", out var cur) || TryGetString(info, "states", out cur))
            {
                target.ExtendedProperties["pfStates"] = cur;
            }
        }
        else if (TryGetString(root, "current-entries", out var curRoot))
        {
            target.ExtendedProperties["pfStates"] = curRoot;
        }
    }

    public static void ParseInterfaceConfig(ManagedDevice device, string configJson, string? statsJson, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(configJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var statsByDev = new Dictionary<string, (long InBytes, long OutBytes, long InErr, long OutErr)>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(statsJson))
        {
            try
            {
                using var sdoc = JsonDocument.Parse(statsJson);
                if (sdoc.RootElement.TryGetProperty("statistics", out var statsObj) && statsObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in statsObj.EnumerateObject())
                    {
                        var devName = TryGetString(prop.Value, "device", out var d) ? d : prop.Name;
                        TryGetLong(prop.Value, "bytes received", out var rx);
                        TryGetLong(prop.Value, "bytes transmitted", out var tx);
                        TryGetLong(prop.Value, "input errors", out var rxErr);
                        TryGetLong(prop.Value, "output errors", out var txErr);
                        statsByDev[devName] = (rx, tx, rxErr, txErr);
                    }
                }
            }
            catch
            {
                // Optional interface stats
            }
        }

        var idx = 1;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var devName = prop.Name;
            if (devName.StartsWith("lo", StringComparison.OrdinalIgnoreCase) || devName.StartsWith("pflog", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var obj = prop.Value;
            var statusRaw = TryGetString(obj, "status", out var st) ? st : "unknown";
            var operStatus = statusRaw.Contains("active", StringComparison.OrdinalIgnoreCase) || statusRaw.Equals("up", StringComparison.OrdinalIgnoreCase)
                ? "up"
                : "down";
            var mac = TryGetString(obj, "macaddr", out var m) ? MikroTikRouterOsCliProfile.NormalizeMac(m) : null;
            var descr = TryGetString(obj, "description", out var d) ? d : null;
            var media = TryGetString(obj, "media", out var med) ? med : string.Empty;
            var speedMbps = ParseMediaSpeedMbps(media);

            var stats = statsByDev.GetValueOrDefault(devName);
            var iface = new DeviceInterface
            {
                IfIndex = idx++,
                Name = devName,
                Description = descr,
                AdminStatus = operStatus,
                OperStatus = operStatus,
                SpeedMbps = speedMbps,
                MacAddress = mac,
                InOctets = stats.InBytes,
                OutOctets = stats.OutBytes,
                InErrors = stats.InErr,
                OutErrors = stats.OutErr
            };

            int? vlanId = null;
            if (obj.TryGetProperty("vlan", out var vlanObj) && vlanObj.ValueKind == JsonValueKind.Object)
            {
                if (TryGetString(vlanObj, "tag", out var tagStr) && int.TryParse(tagStr, out var parsedVid))
                {
                    vlanId = parsedVid;
                    var parent = TryGetString(vlanObj, "parent", out var p) ? p : devName;
                    iface.TaggedVlans.Add(parsedVid);
                    target.Vlans.Add(new PortVlanMembership
                    {
                        DeviceId = device.Id,
                        DeviceName = device.Name,
                        VlanId = parsedVid,
                        VlanName = !string.IsNullOrWhiteSpace(descr) ? descr : $"VLAN {parsedVid}",
                        InterfaceName = parent,
                        Mode = "trunk",
                        IsTagged = true,
                        IsPvid = false
                    });
                }
            }

            if (obj.TryGetProperty("ipv4", out var ipv4Arr) && ipv4Arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in ipv4Arr.EnumerateArray())
                {
                    if (TryGetString(entry, "ipaddr", out var ipAddr) && TryGetString(entry, "subnetbits", out var bits))
                    {
                        if (MikroTikRouterOsCliProfile.TryParseIpv4Cidr($"{ipAddr}/{bits}", out var cleanIp, out var prefix, out var cidr))
                        {
                            target.IpAddresses.Add(new InterfaceIpAddress
                            {
                                IpAddress = cleanIp,
                                PrefixLength = prefix,
                                NetworkCidr = cidr,
                                InterfaceName = devName,
                                VlanId = vlanId ?? MikroTikRouterOsCliProfile.ExtractVlanIdFromInterfaceName(devName),
                                Comment = descr
                            });
                        }
                    }
                }
            }

            target.Interfaces.Add(iface);
        }
    }

    public static void ApplyVlanSettingsNames(ManagedDevice device, string vlanSettingsJson, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(vlanSettingsJson);
        if (!doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var row in rows.EnumerateArray())
        {
            if (!TryGetString(row, "tag", out var tagStr) || !int.TryParse(tagStr, out var vid) || vid is < 1 or > 4094)
            {
                continue;
            }

            var descr = TryGetString(row, "descr", out var d) ? d.Trim() : string.Empty;
            var parentIf = TryGetString(row, "if", out var p) ? p.Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(descr))
            {
                continue;
            }

            var updatedAny = false;
            foreach (var m in target.Vlans.Where(v => v.VlanId == vid))
            {
                m.VlanName = descr;
                updatedAny = true;
            }

            if (!updatedAny && !string.IsNullOrWhiteSpace(parentIf))
            {
                target.Vlans.Add(new PortVlanMembership
                {
                    DeviceId = device.Id,
                    DeviceName = device.Name,
                    VlanId = vid,
                    VlanName = descr,
                    InterfaceName = parentIf,
                    Mode = "trunk",
                    IsTagged = true,
                    IsPvid = false
                });
            }

            foreach (var ip in target.IpAddresses.Where(a => a.VlanId == vid && string.IsNullOrWhiteSpace(a.Comment)))
            {
                ip.Comment = descr;
            }
        }
    }

    public static List<ArpEntry> ParseArpJson(string json)
    {
        var list = new List<ArpEntry>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var ip = TryGetString(item, "ip", out var i) ? i : null;
            var mac = TryGetString(item, "mac", out var m) ? MikroTikRouterOsCliProfile.NormalizeMac(m) : null;
            var intf = TryGetString(item, "intf", out var iface) ? iface : null;

            if (!string.IsNullOrWhiteSpace(ip) && !string.IsNullOrWhiteSpace(mac))
            {
                list.Add(new ArpEntry
                {
                    IpAddress = ip,
                    MacAddress = mac,
                    InterfaceName = intf
                });
            }
        }

        return list;
    }

    private static long ParseMediaSpeedMbps(string media)
    {
        if (string.IsNullOrWhiteSpace(media)) return 0;
        if (media.Contains("10G", StringComparison.OrdinalIgnoreCase)) return 10000;
        if (media.Contains("2500", StringComparison.OrdinalIgnoreCase)) return 2500;
        if (media.Contains("1000", StringComparison.OrdinalIgnoreCase)) return 1000;
        if (media.Contains("100", StringComparison.OrdinalIgnoreCase)) return 100;
        return 0;
    }

    public static List<DhcpHostEntry> ParseDhcpRows(string json, string source, bool isStaticDefault)
    {
        var list = new List<DhcpHostEntry>();
        using var doc = JsonDocument.Parse(json);
        JsonElement rows;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            rows = doc.RootElement;
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                 doc.RootElement.TryGetProperty("rows", out var r) &&
                 r.ValueKind == JsonValueKind.Array)
        {
            rows = r;
        }
        else
        {
            return list;
        }

        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // Skip explicitly disabled reservations/overrides
            if (TryGetString(row, "enabled", out var en) && en is "0" or "false" or "False")
            {
                continue;
            }

            string? ip = null;
            foreach (var ipKey in new[] { "ip_address", "address", "ip", "server" })
            {
                if (TryGetString(row, ipKey, out var candidate))
                {
                    ip = candidate.Split('/')[0].Trim();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(ip) || !System.Net.IPAddress.TryParse(ip, out var parsedIp) ||
                parsedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                continue;
            }

            string? mac = null;
            foreach (var macKey in new[] { "hw_address", "hwaddr", "mac" })
            {
                if (TryGetString(row, macKey, out var m))
                {
                    mac = m.Trim().ToUpperInvariant();
                    break;
                }
            }

            string? hostname = null;
            foreach (var hostKey in new[] { "hostname", "host" })
            {
                if (TryGetString(row, hostKey, out var h) && h != "*")
                {
                    hostname = h.Trim();
                    break;
                }
            }

            if (!string.IsNullOrWhiteSpace(hostname) && TryGetString(row, "domain", out var domain) &&
                !hostname.Contains('.') && !string.IsNullOrWhiteSpace(domain))
            {
                hostname = $"{hostname}.{domain.Trim()}";
            }

            string? descr = null;
            foreach (var dKey in new[] { "description", "descr" })
            {
                if (TryGetString(row, dKey, out var d))
                {
                    descr = d.Trim();
                    break;
                }
            }

            string? ifName = null;
            foreach (var ifKey in new[] { "if_descr", "if", "interface" })
            {
                if (TryGetString(row, ifKey, out var i))
                {
                    ifName = i.Trim();
                    break;
                }
            }

            var isStatic = isStaticDefault ||
                           (TryGetString(row, "type", out var typ) && typ.Equals("static", StringComparison.OrdinalIgnoreCase));

            list.Add(new DhcpHostEntry
            {
                IpAddress = ip,
                MacAddress = mac,
                Hostname = hostname,
                Description = descr,
                InterfaceName = ifName,
                IsStatic = isStatic,
                Source = source
            });
        }

        return list;
    }

    public static List<DhcpHostEntry> DeduplicateDhcpHosts(List<DhcpHostEntry> raw)
    {
        var byIp = new Dictionary<string, DhcpHostEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw)
        {
            if (!byIp.TryGetValue(entry.IpAddress, out var existing))
            {
                byIp[entry.IpAddress] = entry;
                continue;
            }

            // Static reservations & overrides take priority over dynamic leases; fill missing fields from either
            if (entry.IsStatic && !existing.IsStatic)
            {
                entry.MacAddress ??= existing.MacAddress;
                entry.Hostname ??= existing.Hostname;
                entry.Description ??= existing.Description;
                entry.InterfaceName ??= existing.InterfaceName;
                byIp[entry.IpAddress] = entry;
            }
            else
            {
                existing.MacAddress ??= entry.MacAddress;
                existing.Hostname ??= entry.Hostname;
                existing.Description ??= entry.Description;
                existing.InterfaceName ??= entry.InterfaceName;
            }
        }

        return byIp.Values.ToList();
    }

    private static bool TryGetString(JsonElement el, string prop, out string value)
    {
        value = string.Empty;
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p))
        {
            return false;
        }

        value = p.ValueKind == JsonValueKind.String ? (p.GetString() ?? string.Empty) : p.ToString();
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool TryGetDouble(JsonElement el, string prop, out double value)
    {
        value = 0;
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p))
        {
            return false;
        }

        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out value))
        {
            return true;
        }

        var raw = p.ToString().TrimEnd('%', 'C', ' ');
        return double.TryParse(raw, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetLong(JsonElement el, string prop, out long value)
    {
        value = 0;
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p))
        {
            return false;
        }

        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out value))
        {
            return true;
        }

        return long.TryParse(p.ToString(), CultureInfo.InvariantCulture, out value);
    }
}
