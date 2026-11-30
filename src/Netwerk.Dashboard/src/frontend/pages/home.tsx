import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import { PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import { sseClient } from '../sse';
import type { AlarmRecord, DeviceRuntimeState, HeartbeatDto, NetworkTestResult } from '../types';

export function HomePage({ onNavigate }: { onNavigate: (slug: string) => void }) {
  const [devices, setDevices] = useState<DeviceRuntimeState[]>([]);
  const [alarms, setAlarms] = useState<AlarmRecord[]>([]);
  const [heartbeat, setHeartbeat] = useState<HeartbeatDto | null>(null);
  const [testResults, setTestResults] = useState<NetworkTestResult[]>([]);

  const load = () => {
    api.get<DeviceRuntimeState[]>('/devices').then(setDevices).catch(() => {});
    api.get<AlarmRecord[]>('/alarms?includeCleared=false&limit=10').then(setAlarms).catch(() => {});
    api.get<HeartbeatDto>('/heartbeat').then(setHeartbeat).catch(() => {});
    api.get<{ results: NetworkTestResult[] }>('/tests?resultLimit=15').then((d) => setTestResults(d.results)).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (['device', 'alarm', 'alarm_cleared', 'heartbeat', 'test_result'].includes(ev)) {
        load();
      }
    });
  }, []);

  const online = devices.filter((d) => d.isOnline).length;
  const passCount = testResults.filter((r) => r.success).length;
  const passRate = testResults.length > 0 ? Math.round((passCount / testResults.length) * 100) : 100;

  return (
    <div class="space-y-6">
      <PageHeader
        title="Overview"
        subtitle="Real-time fleet health, active alarms, synthetic test status, and recent configuration backups."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <button onClick={() => onNavigate('devices')} class="card p-4 text-left hover:border-sky-500/40 transition">
          <div class="text-xs text-slate-400 uppercase tracking-wider">Devices Online</div>
          <div class="mt-2 text-2xl font-bold text-slate-100">
            {online} <span class="text-base font-normal text-slate-500">/ {devices.length}</span>
          </div>
          <div class="mt-1 text-xs text-emerald-400">SNMP + SSH Fleet</div>
        </button>

        <button onClick={() => onNavigate('alarms')} class="card p-4 text-left hover:border-rose-500/40 transition">
          <div class="text-xs text-slate-400 uppercase tracking-wider">Active Alarms</div>
          <div class={`mt-2 text-2xl font-bold ${alarms.length > 0 ? 'text-rose-400' : 'text-emerald-400'}`}>
            {alarms.length}
          </div>
          <div class="mt-1 text-xs text-slate-400">Unacknowledged & Active</div>
        </button>

        <button onClick={() => onNavigate('tests')} class="card p-4 text-left hover:border-sky-500/40 transition">
          <div class="text-xs text-slate-400 uppercase tracking-wider">Test Pass Rate</div>
          <div class="mt-2 text-2xl font-bold text-sky-400">{passRate}%</div>
          <div class="mt-1 text-xs text-slate-400">{testResults.length} recent checks</div>
        </button>

        <button onClick={() => onNavigate('backups')} class="card p-4 text-left hover:border-sky-500/40 transition">
          <div class="text-xs text-slate-400 uppercase tracking-wider">Config Snapshots</div>
          <div class="mt-2 text-2xl font-bold text-slate-100">{heartbeat?.totalBackups ?? 0}</div>
          <div class="mt-1 text-xs text-slate-400">
            InfluxDB: {heartbeat?.influxDbEnabled ? (heartbeat.influxDbHealthy ? 'Connected' : 'Buffered') : 'Off'}
          </div>
        </button>
      </div>

      <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <div class="card p-4">
          <div class="flex items-center justify-between mb-3">
            <h2 class="font-semibold text-slate-200">Managed Devices</h2>
            <button onClick={() => onNavigate('devices')} class="text-xs text-sky-400 hover:underline">
              View all →
            </button>
          </div>
          {devices.length === 0 ? (
            <div class="text-sm text-slate-500 py-6 text-center">
              No devices configured yet. Add a MikroTik router or run subnet discovery.
            </div>
          ) : (
            <div class="divide-y divide-slate-800">
              {devices.slice(0, 8).map((d) => (
                <div key={d.device.id} class="py-2.5 flex items-center justify-between text-sm">
                  <div class="flex items-center gap-2.5">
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
                    <div>
                      <EntityLink href={hrefFor.device(d.device.id)} class="font-medium text-slate-100 hover:text-sky-300 flex items-center gap-2">
                        <span class={`w-2 h-2 rounded-full ${d.isOnline ? 'bg-emerald-400' : 'bg-rose-500'}`} />
                        {d.device.name}
                      </EntityLink>
                      <div class="text-xs text-slate-400 flex items-center gap-1.5">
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
                  <div class="text-right text-xs text-slate-400">
                    <div>{d.isOnline ? `${d.latencyMs.toFixed(1)} ms` : 'Offline'}</div>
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
          )}
        </div>

        <div class="card p-4">
          <div class="flex items-center justify-between mb-3">
            <h2 class="font-semibold text-slate-200">Active Alarms</h2>
            <button onClick={() => onNavigate('alarms')} class="text-xs text-sky-400 hover:underline">
              Manage →
            </button>
          </div>
          {alarms.length === 0 ? (
            <div class="text-sm text-emerald-400/90 py-6 text-center">All systems nominal — no active alarms.</div>
          ) : (
            <div class="space-y-2">
              {alarms.slice(0, 6).map((a) => (
                <div key={a.id} class="p-3 rounded-lg bg-slate-950/70 border border-slate-800 text-xs">
                  <div class="flex items-center justify-between">
                    <span class="font-semibold text-rose-400">{a.originator}</span>
                    <span class="px-1.5 py-0.5 rounded bg-rose-500/20 text-rose-300 uppercase">{a.state}</span>
                  </div>
                  <div class="mt-1 text-slate-300">{a.message}</div>
                </div>
              ))}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
