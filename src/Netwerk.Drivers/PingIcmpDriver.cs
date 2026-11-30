using System.Net.NetworkInformation;
using Netwerk.Core;

namespace Netwerk.Drivers;

public sealed class PingIcmpDriver : INetworkDeviceDriver
{
    public string DriverName => "ping";
    public bool IsBusy { get; private set; }

    public DriverCapabilities GetCapabilities() => new(
        SupportsPolling: true,
        SupportsInterfaces: false,
        SupportsVlans: false,
        SupportsNeighbors: false,
        SupportsConfigBackup: false,
        SupportsDiagnostics: false,
        SupportsWriteBack: false);

    public async Task<DevicePollResult> PollAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(device.Host, TimeSpan.FromSeconds(3), cancellationToken: cancellationToken);
            var online = reply.Status == IPStatus.Success;
            string? model = null;
            string? firmwareVersion = null;
            string? sysDescr = null;

            if (online && device.VendorProfile.Equals("zyxel-ap", StringComparison.OrdinalIgnoreCase))
            {
                var (_, body) = await NetworkScanService.ProbeWebBannerAsync(device.Host, "https", 443, 1200, cancellationToken);
                if (string.IsNullOrWhiteSpace(body))
                {
                    (_, body) = await NetworkScanService.ProbeWebBannerAsync(device.Host, "http", 80, 1200, cancellationToken);
                }

                model = NetworkScanService.ExtractZyxelModelFromHtml(body);
                if (!string.IsNullOrWhiteSpace(model))
                {
                    sysDescr = $"Zyxel {model}";
                }
            }
            else if (online && device.VendorProfile.Equals("avm-fritzbox", StringComparison.OrdinalIgnoreCase))
            {
                var fritz = await NetworkScanService.ProbeFritzBoxInfoAsync(device.Host, "http", 80, 1200, cancellationToken);
                if (!fritz.Detected)
                {
                    fritz = await NetworkScanService.ProbeFritzBoxInfoAsync(device.Host, "https", 443, 1200, cancellationToken);
                }

                if (fritz.Detected)
                {
                    model = fritz.Model ?? "AVM FRITZ!Box";
                    firmwareVersion = !string.IsNullOrWhiteSpace(fritz.FirmwareVersion) ? $"FRITZ!OS {fritz.FirmwareVersion}" : null;
                    sysDescr = !string.IsNullOrWhiteSpace(firmwareVersion) ? $"{model} ({firmwareVersion})" : model;
                }
            }

            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = online,
                LatencyMs = online ? reply.RoundtripTime : 0,
                Model = model,
                FirmwareVersion = firmwareVersion,
                SysDescr = sysDescr,
                Error = online ? null : $"ICMP {reply.Status}",
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            return new DevicePollResult
            {
                DeviceId = device.Id,
                IsOnline = false,
                Error = ex.Message,
                PolledAt = DateTimeOffset.UtcNow
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<IReadOnlyDictionary<string, string>> GetExtendedPropertiesAsync(ManagedDevice device, CredentialProfile? credentials, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["driver"] = DriverName });
}
