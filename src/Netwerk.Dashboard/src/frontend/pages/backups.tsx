import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  FilterBar,
  FilterSelect,
  LoadingState,
  NoticeBanner,
  PageHeader,
  SegmentedControl,
  Select,
  useToast
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { EntityLink, hrefFor } from '../router';
import type { ConfigDiffLine, ConfigSnapshot, DeviceSummary, UserIdentity } from '../types';

function ConfigTypeBadge({ type }: { type?: string }) {
  const isHw = (type || 'os').toLowerCase() === 'hw';
  return (
    <Badge variant={isHw ? 'hw' : 'info'} size="xs" class="uppercase tracking-wide">
      {isHw ? 'HW / VM-Conf' : 'OS Config'}
    </Badge>
  );
}

export function BackupsPage({ identity }: { identity: UserIdentity }) {
  const [backups, setBackups] = useState<ConfigSnapshot[]>([]);
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [loading, setLoading] = useState(true);
  const [filterDeviceId, setFilterDeviceId] = useState<string>('');
  const [filterConfigType, setFilterConfigType] = useState<string>('');
  const [triggerDeviceId, setTriggerDeviceId] = useState<string>('');
  const [triggering, setTriggering] = useState(false);
  const [diffLoading, setDiffLoading] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [selected, setSelected] = useState<ConfigSnapshot | null>(null);
  const [leftId, setLeftId] = useState<string>('');
  const [rightId, setRightId] = useState<string>('');
  const [diff, setDiff] = useState<ConfigDiffLine[]>([]);

  const { canBackupConfig: canBackup } = usePermissions(identity);
  const toast = useToast();

  const loadBackups = useCallback(() => {
    setLoading(true);
    const sp = new URLSearchParams({ limit: '100' });
    if (filterDeviceId) sp.set('deviceId', filterDeviceId);
    if (filterConfigType) sp.set('configType', filterConfigType);
    api
      .get<ConfigSnapshot[]>(`/backups?${sp.toString()}`)
      .then((list) => {
        setBackups(list);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load configuration backups.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, [filterDeviceId, filterConfigType]);

  const loadDevices = useCallback(() => {
    api
      .get<DeviceSummary[]>('/devices?summary=true')
      .then((list) => setDevices(Array.isArray(list) ? list : []))
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load device list.');
      });
  }, []);

  const load = useCallback(() => {
    loadBackups();
    loadDevices();
  }, [loadBackups, loadDevices]);

  useEffect(() => {
    loadBackups();
  }, [loadBackups]);

  useEffect(() => {
    loadDevices();
  }, [loadDevices]);

  useSseReload(['backup'], loadBackups, { debounceMs: 1500 });

  const triggerBackup = async () => {
    if (!triggerDeviceId) return;
    setTriggering(true);
    setNotice(null);
    setError(null);
    try {
      const res = await api.post<{ changed: boolean }>(`/devices/${encodeURIComponent(triggerDeviceId)}/backups`);
      const msg = res.changed ? 'New config snapshot captured.' : 'Config unchanged since last backup.';
      setNotice(msg);
      toast.success(msg);
      loadBackups();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Backup failed.';
      setError(msg);
      toast.error(msg);
    } finally {
      setTriggering(false);
    }
  };

  const viewSnapshot = async (id: number) => {
    setError(null);
    try {
      const full = await api.get<ConfigSnapshot>(`/backups/${id}`);
      setSelected(full);
    } catch (err) {
      const msg = err instanceof Error ? err.message : `Failed to load snapshot #${id}.`;
      setError(msg);
      toast.error(msg);
    }
  };

  const runDiff = async () => {
    if (!leftId || !rightId) return;
    setDiffLoading(true);
    setError(null);
    try {
      const lines = await api.get<ConfigDiffLine[]>(
        `/backups/diff?leftId=${encodeURIComponent(leftId)}&rightId=${encodeURIComponent(rightId)}`
      );
      setDiff(lines);
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to compute diff.';
      setError(msg);
      toast.error(msg);
    } finally {
      setDiffLoading(false);
    }
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Config Backups"
        subtitle="Versioned OS and Proxmox HW/VM configuration snapshots with side-by-side revision diffs."
        actions={
          <Button variant="secondary" onClick={load} loading={loading && backups.length > 0}>
            Refresh
          </Button>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}
      {notice && <NoticeBanner message={notice} tone="success" onDismiss={() => setNotice(null)} />}

      <Card class="space-y-3">
        <FilterBar
          count={backups.length}
          countLabel="snapshot(s)"
          actions={
            canBackup && devices.length > 0 ? (
              <div class="flex flex-wrap items-center gap-2">
                <Select
                  autoWidth
                  class="max-w-[180px]"
                  aria-label="Select device to backup"
                  value={triggerDeviceId}
                  onChange={(e) => setTriggerDeviceId((e.target as HTMLSelectElement).value)}
                >
                  <option value="">Backup device...</option>
                  {devices.map((d) => (
                    <option key={d.device.id} value={d.device.id}>
                      {d.device.name}
                    </option>
                  ))}
                </Select>
                <Button
                  variant="secondary"
                  onClick={triggerBackup}
                  disabled={!triggerDeviceId}
                  loading={triggering}
                >
                  {triggering ? 'Backing up...' : 'Run Backup'}
                </Button>
              </div>
            ) : undefined
          }
        >
          <SegmentedControl
            value={filterConfigType}
            onChange={setFilterConfigType}
            items={[
              { id: '', label: 'All' },
              { id: 'os', label: 'OS' },
              { id: 'hw', label: 'HW / VM' }
            ]}
          />
          <FilterSelect
            value={filterDeviceId}
            onChange={setFilterDeviceId}
            allLabel="All Devices"
            aria-label="Filter by device"
            class="max-w-[200px]"
            options={devices.map((d) => ({ value: d.device.id, label: d.device.name }))}
          />
        </FilterBar>

        <div class="pt-3 border-t border-slate-800 flex flex-wrap items-center gap-2">
          <span class="text-xs font-medium text-slate-300">Compare:</span>
          <Select
            autoWidth
            class="max-w-[220px]"
            aria-label="Left revision"
            value={leftId}
            onChange={(e) => setLeftId((e.target as HTMLSelectElement).value)}
          >
            <option value="">Left revision...</option>
            {backups.map((b) => (
              <option key={b.id} value={b.id}>
                #{b.id} [{(b.configType ?? 'os').toUpperCase()}] {b.deviceName} ({b.sha256.slice(0, 8)})
              </option>
            ))}
          </Select>
          <Select
            autoWidth
            class="max-w-[220px]"
            aria-label="Right revision"
            value={rightId}
            onChange={(e) => setRightId((e.target as HTMLSelectElement).value)}
          >
            <option value="">Right revision...</option>
            {backups.map((b) => (
              <option key={b.id} value={b.id}>
                #{b.id} [{(b.configType ?? 'os').toUpperCase()}] {b.deviceName} ({b.sha256.slice(0, 8)})
              </option>
            ))}
          </Select>
          <Button variant="primary" onClick={runDiff} disabled={!leftId || !rightId} loading={diffLoading}>
            Show Diff
          </Button>
        </div>
      </Card>

      {diff.length > 0 && (
        <Card class="space-y-2">
          <div class="flex justify-between items-center">
            <h3 class="font-semibold text-slate-200 text-sm">Side-by-Side Diff</h3>
            <Button variant="secondary" size="sm" onClick={() => setDiff([])}>
              Close Diff
            </Button>
          </div>
          <div class="font-mono text-xs bg-slate-950 rounded-lg border border-slate-800 overflow-x-auto max-h-96">
            {diff.map((line, i) => (
              <div
                key={i}
                class={`grid grid-cols-2 border-b border-slate-900 ${
                  line.kind === 'added'
                    ? 'bg-emerald-500/10 text-emerald-200'
                    : line.kind === 'removed'
                      ? 'bg-rose-500/10 text-rose-200'
                      : 'text-slate-400'
                }`}
              >
                <div class="px-2 py-0.5 border-r border-slate-800 whitespace-pre">
                  {line.leftLineNumber ?? ''} {line.leftText}
                </div>
                <div class="px-2 py-0.5 whitespace-pre">
                  {line.rightLineNumber ?? ''} {line.rightText}
                </div>
              </div>
            ))}
          </div>
        </Card>
      )}

      <Card padding="none" class="overflow-hidden">
        {loading && backups.length === 0 ? (
          <LoadingState label="Loading configuration snapshots…" />
        ) : backups.length === 0 ? (
          <EmptyState
            icon="backups"
            title="No configuration snapshots yet"
            description="Trigger an on-demand backup above or wait for the scheduled backup interval."
          />
        ) : (
          <div class="overflow-x-auto">
            <table class="w-full text-xs text-left">
              <thead class="table-head">
                <tr>
                  <th class="px-4 py-3">ID</th>
                  <th class="px-4 py-3">Device</th>
                  <th class="px-4 py-3">Type</th>
                  <th class="px-4 py-3">SHA-256</th>
                  <th class="px-4 py-3">Triggered By</th>
                  <th class="px-4 py-3">Captured At</th>
                  <th class="px-4 py-3 text-right">Action</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800/80">
                {backups.map((b) => (
                  <tr key={b.id} class="hover:bg-slate-800/40 transition-colors">
                    <td class="px-4 py-2.5 font-mono">#{b.id}</td>
                    <td class="px-4 py-2.5 font-medium">
                      <EntityLink
                        href={hrefFor.device(b.deviceId)}
                        class="text-slate-100 hover:text-sky-300 hover:underline"
                      >
                        {b.deviceName}
                      </EntityLink>
                    </td>
                    <td class="px-4 py-2.5">
                      <ConfigTypeBadge type={b.configType} />
                    </td>
                    <td class="px-4 py-2.5 font-mono text-slate-400">{b.sha256.slice(0, 12)}</td>
                    <td class="px-4 py-2.5 text-slate-300">{b.triggeredBy}</td>
                    <td class="px-4 py-2.5 text-slate-400">{new Date(b.capturedAt).toLocaleString()}</td>
                    <td class="px-4 py-2.5 text-right">
                      <Button variant="secondary" size="sm" onClick={() => viewSnapshot(b.id)}>
                        View
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      {selected && (
        <Card class="space-y-2">
          <div class="flex justify-between items-center">
            <h3 class="font-semibold text-sm text-slate-200 flex items-center gap-2">
              <span>
                #{selected.id} — {selected.deviceName}
              </span>
              <ConfigTypeBadge type={selected.configType} />
            </h3>
            <Button variant="secondary" size="sm" onClick={() => setSelected(null)}>
              Close
            </Button>
          </div>
          <pre class="p-3 rounded-lg bg-slate-950 border border-slate-800 text-xs font-mono text-slate-300 overflow-x-auto max-h-96 whitespace-pre">
            {selected.content}
          </pre>
        </Card>
      )}
    </div>
  );
}
