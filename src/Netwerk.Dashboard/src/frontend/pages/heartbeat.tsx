import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  LoadingState,
  NoticeBanner,
  PageHeader,
  StatCard
} from '../components/ui';
import { useSseReload } from '../hooks';
import type { HeartbeatDto } from '../types';
import { formatDurationMs, formatUptime } from '../utils/format';

export function HeartbeatPage() {
  const [hb, setHb] = useState<HeartbeatDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    setLoading(true);
    api
      .get<HeartbeatDto>('/heartbeat')
      .then((res) => {
        setHb(res);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load heartbeat.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(['heartbeat'], load, {
    debounceMs: 1500,
    onPatch: (ev, payload) => {
      if (ev === 'heartbeat' && payload) {
        setHb(payload as HeartbeatDto);
        setError(null);
        setLoading(false);
        return true;
      }
      return false;
    }
  });

  return (
    <div class="space-y-6">
      <PageHeader
        title="Heartbeat"
        subtitle="Runtime health, polling engine telemetry, concurrency, error counters, and storage backend status."
        actions={
          <Button variant="secondary" onClick={load} loading={loading && hb !== null}>
            Refresh
          </Button>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

      {hb?.configRestartRequired && (
        <NoticeBanner
          tone="warning"
          message="Service Restart Required — Runtime configuration changes have been saved that require restarting the Netwerk service to take full effect."
          action={
            <Badge variant="warning" size="xs" class="font-mono">
              RESTART PENDING
            </Badge>
          }
        />
      )}

      {loading && !hb ? (
        <Card>
          <LoadingState label="Loading heartbeat…" />
        </Card>
      ) : hb ? (
        <div class="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-4">
          <StatCard
            label="Netwerk Version"
            value={`v${hb.version}`}
            subtext={`Uptime: ${formatUptime(hb.uptimeSeconds)}`}
            tone="info"
          />

          <StatCard
            label="Polling Engine"
            value={`${hb.totalPolls.toLocaleString()} polls`}
            subtext={
              <span>
                Last: {hb.lastPollCycleAt ? new Date(hb.lastPollCycleAt).toLocaleTimeString() : 'Pending'} ·{' '}
                <span class="font-mono">{formatDurationMs(hb.lastPollDurationMs)}</span>
              </span>
            }
          />

          <StatCard
            label="Poller Scale & Errors"
            value={hb.pollConcurrency != null ? `${hb.pollConcurrency} workers` : '—'}
            tone={(hb.pollErrorCount ?? 0) > 0 ? 'danger' : 'success'}
            subtext={`Last cycle errors: ${hb.pollErrorCount ?? 0} · Fleet: ${hb.onlineDevices}/${hb.managedDevices} online`}
          />

          <Card class="space-y-2">
            <div class="text-[11px] font-medium uppercase tracking-wider text-slate-400">Storage Backends</div>
            <div class="flex items-center justify-between gap-2 text-xs">
              <span class="text-slate-300">SQLite (WAL)</span>
              <Badge variant={hb.sqliteStatus.toLowerCase() === 'ok' ? 'success' : 'warning'} size="xs" dot>
                {hb.sqliteStatus.toUpperCase()}
              </Badge>
            </div>
            <div class="flex items-center justify-between gap-2 text-xs">
              <span class="text-slate-300">InfluxDB 2.x</span>
              <Badge
                variant={!hb.influxDbEnabled ? 'neutral' : hb.influxDbHealthy ? 'success' : 'warning'}
                size="xs"
                dot={hb.influxDbEnabled}
              >
                {hb.influxDbEnabled ? (hb.influxDbHealthy ? 'HEALTHY' : 'DEGRADED / BUFFERED') : 'DISABLED'}
              </Badge>
            </div>
            <div class="text-[11px] text-slate-500 pt-1 border-t border-slate-800">
              Backups: {hb.totalBackups} · Tests: {hb.scheduledTests}
            </div>
          </Card>
        </div>
      ) : null}
    </div>
  );
}
