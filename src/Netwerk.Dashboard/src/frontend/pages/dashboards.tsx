import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { TelemetryChart } from '../components/TelemetryChart';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  LoadingState,
  NoticeBanner,
  PageHeader,
  StatCard,
  TrafficCell,
  useToast
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { EntityLink, hrefFor } from '../router';
import type {
  DashboardLayout,
  DeviceSummary,
  HeartbeatDto,
  NetworkTestResult,
  NetworksOverview,
  UserIdentity
} from '../types';

const COL_SPAN_CLASS: Record<number, string> = {
  3: 'md:col-span-3',
  4: 'md:col-span-4',
  5: 'md:col-span-5',
  6: 'md:col-span-6',
  7: 'md:col-span-7',
  8: 'md:col-span-8',
  9: 'md:col-span-9',
  10: 'md:col-span-10',
  11: 'md:col-span-11',
  12: 'md:col-span-12'
};

export function DashboardsPage({ identity }: { identity: UserIdentity }) {
  const [layouts, setLayouts] = useState<DashboardLayout[]>([]);
  const [activeId, setActiveId] = useState<string>('default');
  const [loading, setLoading] = useState(true);
  const [heartbeat, setHeartbeat] = useState<HeartbeatDto | null>(null);
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [testResults, setTestResults] = useState<NetworkTestResult[]>([]);
  const [networks, setNetworks] = useState<NetworksOverview | null>(null);
  const [refreshTick, setRefreshTick] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [savedMsg, setSavedMsg] = useState<string | null>(null);

  const { canEditDashboard: canEdit } = usePermissions(identity);
  const toast = useToast();

  const loadLiveData = useCallback(() => {
    Promise.allSettled([
      api.get<HeartbeatDto>('/heartbeat'),
      api.get<DeviceSummary[]>('/devices?summary=true'),
      api.get<{ results: NetworkTestResult[] }>('/tests?resultLimit=50'),
      api.get<NetworksOverview>('/networks')
    ]).then(([hbRes, devRes, testRes, netRes]) => {
      if (hbRes.status === 'fulfilled') setHeartbeat(hbRes.value);
      if (devRes.status === 'fulfilled') setDevices(Array.isArray(devRes.value) ? devRes.value : []);
      if (testRes.status === 'fulfilled') setTestResults(testRes.value.results ?? []);
      if (netRes.status === 'fulfilled') setNetworks(netRes.value);
      setRefreshTick((t) => t + 1);
    });
  }, []);

  const load = useCallback(() => {
    setLoading(true);
    api
      .get<DashboardLayout[]>('/dashboards')
      .then((list) => {
        setLayouts(list);
        setActiveId((prev) => (list.length > 0 && !list.some((l) => l.id === prev) ? list[0].id : prev));
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load dashboards.');
      })
      .finally(() => {
        setLoading(false);
      });
    loadLiveData();
  }, [loadLiveData]);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(
    ['heartbeat', 'poll_cycle_complete', 'alarm', 'alarm_acked', 'alarm_cleared', 'test_result'],
    loadLiveData,
    {
      debounceMs: 2500,
      onPatch: (ev, payload) => {
        if (ev === 'heartbeat' && payload) {
          setHeartbeat(payload as HeartbeatDto);
          return true;
        }
        return false;
      }
    }
  );

  const active = layouts.find((l) => l.id === activeId) ?? layouts[0];

  const addWidget = async (type: string, title: string, w = 4, settings: Record<string, string> = {}) => {
    if (!active) return;
    setError(null);
    const updated: DashboardLayout = {
      ...active,
      widgets: [
        ...active.widgets,
        { id: `w-${Date.now().toString(36)}`, type, title, x: 0, y: active.widgets.length, w, h: 2, settings }
      ]
    };
    try {
      await api.post('/dashboards', updated);
      setSavedMsg('Dashboard saved.');
      toast.success(`Added "${title}" widget.`);
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save dashboard.';
      setError(msg);
      toast.error(msg);
    }
  };

  const removeWidget = async (widgetId: string) => {
    if (!active) return;
    setError(null);
    const updated: DashboardLayout = {
      ...active,
      widgets: active.widgets.filter((w) => w.id !== widgetId)
    };
    try {
      await api.post('/dashboards', updated);
      toast.success('Widget removed.');
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to remove widget.';
      setError(msg);
      toast.error(msg);
    }
  };

  const passCount = testResults.filter((r) => r.success).length;
  const passRate = testResults.length > 0 ? Math.round((passCount / testResults.length) * 100) : null;

  const topTalkers = [...devices]
    .filter((d) => (d.totalRxBps ?? 0) + (d.totalTxBps ?? 0) > 0)
    .sort((a, b) => (b.totalRxBps ?? 0) + (b.totalTxBps ?? 0) - ((a.totalRxBps ?? 0) + (a.totalTxBps ?? 0)))
    .slice(0, 6);

  const topVlans = [...(networks?.vlans ?? [])].sort((a, b) => b.portCount - a.portCount).slice(0, 6);

  const firstOnlineDevice = devices.find((d) => d.isOnline) ?? devices[0];

  const online = heartbeat?.onlineDevices ?? devices.filter((d) => d.isOnline).length;
  const total = heartbeat?.managedDevices ?? devices.length;
  const healthPct = total > 0 ? Math.round((online / total) * 100) : 0;

  return (
    <div class="space-y-6">
      <PageHeader
        title="Dashboards"
        subtitle="Live customizable operational boards with fleet health, top talkers, VLAN summaries, and ApexCharts telemetry."
        actions={
          canEdit ? (
            <>
              <Button variant="secondary" size="sm" onClick={() => addWidget('fleet-status', 'Fleet Health', 4)}>
                + Fleet Health
              </Button>
              <Button variant="secondary" size="sm" onClick={() => addWidget('active-alarms', 'Alarm Counter', 4)}>
                + Alarms
              </Button>
              <Button variant="secondary" size="sm" onClick={() => addWidget('test-pass-rate', 'Test Pass Rate', 4)}>
                + Test Rate
              </Button>
              <Button
                variant="secondary"
                size="sm"
                onClick={() => addWidget('top-talkers', 'Top Talkers (Live bps)', 6)}
              >
                + Top Talkers
              </Button>
              <Button variant="secondary" size="sm" onClick={() => addWidget('vlan-summary', 'VLAN Summary', 6)}>
                + VLAN Summary
              </Button>
              <Button
                variant="secondary"
                size="sm"
                onClick={() =>
                  addWidget('telemetry-chart', 'Device Latency Telemetry', 6, {
                    deviceId: firstOnlineDevice?.device.id ?? '',
                    measurement: 'device_health',
                    field: 'latency_ms'
                  })
                }
              >
                + Telemetry Chart
              </Button>
            </>
          ) : (
            <Button variant="secondary" onClick={load} loading={loading && layouts.length > 0}>
              Refresh
            </Button>
          )
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}
      {savedMsg && <NoticeBanner message={savedMsg} tone="success" onDismiss={() => setSavedMsg(null)} />}

      {layouts.length > 1 && (
        <div class="flex flex-wrap items-center gap-2">
          {layouts.map((l) => (
            <Button
              key={l.id}
              variant={l.id === active?.id ? 'primary' : 'secondary'}
              size="sm"
              onClick={() => setActiveId(l.id)}
            >
              {l.name}
            </Button>
          ))}
        </div>
      )}

      {loading && layouts.length === 0 ? (
        <Card>
          <LoadingState label="Loading dashboard layout…" />
        </Card>
      ) : !active || active.widgets.length === 0 ? (
        <Card>
          <EmptyState
            icon="dashboard"
            title="No widgets on this dashboard"
            description={
              canEdit
                ? 'Use the buttons in the header to add Fleet Health, Alarms, Top Talkers, or Telemetry widgets.'
                : 'No widgets are configured for this operational board yet.'
            }
          />
        </Card>
      ) : (
        <div class="grid grid-cols-1 md:grid-cols-12 gap-4">
          {active.widgets.map((w) => {
            const span = COL_SPAN_CLASS[Math.min(12, Math.max(3, w.w))] ?? 'md:col-span-4';

            return (
              <Card key={w.id} class={`${span} flex flex-col justify-between`}>
                <div class="flex items-center justify-between mb-3">
                  <h3 class="text-sm font-semibold text-slate-200">{w.title}</h3>
                  {canEdit && (
                    <Button
                      variant="ghost"
                      size="icon"
                      onClick={() => removeWidget(w.id)}
                      aria-label={`Remove ${w.title} widget`}
                      class="text-slate-500 hover:text-rose-400"
                    >
                      ✕
                    </Button>
                  )}
                </div>

                <div class="text-xs text-slate-400 flex-1">
                  {w.type === 'fleet-status' && (
                    <div class="space-y-2.5">
                      <StatCard
                        label="Fleet Reachability"
                        value={
                          <span>
                            {online} <span class="text-base font-normal text-slate-500">/ {total} Online</span>
                          </span>
                        }
                        subtext={
                          total - online > 0 ? `${total - online} device(s) offline` : 'All managed devices reachable'
                        }
                        tone={healthPct === 100 ? 'success' : healthPct >= 80 ? 'warning' : 'danger'}
                        icon={<Badge variant="neutral" size="xs">{healthPct}%</Badge>}
                      />
                      <div class="w-full h-2 rounded-full bg-slate-800 overflow-hidden">
                        <div
                          class={`h-full rounded-full ${
                            healthPct === 100 ? 'bg-emerald-400' : healthPct >= 80 ? 'bg-amber-400' : 'bg-rose-500'
                          }`}
                          style={{ width: `${healthPct}%` }}
                        />
                      </div>
                    </div>
                  )}

                  {w.type === 'active-alarms' && (
                    <div class="space-y-2">
                      <StatCard
                        label="Active Alerts"
                        value={`${heartbeat?.activeAlarms ?? 0} Active`}
                        tone={(heartbeat?.activeAlarms ?? 0) > 0 ? 'danger' : 'success'}
                        href={hrefFor.page('alarms')}
                        subtext="Open Alarms Console →"
                      />
                    </div>
                  )}

                  {w.type === 'test-pass-rate' && (
                    <StatCard
                      label="Synthetic SLA Pass Rate"
                      value={passRate == null ? '—' : `${passRate}%`}
                      tone={passRate == null ? 'default' : passRate < 100 ? 'warning' : 'info'}
                      subtext={
                        testResults.length > 0
                          ? `${passCount} of ${testResults.length} recent checks passed (${heartbeat?.scheduledTests ?? 0} scheduled)`
                          : `${heartbeat?.scheduledTests ?? 0} scheduled · no results yet`
                      }
                    />
                  )}

                  {w.type === 'top-talkers' && (
                    <div class="space-y-2">
                      {topTalkers.length === 0 ? (
                        <EmptyState title="No live traffic rates recorded yet" compact />
                      ) : (
                        topTalkers.map((d) => (
                          <div
                            key={d.device.id}
                            class="flex items-center justify-between gap-2 py-1 border-b border-slate-800/70 last:border-0"
                          >
                            <EntityLink
                              href={hrefFor.device(d.device.id)}
                              class="text-slate-200 hover:text-sky-300 font-medium truncate"
                            >
                              {d.device.name}
                            </EntityLink>
                            <TrafficCell rxBps={d.totalRxBps} txBps={d.totalTxBps} compact />
                          </div>
                        ))
                      )}
                    </div>
                  )}

                  {w.type === 'vlan-summary' && (
                    <div class="space-y-2">
                      {topVlans.length === 0 ? (
                        <EmptyState title="No 802.1Q VLANs discovered yet" compact />
                      ) : (
                        topVlans.map((v) => (
                          <div
                            key={v.vlanId}
                            class="flex items-center justify-between gap-2 py-1 border-b border-slate-800/70 last:border-0"
                          >
                            <EntityLink href={hrefFor.vlan(v.vlanId)} class="hover:underline truncate">
                              <Badge variant="vlan" size="xs" class="font-mono">
                                VLAN {v.vlanId}
                                {v.vlanName && v.vlanName !== `VLAN ${v.vlanId}` ? ` · ${v.vlanName}` : ''}
                              </Badge>
                            </EntityLink>
                            <span class="text-slate-400 shrink-0 tabular-nums">
                              {v.deviceCount} dev · {v.portCount} ports
                            </span>
                          </div>
                        ))
                      )}
                    </div>
                  )}

                  {w.type === 'telemetry-chart' &&
                    (() => {
                      const targetDevId = w.settings.deviceId || firstOnlineDevice?.device.id;
                      const targetDev = devices.find((d) => d.device.id === targetDevId);
                      if (!targetDevId) {
                        return <EmptyState title="Add a device to display telemetry charts" compact />;
                      }
                      const meas = w.settings.measurement || 'device_health';
                      const fld = w.settings.field || 'latency_ms';
                      return (
                        <TelemetryChart
                          deviceId={targetDevId}
                          measurement={meas}
                          field={fld}
                          title={targetDev ? `${targetDev.device.name} (${fld})` : fld}
                          unit={fld === 'cpu_load' || fld === 'cpu_percent' ? '%' : fld === 'latency_ms' ? 'ms' : ''}
                          height={170}
                          refreshKey={refreshTick}
                        />
                      );
                    })()}

                  {![
                    'fleet-status',
                    'active-alarms',
                    'test-pass-rate',
                    'top-talkers',
                    'vlan-summary',
                    'telemetry-chart'
                  ].includes(w.type) && <div class="py-4 text-slate-500">Widget type: {w.type}</div>}
                </div>
              </Card>
            );
          })}
        </div>
      )}
    </div>
  );
}
