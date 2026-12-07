using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed partial class ProxmoxApiDriver : INetworkDeviceDriver, IConfigBackupDriver, INetworkDiagnosticDriver
{
    [GeneratedRegex(@"\b([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})\b", RegexOptions.Compiled)]
    private static partial Regex MacRegex();

    [GeneratedRegex(@"\bbridge=([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BridgeRegex();

    [GeneratedRegex(@"\btag=(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VlanTagRegex();

    [GeneratedRegex(@"\btrunks=([0-9;\-,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TrunksRegex();

    [GeneratedRegex(@"\bip=(\d{1,3}(?:\.\d{1,3}){3})(?:/\d+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StaticIpRegex();

    [GeneratedRegex(@"\bname=([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NicNameRegex();

    [GeneratedRegex(@"\blink_down=1\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LinkDownRegex();
    public string DriverName => "proxmox-api";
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
                Error = "Proxmox VE API polling skipped: no API token ID/secret configured for this device.",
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
            var (versionJson, versionStatus, versionErr) = await GetJsonWithStatusAsync(client, "/api2/json/version", cancellationToken);
            if (versionStatus is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                sw.Stop();
                return new DevicePollResult
                {
                    DeviceId = device.Id,
                    IsOnline = true,
                    LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                    Error = $"Proxmox VE API authentication failed ({(int)versionStatus}): check API Token ID/Secret.",
                    ExtendedProperties = new Dictionary<string, string>
                    {
                        ["authStatus"] = "permission_denied",
                        ["authError"] = versionErr ?? $"HTTP {(int)versionStatus}"
                    },
                    PolledAt = DateTimeOffset.UtcNow
                };
            }

            var (nodesJson, nodesStatus, nodesErr) = await GetJsonWithStatusAsync(client, "/api2/json/nodes", cancellationToken);
            if (versionJson is null && nodesStatus is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                sw.Stop();
                return new DevicePollResult
                {
                    DeviceId = device.Id,
                    IsOnline = true,
                    LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                    Error = $"Proxmox VE API authentication failed ({(int)nodesStatus}): check API Token ID/Secret.",
                    ExtendedProperties = new Dictionary<string, string>
                    {
                        ["authStatus"] = "permission_denied",
                        ["authError"] = nodesErr ?? $"HTTP {(int)nodesStatus}"
                    },
                    PolledAt = DateTimeOffset.UtcNow
                };
            }

            if (versionJson is null && nodesJson is null)
            {
                return new DevicePollResult
                {
                    DeviceId = device.Id,
                    IsOnline = false,
                    Error = $"Proxmox VE API unreachable ({nodesErr ?? versionErr ?? "no response"}).",
                    PolledAt = DateTimeOffset.UtcNow
                };
            }

            var clusterJson = await GetJsonSafeAsync(client, "/api2/json/cluster/status", cancellationToken);

            sw.Stop();
            var result = new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = true,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Model = "Proxmox VE",
                PolledAt = DateTimeOffset.UtcNow
            };

            if (versionJson is not null)
            {
                ParseVersion(versionJson, result);
            }

            if (clusterJson is not null)
            {
                ParseClusterStatus(clusterJson, result);
            }

            string? primaryNode = null;
            if (nodesJson is not null)
            {
                primaryNode = ParseNodes(device, nodesJson, result);
            }

            if (!string.IsNullOrWhiteSpace(primaryNode))
            {
                var netTask = GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/network", cancellationToken);
                var qemuTask = GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/qemu", cancellationToken);
                var lxcTask = GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/lxc", cancellationToken);
                var storageTask = GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/storage", cancellationToken);
                var aptTask = GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/apt/update", cancellationToken);

                await Task.WhenAll(netTask, qemuTask, lxcTask, storageTask, aptTask);

                if (netTask.Result is not null) ParseNodeNetwork(device, netTask.Result, result);
                if (qemuTask.Result is not null) ParseGuests(qemuTask.Result, "vmsRunning", result);
                if (lxcTask.Result is not null) ParseGuests(lxcTask.Result, "lxcsRunning", result);
                if (storageTask.Result is not null) ParseStorage(storageTask.Result, result);
                if (aptTask.Result is not null) ParseAptUpdates(aptTask.Result, result);

                result.ExtendedProperties["proxmoxNode"] = primaryNode;

                // Query VMs & LXCs across ALL online nodes (plus /cluster/resources?type=vm fallback)
                var allNodes = nodesJson is not null ? ParseOnlineNodeNames(nodesJson) : [primaryNode];
                if (allNodes.Count == 0)
                {
                    allNodes = [primaryNode];
                }

                var guests = new List<ProxmoxGuestInfo>();
                if (qemuTask.Result is not null) guests.AddRange(ParseGuestList(qemuTask.Result, "qemu", primaryNode));
                if (lxcTask.Result is not null) guests.AddRange(ParseGuestList(lxcTask.Result, "lxc", primaryNode));

                foreach (var otherNode in allNodes.Where(n => !n.Equals(primaryNode, StringComparison.OrdinalIgnoreCase)))
                {
                    var oq = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(otherNode)}/qemu", cancellationToken, logFailure: true);
                    var ol = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(otherNode)}/lxc", cancellationToken, logFailure: true);
                    if (oq is not null) guests.AddRange(ParseGuestList(oq, "qemu", otherNode));
                    if (ol is not null) guests.AddRange(ParseGuestList(ol, "lxc", otherNode));
                }

                if (guests.Count == 0)
                {
                    var clusterResJson = await GetJsonSafeAsync(client, "/api2/json/cluster/resources?type=vm", cancellationToken, logFailure: true);
                    if (clusterResJson is not null)
                    {
                        guests.AddRange(ParseClusterVmResources(clusterResJson));
                    }
                }

                if (guests.Count > 0)
                {
                    using var sem = new SemaphoreSlim(6);
                    var guestTasks = guests.Take(128).Select(async g =>
                    {
                        await sem.WaitAsync(cancellationToken);
                        try
                        {
                            var cfgJson = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(g.Node)}/{g.Type}/{g.Vmid}/config", cancellationToken, logFailure: true);
                            if (cfgJson is not null)
                            {
                                ParseGuestConfig(cfgJson, g);
                            }

                            if (g.Type == "qemu" && g.Status.Equals("running", StringComparison.OrdinalIgnoreCase))
                            {
                                var agentJson = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(g.Node)}/qemu/{g.Vmid}/agent/network-get-interfaces", cancellationToken);
                                if (agentJson is not null)
                                {
                                    ParseQemuAgentInterfaces(agentJson, g);
                                }
                            }
                        }
                        finally
                        {
                            sem.Release();
                        }
                    });
                    await Task.WhenAll(guestTasks);
                    result.ProxmoxGuests = guests;
                    result.ExtendedProperties["proxmoxGuestsDiscovered"] = guests.Count.ToString(CultureInfo.InvariantCulture);
                }
            }

            if (string.IsNullOrWhiteSpace(result.SysDescr))
            {
                result.SysDescr = $"Proxmox VE {result.FirmwareVersion}".Trim();
            }

            return result;
        }
        catch (Exception ex)
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = $"Proxmox VE API poll failed: {ex.Message}",
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<(string Content, List<ProxmoxGuestInfo> Guests)> ExportRunningConfigWithGuestsAsync(
        ManagedDevice device,
        CredentialProfile? credentials,
        CancellationToken cancellationToken)
    {
        using var client = CreateHttpClient(device, credentials);
        var nodesJson = await GetJsonSafeAsync(client, "/api2/json/nodes", cancellationToken, logFailure: true)
            ?? throw new InvalidOperationException("Failed to query Proxmox VE nodes for config backup.");

        var temp = new DevicePollResult();
        var primaryNode = ParseNodes(device, nodesJson, temp)
            ?? throw new InvalidOperationException("No Proxmox VE node found.");

        var allNodes = ParseOnlineNodeNames(nodesJson);
        if (allNodes.Count == 0)
        {
            allNodes = [primaryNode];
        }

        var netJson = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(primaryNode)}/network", cancellationToken, logFailure: true)
            ?? throw new InvalidOperationException($"Failed to export network configuration from Proxmox node '{primaryNode}'.");

        var sb = new StringBuilder();
        sb.AppendLine($"# === Proxmox VE Node Network Config ({primaryNode}) ===");
        using (var doc = JsonDocument.Parse(netJson))
        {
            sb.AppendLine(JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }));
        }

        // Collect all QEMU VMs & LXC containers across all online nodes in the cluster
        var guests = new List<ProxmoxGuestInfo>();
        var vmAccessErrors = new List<string>();
        foreach (var node in allNodes)
        {
            var (qemuJson, qErr) = await GetJsonWithErrorAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(node)}/qemu", cancellationToken);
            if (qemuJson is not null) guests.AddRange(ParseGuestList(qemuJson, "qemu", node));
            else if (qErr is not null) vmAccessErrors.Add($"{node}/qemu: {qErr}");

            var (lxcJson, lErr) = await GetJsonWithErrorAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(node)}/lxc", cancellationToken);
            if (lxcJson is not null) guests.AddRange(ParseGuestList(lxcJson, "lxc", node));
            else if (lErr is not null) vmAccessErrors.Add($"{node}/lxc: {lErr}");
        }

        if (guests.Count == 0)
        {
            var (clusterResJson, cErr) = await GetJsonWithErrorAsync(client, "/api2/json/cluster/resources?type=vm", cancellationToken);
            if (clusterResJson is not null) guests.AddRange(ParseClusterVmResources(clusterResJson));
            else if (cErr is not null) vmAccessErrors.Add($"cluster/resources: {cErr}");
        }

        var exportedConfigs = 0;
        foreach (var g in guests.OrderBy(x => x.Node, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Type).ThenBy(x => x.Vmid))
        {
            var (cfgJson, cfgErr) = await GetJsonWithErrorAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(g.Node)}/{g.Type}/{g.Vmid}/config", cancellationToken);
            if (cfgJson is null)
            {
                if (cfgErr is not null) vmAccessErrors.Add($"{g.Node}/{g.Type}/{g.Vmid}/config: {cfgErr}");
                continue;
            }

            ParseGuestConfig(cfgJson, g);
            if (!string.IsNullOrWhiteSpace(g.ConfigText))
            {
                exportedConfigs++;
                sb.AppendLine();
                sb.AppendLine($"# === Proxmox {g.Type.ToUpperInvariant()} {g.Vmid} on {g.Node}: {g.Name} ({g.Status}) ===");
                sb.AppendLine(g.ConfigText);
            }
        }

        if (exportedConfigs == 0)
        {
            sb.AppendLine();
            sb.AppendLine("# === Proxmox VM/LXC Configs ===");
            if (vmAccessErrors.Count > 0)
            {
                var summary = string.Join("; ", vmAccessErrors.Take(5));
                Log.Warning("Proxmox", $"No VM/LXC configs exported for {device.Name}: {summary}");
                sb.AppendLine($"# Note: Could not read VM/LXC configs ({summary}).");
                sb.AppendLine("# Ensure the Proxmox API Token has 'PVEAuditor' (VM.Audit) permission on path '/' (and check Privilege Separation).");
            }
            else
            {
                sb.AppendLine($"# No VMs or LXC containers found across node(s): {string.Join(", ", allNodes)} (verify API token has VM.Audit on '/').");
            }
        }

        return (sb.ToString().TrimEnd(), guests);
    }

    public async Task<string> ExportRunningConfigAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        var (content, _) = await ExportRunningConfigWithGuestsAsync(device, credentials, cancellationToken);
        return content;
    }

    public async Task<string> ExportSingleGuestConfigAsync(
        ManagedDevice pveDevice,
        CredentialProfile? credentials,
        string node,
        string guestType,
        int vmid,
        CancellationToken cancellationToken)
    {
        using var client = CreateHttpClient(pveDevice, credentials);
        var cfgJson = await GetJsonSafeAsync(client, $"/api2/json/nodes/{Uri.EscapeDataString(node)}/{guestType}/{vmid}/config", cancellationToken)
            ?? throw new InvalidOperationException($"Failed to export Proxmox {guestType}/{vmid} config from node '{node}'.");

        var guest = new ProxmoxGuestInfo { Vmid = vmid, Type = guestType, Node = node };
        ParseGuestConfig(cfgJson, guest);
        return $"# Proxmox {guestType.ToUpperInvariant()} {vmid} on {pveDevice.Name} (node: {node})\n{guest.ConfigText}";
    }

    public Task<DeviceChangeResult> RestoreConfigAsync(ManagedDevice device, CredentialProfile? credentials, string configContent, CancellationToken cancellationToken) =>
        Task.FromResult(new DeviceChangeResult(false, "Proxmox config restore is disabled in v1 (read-only mode)."));

    public async Task<NetworkTestResult> RunDiagnosticAsync(ManagedDevice device, CredentialProfile? credentials, DiagnosticRequest request, CancellationToken cancellationToken)
    {
        var target = CliInputSanitizer.RequireSafeTarget(request.Target);
        var res = await new HostDiagnosticRunner().RunAsync(request with { Target = target }, cancellationToken);
        res.Source = device.Id;
        res.TestName = $"{device.Name} -> {target}";
        return res;
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>
        {
            ["driver"] = DriverName,
            ["httpsPort"] = (device.SshPort ?? 8006).ToString(CultureInfo.InvariantCulture)
        });

    private static HttpClient CreateHttpClient(ManagedDevice device, CredentialProfile? credentials)
    {
        var port = device.SshPort is > 0 and <= 65535 ? device.SshPort.Value : 8006;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://{device.Host}:{port}"),
            Timeout = TimeSpan.FromSeconds(10)
        };

        var tokenId = credentials?.SshUsername?.Trim() ?? string.Empty;
        var tokenSecret = credentials?.SshPassword?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(tokenId) && !string.IsNullOrWhiteSpace(tokenSecret))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("PVEAPIToken", $"{tokenId}={tokenSecret}");
        }

        return client;
    }

    private static async Task<string?> GetJsonSafeAsync(HttpClient client, string path, CancellationToken ct, bool logFailure = false)
    {
        var (body, err) = await GetJsonWithErrorAsync(client, path, ct);
        if (body is null && logFailure && err is not null)
        {
            Log.Warning("Proxmox", $"GET {path} failed: {err}");
        }

        return body;
    }

    private static async Task<(string? Body, string? Error)> GetJsonWithErrorAsync(HttpClient client, string path, CancellationToken ct)
    {
        var (body, _, err) = await GetJsonWithStatusAsync(client, path, ct);
        return (body, err);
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

    public static List<ProxmoxGuestInfo> ParseClusterVmResources(string json)
    {
        var list = new List<ProxmoxGuestInfo>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var el in arr.EnumerateArray())
        {
            if (!TryGetLong(el, "vmid", out var vmid) || vmid <= 0)
            {
                continue;
            }

            var type = TryGetString(el, "type", out var t) ? t.ToLowerInvariant() : "qemu";
            if (type is not ("qemu" or "lxc"))
            {
                continue;
            }

            var node = TryGetString(el, "node", out var nd) ? nd : string.Empty;
            var name = TryGetString(el, "name", out var nm) ? nm : $"{type}-{vmid}";
            var status = TryGetString(el, "status", out var st) ? st : "unknown";
            list.Add(new ProxmoxGuestInfo
            {
                Vmid = (int)vmid,
                Name = name,
                Type = type,
                Node = node,
                Status = status
            });
        }

        return list;
    }

    public static void ParseVersion(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (TryGetString(data, "version", out var ver))
        {
            target.FirmwareVersion = ver;
        }

        if (TryGetString(data, "release", out var rel))
        {
            target.SysDescr = $"Proxmox VE {rel} ({target.FirmwareVersion})".Trim();
        }
    }

    public static void ParseClusterStatus(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (TryGetString(item, "type", out var typ) &&
                typ.Equals("cluster", StringComparison.OrdinalIgnoreCase) &&
                TryGetString(item, "name", out var clusterName))
            {
                target.ExtendedProperties["proxmoxClusterName"] = clusterName;
                break;
            }
        }
    }

    public static string? ParseNodes(ManagedDevice device, string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var nodes = data.EnumerateArray().ToList();
        if (nodes.Count == 0)
        {
            return null;
        }

        var chosen = nodes.FirstOrDefault(n =>
            TryGetString(n, "node", out var name) &&
            device.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (chosen.ValueKind != JsonValueKind.Object)
        {
            chosen = nodes[0];
        }

        var nodeName = TryGetString(chosen, "node", out var nn) ? nn : null;
        if (!string.IsNullOrWhiteSpace(nodeName))
        {
            target.ExtendedProperties["proxmoxNode"] = nodeName;
        }

        if (nodes.Count > 1)
        {
            target.ExtendedProperties["clusterNodes"] = nodes.Count.ToString(CultureInfo.InvariantCulture);
        }

        if (TryGetDouble(chosen, "cpu", out var cpuRatio))
        {
            target.CpuLoadPercent = Math.Round(cpuRatio * 100.0, 1);
        }

        if (TryGetDouble(chosen, "mem", out var mem) && TryGetDouble(chosen, "maxmem", out var maxMem) && maxMem > 0)
        {
            target.MemoryUsagePercent = Math.Round(mem / maxMem * 100.0, 1);
        }

        if (TryGetLong(chosen, "uptime", out var uptimeSec) && uptimeSec > 0)
        {
            target.Uptime = TimeSpan.FromSeconds(uptimeSec);
        }

        return nodeName;
    }

    public static List<string> ParseOnlineNodeNames(string json)
    {
        var names = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return names;
        }

        foreach (var item in data.EnumerateArray())
        {
            if (TryGetString(item, "status", out var st) && !st.Equals("online", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryGetString(item, "node", out var name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }

        return names;
    }

    public static void ParseNodeNetwork(ManagedDevice device, string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var idx = 1;
        var bridgePortToBridge = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in data.EnumerateArray())
        {
            if (!TryGetString(item, "iface", out var ifaceName) || ifaceName.Equals("lo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var type = TryGetString(item, "type", out var t) ? t : "eth";
            var active = TryGetLong(item, "active", out var act) && act == 1;
            var comments = TryGetString(item, "comments", out var c) ? c.Trim() : null;
            var bridgePorts = TryGetString(item, "bridge_ports", out var bp) ? bp.Trim() : null;
            var bridgeVlanAware = (TryGetLong(item, "bridge_vlan_aware", out var bva) && bva == 1) ||
                                  (TryGetString(item, "bridge_vlan_aware", out var bvaStr) &&
                                   (bvaStr.Equals("yes", StringComparison.OrdinalIgnoreCase) || bvaStr.Equals("true", StringComparison.OrdinalIgnoreCase)));
            var bridgeVids = TryGetString(item, "bridge_vids", out var bv) ? bv.Trim() : null;

            int? vlanId = null;
            if (TryGetString(item, "vlan-id", out var vidStr) && int.TryParse(vidStr, out var parsedVid))
            {
                vlanId = parsedVid;
            }
            else
            {
                vlanId = MikroTikRouterOsCliProfile.ExtractVlanIdFromInterfaceName(ifaceName);
            }

            var isBridge = type.Equals("bridge", StringComparison.OrdinalIgnoreCase) ||
                           type.Equals("OVSBridge", StringComparison.OrdinalIgnoreCase) ||
                           ifaceName.StartsWith("vmbr", StringComparison.OrdinalIgnoreCase);

            var descParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(comments))
            {
                descParts.Add(comments);
            }
            else if (!string.IsNullOrWhiteSpace(bridgePorts))
            {
                descParts.Add($"{type} ({bridgePorts})");
            }
            else
            {
                descParts.Add(type);
            }

            if (isBridge && bridgeVlanAware)
            {
                descParts.Add(string.IsNullOrWhiteSpace(bridgeVids) ? "vlan-aware" : $"vlan-aware vids={bridgeVids}");
                target.ExtendedProperties[$"bridge.{ifaceName}.vlanAware"] = "true";
                if (!string.IsNullOrWhiteSpace(bridgeVids))
                {
                    target.ExtendedProperties[$"bridge.{ifaceName}.vids"] = bridgeVids;
                }
            }

            var iface = new DeviceInterface
            {
                IfIndex = idx++,
                Name = ifaceName,
                Description = string.Join(" | ", descParts),
                AdminStatus = active ? "up" : "down",
                OperStatus = active ? "up" : "down",
                MediaType = ClassifyProxmoxMediaType(ifaceName, type, comments, vlanId.HasValue)
            };

            if (isBridge && !string.IsNullOrWhiteSpace(bridgePorts))
            {
                foreach (var slave in bridgePorts.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!slave.Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        bridgePortToBridge[slave] = ifaceName;
                    }
                }
            }

            if (isBridge && bridgeVlanAware && !string.IsNullOrWhiteSpace(bridgeVids))
            {
                var expandedVids = ExpandVlanSpec(bridgeVids, maxCount: 65);
                if (expandedVids.Count is > 0 and <= 64)
                {
                    foreach (var vid in expandedVids)
                    {
                        if (!iface.TaggedVlans.Contains(vid))
                        {
                            iface.TaggedVlans.Add(vid);
                        }

                        if (!target.Vlans.Any(v => v.VlanId == vid && v.InterfaceName.Equals(ifaceName, StringComparison.OrdinalIgnoreCase)))
                        {
                            target.Vlans.Add(new PortVlanMembership
                            {
                                DeviceId = device.Id,
                                DeviceName = device.Name,
                                VlanId = vid,
                                VlanName = $"VLAN {vid}",
                                InterfaceName = ifaceName,
                                Mode = "trunk",
                                IsTagged = true,
                                IsPvid = false
                            });
                        }
                    }
                }
            }

            if (vlanId.HasValue)
            {
                if (!iface.TaggedVlans.Contains(vlanId.Value))
                {
                    iface.TaggedVlans.Add(vlanId.Value);
                }

                var rawParent = TryGetString(item, "vlan-raw-device", out var p) ? p : ifaceName;
                target.Vlans.Add(new PortVlanMembership
                {
                    DeviceId = device.Id,
                    DeviceName = device.Name,
                    VlanId = vlanId.Value,
                    VlanName = !string.IsNullOrWhiteSpace(comments) ? comments : $"VLAN {vlanId.Value}",
                    InterfaceName = rawParent,
                    Mode = "trunk",
                    IsTagged = true,
                    IsPvid = false
                });
            }

            if (TryGetString(item, "cidr", out var rawCidr) &&
                MikroTikRouterOsCliProfile.TryParseIpv4Cidr(rawCidr, out var cleanIp, out var prefix, out var netCidr))
            {
                target.IpAddresses.Add(new InterfaceIpAddress
                {
                    IpAddress = cleanIp,
                    PrefixLength = prefix,
                    NetworkCidr = netCidr,
                    InterfaceName = ifaceName,
                    VlanId = vlanId,
                    Comment = comments
                });
            }

            target.Interfaces.Add(iface);
        }

        // Link physical slave NICs (and bonds) to their parent vmbr* bridge
        foreach (var iface in target.Interfaces)
        {
            if (bridgePortToBridge.TryGetValue(iface.Name, out var bridgeName))
            {
                iface.BridgeName = bridgeName;
            }
        }
    }

    private static string ClassifyProxmoxMediaType(string ifaceName, string type, string? comments, bool isVlanSubinterface)
    {
        var lowerType = type.Trim().ToLowerInvariant();
        var lowerName = ifaceName.Trim().ToLowerInvariant();

        if (isVlanSubinterface ||
            lowerType is "bridge" or "ovsbridge" or "vlan" or "ovsintport" or "alias" ||
            lowerName.StartsWith("vmbr", StringComparison.Ordinal) ||
            lowerName.StartsWith("br", StringComparison.Ordinal) ||
            lowerName.StartsWith("vlan", StringComparison.Ordinal) ||
            lowerName.StartsWith("veth", StringComparison.Ordinal) ||
            lowerName.StartsWith("tap", StringComparison.Ordinal) ||
            lowerName.StartsWith("fwbr", StringComparison.Ordinal) ||
            lowerName.StartsWith("fwpr", StringComparison.Ordinal) ||
            lowerName.StartsWith("fwln", StringComparison.Ordinal) ||
            lowerName.StartsWith("wg", StringComparison.Ordinal) ||
            lowerName.StartsWith("tun", StringComparison.Ordinal))
        {
            return "virtual";
        }

        if (lowerType is "bond" or "ovsbond" || lowerName.StartsWith("bond", StringComparison.Ordinal))
        {
            return "lag";
        }

        var combined = $"{lowerName} {comments?.ToLowerInvariant() ?? string.Empty}";
        if (combined.Contains("sfp", StringComparison.Ordinal) ||
            combined.Contains("qsfp", StringComparison.Ordinal) ||
            combined.Contains("fiber", StringComparison.Ordinal) ||
            combined.Contains("optical", StringComparison.Ordinal))
        {
            return "fiber";
        }

        return "copper";
    }

    private static List<int> ExpandVlanSpec(string spec, int maxCount = 256)
    {
        var result = new List<int>();
        var seen = new HashSet<int>();
        foreach (var token in spec.Split([';', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dash = token.IndexOf('-');
            if (dash > 0 && dash < token.Length - 1 &&
                int.TryParse(token[..dash], out var start) &&
                int.TryParse(token[(dash + 1)..], out var end))
            {
                var lo = Math.Max(1, Math.Min(start, end));
                var hi = Math.Min(4094, Math.Max(start, end));
                for (var v = lo; v <= hi; v++)
                {
                    if (seen.Add(v))
                    {
                        result.Add(v);
                        if (result.Count >= maxCount)
                        {
                            return result;
                        }
                    }
                }
            }
            else if (int.TryParse(token, out var single) && single is >= 1 and <= 4094 && seen.Add(single))
            {
                result.Add(single);
                if (result.Count >= maxCount)
                {
                    return result;
                }
            }
        }

        return result;
    }

    public static void ParseGuests(string json, string propertyKey, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var total = 0;
        var running = 0;
        foreach (var g in data.EnumerateArray())
        {
            total++;
            if (TryGetString(g, "status", out var status) && status.Equals("running", StringComparison.OrdinalIgnoreCase))
            {
                running++;
            }
        }

        target.ExtendedProperties[propertyKey] = $"{running} / {total} running";
    }

    public static void ParseStorage(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var parts = new List<string>();
        foreach (var s in data.EnumerateArray())
        {
            if (!TryGetString(s, "storage", out var name))
            {
                continue;
            }

            if (TryGetDouble(s, "used_fraction", out var frac))
            {
                parts.Add($"{name}: {frac * 100.0:F0}%");
            }
        }

        if (parts.Count > 0)
        {
            target.ExtendedProperties["storage"] = string.Join(" | ", parts.Take(5));
        }
    }

    public static void ParseAptUpdates(string json, DevicePollResult target)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var items = new List<string>();
        string? pveLatest = null;
        foreach (var pkg in arr.EnumerateArray())
        {
            var name = TryGetString(pkg, "Package", out var p) ? p : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var oldVer = TryGetString(pkg, "OldVersion", out var ov) ? ov : null;
            var newVer = TryGetString(pkg, "Version", out var nv) ? nv : null;
            if (name.Equals("pve-manager", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(newVer))
            {
                pveLatest = newVer;
            }

            items.Add(!string.IsNullOrWhiteSpace(oldVer) && !string.IsNullOrWhiteSpace(newVer)
                ? $"{name} {oldVer} → {newVer}"
                : !string.IsNullOrWhiteSpace(newVer) ? $"{name} {newVer}" : name);
        }

        target.ExtendedProperties["firmwareUpdatesCount"] = items.Count.ToString();
        target.ExtendedProperties["firmwareUpdateStatus"] = items.Count > 0 ? "update-available" : "up-to-date";
        if (!string.IsNullOrWhiteSpace(pveLatest))
        {
            target.ExtendedProperties["firmwareLatestVersion"] = pveLatest;
        }

        if (items.Count > 0)
        {
            target.ExtendedProperties["firmwarePendingItems"] = string.Join("\n", items.Take(20));
            target.ExtendedProperties["firmwareUpdateSummary"] = $"{items.Count} APT package update(s): " + string.Join(", ", items.Take(4));
        }
        else
        {
            target.ExtendedProperties["firmwareUpdateSummary"] = "All Proxmox APT packages are up to date";
        }
    }

    public static List<ProxmoxGuestInfo> ParseGuestList(string json, string type, string node)
    {
        var list = new List<ProxmoxGuestInfo>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var el in arr.EnumerateArray())
        {
            if (!TryGetLong(el, "vmid", out var vmid) || vmid <= 0)
            {
                continue;
            }

            var name = TryGetString(el, "name", out var n) ? n : $"{type}-{vmid}";
            var status = TryGetString(el, "status", out var s) ? s : "unknown";
            list.Add(new ProxmoxGuestInfo
            {
                Vmid = (int)vmid,
                Name = name,
                Type = type,
                Node = node,
                Status = status
            });
        }

        return list;
    }

    public static void ParseGuestConfig(string json, ProxmoxGuestInfo guest)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var lines = new List<string>();
        foreach (var prop in data.EnumerateObject().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (prop.Name.Equals("digest", StringComparison.OrdinalIgnoreCase))
            {
                continue; // skip volatile digest so backup diffs stay clean
            }

            var val = prop.Value.ValueKind == JsonValueKind.String
                ? (prop.Value.GetString() ?? string.Empty)
                : prop.Value.ToString();
            lines.Add($"{prop.Name}: {val}");

            if (prop.Name.Equals("hostname", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(guest.Name))
            {
                guest.Name = val;
            }

            if (prop.Name.StartsWith("net", StringComparison.OrdinalIgnoreCase) && prop.Name.Length <= 5)
            {
                var nicNameMatch = NicNameRegex().Match(val);
                var nic = new ProxmoxGuestNic
                {
                    Name = nicNameMatch.Success ? nicNameMatch.Groups[1].Value : prop.Name
                };

                foreach (Match m in MacRegex().Matches(val))
                {
                    var mac = m.Groups[1].Value.ToUpperInvariant();
                    nic.MacAddress ??= mac;
                    if (!guest.MacAddresses.Contains(mac, StringComparer.OrdinalIgnoreCase))
                    {
                        guest.MacAddresses.Add(mac);
                    }
                }

                var brMatch = BridgeRegex().Match(val);
                if (brMatch.Success)
                {
                    nic.Bridge = brMatch.Groups[1].Value;
                    if (!guest.Bridges.Contains(nic.Bridge, StringComparer.OrdinalIgnoreCase))
                    {
                        guest.Bridges.Add(nic.Bridge);
                    }
                }

                var vlanMatch = VlanTagRegex().Match(val);
                if (vlanMatch.Success && int.TryParse(vlanMatch.Groups[1].Value, out var vid))
                {
                    nic.VlanId = vid;
                    if (!guest.VlanIds.Contains(vid))
                    {
                        guest.VlanIds.Add(vid);
                    }
                }

                var trunksMatch = TrunksRegex().Match(val);
                if (trunksMatch.Success)
                {
                    foreach (var trunkVid in ExpandVlanSpec(trunksMatch.Groups[1].Value, maxCount: 256))
                    {
                        if (!nic.TrunkVlans.Contains(trunkVid))
                        {
                            nic.TrunkVlans.Add(trunkVid);
                        }

                        if (!guest.VlanIds.Contains(trunkVid))
                        {
                            guest.VlanIds.Add(trunkVid);
                        }
                    }
                }

                var ipMatch = StaticIpRegex().Match(val);
                if (ipMatch.Success)
                {
                    nic.IpAddress = ipMatch.Groups[1].Value;
                    if (!guest.IpAddresses.Contains(nic.IpAddress, StringComparer.OrdinalIgnoreCase))
                    {
                        guest.IpAddresses.Add(nic.IpAddress);
                    }
                }

                nic.LinkDown = LinkDownRegex().IsMatch(val);

                guest.Nics.Add(nic);
            }
        }

        guest.ConfigText = string.Join("\n", lines);
    }

    public static void ParseQemuAgentInterfaces(string json, ProxmoxGuestInfo guest)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("result", out var resultArr) ||
            resultArr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var iface in resultArr.EnumerateArray())
        {
            string? normMac = null;
            if (TryGetString(iface, "hardware-address", out var mac))
            {
                var norm = mac.ToUpperInvariant();
                if (norm != "00:00:00:00:00:00")
                {
                    normMac = norm;
                    if (!guest.MacAddresses.Contains(norm, StringComparer.OrdinalIgnoreCase))
                    {
                        guest.MacAddresses.Add(norm);
                    }
                }
            }

            if (iface.TryGetProperty("ip-addresses", out var ips) && ips.ValueKind == JsonValueKind.Array)
            {
                foreach (var ipObj in ips.EnumerateArray())
                {
                    if (TryGetString(ipObj, "ip-address-type", out var ipType) &&
                        ipType.Equals("ipv4", StringComparison.OrdinalIgnoreCase) &&
                        TryGetString(ipObj, "ip-address", out var ip) &&
                        !ip.StartsWith("127.", StringComparison.Ordinal))
                    {
                        if (!guest.IpAddresses.Contains(ip, StringComparer.OrdinalIgnoreCase))
                        {
                            guest.IpAddresses.Add(ip);
                        }

                        if (!string.IsNullOrWhiteSpace(normMac))
                        {
                            var matchedNic = guest.Nics.FirstOrDefault(n =>
                                !string.IsNullOrWhiteSpace(n.MacAddress) &&
                                n.MacAddress.Equals(normMac, StringComparison.OrdinalIgnoreCase) &&
                                string.IsNullOrWhiteSpace(n.IpAddress));
                            if (matchedNic is not null)
                            {
                                matchedNic.IpAddress = ip;
                            }
                        }
                    }
                }
            }
        }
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

        return double.TryParse(p.ToString(), CultureInfo.InvariantCulture, out value);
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
