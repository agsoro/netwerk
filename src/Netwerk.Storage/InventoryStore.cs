using System.Text.Json;
using Microsoft.Data.Sqlite;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class InventoryStore
{
    private readonly string _dbPath;
    private readonly ISecretProtector _protector;
    private readonly Lock _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public InventoryStore(string dbPath, ISecretProtector protector)
    {
        _dbPath = dbPath;
        _protector = protector;
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS credential_profiles (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL UNIQUE,
                    protocol TEXT NOT NULL,
                    payload_encrypted TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS devices (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    host TEXT NOT NULL,
                    snmp_port INTEGER NULL,
                    ssh_port INTEGER NULL,
                    driver_type TEXT NOT NULL,
                    vendor_profile TEXT NOT NULL,
                    credential_profile_id TEXT NULL,
                    site TEXT NOT NULL,
                    tags_json TEXT NOT NULL,
                    poll_interval_seconds INTEGER NULL,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    notes TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS device_snapshots (
                    device_id TEXT PRIMARY KEY,
                    interfaces_json TEXT NOT NULL,
                    vlans_json TEXT NOT NULL,
                    neighbors_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS manual_topology_links (
                    id TEXT PRIMARY KEY,
                    source_device_id TEXT NOT NULL,
                    source_interface TEXT NOT NULL,
                    target_device_id TEXT NOT NULL,
                    target_interface TEXT NOT NULL,
                    label TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS locations (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    location_type TEXT NOT NULL DEFAULT 'site',
                    parent_location TEXT NULL,
                    description TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ManagedDevice> GetDevices()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM devices ORDER BY site, name;";
            using var reader = cmd.ExecuteReader();
            var list = new List<ManagedDevice>();
            while (reader.Read())
            {
                list.Add(ReadDevice(reader));
            }

            return list;
        }
    }

    public ManagedDevice? GetDevice(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM devices WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadDevice(reader) : null;
        }
    }

    public ManagedDevice UpsertDevice(ManagedDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(device.Id))
        {
            device.Id = Guid.NewGuid().ToString("N")[..12];
        }

        device.UpdatedAt = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO devices (
                    id, name, host, snmp_port, ssh_port, driver_type, vendor_profile,
                    credential_profile_id, site, tags_json, poll_interval_seconds, enabled, notes, created_at, updated_at
                ) VALUES (
                    $id, $name, $host, $snmpPort, $sshPort, $driverType, $vendorProfile,
                    $credId, $site, $tagsJson, $pollInterval, $enabled, $notes, $createdAt, $updatedAt
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    host = excluded.host,
                    snmp_port = excluded.snmp_port,
                    ssh_port = excluded.ssh_port,
                    driver_type = excluded.driver_type,
                    vendor_profile = excluded.vendor_profile,
                    credential_profile_id = excluded.credential_profile_id,
                    site = excluded.site,
                    tags_json = excluded.tags_json,
                    poll_interval_seconds = excluded.poll_interval_seconds,
                    enabled = excluded.enabled,
                    notes = excluded.notes,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", device.Id);
            cmd.Parameters.AddWithValue("$name", device.Name);
            cmd.Parameters.AddWithValue("$host", device.Host);
            cmd.Parameters.AddWithValue("$snmpPort", (object?)device.SnmpPort ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sshPort", (object?)device.SshPort ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$driverType", device.DriverType);
            cmd.Parameters.AddWithValue("$vendorProfile", device.VendorProfile);
            cmd.Parameters.AddWithValue("$credId", (object?)device.CredentialProfileId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$site", device.Site);
            cmd.Parameters.AddWithValue("$tagsJson", JsonSerializer.Serialize(device.Tags, JsonOptions));
            cmd.Parameters.AddWithValue("$pollInterval", (object?)device.PollIntervalSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$enabled", device.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$notes", (object?)device.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$createdAt", device.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updatedAt", device.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }

        return device;
    }

    public bool DeleteDevice(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM device_snapshots WHERE device_id = $id;
                DELETE FROM manual_topology_links WHERE source_device_id = $id OR target_device_id = $id;
                DELETE FROM devices WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public (int DevicesRemoved, int LinksRemoved) ClearAllDevicesAndLinks()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var tx = conn.BeginTransaction();

            using (var snapCmd = conn.CreateCommand())
            {
                snapCmd.Transaction = tx;
                snapCmd.CommandText = "DELETE FROM device_snapshots;";
                snapCmd.ExecuteNonQuery();
            }

            int linksRemoved;
            using (var linkCmd = conn.CreateCommand())
            {
                linkCmd.Transaction = tx;
                linkCmd.CommandText = "DELETE FROM manual_topology_links;";
                linksRemoved = linkCmd.ExecuteNonQuery();
            }

            int devicesRemoved;
            using (var devCmd = conn.CreateCommand())
            {
                devCmd.Transaction = tx;
                devCmd.CommandText = "DELETE FROM devices;";
                devicesRemoved = devCmd.ExecuteNonQuery();
            }

            tx.Commit();
            return (devicesRemoved, linksRemoved);
        }
    }

    public IReadOnlyList<CredentialProfile> GetCredentialProfiles()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, protocol, payload_encrypted, created_at, updated_at FROM credential_profiles ORDER BY name;";
            using var reader = cmd.ExecuteReader();
            var list = new List<CredentialProfile>();
            while (reader.Read())
            {
                list.Add(ReadCredentialProfile(reader));
            }

            return list;
        }
    }

    public CredentialProfile? GetCredentialProfile(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, protocol, payload_encrypted, created_at, updated_at FROM credential_profiles WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCredentialProfile(reader) : null;
        }
    }

    public CredentialProfile UpsertCredentialProfile(CredentialProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var isExisting = !string.IsNullOrWhiteSpace(profile.Id);
        if (!isExisting)
        {
            profile.Id = Guid.NewGuid().ToString("N")[..12];
        }
        else
        {
            var existing = GetCredentialProfile(profile.Id);
            if (existing is not null)
            {
                profile.SnmpCommunity = string.IsNullOrEmpty(profile.SnmpCommunity) ? existing.SnmpCommunity : profile.SnmpCommunity;
                profile.SnmpAuthPassword = string.IsNullOrEmpty(profile.SnmpAuthPassword) ? existing.SnmpAuthPassword : profile.SnmpAuthPassword;
                profile.SnmpPrivPassword = string.IsNullOrEmpty(profile.SnmpPrivPassword) ? existing.SnmpPrivPassword : profile.SnmpPrivPassword;
                profile.SshPassword = string.IsNullOrEmpty(profile.SshPassword) ? existing.SshPassword : profile.SshPassword;
                profile.SshPrivateKeyPem = string.IsNullOrEmpty(profile.SshPrivateKeyPem) ? existing.SshPrivateKeyPem : profile.SshPrivateKeyPem;
                profile.CreatedAt = existing.CreatedAt;
            }
        }

        profile.UpdatedAt = DateTimeOffset.UtcNow;

        var secretPayload = JsonSerializer.Serialize(new CredentialSecretPayload(
            profile.SnmpCommunity,
            profile.SnmpUsername,
            profile.SnmpAuthPassword,
            profile.SnmpPrivPassword,
            profile.SshUsername,
            profile.SshPassword,
            profile.SshPrivateKeyPem,
            profile.SnmpAuthProtocol,
            profile.SnmpPrivProtocol), JsonOptions);

        var encrypted = _protector.Protect(secretPayload);

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO credential_profiles (id, name, protocol, payload_encrypted, created_at, updated_at)
                VALUES ($id, $name, $protocol, $payload, $createdAt, $updatedAt)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    protocol = excluded.protocol,
                    payload_encrypted = excluded.payload_encrypted,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", profile.Id);
            cmd.Parameters.AddWithValue("$name", profile.Name);
            cmd.Parameters.AddWithValue("$protocol", profile.Protocol);
            cmd.Parameters.AddWithValue("$payload", encrypted);
            cmd.Parameters.AddWithValue("$createdAt", profile.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updatedAt", profile.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }

        return profile;
    }

    public bool DeleteCredentialProfile(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE devices SET credential_profile_id = NULL WHERE credential_profile_id = $id;
                DELETE FROM credential_profiles WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void SaveDeviceSnapshot(string deviceId, IReadOnlyList<DeviceInterface> interfaces, IReadOnlyList<PortVlanMembership> vlans, IReadOnlyList<NeighborLink> neighbors)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO device_snapshots (device_id, interfaces_json, vlans_json, neighbors_json, updated_at)
                VALUES ($id, $ifaces, $vlans, $neighbors, $updatedAt)
                ON CONFLICT(device_id) DO UPDATE SET
                    interfaces_json = excluded.interfaces_json,
                    vlans_json = excluded.vlans_json,
                    neighbors_json = excluded.neighbors_json,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.Parameters.AddWithValue("$ifaces", JsonSerializer.Serialize(interfaces, JsonOptions));
            cmd.Parameters.AddWithValue("$vlans", JsonSerializer.Serialize(vlans, JsonOptions));
            cmd.Parameters.AddWithValue("$neighbors", JsonSerializer.Serialize(neighbors, JsonOptions));
            cmd.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public (List<DeviceInterface> Interfaces, List<PortVlanMembership> Vlans, List<NeighborLink> Neighbors) GetDeviceSnapshot(string deviceId)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT interfaces_json, vlans_json, neighbors_json FROM device_snapshots WHERE device_id = $id;";
            cmd.Parameters.AddWithValue("$id", deviceId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return ([], [], []);
            }

            var ifaces = JsonSerializer.Deserialize<List<DeviceInterface>>(reader.GetString(0), JsonOptions) ?? [];
            var vlans = JsonSerializer.Deserialize<List<PortVlanMembership>>(reader.GetString(1), JsonOptions) ?? [];
            var neighbors = JsonSerializer.Deserialize<List<NeighborLink>>(reader.GetString(2), JsonOptions) ?? [];
            return (ifaces, vlans, neighbors);
        }
    }

    public IReadOnlyList<ManualTopologyLink> GetManualTopologyLinks()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, source_device_id, source_interface, target_device_id, target_interface, label FROM manual_topology_links;";
            using var reader = cmd.ExecuteReader();
            var list = new List<ManualTopologyLink>();
            while (reader.Read())
            {
                list.Add(new ManualTopologyLink
                {
                    Id = reader.GetString(0),
                    SourceDeviceId = reader.GetString(1),
                    SourceInterface = reader.GetString(2),
                    TargetDeviceId = reader.GetString(3),
                    TargetInterface = reader.GetString(4),
                    Label = reader.IsDBNull(5) ? null : reader.GetString(5)
                });
            }

            return list;
        }
    }

    public ManualTopologyLink AddManualTopologyLink(ManualTopologyLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (string.IsNullOrWhiteSpace(link.Id))
        {
            link.Id = Guid.NewGuid().ToString("N")[..12];
        }

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO manual_topology_links (id, source_device_id, source_interface, target_device_id, target_interface, label)
                VALUES ($id, $srcId, $srcIf, $dstId, $dstIf, $label);
                """;
            cmd.Parameters.AddWithValue("$id", link.Id);
            cmd.Parameters.AddWithValue("$srcId", link.SourceDeviceId);
            cmd.Parameters.AddWithValue("$srcIf", link.SourceInterface);
            cmd.Parameters.AddWithValue("$dstId", link.TargetDeviceId);
            cmd.Parameters.AddWithValue("$dstIf", link.TargetInterface);
            cmd.Parameters.AddWithValue("$label", (object?)link.Label ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        return link;
    }

    public bool DeleteManualTopologyLink(string id)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM manual_topology_links WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    private static ManagedDevice ReadDevice(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Name = reader.GetString(1),
        Host = reader.GetString(2),
        SnmpPort = reader.IsDBNull(3) ? null : reader.GetInt32(3),
        SshPort = reader.IsDBNull(4) ? null : reader.GetInt32(4),
        DriverType = reader.GetString(5),
        VendorProfile = reader.GetString(6),
        CredentialProfileId = reader.IsDBNull(7) ? null : reader.GetString(7),
        Site = reader.GetString(8),
        Tags = JsonSerializer.Deserialize<List<string>>(reader.GetString(9), JsonOptions) ?? [],
        PollIntervalSeconds = reader.IsDBNull(10) ? null : reader.GetInt32(10),
        Enabled = reader.GetInt32(11) != 0,
        Notes = reader.IsDBNull(12) ? null : reader.GetString(12),
        CreatedAt = DateTimeOffset.Parse(reader.GetString(13)),
        UpdatedAt = DateTimeOffset.Parse(reader.GetString(14))
    };

    private CredentialProfile ReadCredentialProfile(SqliteDataReader reader)
    {
        var encrypted = reader.GetString(3);
        CredentialSecretPayload? secrets = null;
        try
        {
            var decrypted = _protector.Unprotect(encrypted);
            secrets = JsonSerializer.Deserialize<CredentialSecretPayload>(decrypted, JsonOptions);
        }
        catch (Exception ex)
        {
            Log.Warning("InventoryStore", $"Failed to decrypt credential profile {reader.GetString(0)}: {ex.Message}");
        }

        return new CredentialProfile
        {
            Id = reader.GetString(0),
            Name = reader.GetString(1),
            Protocol = reader.GetString(2),
            SnmpCommunity = secrets?.SnmpCommunity,
            SnmpUsername = secrets?.SnmpUsername,
            SnmpAuthProtocol = secrets?.SnmpAuthProtocol,
            SnmpAuthPassword = secrets?.SnmpAuthPassword,
            SnmpPrivProtocol = secrets?.SnmpPrivProtocol,
            SnmpPrivPassword = secrets?.SnmpPrivPassword,
            SshUsername = secrets?.SshUsername,
            SshPassword = secrets?.SshPassword,
            SshPrivateKeyPem = secrets?.SshPrivateKeyPem,
            CreatedAt = DateTimeOffset.Parse(reader.GetString(4)),
            UpdatedAt = DateTimeOffset.Parse(reader.GetString(5))
        };
    }

    public IReadOnlyList<NetworkLocation> GetLocations()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, location_type, parent_location, description, created_at, updated_at FROM locations ORDER BY name COLLATE NOCASE;";
            using var reader = cmd.ExecuteReader();
            var list = new List<NetworkLocation>();
            while (reader.Read())
            {
                list.Add(new NetworkLocation
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    LocationType = reader.GetString(2),
                    ParentLocation = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Description = reader.IsDBNull(4) ? null : reader.GetString(4),
                    CreatedAt = DateTimeOffset.Parse(reader.GetString(5)),
                    UpdatedAt = DateTimeOffset.Parse(reader.GetString(6))
                });
            }

            return list;
        }
    }

    public NetworkLocation UpsertLocation(NetworkLocation location)
    {
        var now = DateTimeOffset.UtcNow;
        var name = location.Name.Trim();
        var type = string.IsNullOrWhiteSpace(location.LocationType) ? "site" : location.LocationType.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(location.Id))
        {
            location.Id = Guid.NewGuid().ToString("N")[..12];
        }

        location.Name = name;
        location.LocationType = type;
        location.UpdatedAt = now;

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO locations (id, name, location_type, parent_location, description, created_at, updated_at)
                VALUES ($id, $name, $type, $parent, $desc, $created, $updated)
                ON CONFLICT(name) DO UPDATE SET
                    location_type = excluded.location_type,
                    parent_location = excluded.parent_location,
                    description = excluded.description,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", location.Id);
            cmd.Parameters.AddWithValue("$name", location.Name);
            cmd.Parameters.AddWithValue("$type", location.LocationType);
            cmd.Parameters.AddWithValue("$parent", (object?)location.ParentLocation ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$desc", (object?)location.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", location.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updated", location.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();

            using var fetch = conn.CreateCommand();
            fetch.CommandText = "SELECT id, name, location_type, parent_location, description, created_at, updated_at FROM locations WHERE name = $name COLLATE NOCASE LIMIT 1;";
            fetch.Parameters.AddWithValue("$name", location.Name);
            using var reader = fetch.ExecuteReader();
            if (reader.Read())
            {
                return new NetworkLocation
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    LocationType = reader.GetString(2),
                    ParentLocation = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Description = reader.IsDBNull(4) ? null : reader.GetString(4),
                    CreatedAt = DateTimeOffset.Parse(reader.GetString(5)),
                    UpdatedAt = DateTimeOffset.Parse(reader.GetString(6))
                };
            }

            return location;
        }
    }

    public bool DeleteLocation(string idOrName)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM locations WHERE id = $v OR name = $v COLLATE NOCASE;";
            cmd.Parameters.AddWithValue("$v", idOrName);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    private sealed record CredentialSecretPayload(
        string? SnmpCommunity,
        string? SnmpUsername,
        string? SnmpAuthPassword,
        string? SnmpPrivPassword,
        string? SshUsername,
        string? SshPassword,
        string? SshPrivateKeyPem,
        string? SnmpAuthProtocol = null,
        string? SnmpPrivProtocol = null);
}
