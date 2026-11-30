using System.Net;

namespace Netwerk.Core;

public static class ConfigValidator
{
    public static IReadOnlyList<string> Validate(NetwerkConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>();

        if (config.Server.Port is < 1 or > 65535)
        {
            errors.Add($"server.port must be between 1 and 65535 (got {config.Server.Port}).");
        }

        if (string.IsNullOrWhiteSpace(config.Server.BasePath) || !config.Server.BasePath.StartsWith('/'))
        {
            errors.Add("server.basePath must start with '/'.");
        }

        if (string.IsNullOrWhiteSpace(config.Server.DataDirectory))
        {
            errors.Add("server.dataDirectory cannot be empty.");
        }

        foreach (var proxy in config.Server.Auth.TrustedProxies)
        {
            if (!IsValidIpOrCidr(proxy))
            {
                errors.Add($"server.auth.trustedProxies contains invalid IP/CIDR '{proxy}'.");
            }
        }

        if (config.Polling.DefaultPollIntervalSeconds < 5)
        {
            errors.Add("polling.defaultPollIntervalSeconds must be at least 5 seconds.");
        }

        if (config.Polling.BackupIntervalMinutes < 1)
        {
            errors.Add("polling.backupIntervalMinutes must be at least 1 minute.");
        }

        if (config.Polling.TestSchedulerTickSeconds < 2)
        {
            errors.Add("polling.testSchedulerTickSeconds must be at least 2 seconds.");
        }

        if (config.InfluxDb.Enabled)
        {
            if (!Uri.TryCreate(config.InfluxDb.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add("influxDb.url must be a valid http:// or https:// URL when influxDb.enabled is true.");
            }

            if (string.IsNullOrWhiteSpace(config.InfluxDb.Org))
            {
                errors.Add("influxDb.org cannot be empty when influxDb.enabled is true.");
            }

            if (string.IsNullOrWhiteSpace(config.InfluxDb.Bucket))
            {
                errors.Add("influxDb.bucket cannot be empty when influxDb.enabled is true.");
            }
        }

        return errors;
    }

    public static bool IsValidIpOrCidr(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length > 2)
        {
            return false;
        }

        if (!IPAddress.TryParse(parts[0], out var address))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            return true;
        }

        if (!int.TryParse(parts[1], out var prefix))
        {
            return false;
        }

        var maxBits = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        return prefix >= 0 && prefix <= maxBits;
    }
}
