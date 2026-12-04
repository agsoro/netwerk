import { useCallback, useEffect, useRef, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  EntityLink,
  LoadingState,
  NoticeBanner,
  PageHeader,
  StatCard,
  StatusDot
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { hrefFor } from '../router';
import type {
  AlarmRecord,
  DeviceSummary,
  FirmwareOverview,
  HeartbeatDto,
  NetworkTestResult,
  UserIdentity
} from '../types';
import { extractDeviceIdFromText, formatBps } from '../utils/format';

const FALLBACK_IDENTITY: UserIdentity = {
  user: '',
  name: '',
  email: '',
  groups: [],
  permissions: {
    canView: true,
    canManageInventory: true,
    canEditConfig: true,
    canRunTests: true,
    canBackupConfig: true,
    canAckAlarm: true,
    canEditDashboard: true,
    canWriteDevice: false,
    canUseTerminal: false
  },
  modules: {
    dashboards: true,
    devices: true,
    vlans: true,
    tests: true,
    topology: true,
    backups: true,
    alarms: true,
    logs: true,
    heartbeat: true,
    discovery: true,
    terminal: false
  }
};

export function HomePage({
  onNavigate,
  identity
}: {
  onNavigate: (slug: string) => void;
  identity?: UserIdentity;
}) {
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [alarms, setAlarms] = useState<AlarmRecord[]>([]);
  const [heartbeat, setHeartbeat] = useState<HeartbeatDto | null>(null);
  const [testResults, setTestResults] = useState<NetworkTestResult[]>([]);
  const [firmware, setFirmware] = useState<FirmwareOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const deviceIdsRef = useRef<Set<string>>(new Set());

  useEffect(() => {
    deviceIdsRef.current = new Set(devices.map((d) => d.device.id));
  }, [devices]);

  const perms = usePermissions(identity ?? FALLBACK_IDENTITY);

  const load = useCallback(async () => {
    setLoading(true);
    const results = await Promise.allSettled([
      api.get<DeviceSummary[]>('/devices?summary=true'),
      api.get<AlarmRecord[]>('/alarms?includeCleared=false&limit=25'),
      api.get<HeartbeatDto>('/heartbeat'),
      api.get<{ results: NetworkTestResult[] }>('/tests?resultLimit=25'),
      api.get<FirmwareOverview>('/firmware')
    ]);

    const errors: string[] = [];

    if (results[0].status === 'fulfilled') {
      setDevices(Array.isArray(results[0].value) ? results[0].value : []);
    } else {
      errors.push(`Devices: ${(results[0].reason as Error)?.message ?? 'failed to load'}`);
    }

    if (results[1].status === 'fulfilled') {
      setAlarms(Array.isArray(results[1].value) ? results[1].value : []);
    } else {
      errors.push(`Alarms: ${(results[1].reason as Error)?.message ?? 'failed to load'}`);
    }

    if (results[2].status === 'fulfilled') {
      setHeartbeat(results[2].value);
    } else {
      errors.push(`Heartbeat: ${(results[2].reason as Error)?.message ?? 'failed to load'}`);
    }

    if (results[3].status === 'fulfilled') {
      setTestResults(results[3].value?.results ?? []);
    } else {
      errors.push(`Tests: ${(results[3].reason as Error)?.message ?? 'failed to load'}`);
    }

    if (results[4].status === 'fulfilled') {
      setFirmware(results[4].value);
    } else {
      errors.push(`Firmware: ${(results[4].reason as Error)?.message ?? 'failed to load'}`);
    }

    setError(errors.length > 0 ? `Some overview data failed to load — ${errors[0]}` : null);
    setLoading(false);
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  useSseReload(
    ['device_summary', 'heartbeat', 'device', 'poll_cycle_complete', 'alarm', 'alarm_acked', 'alarm_cleared', 'test_result'],
    () => {
      void load();
    },
    {
      debounceMs: 2500,
      onPatch: (ev, payload) => {
        if (ev === 'device_summary' && payload) {
          const updated = payload as DeviceSummary;
          if (updated?.device?.id) {
            if (!deviceIdsRef.current.has(updated.device.id)) {
              return false;
            }
            setDevices((prev) => {
              const idx = prev.findIndex((d) => d.device.id === updated.device.id);
              if (idx === -1) return prev;
              const next = prev.slice();
              next[idx] = updated;
              return next;
            });
            return true;
          }
          return true;
        }
        if (ev === 'heartbeat' && payload) {
          setHeartbeat(payload as HeartbeatDto);
          return true;
        }
        return false;
      }
    }
  );

  const online = heartbeat?.onlineDevices ?? devices.filter((d) => d.isOnline).length;
  const totalDevices = heartbeat?.managedDevices ?? devices.length;
  const activeAlarmCount = heartbeat?.activeAlarms ?? alarms.length;

  const passCount = testResults.filter((r) => r.success).length;
  const passRate = testResults.length > 0 ? Math.round((passCount / testResults.length) * 100) : null;

  const offlineDevices = devices.filter((d) => !d.isOnline);
  const unackedAlerts = alarms.filter(
    (a) => a.state === 'ACTIVE_UNACK' && ['critical', 'major', 'warning', 'error'].includes(a.severity.toLowerCase())
  );
  const failingTests = testResults.filter((r) => !r.success);
  const firmwareAlerts = (firmware?.devices ?? []).filter(
    (f) => f.rebootRequired || f.updatesAvailable > 0 || f.hasFleetDrift
  );

  const attentionCount =
    offlineDevices.length +
    unackedAlerts.length +
    failingTests.length +
    (firmware?.rebootRequiredCount ?? 0) +
    (firmware?.updatesAvailableCount ?? 0) +
    (firmware?.fleetDriftCount ?? 0);

  return (
    <div class="space-y-6">
      <PageHeader
        title="Overview"
        subtitle="Morning operator cockpit: fleet health, items needing attention, synthetic SLA checks, and live status."
        actions={
          <>
            <EntityLink href={hrefFor.topology()} class="btn-secondary">
              ❖ Topology
            </EntityLink>
            <Button variant="secondary" loading={loading} onClick={() => void load()}>
              Refresh
            </Button>
          </>
        }
      />

      {error && (
        <NoticeBanner
          tone="error"
          message={error}
          onDismiss={() => setError(null)}
          action={
            <Button size="sm" variant="secondary" onClick={() => void load()}>
              Retry
            </Button>
          }
        />
      )}

      {/* KPI Cards */}
      <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <StatCard
          label="Devices Online"
          value={
            <>
              {online} <span class="text-base font-normal text-slate-500">/ {totalDevices}</span>
            </>
          }
          subtext={
            <span class={offlineDevices.length > 0 ? 'text-rose-400' : 'text-emerald-400'}>
              {offlineDevices.length > 0 ? `${offlineDevices.length} offline` : 'All managed devices reachable'}
            </span>
          }
          tone={offlineDevices.length > 0 ? 'danger' : 'default'}
          onClick={() => onNavigate('devices')}
        />

        <StatCard
          label="Active Alarms"
          value={activeAlarmCount}
          subtext={unackedAlerts.length > 0 ? `${unackedAlerts.length} unacknowledged` : 'Unacknowledged & Active'}
          tone={activeAlarmCount > 0 ? 'danger' : 'success'}
          onClick={() => onNavigate('alarms')}
        />

        <StatCard
          label="Test Pass Rate"
          value={passRate == null ? '—' : `${passRate}%`}
          subtext={testResults.length > 0 ? `${passCount}/${testResults.length} recent checks passed` : 'No recent checks'}
          tone={passRate == null ? 'default' : passRate < 100 ? 'warning' : 'info'}
          onClick={() => onNavigate('tests')}
        />

        <StatCard
          label="Config Snapshots"
          value={heartbeat?.totalBackups ?? 0}
          subtext={`InfluxDB: ${heartbeat?.influxDbEnabled ? (heartbeat.influxDbHealthy ? 'Connected' : 'Buffered') : 'Off'}`}
          onClick={() => onNavigate('backups')}
        />
      </div>

      {loading && devices.length === 0 && !heartbeat ? (
        <Card>
          <LoadingState label="Loading overview…" />
        </Card>
      ) : !loading && devices.length === 0 ? (
        <Card tone="accent" padding="lg" class="bg-gradient-to-br from-slate-900 to-slate-950">
          <EmptyState
            icon="topology"
            title="Let's discover your network infrastructure"
            description="Start by configuring SNMP/SSH/API credentials, scanning a subnet to auto-detect routers, switches, firewalls, and hypervisors, or adding your first core device manually."
            action={
              perms.canManage ? (
                <div class="flex flex-wrap items-center justify-center gap-3">
                  <Button variant="secondary" onClick={() => onNavigate('config')}>
                    1. Add Credentials
                  </Button>
                  <Button variant="primary" onClick={() => onNavigate('devices')}>
                    2. Discover Subnet
                  </Button>
                  <Button variant="secondary" onClick={() => onNavigate('devices')}>
                    3. Add Device Manually
                  </Button>
                </div>
              ) : (
                <Button variant="secondary" onClick={() => onNavigate('devices')}>
                  View Devices
                </Button>
              )
            }
          />
        </Card>
      ) : (
        <>
          {/* Attention Required Panel */}
          <Card tone={attentionCount > 0 ? 'warning' : 'success'} class="space-y-3">
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <h2 class="font-semibold text-slate-100">Attention Required</h2>
                <Badge variant={attentionCount > 0 ? 'warning' : 'success'} size="xs">
                  {attentionCount > 0 ? `${attentionCount} item(s)` : 'All Clear'}
                </Badge>
              </div>
              <span class="text-[11px] text-slate-500">
                Offline · Unacked Alarms · Firmware · Failing SLA Tests
              </span>
            </div>

            {attentionCount === 0 ? (
              <div class="text-xs text-emerald-400/90 py-2">
                All systems nominal — no offline devices, unacknowledged alerts, firmware warnings, or failing SLA tests.
              </div>
            ) : (
              <div class="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-3 text-xs">
                {/* Offline Devices */}
                <div class="p-3 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="flex items-center justify-between">
                    <span class="font-semibold text-rose-300">Offline Devices ({offlineDevices.length})</span>
                    <Button variant="ghost" size="sm" class="!px-1.5 !py-0.5 text-sky-400" onClick={() => onNavigate('devices')}>
                      View
                    </Button>
                  </div>
                  {offlineDevices.length === 0 ? (
                    <div class="text-slate-500">None</div>
                  ) : (
                    <div class="space-y-1.5">
                      {offlineDevices.slice(0, 4).map((d) => (
                        <EntityLink
                          key={d.device.id}
                          href={hrefFor.device(d.device.id)}
                          class="flex items-center justify-between gap-2 p-1.5 rounded-lg bg-slate-900 hover:bg-slate-800"
                        >
                          <span class="truncate text-slate-200 font-medium">{d.device.name}</span>
                          <span class="font-mono text-[10px] text-slate-400 shrink-0">{d.device.host}</span>
                        </EntityLink>
                      ))}
                      {offlineDevices.length > 4 && (
                        <div class="text-[11px] text-slate-500">+{offlineDevices.length - 4} more offline</div>
                      )}
                    </div>
                  )}
                </div>

                {/* Unacked Critical/Warning Alarms */}
                <div class="p-3 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="flex items-center justify-between">
                    <span class="font-semibold text-amber-300">Unacked Alarms ({unackedAlerts.length})</span>
                    <Button variant="ghost" size="sm" class="!px-1.5 !py-0.5 text-sky-400" onClick={() => onNavigate('alarms')}>
                      Manage
                    </Button>
                  </div>
                  {unackedAlerts.length === 0 ? (
                    <div class="text-slate-500">None</div>
                  ) : (
                    <div class="space-y-1.5">
                      {unackedAlerts.slice(0, 4).map((a) => {
                        const devId = extractDeviceIdFromText(a.originator);
                        return (
                          <div key={a.id} class="p-1.5 rounded-lg bg-slate-900 space-y-0.5">
                            <div class="flex items-center justify-between gap-1">
                              {devId ? (
                                <EntityLink href={hrefFor.device(devId)} class="text-rose-300 hover:underline font-medium truncate">
                                  {a.originator}
                                </EntityLink>
                              ) : (
                                <EntityLink href={hrefFor.page('alarms')} class="text-rose-300 hover:underline font-medium truncate">
                                  {a.originator}
                                </EntityLink>
                              )}
                              <Badge variant="warning" size="xs" class="uppercase shrink-0">
                                {a.severity}
                              </Badge>
                            </div>
                            <div class="text-[11px] text-slate-400 truncate">{a.message}</div>
                          </div>
                        );
                      })}
                    </div>
                  )}
                </div>

                {/* Firmware Updates / Reboots / Drift */}
                <div class="p-3 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="flex items-center justify-between">
                    <span class="font-semibold text-sky-300">Firmware &amp; Drift ({firmwareAlerts.length})</span>
                    <Button variant="ghost" size="sm" class="!px-1.5 !py-0.5 text-sky-400" onClick={() => onNavigate('firmware')}>
                      Inspect
                    </Button>
                  </div>
                  {firmwareAlerts.length === 0 ? (
                    <div class="text-slate-500">Fleet up to date</div>
                  ) : (
                    <div class="space-y-1.5">
                      {firmwareAlerts.slice(0, 4).map((f) => (
                        <EntityLink
                          key={f.deviceId}
                          href={hrefFor.device(f.deviceId)}
                          class="flex items-center justify-between gap-2 p-1.5 rounded-lg bg-slate-900 hover:bg-slate-800"
                        >
                          <span class="truncate text-slate-200">{f.deviceName}</span>
                          <Badge variant="warning" size="xs" class="font-mono shrink-0">
                            {f.rebootRequired
                              ? 'Reboot'
                              : f.updatesAvailable > 0
                                ? `${f.updatesAvailable} upd`
                                : 'Drift'}
                          </Badge>
                        </EntityLink>
                      ))}
                      {firmwareAlerts.length > 4 && (
                        <div class="text-[11px] text-slate-500">+{firmwareAlerts.length - 4} more</div>
                      )}
                    </div>
                  )}
                </div>

                {/* Failing SLA Tests */}
                <div class="p-3 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="flex items-center justify-between">
                    <span class="font-semibold text-rose-300">Failing SLA Tests ({failingTests.length})</span>
                    <Button variant="ghost" size="sm" class="!px-1.5 !py-0.5 text-sky-400" onClick={() => onNavigate('tests')}>
                      Tests
                    </Button>
                  </div>
                  {failingTests.length === 0 ? (
                    <div class="text-slate-500">All checks passing</div>
                  ) : (
                    <div class="space-y-1.5">
                      {failingTests.slice(0, 4).map((r) => (
                        <EntityLink
                          key={r.id}
                          href={hrefFor.page('tests')}
                          class="block p-1.5 rounded-lg bg-slate-900 hover:bg-slate-800"
                        >
                          <div class="flex items-center justify-between gap-1">
                            <span class="text-slate-200 font-medium truncate">{r.testName}</span>
                            <span class="font-mono text-[10px] text-rose-300 shrink-0">{r.packetLossPercent}% loss</span>
                          </div>
                          <div class="text-[10px] text-slate-500 truncate">{r.target}</div>
                        </EntityLink>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            )}
          </Card>

          {/* Fleet Snapshot + Active Alarms */}
          <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
            <Card>
              <div class="flex items-center justify-between mb-3">
                <h2 class="font-semibold text-slate-200">Managed Devices</h2>
                <Button variant="ghost" size="sm" class="text-sky-400" onClick={() => onNavigate('devices')}>
                  View all ({totalDevices}) →
                </Button>
              </div>
              <div class="divide-y divide-slate-800">
                {devices.slice(0, 8).map((d) => (
                  <div key={d.device.id} class="py-2.5 flex items-center justify-between text-sm gap-2">
                    <div class="flex items-center gap-2.5 min-w-0">
                      <DeviceIcon
                        hint={{
                          name: d.device.name,
                          model: d.model,
                          vendorProfile: d.device.vendorProfile,
                          sysDescr: d.sysDescr,
                          interfaceCount: d.interfaceCount,
                          isManaged: true
                        }}
                      />
                      <div class="min-w-0">
                        <EntityLink href={hrefFor.device(d.device.id)} class="font-medium text-slate-100 hover:text-sky-300 flex items-center gap-2">
                          <StatusDot online={d.isOnline} size="sm" />
                          <span class="truncate">{d.device.name}</span>
                        </EntityLink>
                        <div class="text-xs text-slate-400 flex items-center gap-1.5 truncate">
                          <EntityLink href={hrefFor.location(d.device.site || 'default')} class="text-sky-400/80 hover:underline">
                            {d.device.site || 'default'}
                          </EntityLink>
                          <span>·</span>
                          <EntityLink href={hrefFor.ip(d.device.host)} class="font-mono hover:text-sky-300 hover:underline">
                            {d.device.host}
                          </EntityLink>
                          <span>· {d.model ?? d.device.vendorProfile}</span>
                        </div>
                      </div>
                    </div>
                    <div class="text-right text-xs text-slate-400 shrink-0">
                      <div>
                        {d.isOnline ? `${d.latencyMs.toFixed(1)} ms` : 'Offline'}
                        {(d.totalRxBps || d.totalTxBps) ? (
                          <span class="ml-1.5 font-mono text-[11px] text-sky-300">
                            {formatBps((d.totalRxBps ?? 0) + (d.totalTxBps ?? 0))}
                          </span>
                        ) : null}
                      </div>
                      <div>
                        <EntityLink href={hrefFor.device(d.device.id, 'interfaces')} class="hover:text-sky-300 hover:underline">
                          {d.interfacesUp}/{d.interfaceCount} ports
                        </EntityLink>
                        {' · '}
                        <EntityLink href={hrefFor.device(d.device.id, 'vlans')} class="hover:text-sky-300 hover:underline">
                          {d.vlanCount} VLANs
                        </EntityLink>
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            </Card>

            <Card>
              <div class="flex items-center justify-between mb-3">
                <h2 class="font-semibold text-slate-200">Active Alarms</h2>
                <Button variant="ghost" size="sm" class="text-sky-400" onClick={() => onNavigate('alarms')}>
                  Manage ({activeAlarmCount}) →
                </Button>
              </div>
              {alarms.length === 0 ? (
                <EmptyState
                  compact
                  icon="check"
                  title="All systems nominal"
                  description="No active alarms across your managed fleet."
                />
              ) : (
                <div class="space-y-2">
                  {alarms.slice(0, 6).map((a) => {
                    const devId = extractDeviceIdFromText(a.originator);
                    return (
                      <div key={a.id} class="p-3 rounded-lg bg-slate-950/70 border border-slate-800 text-xs">
                        <div class="flex items-center justify-between gap-2">
                          {devId ? (
                            <EntityLink href={hrefFor.device(devId)} class="font-semibold text-rose-400 hover:underline truncate">
                              {a.originator}
                            </EntityLink>
                          ) : (
                            <span class="font-semibold text-rose-400 truncate">{a.originator}</span>
                          )}
                          <Badge
                            variant={a.state === 'ACTIVE_UNACK' ? 'danger' : 'warning'}
                            size="xs"
                            class="uppercase shrink-0"
                          >
                            {a.state}
                          </Badge>
                        </div>
                        <div class="mt-1 text-slate-300">{a.message}</div>
                      </div>
                    );
                  })}
                </div>
              )}
            </Card>
          </div>
        </>
      )}
    </div>
  );
}
