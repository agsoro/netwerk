using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Netwerk.Core;

namespace Netwerk.Dashboard;

public sealed class DashboardAuth
{
    private readonly NetwerkConfig _config;
    private readonly List<CidrRange> _trustedProxies;

    public DashboardAuth(NetwerkConfig config)
    {
        _config = config;
        _trustedProxies = config.Server.Auth.TrustedProxies
            .Select(CidrRange.TryParse)
            .Where(r => r is not null)
            .Cast<CidrRange>()
            .ToList();
    }

    public bool IsTrustedProxy(IPAddress? remoteIp)
    {
        if (remoteIp is null)
        {
            return false;
        }

        var normalized = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp;
        return _trustedProxies.Any(r => r.Contains(normalized));
    }

    public UserIdentityDto ResolveIdentity(HttpContext ctx)
    {
        var user = ctx.Request.Headers["Remote-User"].FirstOrDefault();
        var name = ctx.Request.Headers["Remote-Name"].FirstOrDefault();
        var email = ctx.Request.Headers["Remote-Email"].FirstOrDefault();
        var groupsRaw = ctx.Request.Headers["Remote-Groups"].FirstOrDefault();

        var groups = string.IsNullOrWhiteSpace(groupsRaw)
            ? []
            : groupsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        var identity = new UserIdentityDto
        {
            User = string.IsNullOrWhiteSpace(user) ? (_config.Server.Rights.Enabled ? "anonymous" : "local-admin") : user,
            Name = string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(user) ? "Local Admin" : user) : name,
            Email = email ?? string.Empty,
            Groups = groups,
            Modules = _config.Modules
        };

        identity.Permissions = new Dictionary<string, bool>
        {
            ["canView"] = CanView(groups),
            ["canEditConfig"] = CanEditConfig(groups),
            ["canManageInventory"] = CanManageInventory(groups),
            ["canWriteDevice"] = CanWriteDevice(groups),
            ["canBackupConfig"] = CanBackupConfig(groups),
            ["canRunTests"] = CanRunTests(groups),
            ["canUseTerminal"] = CanUseTerminal(groups),
            ["canAckAlarm"] = CanAckAlarm(groups),
            ["canEditDashboard"] = CanEditDashboard(groups)
        };

        return identity;
    }

    public bool CanView(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || HasAny(groups, _config.Server.Rights.ViewerGroups) || IsAdmin(groups);

    public bool CanEditConfig(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsAdmin(groups);

    public bool CanManageInventory(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsAdmin(groups);

    public bool CanWriteDevice(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsAdmin(groups);

    public bool CanBackupConfig(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsOperatorOrAdmin(groups);

    public bool CanRunTests(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsOperatorOrAdmin(groups);

    public bool CanUseTerminal(IReadOnlyCollection<string> groups) =>
        _config.Modules.Terminal && (!_config.Server.Rights.Enabled || IsAdmin(groups));

    public bool CanAckAlarm(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsOperatorOrAdmin(groups);

    public bool CanEditDashboard(IReadOnlyCollection<string> groups) =>
        !_config.Server.Rights.Enabled || IsOperatorOrAdmin(groups);

    private bool IsAdmin(IReadOnlyCollection<string> groups) =>
        HasAny(groups, _config.Server.Rights.AdminGroups);

    private bool IsOperatorOrAdmin(IReadOnlyCollection<string> groups) =>
        IsAdmin(groups) || HasAny(groups, _config.Server.Rights.OperatorGroups);

    private static bool HasAny(IReadOnlyCollection<string> userGroups, IReadOnlyCollection<string> allowed) =>
        userGroups.Any(g => allowed.Contains(g, StringComparer.OrdinalIgnoreCase));

    public bool IsModuleEnabled(string moduleName) => moduleName.ToLowerInvariant() switch
    {
        "dashboards" => _config.Modules.Dashboards,
        "devices" or "firmware" or "hierarchy" or "locations" or "interfaces" or "ips" => _config.Modules.Devices,
        "vlans" or "networks" => _config.Modules.Vlans,
        "tests" => _config.Modules.Tests,
        "topology" => _config.Modules.Topology,
        "backups" => _config.Modules.Backups,
        "alarms" => _config.Modules.Alarms,
        "logs" => _config.Modules.Logs,
        "heartbeat" => _config.Modules.Heartbeat,
        "discover" or "discovery" => _config.Modules.Discovery,
        "terminal" => _config.Modules.Terminal,
        _ => true
    };

    private sealed class CidrRange
    {
        private readonly byte[] _networkBytes;
        private readonly int _prefixLength;
        private readonly AddressFamily _family;

        private CidrRange(IPAddress ip, int prefixLength)
        {
            _networkBytes = ip.GetAddressBytes();
            _prefixLength = prefixLength;
            _family = ip.AddressFamily;
        }

        public static CidrRange? TryParse(string value)
        {
            var parts = value.Split('/', StringSplitOptions.TrimEntries);
            if (!IPAddress.TryParse(parts[0], out var ip))
            {
                return null;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            var maxBits = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            var prefix = parts.Length == 2 && int.TryParse(parts[1], out var p) ? p : maxBits;
            if (prefix < 0 || prefix > maxBits)
            {
                return null;
            }

            return new CidrRange(ip, prefix);
        }

        public bool Contains(IPAddress address)
        {
            if (address.AddressFamily != _family)
            {
                return false;
            }

            var target = address.GetAddressBytes();
            var fullBytes = _prefixLength / 8;
            var remBits = _prefixLength % 8;

            for (var i = 0; i < fullBytes; i++)
            {
                if (_networkBytes[i] != target[i])
                {
                    return false;
                }
            }

            if (remBits > 0)
            {
                var mask = (byte)(0xFF << (8 - remBits));
                if ((_networkBytes[fullBytes] & mask) != (target[fullBytes] & mask))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
