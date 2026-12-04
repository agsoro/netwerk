using Netwerk.Core;
using Netwerk.Drivers;

namespace Netwerk.Dashboard.Services;

public sealed partial class DashboardDataService
{
    public async Task<(ConfigSnapshot? Snapshot, bool Changed, string? Error)> CaptureBackupAsync(
        string deviceId,
        string triggeredBy,
        CancellationToken ct)
    {
        var device = _inventory.GetDevice(deviceId);
        if (device is null)
        {
            return (null, false, "Device not found.");
        }

        var creds = _inventory.GetCredentialProfile(device.CredentialProfileId);
        var driver = _driverFactory.CreateDriver(device.DriverType, device.VendorProfile);

        // If this device is a detected Proxmox VM/LXC whose own driver doesn't support backups (or is a regular host),
        // fetch its VM config directly from its parent Proxmox hypervisor!
        var state = GetDeviceState(device.Id);
        var vmid = 0;
        var isProxmoxVm = state?.ExtendedProperties.GetValueOrDefault("isVirtualMachine") == "true" &&
                          state.ExtendedProperties.TryGetValue("proxmoxHostId", out var pveHostId) &&
                          !string.IsNullOrWhiteSpace(pveHostId) &&
                          state.ExtendedProperties.TryGetValue("proxmoxVmid", out var vmidStr) &&
                          int.TryParse(vmidStr, out vmid);

        if (driver is not IConfigBackupDriver && !isProxmoxVm)
        {
            return (null, false, $"Driver '{driver.DriverName}' does not support config backups.");
        }

        var orig = $"{device.Name} ({device.Id})";
        try
        {
            ConfigSnapshot? primarySnapshot = null;
            var primaryChanged = false;

            // 1. OS / Running Config (from the device's own driver, e.g. OPNsense config.xml, RouterOS /export, Netgear/Zyxel, Proxmox node)
            var shouldCaptureOs = driver is IConfigBackupDriver && (!isProxmoxVm || !IsRegularHost(device));
            if (shouldCaptureOs)
            {
                string osContent;
                if (driver is ProxmoxApiDriver pveBackupDriver)
                {
                    var (pveContent, guests) = await pveBackupDriver.ExportRunningConfigWithGuestsAsync(device, creds, ct);
                    osContent = pveContent;
                    if (state is not null && guests.Count > 0)
                    {
                        state.ProxmoxGuests = guests;
                        CorrelateProxmoxVms();
                    }
                }
                else
                {
                    osContent = await ((IConfigBackupDriver)driver).ExportRunningConfigAsync(device, creds, ct);
                }

                var hadPriorOs = _backups.GetBackups(device.Id, limit: 1, configType: "os").Count > 0;
                var (osSnap, osChanged) = _backups.SaveBackupIfChanged(device.Id, device.Name, osContent, triggeredBy, configType: "os");
                primarySnapshot = osSnap;
                primaryChanged = osChanged;

                _audit.Record(triggeredBy, "config_backup", device.Name, osChanged ? $"Saved OS revision #{osSnap.Id}" : "No OS config changes", true);
                if (osChanged && hadPriorOs)
                {
                    var alarm = _alarms.Raise(orig, "config_drift:os", "info", $"OS configuration changed on {device.Name} (revision #{osSnap.Id})");
                    _sse.Broadcast("alarm", alarm);
                }

                _sse.Broadcast("backup", new { osSnap.Id, osSnap.DeviceId, osSnap.DeviceName, osSnap.ConfigType, osSnap.CapturedAt, changed = osChanged });
            }

            // 2. HW / Platform Config (e.g. Proxmox VM/LXC .conf from its parent hypervisor)
            if (isProxmoxVm)
            {
                var pveHost = _inventory.GetDevice(state!.ExtendedProperties["proxmoxHostId"]);
                if (pveHost is not null)
                {
                    var pveCreds = _inventory.GetCredentialProfile(pveHost.CredentialProfileId);
                    var pveNode = state.ExtendedProperties.GetValueOrDefault("proxmoxNode") ?? pveHost.Name;
                    var vmType = state.ExtendedProperties.GetValueOrDefault("vmType") ?? "qemu";
                    var pveDriver = new ProxmoxApiDriver();
                    var hwContent = await pveDriver.ExportSingleGuestConfigAsync(pveHost, pveCreds, pveNode, vmType, vmid, ct);

                    var hadPriorHw = _backups.GetBackups(device.Id, limit: 1, configType: "hw").Count > 0;
                    var (hwSnap, hwChanged) = _backups.SaveBackupIfChanged(device.Id, device.Name, hwContent, triggeredBy, configType: "hw");
                    primarySnapshot ??= hwSnap;
                    primaryChanged = primaryChanged || hwChanged;

                    _audit.Record(triggeredBy, "config_backup_hw", device.Name, hwChanged ? $"Saved HW/VM revision #{hwSnap.Id}" : "No HW/VM config changes", true);
                    if (hwChanged && hadPriorHw)
                    {
                        var alarm = _alarms.Raise(orig, "config_drift:hw", "info", $"HW/VM configuration changed on {device.Name} (revision #{hwSnap.Id})");
                        _sse.Broadcast("alarm", alarm);
                    }

                    _sse.Broadcast("backup", new { hwSnap.Id, hwSnap.DeviceId, hwSnap.DeviceName, hwSnap.ConfigType, hwSnap.CapturedAt, changed = hwChanged });
                }
            }

            if (_alarms.Clear(orig, "backup_failed") > 0)
            {
                _sse.Broadcast("alarm_cleared", new { originator = orig, type = "backup_failed" });
            }

            // If this is a Proxmox hypervisor, also link/save individual HW (vm-conf) backups to their matched VM devices!
            if (driver is ProxmoxApiDriver && state is { ProxmoxGuests.Count: > 0 })
            {
                SaveLinkedProxmoxVmBackups(device, state, $"proxmox:{device.Name}");
            }

            return (primarySnapshot, primaryChanged, null);
        }
        catch (Exception ex)
        {
            _audit.Record(triggeredBy, "config_backup", device.Name, ex.Message, false);
            if (IsAuthFailure(ex.Message))
            {
                MarkAuthBlocked(device.Id);
            }

            if (IsRegularHost(device) && IsAuthFailure(ex.Message))
            {
                if (_alarms.Clear(orig, "backup_failed") > 0)
                {
                    _sse.Broadcast("alarm_cleared", new { originator = orig, type = "backup_failed" });
                }

                Log.Info("Backup", $"Skipping backup alarm for regular host {device.Name} ({device.Host}): {ex.Message}");
                return (null, false, ex.Message);
            }

            var alarm = _alarms.Raise(orig, "backup_failed", "warning", $"Config backup failed on {device.Name}: {ex.Message}");
            _sse.Broadcast("alarm", alarm);
            return (null, false, ex.Message);
        }
    }

