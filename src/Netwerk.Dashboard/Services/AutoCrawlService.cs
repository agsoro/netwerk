using Netwerk.Core;
using Netwerk.Drivers;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    private readonly SemaphoreSlim _autoCrawlLock = new(1, 1);

    public async Task<AutoCrawlResultDto> RunAutoCrawlAsync(
        string actor,
        CancellationToken ct,
        IReadOnlyList<string>? explicitSubnets = null,
        bool autoAddDevices = true,
        string? snmpCommunity = null)
    {
        if (!await _autoCrawlLock.WaitAsync(0, ct))
        {
            throw new InvalidOperationException("An auto-crawl is already in progress.");
        }

        try
        {
            var subnets = CollectKnownPrivateSubnets(explicitSubnets);
            var result = new AutoCrawlResultDto
            {
                SubnetsScanned = subnets
            };

            if (subnets.Count == 0)
            {
                Log.Info("AutoCrawl", "No RFC 1918 private subnets found to crawl.");
                return result;
            }

            var creds = _inventory.GetCredentialProfiles();
            var effectiveCommunity = !string.IsNullOrWhiteSpace(snmpCommunity)
                ? snmpCommunity
                : (creds.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.SnmpCommunity))?.SnmpCommunity ?? "public");

            var existingDevices = _inventory.GetDevices();
            var deviceStates = GetDeviceStates();
            var knownHostIps = existingDevices
                .Select(d => d.Host)
                .Concat(deviceStates.SelectMany(s => s.IpAddresses.Select(ip => ip.IpAddress)))
                .Concat(deviceStates.SelectMany(s => s.ProxmoxGuests.SelectMany(g => g.IpAddresses)))
                .Where(ip => !string.IsNullOrWhiteSpace(ip))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Also treat any fleet ARP/DHCP IP belonging to a known Proxmox guest MAC as already managed
            // so multi-VLAN VMs are not re-added as separate ping hosts during subnet crawls.
            var proxmoxGuestMacs = deviceStates
                .SelectMany(s => s.ProxmoxGuests)
                .SelectMany(g => g.MacAddresses)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (proxmoxGuestMacs.Count > 0)
            {
                foreach (var st in deviceStates)
                {
                    foreach (var arp in st.ArpTable)
                    {
                        if (!string.IsNullOrWhiteSpace(arp.IpAddress) &&
                            !string.IsNullOrWhiteSpace(arp.MacAddress) &&
                            proxmoxGuestMacs.Contains(arp.MacAddress))
                        {
                            knownHostIps.Add(arp.IpAddress);
                        }
                    }

                    foreach (var dhcp in st.DhcpHosts)
                    {
                        if (!string.IsNullOrWhiteSpace(dhcp.IpAddress) &&
                            !string.IsNullOrWhiteSpace(dhcp.MacAddress) &&
                            proxmoxGuestMacs.Contains(dhcp.MacAddress))
                        {
                            knownHostIps.Add(dhcp.IpAddress);
                        }
                    }
                }
            }

            var newlyAddedIds = new List<string>();

            foreach (var cidr in subnets)
            {
                ct.ThrowIfCancellationRequested();
                Log.Info("AutoCrawl", $"Crawling private subnet {cidr}...");

                IReadOnlyList<DiscoveredHostDto> hosts;
                try
                {
                    hosts = await _scanner.ScanCidrAsync(cidr, knownHostIps, ct, effectiveCommunity);
                }
                catch (Exception ex)
                {
                    Log.Warning("AutoCrawl", $"Skipping {cidr}: {ex.Message}");
                    continue;
                }

                result.HostsDiscovered += hosts.Count;

                if (!autoAddDevices)
                {
                    continue;
                }

                foreach (var h in hosts)
                {
                    if (h.AlreadyManaged)
                    {
                        // Auto-upgrade previously discovered generic-posix hosts when a concrete vendor is now fingerprinted
                        var existing = existingDevices.FirstOrDefault(d => d.Host.Equals(h.IpAddress, StringComparison.OrdinalIgnoreCase));
                        if (existing is not null &&
                            existing.VendorProfile.Equals("generic-posix", StringComparison.OrdinalIgnoreCase) &&
                            !h.SuggestedVendor.Equals("generic-posix", StringComparison.OrdinalIgnoreCase))
                        {
                            existing.VendorProfile = h.SuggestedVendor;
                            if (existing.Name.Equals($"host-{h.IpAddress}", StringComparison.OrdinalIgnoreCase))
                            {
                                existing.Name = BuildDiscoveredDeviceName(h);
                            }

                            if (existing.DriverType.Equals("ping", StringComparison.OrdinalIgnoreCase) &&
                                !h.SuggestedDriver.Equals("ping", StringComparison.OrdinalIgnoreCase))
                            {
                                existing.DriverType = h.SuggestedDriver;
                            }

                            AddVendorTags(existing.Tags, h);
                            if (string.IsNullOrWhiteSpace(existing.Notes) || existing.Notes.StartsWith("Auto-crawled from ", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!string.IsNullOrWhiteSpace(h.SysDescr))
                                {
                                    existing.Notes = h.SysDescr;
                                }
                            }

                            _inventory.UpsertDevice(existing);
                            newlyAddedIds.Add(existing.Id);
                        }

                        continue;
                    }

                    if (!knownHostIps.Add(h.IpAddress))
                    {
                        continue;
                    }

                    var matchedCred = SelectBestCredentialProfile(h, creds);
                    var effectiveDriver = h.SuggestedDriver;
                    if ((effectiveDriver.Equals("ssh", StringComparison.OrdinalIgnoreCase) ||
                         effectiveDriver.Equals("snmp+ssh", StringComparison.OrdinalIgnoreCase)) &&
                        !SshCliDriver.HasSshCredentials(matchedCred))
                    {
                        effectiveDriver = h.SnmpOpen ? "snmp" : "ping";
                    }

                    var deviceName = BuildDiscoveredDeviceName(h);

                    var tags = new List<string> { "auto-crawled" };
                    AddVendorTags(tags, h);

                    var device = new ManagedDevice
                    {
                        Name = deviceName,
                        Host = h.IpAddress,
                        DriverType = effectiveDriver,
                        VendorProfile = h.SuggestedVendor,
                        SnmpPort = 161,
                        SshPort = h.ProxmoxDetected ? (h.HttpsPort ?? 8006) : (h.OpnsenseDetected ? (h.HttpsPort ?? 443) : 22),
                        CredentialProfileId = matchedCred?.Id,
                        Site = "auto-discovered",
                        Tags = tags,
                        Enabled = true,
                        Notes = !string.IsNullOrWhiteSpace(h.SysDescr) ? h.SysDescr : $"Auto-crawled from {cidr}"
                    };

                    var saved = _inventory.UpsertDevice(device);
                    newlyAddedIds.Add(saved.Id);
                    result.AddedDeviceNames.Add(saved.Name);
                    result.DevicesAdded++;
                }
            }

            // Immediately poll newly added devices so their IPs, VLANs, MACs, ARP, and Neighbors populate Networks & Topology.
            if (newlyAddedIds.Count > 0)
            {
                var polledCount = 0;
                using var sem = new SemaphoreSlim(6);
                var pollTasks = newlyAddedIds.Select(async id =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        await PollDeviceAsync(id, ct);
                        Interlocked.Increment(ref polledCount);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("AutoCrawl", $"Initial poll failed for {id}: {ex.Message}");
                    }
                    finally
                    {
                        sem.Release();
                    }
                });

                await Task.WhenAll(pollTasks);
                result.DevicesPolled = polledCount;
            }

            result.CompletedAt = DateTimeOffset.UtcNow;
            var summary = $"Crawled {result.SubnetsScanned.Count} subnet(s): {result.HostsDiscovered} host(s) found, {result.DevicesAdded} added, {result.DevicesPolled} polled";
            Log.Info("AutoCrawl", summary);
            _audit.Record(actor, "auto_crawl", string.Join(", ", result.SubnetsScanned), summary, true);
            _sse.Broadcast("heartbeat", GetHeartbeat());

            return result;
        }
        finally
        {
            _autoCrawlLock.Release();
        }
    }

    public List<string> CollectKnownPrivateSubnets(IReadOnlyList<string>? explicitSubnets = null)
    {
        var cidrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (explicitSubnets is { Count: > 0 })
        {
            foreach (var raw in explicitSubnets)
            {
                if (NetworkScanService.IsPrivateIpv4Cidr(raw))
                {
                    cidrs.Add(NormalizeSubnetForScan(raw));
                }
            }
        }
        else
        {
            // 1. All detected private networks from routers, switches, firewalls, and ARP
            foreach (var net in GetNetworksOverview().Networks)
            {
                if (NetworkScanService.IsPrivateIpv4Cidr(net.Cidr))
                {
                    cidrs.Add(NormalizeSubnetForScan(net.Cidr));
                }
            }

            // 2. Local Netwerk host's own active RFC 1918 NIC subnets
            foreach (var localCidr in NetworkScanService.GetLocalPrivateSubnets())
            {
                if (NetworkScanService.IsPrivateIpv4Cidr(localCidr))
                {
                    cidrs.Add(NormalizeSubnetForScan(localCidr));
                }
            }
        }

        // Cap at 8 subnets per crawl run to stay fast and predictable
        return cidrs.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).Take(8).ToList();
    }

    private static string NormalizeSubnetForScan(string cidr)
    {
        var parts = cidr.Split('/');
        if (parts.Length == 2 && int.TryParse(parts[1], out var prefix) && prefix < 24)
        {
            return $"{parts[0]}/24";
        }

        return cidr;
    }

    private static string BuildDiscoveredDeviceName(DiscoveredHostDto h)
    {
        if (!string.IsNullOrWhiteSpace(h.Hostname))
        {
            return h.Hostname;
        }

        if (h.ProxmoxDetected)
        {
            return $"proxmox-{h.IpAddress}";
        }

        if (h.OpnsenseDetected)
        {
            return $"opnsense-{h.IpAddress}";
        }

        if (h.WinBoxOpen)
        {
            return $"mikrotik-{h.IpAddress}";
        }

        if (h.SuggestedVendor.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(h.SysDescr))
            {
                var parenIdx = h.SysDescr.IndexOf(" (", StringComparison.Ordinal);
                var cleanModel = (parenIdx > 0 ? h.SysDescr[..parenIdx] : h.SysDescr).Trim();
                if (!string.IsNullOrWhiteSpace(cleanModel) && !cleanModel.Equals("AVM FRITZ!Box", StringComparison.OrdinalIgnoreCase))
                {
                    return cleanModel;
                }
            }

            return $"fritzbox-{h.IpAddress}";
        }

        if (h.SuggestedVendor.Equals("zyxel-ap", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(h.SysDescr) &&
                h.SysDescr.StartsWith("Zyxel ", StringComparison.OrdinalIgnoreCase) &&
                !h.SysDescr.Equals("Zyxel Access Point", StringComparison.OrdinalIgnoreCase))
            {
                return h.SysDescr["Zyxel ".Length..].Trim();
            }

            return $"zyxel-{h.IpAddress}";
        }

        if (h.SuggestedVendor.Equals("netgear", StringComparison.OrdinalIgnoreCase))
        {
            return $"netgear-{h.IpAddress}";
        }

        return $"host-{h.IpAddress}";
    }

    private static void AddVendorTags(List<string> tags, DiscoveredHostDto h)
    {
        void AddUnique(string tag)
        {
            if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(tag);
            }
        }

        if (h.SuggestedVendor.Equals("mikrotik-routeros", StringComparison.OrdinalIgnoreCase))
        {
            AddUnique("mikrotik");
        }
        else if (h.SuggestedVendor.Equals("opnsense", StringComparison.OrdinalIgnoreCase) || h.OpnsenseDetected)
        {
            AddUnique("opnsense");
        }
        else if (h.SuggestedVendor.Equals("proxmox", StringComparison.OrdinalIgnoreCase) || h.ProxmoxDetected)
        {
            AddUnique("proxmox");
        }
        else if (h.SuggestedVendor.Equals("netgear", StringComparison.OrdinalIgnoreCase))
        {
            AddUnique("netgear");
        }
        else if (h.SuggestedVendor.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase))
        {
            AddUnique("fritzbox");
            AddUnique((h.SysDescr?.Contains("Repeater", StringComparison.OrdinalIgnoreCase) ?? false) ? "ap" : "router");
        }
        else if (h.SuggestedVendor.Equals("zyxel-ap", StringComparison.OrdinalIgnoreCase))
        {
            AddUnique("zyxel");
            AddUnique("ap");
        }
    }

    private static CredentialProfile? SelectBestCredentialProfile(DiscoveredHostDto host, IReadOnlyList<CredentialProfile> creds)
    {
        if (creds.Count == 0)
        {
            return null;
        }

        if (host.ProxmoxDetected)
        {
            return creds.FirstOrDefault(c => c.Protocol.Equals("proxmox-api", StringComparison.OrdinalIgnoreCase));
        }

        if (host.OpnsenseDetected)
        {
            return creds.FirstOrDefault(c => c.Protocol.Equals("opnsense-api", StringComparison.OrdinalIgnoreCase));
        }

        if (host.SuggestedVendor.Equals("generic-posix", StringComparison.OrdinalIgnoreCase))
        {
            return host.SnmpOpen
                ? creds.FirstOrDefault(c => c.Protocol.StartsWith("snmp", StringComparison.OrdinalIgnoreCase))
                : null;
        }

        return host.SuggestedDriver.ToLowerInvariant() switch
        {
            "snmp+ssh" => creds.FirstOrDefault(c => c.Protocol.Equals("snmpv3+ssh", StringComparison.OrdinalIgnoreCase) || c.Protocol.Equals("snmp+ssh", StringComparison.OrdinalIgnoreCase))
                          ?? creds.FirstOrDefault(c => c.Protocol.StartsWith("snmp", StringComparison.OrdinalIgnoreCase))
                          ?? creds.FirstOrDefault(c => c.Protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase)),
            "snmp" => creds.FirstOrDefault(c => c.Protocol.StartsWith("snmp", StringComparison.OrdinalIgnoreCase)),
            "ssh" => creds.FirstOrDefault(c => c.Protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase))
                     ?? creds.FirstOrDefault(c => c.Protocol.Equals("snmpv3+ssh", StringComparison.OrdinalIgnoreCase) || c.Protocol.Equals("snmp+ssh", StringComparison.OrdinalIgnoreCase)),
            _ => null
        };
    }
}
