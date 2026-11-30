import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { NoticeBanner, PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import { sseClient } from '../sse';
import type { ConfigDiffLine, ConfigSnapshot, DeviceRuntimeState, UserIdentity } from '../types';

function ConfigTypeBadge({ type }: { type?: string }) {
  const isHw = (type || 'os').toLowerCase() === 'hw';
  return (
    <span
      class={`px-2 py-0.5 rounded-full text-[10px] font-semibold uppercase tracking-wide border ${
        isHw
          ? 'bg-orange-500/20 text-orange-300 border-orange-500/30'
          : 'bg-sky-500/15 text-sky-300 border-sky-500/30'
      }`}
    >
      {isHw ? 'HW / VM-Conf' : 'OS Config'}
    </span>
  );
}

export function BackupsPage({ identity }: { identity: UserIdentity }) {
  const [backups, setBackups] = useState<ConfigSnapshot[]>([]);
  const [devices, setDevices] = useState<DeviceRuntimeState[]>([]);
  const [filterDeviceId, setFilterDeviceId] = useState<string>('');
  const [filterConfigType, setFilterConfigType] = useState<string>('');
  const [triggerDeviceId, setTriggerDeviceId] = useState<string>('');
  const [triggering, setTriggering] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [selected, setSelected] = useState<ConfigSnapshot | null>(null);
  const [leftId, setLeftId] = useState<string>('');
  const [rightId, setRightId] = useState<string>('');
  const [diff, setDiff] = useState<ConfigDiffLine[]>([]);

  const canBackup = !!identity.permissions.canBackupConfig;

  const load = () => {
    const sp = new URLSearchParams({ limit: '100' });
    if (filterDeviceId) sp.set('deviceId', filterDeviceId);
    if (filterConfigType) sp.set('configType', filterConfigType);
    api.get<ConfigSnapshot[]>(`/backups?${sp.toString()}`).then(setBackups).catch(() => {});
    api.get<DeviceRuntimeState[]>('/devices').then(setDevices).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'backup') load();
    });
  }, [filterDeviceId, filterConfigType]);

  const triggerBackup = async () => {
    if (!triggerDeviceId) return;
    setTriggering(true);
    setNotice(null);
    try {
      const res = await api.post<{ changed: boolean }>(`/devices/${triggerDeviceId}/backups`);
      setNotice(res.changed ? 'New config snapshot captured.' : 'Config unchanged since last backup.');
      load();
    } catch (err) {
      setNotice((err as Error).message);
    } finally {
      setTriggering(false);
    }
  };

  const viewSnapshot = async (id: number) => {
    const full = await api.get<ConfigSnapshot>(`/backups/${id}`);
    setSelected(full);
  };

  const runDiff = async () => {
    if (!leftId || !rightId) return;
    const lines = await api.get<ConfigDiffLine[]>(`/backups/diff?leftId=${leftId}&rightId=${rightId}`);
    setDiff(lines);
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Config Backups"
        subtitle="Versioned OS and Proxmox HW/VM configuration snapshots with side-by-side revision diffs."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      {notice && <NoticeBanner message={notice} onDismiss={() => setNotice(null)} />}

      <div class="card p-4 flex flex-wrap items-center justify-between gap-3">
        <div class="flex flex-wrap items-center gap-2">
          <span class="text-xs font-medium text-slate-300">Compare:</span>
          <select class="input-field !w-auto max-w-[220px]" value={leftId} onChange={(e) => setLeftId((e.target as HTMLSelectElement).value)}>
            <option value="">Left revision...</option>
            {backups.map((b) => <option key={b.id} value={b.id}>#{b.id} [{(b.configType ?? 'os').toUpperCase()}] {b.deviceName} ({b.sha256.slice(0, 8)})</option>)}
          </select>
          <select class="input-field !w-auto max-w-[220px]" value={rightId} onChange={(e) => setRightId((e.target as HTMLSelectElement).value)}>
            <option value="">Right revision...</option>
            {backups.map((b) => <option key={b.id} value={b.id}>#{b.id} [{(b.configType ?? 'os').toUpperCase()}] {b.deviceName} ({b.sha256.slice(0, 8)})</option>)}
          </select>
          <button onClick={runDiff} disabled={!leftId || !rightId} class="btn-primary">Show Diff</button>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <div class="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-xs">
            {[
              ['', 'All'],
              ['os', 'OS'],
              ['hw', 'HW / VM']
            ].map(([val, label]) => (
              <button
                key={val || 'all'}
                onClick={() => setFilterConfigType(val)}
                class={`px-2.5 py-1 rounded-md font-medium ${
                  filterConfigType === val ? 'bg-sky-500/20 text-sky-300' : 'text-slate-400 hover:text-slate-200'
                }`}
              >
                {label}
              </button>
            ))}
          </div>
          <select class="input-field !w-auto max-w-[180px]" value={filterDeviceId} onChange={(e) => setFilterDeviceId((e.target as HTMLSelectElement).value)}>
            <option value="">All Devices</option>
            {devices.map((d) => <option key={d.device.id} value={d.device.id}>{d.device.name}</option>)}
          </select>
          {canBackup && devices.length > 0 && (
            <>
              <select class="input-field !w-auto max-w-[180px]" value={triggerDeviceId} onChange={(e) => setTriggerDeviceId((e.target as HTMLSelectElement).value)}>
                <option value="">Backup device...</option>
                {devices.map((d) => <option key={d.device.id} value={d.device.id}>{d.device.name}</option>)}
              </select>
              <button onClick={triggerBackup} disabled={!triggerDeviceId || triggering} class="btn-secondary">
                {triggering ? 'Backing up...' : 'Run Backup'}
              </button>
            </>
          )}
        </div>
      </div>

      {diff.length > 0 && (
        <div class="card p-4 space-y-2">
          <div class="flex justify-between items-center">
            <h3 class="font-semibold text-slate-200 text-sm">Side-by-Side Diff</h3>
            <button onClick={() => setDiff([])} class="btn-secondary text-xs">Close Diff</button>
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
        </div>
      )}

      <div class="card overflow-hidden">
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
              {backups.length === 0 ? (
                <tr>
                  <td colSpan={7} class="px-4 py-8 text-center text-slate-500">
                    No configuration snapshots captured yet.
                  </td>
                </tr>
              ) : (
                backups.map((b) => (
                  <tr key={b.id} class="hover:bg-slate-800/40 transition-colors">
                    <td class="px-4 py-2.5 font-mono">#{b.id}</td>
                    <td class="px-4 py-2.5 font-medium">
                      <EntityLink href={hrefFor.device(b.deviceId)} class="text-slate-100 hover:text-sky-300 hover:underline">
                        {b.deviceName}
                      </EntityLink>
                    </td>
                    <td class="px-4 py-2.5"><ConfigTypeBadge type={b.configType} /></td>
                    <td class="px-4 py-2.5 font-mono text-slate-400">{b.sha256.slice(0, 12)}</td>
                    <td class="px-4 py-2.5 text-slate-300">{b.triggeredBy}</td>
                    <td class="px-4 py-2.5 text-slate-400">{new Date(b.capturedAt).toLocaleString()}</td>
                    <td class="px-4 py-2.5 text-right">
                      <button class="btn-secondary" onClick={() => viewSnapshot(b.id)}>View</button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {selected && (
        <div class="card p-4 space-y-2">
          <div class="flex justify-between items-center">
            <h3 class="font-semibold text-sm text-slate-200 flex items-center gap-2">
              <span>#{selected.id} — {selected.deviceName}</span>
              <ConfigTypeBadge type={selected.configType} />
            </h3>
            <button class="btn-secondary text-xs" onClick={() => setSelected(null)}>Close</button>
          </div>
          <pre class="p-3 rounded-lg bg-slate-950 border border-slate-800 text-xs font-mono text-slate-300 overflow-x-auto max-h-96 whitespace-pre">
            {selected.content}
          </pre>
        </div>
      )}
    </div>
  );
}
