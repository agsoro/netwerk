using Netwerk.Core;
using Netwerk.Storage;
using Xunit;

namespace Netwerk.Storage.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _tempDir;

    public StorageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "netwerk-tests-" + Guid.NewGuid().ToString("N")[..8]);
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
            // Ignore SQLite file lock cleanup on Windows
        }
    }

    [Fact]
    public void AlarmStore_StateMachineAndDeduplication()
    {
        var store = new AlarmStore(Path.Combine(_tempDir, "alarms.db"));
        var first = store.Raise("dev-1", "device_down", "critical", "Device unreachable");
        var second = store.Raise("dev-1", "device_down", "critical", "Still unreachable");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(AlarmStates.ActiveUnack, second.State);
        Assert.Equal(1, store.GetActiveCount());

        Assert.True(store.Acknowledge(first.Id, "admin"));
        var acked = store.GetAlarms(includeCleared: false).Single();
        Assert.Equal(AlarmStates.ActiveAck, acked.State);
        Assert.Equal("admin", acked.AcknowledgedBy);

        Assert.Equal(1, store.Clear("dev-1", "device_down"));
        Assert.Equal(0, store.GetActiveCount());
    }

    [Fact]
    public void ConfigBackupStore_DeduplicatesUnchangedAndComputesDiff()
    {
        var store = new ConfigBackupStore(Path.Combine(_tempDir, "backups.db"));
        var (s1, changed1) = store.SaveBackupIfChanged("dev-1", "CRS326", "/system identity set name=CRS326\n/ip address add address=10.0.0.1/24", "admin");
        var (s2, changed2) = store.SaveBackupIfChanged("dev-1", "CRS326", "/system identity set name=CRS326\r\n/ip address add address=10.0.0.1/24", "scheduler");
        var (s3, changed3) = store.SaveBackupIfChanged("dev-1", "CRS326", "/system identity set name=CRS326-Core\n/ip address add address=10.0.0.1/24", "scheduler");

        Assert.True(changed1);
        Assert.False(changed2);
        Assert.Equal(s1.Id, s2.Id);
        Assert.True(changed3);
        Assert.NotEqual(s1.Id, s3.Id);

        var diff = ConfigBackupStore.ComputeDiff(s1.Content, s3.Content);
        Assert.Contains(diff, d => d.Kind == "removed" && d.LeftText.Contains("CRS326"));
        Assert.Contains(diff, d => d.Kind == "added" && d.RightText.Contains("CRS326-Core"));

        // Volatile MikroTik export timestamp headers must not trigger false drift.
        var (m1, mChanged1) = store.SaveBackupIfChanged("dev-mt", "RB5009", "# 2026-11-29 10:00:00 by RouterOS 7.16\n/system identity set name=RB5009", "scheduler");
        var (m2, mChanged2) = store.SaveBackupIfChanged("dev-mt", "RB5009", "# 2026-11-29 16:00:00 by RouterOS 7.16\n/system identity set name=RB5009", "scheduler");
        Assert.True(mChanged1);
        Assert.False(mChanged2);
        Assert.Equal(m1.Id, m2.Id);

        Assert.Throws<InvalidOperationException>(() => store.SaveBackupIfChanged("dev-mt", "RB5009", "   \n ", "scheduler"));
    }

    [Fact]
    public void InventoryStore_EncryptsCredentialsAndPersistsDevices()
    {
        var protector = new PrefixProtector();
        var store = new InventoryStore(Path.Combine(_tempDir, "inventory.db"), protector);

        var cred = store.UpsertCredentialProfile(new CredentialProfile
        {
            Name = "MikroTik Lab",
            Protocol = "snmp+ssh",
            SnmpCommunity = "public",
            SshUsername = "admin",
            SshPassword = "secret-password"
        });

        var loadedCred = store.GetCredentialProfile(cred.Id);
        Assert.NotNull(loadedCred);
        Assert.Equal("secret-password", loadedCred.SshPassword);

        // Updating profile metadata without re-supplying secrets preserves existing encrypted secrets.
        store.UpsertCredentialProfile(new CredentialProfile
        {
            Id = cred.Id,
            Name = "MikroTik Lab Renamed",
            Protocol = "snmp+ssh",
            SshUsername = "admin"
        });
        var preservedCred = store.GetCredentialProfile(cred.Id);
        Assert.NotNull(preservedCred);
        Assert.Equal("MikroTik Lab Renamed", preservedCred.Name);
        Assert.Equal("public", preservedCred.SnmpCommunity);
        Assert.Equal("secret-password", preservedCred.SshPassword);

        var dev = store.UpsertDevice(new ManagedDevice
        {
            Name = "CRS326-Core",
            Host = "192.168.88.1",
            CredentialProfileId = cred.Id,
            Tags = ["core", "mikrotik"]
        });

        var loadedDev = store.GetDevice(dev.Id);
        Assert.NotNull(loadedDev);
        Assert.Equal("CRS326-Core", loadedDev.Name);
        Assert.Contains("mikrotik", loadedDev.Tags);
    }

    private sealed class PrefixProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + plaintext;
        public string Unprotect(string protectedText) => protectedText.StartsWith("ENC:") ? protectedText[4..] : protectedText;
    }
}
