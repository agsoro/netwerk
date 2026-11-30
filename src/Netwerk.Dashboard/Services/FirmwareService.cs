using System.Text.RegularExpressions;
using Netwerk.Core;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    [GeneratedRegex(@"\d+", RegexOptions.Compiled)]
    private static partial Regex VersionNumberRegex();

    public FirmwareOverviewDto GetFirmwareOverview()
    {
        var states = GetDeviceStates();
        var rows = new List<FirmwareDeviceRowDto>(states.Count);

        foreach (var st in states)
        {
            var ext = st.ExtendedProperties;
            var status = ext.GetValueOrDefault("firmwareUpdateStatus") ?? "unknown";
            var latest = ext.GetValueOrDefault("firmwareLatestVersion");
            var channel = ext.GetValueOrDefault("firmwareUpdateChannel");
            var summary = ext.GetValueOrDefault("firmwareUpdateSummary") ?? ext.GetValueOrDefault("firmwareMessage");
            var rebootRequired = string.Equals(ext.GetValueOrDefault("firmwareRebootRequired"), "Yes", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(ext.GetValueOrDefault("rebootRequired"), "Yes", StringComparison.OrdinalIgnoreCase);

            var updatesCount = 0;
            if (ext.TryGetValue("firmwareUpdatesCount", out var cntStr) && int.TryParse(cntStr, out var parsedCnt))
            {
                updatesCount = Math.Max(0, parsedCnt);
            }

            var pendingItems = new List<string>();
            if (ext.TryGetValue("firmwarePendingItems", out var rawItems) && !string.IsNullOrWhiteSpace(rawItems))
            {
                pendingItems = rawItems
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
            }

            if (updatesCount == 0 && pendingItems.Count > 0)
            {
                updatesCount = pendingItems.Count;
            }

            if (rebootRequired && status.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                status = "reboot-required";
            }

            rows.Add(new FirmwareDeviceRowDto
            {
                DeviceId = st.Device.Id,
                DeviceName = st.Device.Name,
                Host = st.Device.Host,
                Site = st.Device.Site,
                VendorProfile = st.Device.VendorProfile,
                DriverType = st.Device.DriverType,
                Model = st.Model,
                IsOnline = st.IsOnline,
                CurrentVersion = st.FirmwareVersion,
                LatestVersion = latest,
                UpdateStatus = status,
                UpdatesAvailable = updatesCount,
                RebootRequired = rebootRequired,
                Channel = channel,
                Summary = summary,
                PendingItems = pendingItems,
                LastPolledAt = st.LastPolledAt
            });
        }

        // Cross-fleet version consistency check per (VendorProfile, Model)
        var modelGroups = rows
            .Where(r => !string.IsNullOrWhiteSpace(r.Model) && !string.IsNullOrWhiteSpace(r.CurrentVersion))
            .GroupBy(r => $"{r.VendorProfile.ToLowerInvariant()}|{r.Model!.Trim().ToLowerInvariant()}");

        foreach (var group in modelGroups)
        {
            var members = group.ToList();
            if (members.Count < 2)
            {
                continue;
            }

            var newest = members
                .Select(m => m.CurrentVersion!)
                .OrderByDescending(v => v, NaturalVersionComparer.Instance)
                .First();

            foreach (var m in members)
            {
                m.FleetNewestVersion = newest;
                if (NaturalVersionComparer.Instance.Compare(m.CurrentVersion!, newest) < 0)
                {
                    m.HasFleetDrift = true;
                    if (m.UpdateStatus.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
                        m.UpdateStatus.Equals("up-to-date", StringComparison.OrdinalIgnoreCase))
                    {
                        m.UpdateStatus = "fleet-drift";
                        m.LatestVersion ??= newest;
                        m.UpdatesAvailable = Math.Max(1, m.UpdatesAvailable);
                        m.Summary ??= $"Behind fleet newest version {newest} (same model)";
                    }
                }
            }
        }

        var ordered = rows
            .OrderBy(r => StatusSortOrder(r.UpdateStatus))
            .ThenByDescending(r => r.UpdatesAvailable)
            .ThenBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new FirmwareOverviewDto
        {
            TotalDevices = ordered.Count,
            UpToDateCount = ordered.Count(r => r.UpdateStatus == "up-to-date"),
            UpdatesAvailableCount = ordered.Count(r => r.UpdateStatus == "update-available"),
            RebootRequiredCount = ordered.Count(r => r.RebootRequired || r.UpdateStatus == "reboot-required"),
            FleetDriftCount = ordered.Count(r => r.HasFleetDrift),
            UnknownCount = ordered.Count(r => r.UpdateStatus == "unknown"),
            TotalPendingUpdates = ordered.Sum(r => r.UpdatesAvailable),
            Devices = ordered
        };
    }

    private static int StatusSortOrder(string status) => status switch
    {
        "reboot-required" => 0,
        "update-available" => 1,
        "fleet-drift" => 2,
        "up-to-date" => 3,
        _ => 4
    };

    private sealed class NaturalVersionComparer : IComparer<string>
    {
        public static readonly NaturalVersionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var xNums = VersionNumberRegex().Matches(x).Select(m => long.TryParse(m.Value, out var n) ? n : 0L).ToList();
            var yNums = VersionNumberRegex().Matches(y).Select(m => long.TryParse(m.Value, out var n) ? n : 0L).ToList();

            var max = Math.Max(xNums.Count, yNums.Count);
            for (var i = 0; i < max; i++)
            {
                var a = i < xNums.Count ? xNums[i] : 0L;
                var b = i < yNums.Count ? yNums[i] : 0L;
                var cmp = a.CompareTo(b);
                if (cmp != 0)
                {
                    return cmp;
                }
            }

            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }
    }
}
