using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Netwerk.Core;
using Netwerk.Dashboard;
using Netwerk.Dashboard.Services;

namespace Netwerk.Host;

public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();

        var configPath = ResolveConfigPath(args);
        var config = LoadConfig(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            foreach (var err in errors)
            {
                Console.Error.WriteLine($"[Config Error] {err}");
            }

            return 1;
        }

        var dataDir = Path.IsPathRooted(config.Server.DataDirectory)
            ? config.Server.DataDirectory
            : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(configPath) ?? Directory.GetCurrentDirectory(), config.Server.DataDirectory));

        Log.Info("Host", $"Starting Netwerk v{DashboardServer.AppVersion} (config: {configPath}, data: {dataDir})");

        var app = DashboardServer.BuildApp(config, configPath, dataDir);
        var data = app.Services.GetRequiredService<DashboardDataService>();

        if (config.TestingSeed.Enabled)
        {
            SeedTestSimulators(config.TestingSeed, data);
        }

        var pollLoop = RunPeriodicLoopAsync(
            "Poller",
            () => TimeSpan.FromSeconds(Math.Max(5, config.Polling.DefaultPollIntervalSeconds)),
            () => data.PollAllDevicesAsync(cts.Token),
            runImmediately: true,
            cts.Token);

        var testLoop = RunPeriodicLoopAsync(
            "TestScheduler",
            () => TimeSpan.FromSeconds(Math.Max(5, config.Polling.TestSchedulerTickSeconds)),
            () => data.RunDueScheduledTestsAsync(cts.Token),
            runImmediately: false,
            cts.Token);

        var backupLoop = RunPeriodicLoopAsync(
            "BackupScheduler",
            () => TimeSpan.FromMinutes(Math.Max(5, config.Polling.BackupIntervalMinutes)),
            () => data.CaptureAllBackupsAsync(cts.Token),
            runImmediately: false,
            cts.Token);

        var crawlLoop = RunPeriodicLoopAsync(
            "AutoCrawl",
            () => TimeSpan.FromMinutes(Math.Max(5, config.Polling.AutoCrawlIntervalMinutes)),
            async () =>
            {
                if (config.Polling.AutoCrawlEnabled)
                {
                    await data.RunAutoCrawlAsync("auto-crawl", cts.Token);
                }
            },
            runImmediately: config.Polling.AutoCrawlEnabled,
            cts.Token);

        try
        {
            await app.RunAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            Log.Info("Host", "Netwerk shutting down cleanly.");
        }

        await Task.WhenAll(pollLoop, testLoop, backupLoop, crawlLoop);
        return 0;
    }

    private static string ResolveConfigPath(string[] args)
    {
        if (args.Length > 0 && File.Exists(args[0]))
        {
            return Path.GetFullPath(args[0]);
        }

        var envPath = Environment.GetEnvironmentVariable("NETWERK_CONFIG");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "netwerk.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        var cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), "netwerk.json");
        if (File.Exists(cwdCandidate))
        {
            return cwdCandidate;
        }

        var example = Path.Combine(Directory.GetCurrentDirectory(), "netwerk.example.json");
        return File.Exists(example) ? example : cwdCandidate;
    }

    private static NetwerkConfig LoadConfig(string path)
    {
        if (!File.Exists(path))
        {
            Log.Warning("Host", $"Config file '{path}' not found; using defaults.");
            return new NetwerkConfig();
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<NetwerkConfig>(json, JsonOptions) ?? new NetwerkConfig();
    }

    private static void SeedTestSimulators(TestingSeedConfig seed, DashboardDataService data)
    {
        if (data.Inventory.GetDevices().Count > 0)
        {
            return;
        }

        Log.Info("Seed", "Seeding deterministic test simulators into SQLite inventory...");
        var cred = data.Inventory.UpsertCredentialProfile(new CredentialProfile
        {
            Id = "cred-sim-default",
            Name = "Simulator Lab Creds",
            Protocol = "snmp+ssh",
            SnmpCommunity = "public",
            SshUsername = "admin",
            SshPassword = "netwerk-sim-password"
        });

        data.Inventory.UpsertDevice(new ManagedDevice
        {
            Id = "dev-mikrotik-core",
            Name = "CRS326-Core",
            Host = seed.SnmpSimHost,
            SnmpPort = seed.SnmpSimPort,
            DriverType = "snmp",
            VendorProfile = "mikrotik-routeros",
            CredentialProfileId = cred.Id,
            Site = "Lab-HQ",
            Tags = ["mikrotik", "core", "switch"]
        });

        data.Inventory.UpsertDevice(new ManagedDevice
        {
            Id = "dev-mikrotik-edge",
            Name = "RB5009-Edge",
            Host = seed.SshSimHost,
            SshPort = seed.SshSimPort,
            DriverType = "ssh",
            VendorProfile = "mikrotik-routeros",
            CredentialProfileId = cred.Id,
            Site = "Lab-HQ",
            Tags = ["mikrotik", "edge", "router"]
        });

        data.Tests.UpsertDefinition(new NetworkTestDefinition
        {
            Id = "test-edge-ssh-ping",
            Name = "Edge Router -> Core Reachability",
            TestType = "ssh-ping",
            Source = "dev-mikrotik-edge",
            Target = "10.10.0.1",
            IntervalSeconds = 30,
            MaxLatencyMs = 50,
            Enabled = true
        });
    }

    private static async Task RunPeriodicLoopAsync(
        string name,
        Func<TimeSpan> getInterval,
        Func<Task> action,
        bool runImmediately,
        CancellationToken ct)
    {
        if (runImmediately)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(name, $"Initial cycle error: {ex.Message}");
            }
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var delay = getInterval();
                if (delay < TimeSpan.FromSeconds(1))
                {
                    delay = TimeSpan.FromSeconds(1);
                }

                await Task.Delay(delay, ct);

                try
                {
                    await action();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning(name, $"Cycle error: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown
        }
    }
}
