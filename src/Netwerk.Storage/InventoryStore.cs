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
                    ip_addresses_json TEXT NOT NULL DEFAULT '[]',
                    mac_table_json TEXT NOT NULL DEFAULT '[]',
                    arp_table_json TEXT NOT NULL DEFAULT '[]',
                    proxmox_guests_json TEXT NOT NULL DEFAULT '[]',
                    dhcp_hosts_json TEXT NOT NULL DEFAULT '[]',
                    routes_json TEXT NOT NULL DEFAULT '[]',
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS manual_topology_links (
                    id TEXT PRIMARY KEY,
                    source_device_id TEXT NOT NULL,
                    source_interface TEXT NOT NULL,
                    target_device_id TEXT NOT NULL,
                    target_interface TEXT NOT NULL,
                    label TEXT NULL,
                    cable_type TEXT NULL,
                    cable_color TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS topology_positions (
                    node_id TEXT NOT NULL,
                    view_key TEXT NOT NULL,
                    x REAL NOT NULL,
                    y REAL NOT NULL,
                    pinned INTEGER NOT NULL DEFAULT 1,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (node_id, view_key)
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

            EnsureColumn(conn, "device_snapshots", "ip_addresses_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "device_snapshots", "mac_table_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "device_snapshots", "arp_table_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "device_snapshots", "proxmox_guests_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "device_snapshots", "dhcp_hosts_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "device_snapshots", "routes_json", "TEXT NOT NULL DEFAULT '[]'");
            EnsureColumn(conn, "manual_topology_links", "cable_type", "TEXT NULL");
            EnsureColumn(conn, "manual_topology_links", "cable_color", "TEXT NULL");
        }
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table});";
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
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
                DELETE FROM topology_positions WHERE node_id = $id;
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

            using (var posCmd = conn.CreateCommand())
            {
                posCmd.Transaction = tx;
                posCmd.CommandText = "DELETE FROM topology_positions;";
                posCmd.ExecuteNonQuery();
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

    public sealed record DeviceSnapshotData(
        List<DeviceInterface> Interfaces,
        List<PortVlanMembership> Vlans,
        List<NeighborLink> Neighbors,
        List<InterfaceIpAddress> IpAddresses,
        List<MacTableEntry> MacTable,
        List<ArpEntry> ArpTable,
        List<ProxmoxGuestInfo> ProxmoxGuests,
        List<DhcpHostEntry> DhcpHosts,
        List<RouteEntry> Routes);

    public void SaveDeviceSnapshot(
        string deviceId,
        IReadOnlyList<DeviceInterface> interfaces,
        IReadOnlyList<PortVlanMembership> vlans,
        IReadOnlyList<NeighborLink> neighbors,
        IReadOnlyList<InterfaceIpAddress>? ipAddresses = null,
        IReadOnlyList<MacTableEntry>? macTable = null,
        IReadOnlyList<ArpEntry>? arpTable = null,
        IReadOnlyList<ProxmoxGuestInfo>? proxmoxGuests = null,
        IReadOnlyList<DhcpHostEntry>? dhcpHosts = null,
        IReadOnlyList<RouteEntry>? routes = null)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO device_snapshots (
                    device_id, interfaces_json, vlans_json, neighbors_json,
                    ip_addresses_json, mac_table_json, arp_table_json,
                    proxmox_guests_json, dhcp_hosts_json, routes_json, updated_at
                )
                VALUES (
                    $id, $ifaces, $vlans, $neighbors,
                    $ips, $macs, $arps,
                    $pveGuests, $dhcpHosts, $routes, $updatedAt
                )
                ON CONFLICT(device_id) DO UPDATE SET
                    interfaces_json = excluded.interfaces_json,
                    vlans_json = excluded.vlans_json,
                    neighbors_json = excluded.neighbors_json,
                    ip_addresses_json = excluded.ip_addresses_json,
                    mac_table_json = excluded.mac_table_json,
                    arp_table_json = excluded.arp_table_json,
                    proxmox_guests_json = excluded.proxmox_guests_json,
                    dhcp_hosts_json = excluded.dhcp_hosts_json,
                    routes_json = excluded.routes_json,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.Parameters.AddWithValue("$ifaces", JsonSerializer.Serialize(interfaces, JsonOptions));
            cmd.Parameters.AddWithValue("$vlans", JsonSerializer.Serialize(vlans, JsonOptions));
            cmd.Parameters.AddWithValue("$neighbors", JsonSerializer.Serialize(neighbors, JsonOptions));
            cmd.Parameters.AddWithValue("$ips", JsonSerializer.Serialize(ipAddresses ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$macs", JsonSerializer.Serialize(macTable ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$arps", JsonSerializer.Serialize(arpTable ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$pveGuests", JsonSerializer.Serialize(proxmoxGuests ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$dhcpHosts", JsonSerializer.Serialize(dhcpHosts ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$routes", JsonSerializer.Serialize(routes ?? [], JsonOptions));
            cmd.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public DeviceSnapshotData GetFullDeviceSnapshot(string deviceId)
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT interfaces_json, vlans_json, neighbors_json,
                       ip_addresses_json, mac_table_json, arp_table_json,
                       proxmox_guests_json, dhcp_hosts_json, routes_json
                FROM device_snapshots WHERE device_id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", deviceId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return new DeviceSnapshotData([], [], [], [], [], [], [], [], []);
            }

            return new DeviceSnapshotData(
                DeserializeList<DeviceInterface>(reader, 0),
                DeserializeList<PortVlanMembership>(reader, 1),
                DeserializeList<NeighborLink>(reader, 2),
                DeserializeList<InterfaceIpAddress>(reader, 3),
                DeserializeList<MacTableEntry>(reader, 4),
                DeserializeList<ArpEntry>(reader, 5),
                DeserializeList<ProxmoxGuestInfo>(reader, 6),
                DeserializeList<DhcpHostEntry>(reader, 7),
                DeserializeList<RouteEntry>(reader, 8));
        }
    }

    private static List<T> DeserializeList<T>(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return [];
        }

        var json = reader.GetString(ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public (List<DeviceInterface> Interfaces, List<PortVlanMembership> Vlans, List<NeighborLink> Neighbors) GetDeviceSnapshot(string deviceId)
    {
        var full = GetFullDeviceSnapshot(deviceId);
        return (full.Interfaces, full.Vlans, full.Neighbors);
    }

    public IReadOnlyList<TopologyNodePosition> GetTopologyPositions(string viewKey = "default")
    {
        var key = string.IsNullOrWhiteSpace(viewKey) ? "default" : viewKey.Trim();
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT node_id, view_key, x, y, pinned, updated_at FROM topology_positions WHERE view_key = $viewKey;";
            cmd.Parameters.AddWithValue("$viewKey", key);
            using var reader = cmd.ExecuteReader();
            var list = new List<TopologyNodePosition>();
            while (reader.Read())
            {
                list.Add(new TopologyNodePosition
                {
                    NodeId = reader.GetString(0),
                    ViewKey = reader.GetString(1),
                    X = reader.GetDouble(2),
                    Y = reader.GetDouble(3),
                    Pinned = reader.GetInt32(4) != 0,
                    UpdatedAt = DateTimeOffset.Parse(reader.GetString(5))
                });
            }

            return list;
        }
    }

    public void UpsertTopologyPositions(IEnumerable<TopologyNodePosition> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        var now = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO topology_positions (node_id, view_key, x, y, pinned, updated_at)
                VALUES ($nodeId, $viewKey, $x, $y, $pinned, $updatedAt)
                ON CONFLICT(node_id, view_key) DO UPDATE SET
                    x = excluded.x,
                    y = excluded.y,
                    pinned = excluded.pinned,
                    updated_at = excluded.updated_at;
                """;
            var pNodeId = cmd.Parameters.Add("$nodeId", SqliteType.Text);
            var pViewKey = cmd.Parameters.Add("$viewKey", SqliteType.Text);
            var pX = cmd.Parameters.Add("$x", SqliteType.Real);
            var pY = cmd.Parameters.Add("$y", SqliteType.Real);
            var pPinned = cmd.Parameters.Add("$pinned", SqliteType.Integer);
            var pUpdatedAt = cmd.Parameters.Add("$updatedAt", SqliteType.Text);

            foreach (var pos in positions)
            {
                if (string.IsNullOrWhiteSpace(pos.NodeId))
                {
                    continue;
                }

                pNodeId.Value = pos.NodeId.Trim();
                pViewKey.Value = string.IsNullOrWhiteSpace(pos.ViewKey) ? "default" : pos.ViewKey.Trim();
                pX.Value = pos.X;
                pY.Value = pos.Y;
                pPinned.Value = pos.Pinned ? 1 : 0;
                pUpdatedAt.Value = now.ToString("O");
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public IReadOnlyList<ManualTopologyLink> GetManualTopologyLinks()
    {
        lock (_lock)
        {
            using var conn = SqliteHelper.OpenConnection(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, source_device_id, source_interface, target_device_id, target_interface, label, cable_type, cable_color FROM manual_topology_links;";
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
                    Label = reader.IsDBNull(5) ? null : reader.GetString(5),
                    CableType = reader.IsDBNull(6) ? null : reader.GetString(6),
                    CableColor = reader.IsDBNull(7) ? null : reader.GetString(7)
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
                INSERT OR REPLACE INTO manual_topology_links (id, source_device_id, source_interface, target_device_id, target_interface, label, cable_type, cable_color)
                VALUES ($id, $srcId, $srcIf, $dstId, $dstIf, $label, $cableType, $cableColor);
                """;
            cmd.Parameters.AddWithValue("$id", link.Id);
            cmd.Parameters.AddWithValue("$srcId", link.SourceDeviceId);
            cmd.Parameters.AddWithValue("$srcIf", link.SourceInterface);
            cmd.Parameters.AddWithValue("$dstId", link.TargetDeviceId);
            cmd.Parameters.AddWithValue("$dstIf", link.TargetInterface);
            cmd.Parameters.AddWithValue("$label", (object?)link.Label ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cableType", (object?)link.CableType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cableColor", (object?)link.CableColor ?? DBNull.Value);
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
