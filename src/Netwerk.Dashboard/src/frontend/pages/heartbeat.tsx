import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { sseClient } from '../sse';
import type { HeartbeatDto } from '../types';
import { formatUptime } from '../utils/format';

export function HeartbeatPage() {
  const [hb, setHb] = useState<HeartbeatDto | null>(null);

  const load = () => {
    api.get<HeartbeatDto>('/heartbeat').then(setHb).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev, payload) => {
      if (ev === 'heartbeat' && payload) setHb(payload as HeartbeatDto);
    });
  }, []);

  return (
    <div class="space-y-6">
      <PageHeader
        title="Heartbeat"
        subtitle="Runtime health, polling engine telemetry, and storage backend status."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      {!hb ? (
        <div class="card p-8 text-center text-xs text-slate-400">Loading heartbeat...</div>
      ) : (
        <div class="grid grid-cols-1 md:grid-cols-3 gap-4">
          <div class="card p-4 space-y-1">
            <div class="text-xs text-slate-400 uppercase tracking-wider">Netwerk Version</div>
            <div class="text-xl font-bold text-sky-400">v{hb.version}</div>
            <div class="text-xs text-slate-500">Uptime: {formatUptime(hb.uptimeSeconds)}</div>
          </div>

          <div class="card p-4 space-y-1">
            <div class="text-xs text-slate-400 uppercase tracking-wider">Polling Engine</div>
            <div class="text-xl font-bold text-slate-100">{hb.totalPolls.toLocaleString()} polls</div>
            <div class="text-xs text-slate-500">
              Last cycle: {hb.lastPollCycleAt ? new Date(hb.lastPollCycleAt).toLocaleTimeString() : 'Pending'}
            </div>
          </div>

          <div class="card p-4 space-y-1">
            <div class="text-xs text-slate-400 uppercase tracking-wider">Storage Backends</div>
            <div class="text-sm text-emerald-400">SQLite (WAL): {hb.sqliteStatus.toUpperCase()}</div>
            <div class={`text-sm ${hb.influxDbHealthy ? 'text-emerald-400' : 'text-amber-400'}`}>
              InfluxDB 2.x: {hb.influxDbEnabled ? (hb.influxDbHealthy ? 'HEALTHY' : 'DEGRADED / BUFFERED') : 'DISABLED'}
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
