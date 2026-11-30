import { useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import { NoticeBanner, PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import { sseClient } from '../sse';
import type { FirmwareDeviceRow, FirmwareOverview, UserIdentity } from '../types';

type FilterMode = 'all' | 'attention' | 'updates' | 'up-to-date' | 'drift' | 'unknown';

function statusBadge(status: string, rebootRequired: boolean) {
  if (rebootRequired || status === 'reboot-required') {
    return (
      <span class="px-2 py-0.5 rounded-full text-[11px] font-medium bg-rose-500/20 text-rose-300 border border-rose-500/30">
        Reboot Required
      </span>
    );
  }
  if (status === 'update-available') {
    return (
      <span class="px-2 py-0.5 rounded-full text-[11px] font-medium bg-amber-500/20 text-amber-300 border border-amber-500/30">
        Update Available
      </span>
    );
  }
  if (status === 'fleet-drift') {
    return (
      <span class="px-2 py-0.5 rounded-full text-[11px] font-medium bg-sky-500/20 text-sky-300 border border-sky-500/30">
        Fleet Drift
      </span>
    );
  }
  if (status === 'up-to-date') {
    return (
      <span class="px-2 py-0.5 rounded-full text-[11px] font-medium bg-emerald-500/20 text-emerald-300 border border-emerald-500/30">
        Up to Date
      </span>
    );
  }
  return (
    <span class="px-2 py-0.5 rounded-full text-[11px] font-medium bg-slate-800 text-slate-400 border border-slate-700">
      Unknown
    </span>
  );
}

export function FirmwarePage({ identity }: { identity: UserIdentity }) {
  const [data, setData] = useState<FirmwareOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState<FilterMode>('all');
  const [expandedId, setExpandedId] = useState<string | null>(null);
  const [pollingId, setPollingId] = useState<string | null>(null);

  const load = () => {
    setLoading(true);
    api
      .get<FirmwareOverview>('/firmware')
      .then((res) => {
        setData(res);
        setError(null);
      })
      .catch((e: Error) => setError(e.message))
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const pollDevice = async (deviceId: string) => {
    setPollingId(deviceId);
    try {
      await api.post(`/devices/${encodeURIComponent(deviceId)}/poll`, {});
      load();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Poll failed');
    } finally {
      setPollingId(null);
    }
  };

  const filteredDevices = useMemo(() => {
    const list = data?.devices ?? [];
    const q = search.trim().toLowerCase();
    return list.filter((d) => {
      if (filter === 'attention') {
        if (d.updateStatus !== 'update-available' && d.updateStatus !== 'reboot-required' && d.updateStatus !== 'fleet-drift' && !d.rebootRequired) {
          return false;
        }
      } else if (filter === 'updates') {
        if (d.updateStatus !== 'update-available' && d.updatesAvailable <= 0) return false;
      } else if (filter === 'up-to-date') {
        if (d.updateStatus !== 'up-to-date') return false;
      } else if (filter === 'drift') {
        if (!d.hasFleetDrift) return false;
      } else if (filter === 'unknown') {
        if (d.updateStatus !== 'unknown') return false;
      }

      if (!q) return true;
      return (
        d.deviceName.toLowerCase().includes(q) ||
        d.host.toLowerCase().includes(q) ||
        (d.model ?? '').toLowerCase().includes(q) ||
        d.vendorProfile.toLowerCase().includes(q) ||
        (d.currentVersion ?? '').toLowerCase().includes(q) ||
        (d.latestVersion ?? '').toLowerCase().includes(q)
      );
    });
  }, [data, search, filter]);

  const toggleExpand = (row: FirmwareDeviceRow) => {
    setExpandedId((prev) => (prev === row.deviceId ? null : row.deviceId));
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Firmware & Updates"
        subtitle="Fleet firmware inventory, pending OS/package updates (OPNsense, Proxmox VE, MikroTik RouterOS), and same-model version drift."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

      {/* KPI Summary Cards */}
      <div class="grid grid-cols-2 sm:grid-cols-5 gap-3">
        <div class="card p-4">
          <div class="text-xs text-slate-400">Tracked Devices</div>
          <div class="text-2xl font-bold text-slate-100 mt-1">{data?.totalDevices ?? 0}</div>
        </div>
        <div class="card p-4">
          <div class="text-xs text-slate-400">Up to Date</div>
          <div class="text-2xl font-bold text-emerald-400 mt-1">{data?.upToDateCount ?? 0}</div>
        </div>
        <div class="card p-4">
          <div class="text-xs text-slate-400">Updates Available</div>
          <div class="text-2xl font-bold text-amber-400 mt-1">
            {data?.updatesAvailableCount ?? 0}
            {(data?.totalPendingUpdates ?? 0) > 0 && (
              <span class="text-xs font-normal text-amber-300/80 ml-1.5">
                ({data?.totalPendingUpdates} pkg)
              </span>
            )}
          </div>
        </div>
        <div class="card p-4">
          <div class="text-xs text-slate-400">Reboot Required</div>
          <div class="text-2xl font-bold text-rose-400 mt-1">{data?.rebootRequiredCount ?? 0}</div>
        </div>
        <div class="card p-4">
          <div class="text-xs text-slate-400">Fleet Drift</div>
          <div class="text-2xl font-bold text-sky-400 mt-1">{data?.fleetDriftCount ?? 0}</div>
        </div>
      </div>

      {/* Filters & Search */}
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex flex-wrap gap-1.5">
          {(
            [
              ['all', 'All'],
              ['attention', 'Needs Attention'],
              ['updates', 'Updates Available'],
              ['drift', 'Fleet Drift'],
              ['up-to-date', 'Up to Date'],
              ['unknown', 'Unknown']
            ] as [FilterMode, string][]
          ).map(([key, label]) => (
            <button
              key={key}
              onClick={() => setFilter(key)}
              class={`px-3 py-1.5 rounded-lg text-xs font-medium transition-colors ${
                filter === key
                  ? 'bg-sky-500/20 text-sky-300 border border-sky-500/40'
                  : 'bg-slate-900 text-slate-400 border border-slate-800 hover:text-slate-200'
              }`}
            >
              {label}
            </button>
          ))}
        </div>

        <input
          type="text"
          value={search}
          onInput={(e) => setSearch((e.target as HTMLInputElement).value)}
          placeholder="Filter by device, model, version..."
          class="input-field max-w-xs"
        />
      </div>

      {/* Firmware Table */}
      <div class="card overflow-hidden">
        <div class="overflow-x-auto">
          <table class="w-full text-left text-xs">
            <thead class="table-head">
              <tr>
                <th class="px-4 py-3">Device</th>
                <th class="px-4 py-3">Model / Vendor</th>
                <th class="px-4 py-3">Current Firmware</th>
                <th class="px-4 py-3">Latest / Target</th>
                <th class="px-4 py-3">Status</th>
                <th class="px-4 py-3">Remaining Updates</th>
                <th class="px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-slate-800/80">
              {loading && !data ? (
                <tr>
                  <td colSpan={7} class="px-4 py-8 text-center text-slate-400">
                    Loading firmware status...
                  </td>
                </tr>
              ) : filteredDevices.length === 0 ? (
                <tr>
                  <td colSpan={7} class="px-4 py-8 text-center text-slate-400">
                    No devices match the selected filter.
                  </td>
                </tr>
              ) : (
                filteredDevices.map((row) => {
                  const isExpanded = expandedId === row.deviceId;
                  const hasDetails = row.pendingItems.length > 0 || Boolean(row.summary);
                  return (
                    <>
                      <tr
                        key={row.deviceId}
                        class={`hover:bg-slate-900/60 transition-colors ${hasDetails ? 'cursor-pointer' : ''}`}
                        onClick={() => hasDetails && toggleExpand(row)}
                      >
                        <td class="px-4 py-3">
                          <div class="flex items-center gap-2.5">
                            <DeviceIcon
                              hint={{
                                vendorProfile: row.vendorProfile,
                                model: row.model,
                                name: row.deviceName
                              }}
                              size={20}
                            />
                            <div>
                              <EntityLink href={hrefFor.device(row.deviceId)} class="font-medium text-slate-100 hover:text-sky-300 hover:underline flex items-center gap-1.5">
                                <span
                                  class={`w-2 h-2 rounded-full ${
                                    row.isOnline ? 'bg-emerald-400' : 'bg-rose-500'
                                  }`}
                                />
                                {row.deviceName}
                              </EntityLink>
                              <div class="text-[11px] font-mono text-slate-500 flex items-center gap-1.5">
                                <EntityLink href={hrefFor.location(row.site || 'default')} class="hover:text-sky-300 hover:underline font-sans">
                                  {row.site || 'default'}
                                </EntityLink>
                                <span>·</span>
                                <EntityLink href={hrefFor.ip(row.host)} class="hover:text-sky-300 hover:underline">
                                  {row.host}
                                </EntityLink>
                              </div>
                            </div>
                          </div>
                        </td>
                        <td class="px-4 py-3">
                          <div class="text-slate-200">{row.model ?? '—'}</div>
                          <div class="text-[11px] text-slate-500">{row.vendorProfile}</div>
                        </td>
                        <td class="px-4 py-3 font-mono text-slate-200">
                          {row.currentVersion ?? <span class="text-slate-500">Not reported</span>}
                        </td>
                        <td class="px-4 py-3 font-mono">
                          {row.latestVersion ? (
                            <span class="text-amber-300">{row.latestVersion}</span>
                          ) : row.fleetNewestVersion && row.hasFleetDrift ? (
                            <span class="text-sky-300">{row.fleetNewestVersion} (fleet)</span>
                          ) : (
                            <span class="text-slate-500">—</span>
                          )}
                          {row.channel && (
                            <span class="ml-1.5 px-1.5 py-0.5 rounded bg-slate-800 text-[10px] text-slate-400">
                              {row.channel}
                            </span>
                          )}
                        </td>
                        <td class="px-4 py-3">{statusBadge(row.updateStatus, row.rebootRequired)}</td>
                        <td class="px-4 py-3">
                          {row.updatesAvailable > 0 ? (
                            <span class="inline-flex items-center gap-1 px-2 py-0.5 rounded bg-amber-500/15 text-amber-200 border border-amber-500/30 font-medium">
                              {row.updatesAvailable} {row.updatesAvailable === 1 ? 'update' : 'updates'}
                              {row.pendingItems.length > 0 && (
                                <span class="text-[10px] text-amber-300/80 ml-0.5">
                                  {isExpanded ? '▲' : '▼'}
                                </span>
                              )}
                            </span>
                          ) : row.updateStatus === 'up-to-date' ? (
                            <span class="text-emerald-400/80">0 remaining</span>
                          ) : (
                            <span class="text-slate-500">—</span>
                          )}
                          {row.summary && (
                            <div class="text-[11px] text-slate-400 truncate max-w-xs mt-0.5" title={row.summary}>
                              {row.summary}
                            </div>
                          )}
                        </td>
                        <td class="px-4 py-3 text-right" onClick={(e) => e.stopPropagation()}>
                          {identity.permissions.canRunTests && (
                            <button
                              onClick={() => pollDevice(row.deviceId)}
                              disabled={pollingId === row.deviceId}
                              class="btn-secondary text-[11px] px-2.5 py-1"
                            >
                              {pollingId === row.deviceId ? 'Checking...' : 'Check Now'}
                            </button>
                          )}
                        </td>
                      </tr>
                      {isExpanded && hasDetails && (
                        <tr key={`${row.deviceId}-details`} class="bg-slate-950/70">
                          <td colSpan={7} class="px-6 py-3">
                            {row.summary && (
                              <div class="text-xs text-slate-300 mb-2">{row.summary}</div>
                            )}
                            {row.pendingItems.length > 0 && (
                              <div class="space-y-1">
                                <div class="text-[11px] uppercase tracking-wider text-slate-500 font-semibold">
                                  Pending Updates ({row.pendingItems.length})
                                </div>
                                <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-1.5">
                                  {row.pendingItems.map((item, idx) => (
                                    <div
                                      key={idx}
                                      class="px-2.5 py-1.5 rounded bg-slate-900 border border-slate-800 font-mono text-[11px] text-slate-200 truncate"
                                      title={item}
                                    >
                                      {item}
                                    </div>
                                  ))}
                                </div>
                              </div>
                            )}
                          </td>
                        </tr>
                      )}
                    </>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