    private void SaveLinkedProxmoxVmBackups(ManagedDevice pveHost, DeviceRuntimeState pveState, string triggeredBy)
    {
        CorrelateProxmoxVms();
        var allStates = GetDeviceStates();
        foreach (var guest in pveState.ProxmoxGuests.Where(g => !string.IsNullOrWhiteSpace(g.ConfigText)))
        {
            var vmState = allStates.FirstOrDefault(s =>
                s.ExtendedProperties.GetValueOrDefault("proxmoxHostId") == pveHost.Id &&
                s.ExtendedProperties.GetValueOrDefault("proxmoxVmid") == guest.Vmid.ToString());
            if (vmState is null)
            {
                continue;
            }

            var header = $"# Proxmox {guest.Type.ToUpperInvariant()} {guest.Vmid} ({guest.Name}) on {pveHost.Name} (node: {guest.Node})\n";
            var (snap, changed) = _backups.SaveBackupIfChanged(vmState.Device.Id, vmState.Device.Name, header + guest.ConfigText, triggeredBy, configType: "hw");
            if (changed)
            {
                _sse.Broadcast("backup", new { snap.Id, snap.DeviceId, snap.DeviceName, snap.ConfigType, snap.CapturedAt, changed });
            }
        }
    }

    public async Task CaptureAllBackupsAsync(CancellationToken ct)
    {
        foreach (var device in _inventory.GetDevices().Where(d => d.Enabled))
        {
            var st = GetDeviceState(device.Id);
            var isProxmoxVm = st?.ExtendedProperties.GetValueOrDefault("isVirtualMachine") == "true";
            if (IsRegularHost(device) && !isProxmoxVm)
            {
                continue;
            }

            if (IsAuthBlocked(device.Id) && !isProxmoxVm)
            {
                continue;
            }

            if (isProxmoxVm &&
                st?.ExtendedProperties.TryGetValue("proxmoxHostId", out var pveHostId) == true &&
                !string.IsNullOrWhiteSpace(pveHostId) &&
                IsAuthBlocked(pveHostId))
            {
                continue;
            }

            var driver = _driverFactory.CreateDriver(device.DriverType, device.VendorProfile);
            if (driver is not IConfigBackupDriver && !isProxmoxVm)
            {
                continue;
            }

            await CaptureBackupAsync(device.Id, "scheduler", ct);
        }
    }

    public HeartbeatDto GetHeartbeat()
    {
        var states = GetDeviceStates();
        return new HeartbeatDto
        {
            Version = DashboardServer.AppVersion,
            StartedAt = _startedAt,
            UptimeSeconds = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
            ManagedDevices = states.Count,
            OnlineDevices = states.Count(s => s.IsOnline),
            ActiveAlarms = _alarms.GetActiveCount(),
            TotalBackups = _backups.GetTotalCount(),
            ScheduledTests = _tests.GetDefinitions().Count(t => t.Enabled),
            TotalPolls = Interlocked.Read(ref _totalPolls),
            LastPollCycleAt = _lastPollCycleAt,
            LastPollDurationMs = Interlocked.Read(ref _lastPollDurationMs),
            PollConcurrency = Math.Clamp(_config.Polling.MaxConcurrency, 4, 128),
            PollErrorCount = Volatile.Read(ref _lastPollErrorCount),
            ConfigRestartRequired = _configRestartRequired,
            InfluxDbEnabled = _telemetry.IsEnabled,
            InfluxDbHealthy = _telemetry.IsHealthy,
            SqliteStatus = "ok"
        };
    }

    public Task<DeviceChangeResult> ApplyWriteBackAsync(
        string deviceId,
        DeviceChangeRequest request,
        string actor,
        CancellationToken ct)
    {
        _audit.Record(actor, "device_write_blocked", deviceId, $"Operation '{request.Operation}' rejected: v1 is read-only", false);
        return Task.FromResult(new DeviceChangeResult(false, "Device write-back is planned for v2 (Netwerk v1 runs in read-only inventory/backup mode)."));
    }
}
