using System.Diagnostics;
using System.Text;
using Netwerk.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Netwerk.Drivers;

public sealed class SshCliDriver : INetworkDeviceDriver, IConfigBackupDriver, INetworkDiagnosticDriver
{
    private readonly IVendorCliProfile _profile;

    public string DriverName => $"ssh:{_profile.ProfileName}";
    public bool IsBusy { get; private set; }

    public SshCliDriver(IVendorCliProfile profile)
    {
        _profile = profile;
    }

    public DriverCapabilities GetCapabilities() => new(
        SupportsPolling: true,
        SupportsInterfaces: !string.IsNullOrWhiteSpace(_profile.InterfacesCommand),
        SupportsVlans: true,
        SupportsNeighbors: true,
        SupportsConfigBackup: true,
        SupportsDiagnostics: true,
        SupportsWriteBack: false);

    public static bool HasSshCredentials(CredentialProfile? credentials) =>
        credentials is not null &&
        (!string.IsNullOrWhiteSpace(credentials.SshPrivateKeyPem) ||
         !string.IsNullOrEmpty(credentials.SshPassword));

    public async Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        if (!HasSshCredentials(credentials))
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = "SSH polling skipped: no SSH credentials configured for this device.",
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
            return await Task.Run(() =>
            {
                using var client = CreateClient(device, credentials);
                client.Connect();
                sw.Stop();

                using var shell = _profile.PreferInteractiveShell ? OpenInteractiveShell(client) : null;

                var result = new DevicePollResult
                {
                    DeviceId = device.Id,
                    IsOnline = true,
                    LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                    PolledAt = DateTimeOffset.UtcNow
                };

                var identityOut = ExecuteSafe(client, shell, _profile.IdentityCommand);
                _profile.ParseIdentity(identityOut, result);

                var sysOut = Execute(client, shell, _profile.SystemInfoCommand);
                _profile.ParseSystemInfo(sysOut, result);

                var fwUpdateOut = ExecuteSafe(client, shell, _profile.FirmwareUpdateCommand);
                _profile.ParseFirmwareUpdate(fwUpdateOut, result);

                var ifOut = ExecuteSafe(client, shell, _profile.InterfacesCommand);
                result.Interfaces = _profile.ParseInterfaces(ifOut);

                var extraOut = ExecuteSafe(client, shell, _profile.ExtraTelemetryCommand);
                _profile.ParseExtraTelemetry(extraOut, result);

                var vlanOut = ExecuteSafe(client, shell, _profile.BridgeVlanCommand);
                var portOut = ExecuteSafe(client, shell, _profile.BridgePortCommand);
                result.Vlans = _profile.ParseVlans(device.Id, result.ReportedName ?? device.Name, vlanOut, portOut);

                var vlanIfOut = ExecuteSafe(client, shell, _profile.VlanInterfaceCommand);
                var vlanNames = _profile.ParseVlanNames(vlanIfOut);
                foreach (var m in result.Vlans)
                {
                    if ((string.IsNullOrWhiteSpace(m.VlanName) || m.VlanName.Equals($"VLAN {m.VlanId}", StringComparison.OrdinalIgnoreCase)) &&
                        vlanNames.TryGetValue(m.VlanId, out var realName))
                    {
                        m.VlanName = realName;
                    }
                }

                var neighborOut = ExecuteSafe(client, shell, _profile.NeighborsCommand);
                result.Neighbors = _profile.ParseNeighbors(device.Id, neighborOut);

                var macOut = ExecuteSafe(client, shell, _profile.MacTableCommand);
                result.MacTable = _profile.ParseMacTable(macOut);

                var arpOut = ExecuteSafe(client, shell, _profile.ArpTableCommand);
                result.ArpTable = _profile.ParseArpTable(arpOut);

                var ipOut = ExecuteSafe(client, shell, _profile.IpAddressCommand);
                result.IpAddresses = _profile.ParseIpAddresses(ipOut);

                client.Disconnect();
                return result;
            }, cancellationToken);
        }
        catch (SshAuthenticationException ex)
        {
            sw.Stop();
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = true,
                LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Error = $"SSH authentication failed: {ex.Message}",
                ExtendedProperties = new Dictionary<string, string>
                {
                    ["authStatus"] = "permission_denied",
                    ["authError"] = ex.Message
                },
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = $"SSH poll failed: {ex.Message}",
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
        if (!HasSshCredentials(credentials))
        {
            throw new InvalidOperationException("SSH backup skipped: no SSH credentials configured for this device.");
        }

        return await Task.Run(() =>
        {
            using var client = CreateClient(device, credentials);
            client.Connect();
            using var shell = _profile.PreferInteractiveShell ? OpenInteractiveShell(client) : null;
            var output = Execute(client, shell, _profile.ExportConfigCommand);
            client.Disconnect();
            return output;
        }, cancellationToken);
    }

    public Task<DeviceChangeResult> RestoreConfigAsync(ManagedDevice device, CredentialProfile? credentials, string configContent, CancellationToken cancellationToken) =>
        Task.FromResult(new DeviceChangeResult(false, "Config restore is disabled in v1 (read-only mode)."));

    public async Task<NetworkTestResult> RunDiagnosticAsync(ManagedDevice device, CredentialProfile? credentials, DiagnosticRequest request, CancellationToken cancellationToken)
    {
        if (!HasSshCredentials(credentials))
        {
            return new NetworkTestResult
            {
                TestName = $"{device.Name} -> {request.Target}",
                TestType = "ssh-ping",
                Source = device.Id,
                Target = request.Target,
                Success = false,
                PacketLossPercent = 100,
                Summary = "SSH diagnostic skipped: no SSH credentials configured for this device.",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }

        try
        {
            return await Task.Run(() =>
            {
                using var client = CreateClient(device, credentials);
                client.Connect();
                using var shell = _profile.PreferInteractiveShell ? OpenInteractiveShell(client) : null;
                var cmd = _profile.BuildPingCommand(request.Target, request.Count);
                var output = Execute(client, shell, cmd);
                client.Disconnect();

                var (success, avgMs, loss, summary) = _profile.ParsePingOutput(output);
                return new NetworkTestResult
                {
                    TestName = $"{device.Name} -> {request.Target}",
                    TestType = "ssh-ping",
                    Source = device.Id,
                    Target = request.Target,
                    Success = success,
                    LatencyMs = avgMs,
                    PacketLossPercent = loss,
                    Summary = summary,
                    RawOutput = output,
                    ExecutedAt = DateTimeOffset.UtcNow
                };
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            return new NetworkTestResult
            {
                TestName = $"{device.Name} -> {request.Target}",
                TestType = "ssh-ping",
                Source = device.Id,
                Target = request.Target,
                Success = false,
                PacketLossPercent = 100,
                Summary = $"SSH diagnostic error: {ex.Message}",
                ExecutedAt = DateTimeOffset.UtcNow
            };
        }
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>
        {
            ["driver"] = DriverName,
            ["sshPort"] = (device.SshPort ?? 22).ToString()
        });

    private static SshClient CreateClient(ManagedDevice device, CredentialProfile? credentials)
    {
        var port = device.SshPort ?? 22;
        var user = string.IsNullOrWhiteSpace(credentials?.SshUsername) ? "admin" : credentials.SshUsername;
        var authMethods = new List<AuthenticationMethod>();

        if (!string.IsNullOrWhiteSpace(credentials?.SshPrivateKeyPem))
        {
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(credentials.SshPrivateKeyPem));
            authMethods.Add(new PrivateKeyAuthenticationMethod(user, new PrivateKeyFile(keyStream)));
        }

        if (!string.IsNullOrEmpty(credentials?.SshPassword))
        {
            var password = credentials.SshPassword;
            authMethods.Add(new PasswordAuthenticationMethod(user, password));

            var kbdAuth = new KeyboardInteractiveAuthenticationMethod(user);
            kbdAuth.AuthenticationPrompt += (_, args) =>
            {
                foreach (var prompt in args.Prompts)
                {
                    prompt.Response = password;
                }
            };
            authMethods.Add(kbdAuth);
        }

        if (authMethods.Count == 0)
        {
            throw new InvalidOperationException("No SSH authentication credentials configured.");
        }

        var connInfo = new ConnectionInfo(device.Host, port, user, [.. authMethods])
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        return new SshClient(connInfo);
    }

    private static ShellStream? OpenInteractiveShell(SshClient client)
    {
        try
        {
            var shell = client.CreateShellStream("vt100", 200, 60, 800, 600, 65536);
            ReadUntilPrompt(shell, TimeSpan.FromSeconds(4));
            return shell;
        }
        catch
        {
            return null;
        }
    }

    private static string Execute(SshClient client, ShellStream? shell, string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return string.Empty;
        }

        var lines = command.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (shell is not null)
        {
            var sb = new StringBuilder();
            foreach (var line in lines)
            {
                shell.WriteLine(line);
                var chunk = ReadUntilPrompt(shell, TimeSpan.FromSeconds(8));
                sb.AppendLine(StripEchoAndPrompt(chunk, line));
            }

            return sb.ToString();
        }

        if (lines.Length == 1)
        {
            return RunCommand(client, lines[0]);
        }

        var combined = new StringBuilder();
        foreach (var line in lines)
        {
            try
            {
                combined.AppendLine(RunCommand(client, line));
            }
            catch
            {
                // Continue executing remaining optional subcommands
            }
        }

        return combined.ToString();
    }

    private static string ExecuteSafe(SshClient client, ShellStream? shell, string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return string.Empty;
        }

        try
        {
            return Execute(client, shell, command);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadUntilPrompt(ShellStream shell, TimeSpan timeout)
    {
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        var lastDataAt = sw.Elapsed;

        while (sw.Elapsed < timeout)
        {
            if (shell.DataAvailable)
            {
                var chunk = shell.Read();
                if (!string.IsNullOrEmpty(chunk))
                {
                    sb.Append(chunk);
                    lastDataAt = sw.Elapsed;

                    // Handle interactive CLI pagination ("--More--" / "Press any key")
                    if (chunk.Contains("--More--", StringComparison.OrdinalIgnoreCase) ||
                        chunk.Contains("-- More --", StringComparison.OrdinalIgnoreCase) ||
                        chunk.Contains("Press any key", StringComparison.OrdinalIgnoreCase))
                    {
                        shell.Write(" ");
                        continue;
                    }
                }
            }
            else
            {
                var current = sb.ToString().TrimEnd();
                if (current.Length > 0 &&
                    (current.EndsWith('>') || current.EndsWith('#') || current.EndsWith('$')) &&
                    sw.Elapsed - lastDataAt >= TimeSpan.FromMilliseconds(180))
                {
                    break;
                }

                if (sb.Length > 0 && sw.Elapsed - lastDataAt >= TimeSpan.FromMilliseconds(900))
                {
                    break;
                }

                Thread.Sleep(35);
            }
        }

        return sb.ToString();
    }

    private static string StripEchoAndPrompt(string raw, string command)
    {
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 0 && lines[0].Trim().Equals(command.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0)
        {
            var last = lines[^1].Trim();
            if (string.IsNullOrEmpty(last) || last.EndsWith('>') || last.EndsWith('#'))
            {
                lines.RemoveAt(lines.Count - 1);
            }
            else
            {
                break;
            }
        }

        return string.Join('\n', lines);
    }

    private static string RunCommand(SshClient client, string command)
    {
        using var cmd = client.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(15);
        return cmd.Execute();
    }
}
