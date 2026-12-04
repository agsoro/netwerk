import { Fragment } from 'preact';
import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  FilterBar,
  LoadingState,
  NoticeBanner,
  PageHeader,
  SearchInput,
  SegmentedControl,
  StatCard,
  StatusDot,
  useToast
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { EntityLink, hrefFor } from '../router';
import type { FirmwareDeviceRow, FirmwareOverview, UserIdentity } from '../types';

type FilterMode = 'all' | 'attention' | 'updates' | 'up-to-date' | 'drift' | 'unknown';

function statusBadge(status: string, rebootRequired: boolean) {
  if (rebootRequired || status === 'reboot-required') {
    return (
      <Badge variant="danger" size="sm" dot>
        Reboot Required
      </Badge>
    );
  }
  if (status === 'update-available') {
    return (
      <Badge variant="warning" size="sm" dot>
        Update Available
      </Badge>
    );
  }
  if (status === 'fleet-drift') {
    return (
      <Badge variant="info" size="sm" dot>
        Fleet Drift
      </Badge>
    );
  }
  if (status === 'up-to-date') {
    return (
      <Badge variant="success" size="sm" dot>
        Up to Date
      </Badge>
    );
  }
  return (
    <Badge variant="neutral" size="sm">
      Unknown
    </Badge>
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

  const { canRunTests } = usePermissions(identity);
  const toast = useToast();

  const load = useCallback(() => {
    setLoading(true);
    api
      .get<FirmwareOverview>('/firmware')
      .then((res) => {
        setData(res);
        setError(null);
      })
      .catch((e: unknown) => setError(e instanceof Error ? e.message : 'Failed to load firmware status.'))
      .finally(() => setLoading(false));
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(['device', 'poll_cycle_complete'], load, { debounceMs: 1500 });

  const pollDevice = async (deviceId: string, deviceName: string) => {
    setPollingId(deviceId);
    setError(null);
    try {
      await api.post(`/devices/${encodeURIComponent(deviceId)}/poll`, {});
      toast.success(`Firmware check queued for ${deviceName}.`);
      load();
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Poll failed';
      setError(msg);
      toast.error(msg);
    } finally {
      setPollingId(null);
    }
  };

  const filteredDevices = useMemo(() => {
    const list = data?.devices ?? [];
    const q = search.trim().toLowerCase();
    return list.filter((d) => {
      if (filter === 'attention') {
        if (
          d.updateStatus !== 'update-available' &&
          d.updateStatus !== 'reboot-required' &&
          d.updateStatus !== 'fleet-drift' &&
          !d.rebootRequired
        ) {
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
        actions={
          <Button variant="secondary" onClick={load} loading={loading && data !== null}>
            Refresh
          </Button>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

      <div class="grid grid-cols-2 sm:grid-cols-5 gap-3">
        <StatCard
          label="Tracked Devices"
          value={data?.totalDevices ?? 0}
          active={filter === 'all'}
          onClick={() => setFilter('all')}
        />
        <StatCard
          label="Up to Date"
          value={data?.upToDateCount ?? 0}
          tone="success"
          active={filter === 'up-to-date'}
          onClick={() => setFilter('up-to-date')}
        />
        <StatCard
          label="Updates Available"
          value={data?.updatesAvailableCount ?? 0}
          subtext={
            (data?.totalPendingUpdates ?? 0) > 0 ? `${data?.totalPendingUpdates} pending pkg` : undefined
          }
          tone="warning"
          active={filter === 'updates'}
          onClick={() => setFilter('updates')}
        />
        <StatCard
          label="Reboot Required"
          value={data?.rebootRequiredCount ?? 0}
          tone="danger"
          active={filter === 'attention'}
          onClick={() => setFilter('attention')}
        />
        <StatCard
          label="Fleet Drift"
          value={data?.fleetDriftCount ?? 0}
          tone="info"
          active={filter === 'drift'}
          onClick={() => setFilter('drift')}
        />
      </div>

      <FilterBar count={filteredDevices.length} countLabel="device(s)">
        <SegmentedControl<FilterMode>
          value={filter}
          onChange={setFilter}
          items={[
            { id: 'all', label: 'All' },
            { id: 'attention', label: 'Needs Attention' },
            { id: 'updates', label: 'Updates Available' },
            { id: 'drift', label: 'Fleet Drift' },
            { id: 'up-to-date', label: 'Up to Date' },
            { id: 'unknown', label: 'Unknown' }
          ]}
        />
        <SearchInput
          value={search}
          onChange={setSearch}
          placeholder="Filter by device, model, version..."
          aria-label="Filter firmware devices"
        />
      </FilterBar>

      <Card padding="none" class="overflow-hidden">
        {loading && !data ? (
          <LoadingState label="Loading firmware status…" />
        ) : filteredDevices.length === 0 ? (
          <EmptyState
            icon="firmware"
            title="No matching devices"
            description="No devices match the selected firmware filter."
          />
        ) : (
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
                {filteredDevices.map((row) => {
                  const isExpanded = expandedId === row.deviceId;
                  const hasDetails = row.pendingItems.length > 0 || Boolean(row.summary);
                  return (
                    <Fragment key={row.deviceId}>
                      <tr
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
                              <EntityLink
                                href={hrefFor.device(row.deviceId)}
                                class="font-medium text-slate-100 hover:text-sky-300 hover:underline flex items-center gap-1.5"
                              >
                                <StatusDot online={row.isOnline} size="sm" />
                                {row.deviceName}
                              </EntityLink>
                              <div class="text-[11px] font-mono text-slate-500 flex items-center gap-1.5">
                                <EntityLink
                                  href={hrefFor.location(row.site || 'default')}
                                  class="hover:text-sky-300 hover:underline font-sans"
                                >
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
                            <Badge variant="neutral" size="xs" class="ml-1.5 font-sans">
                              {row.channel}
                            </Badge>
                          )}
                        </td>
                        <td class="px-4 py-3">{statusBadge(row.updateStatus, row.rebootRequired)}</td>
                        <td class="px-4 py-3">
                          {row.updatesAvailable > 0 ? (
                            <Badge variant="warning" size="sm">
                              {row.updatesAvailable} {row.updatesAvailable === 1 ? 'update' : 'updates'}
                              {row.pendingItems.length > 0 && (
                                <span class="text-[10px] opacity-80 ml-0.5">
                                  {isExpanded ? '▲' : '▼'}
                                </span>
                              )}
                            </Badge>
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
                          {canRunTests && (
                            <Button
                              variant="secondary"
                              size="sm"
                              onClick={() => pollDevice(row.deviceId, row.deviceName)}
                              loading={pollingId === row.deviceId}
                            >
                              {pollingId === row.deviceId ? 'Checking...' : 'Check Now'}
                            </Button>
                          )}
                        </td>
                      </tr>
                      {isExpanded && hasDetails && (
                        <tr class="bg-slate-950/70">
                          <td colSpan={7} class="px-6 py-3">
                            {row.summary && <div class="text-xs text-slate-300 mb-2">{row.summary}</div>}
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
                    </Fragment>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}
