import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import {
  Badge,
  Button,
  DataTable,
  EntityLink,
  FilterBar,
  FilterSelect,
  NoticeBanner,
  PageHeader,
  PaginationBar,
  SearchInput,
  SegmentedControl,
  TrafficCell,
  type DataTableColumn,
  type TabItem
} from '../components/ui';
import { VlanFilterBadges } from '../components/VlanFilterBadges';
import { getUtilBarClass, getUtilTextClass } from '../design/tokens';
import { usePagination, useSseReload } from '../hooks';
import { hrefFor, navigateTo } from '../router';
import type { HierarchyInterface, HierarchyOverview } from '../types';
import { extractUniqueSites } from '../utils/format';

const PAGE_SIZE = 50;

const MODE_OPTIONS = [
  { value: 'access', label: 'Access' },
  { value: 'trunk', label: 'Trunk' },
  { value: 'hybrid', label: 'Hybrid' },
  { value: 'routed', label: 'Routed' }
];

const BRIDGE_TABS: TabItem<'all' | 'only' | 'members'>[] = [
  { id: 'all', label: 'All Interfaces' },
  { id: 'only', label: 'Bridges Only' },
  { id: 'members', label: 'Bridge Ports' }
];

export function InterfacesPage({ params }: { params: Record<string, string> }) {
  const [data, setData] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState(params.q ?? '');
  const [siteFilter, setSiteFilter] = useState(params.site ?? '');
  const [bridgeFilter, setBridgeFilter] = useState<'all' | 'only' | 'members'>(
    params.bridge === 'only' || params.bridge === 'members' ? params.bridge : 'all'
  );
  const [modeFilter, setModeFilter] = useState(params.mode ?? '');

  useEffect(() => {
    setSiteFilter(params.site ?? '');
    setBridgeFilter(params.bridge === 'only' || params.bridge === 'members' ? params.bridge : 'all');
    setSearch(params.q ?? '');
    setModeFilter(params.mode ?? '');
  }, [params.site, params.bridge, params.q, params.mode]);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get<HierarchyOverview>('/hierarchy');
      setData(res);
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load interfaces.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  useSseReload(
    ['device', 'poll_cycle_complete'],
    () => {
      void load();
    },
    { debounceMs: 2500 }
  );

  const syncUrl = (next: { site?: string; bridge?: 'all' | 'only' | 'members'; mode?: string; q?: string }) => {
    const s = next.site !== undefined ? next.site : siteFilter;
    const b = next.bridge !== undefined ? next.bridge : bridgeFilter;
    const m = next.mode !== undefined ? next.mode : modeFilter;
    const q = next.q !== undefined ? next.q : search;
    navigateTo(
      hrefFor.interfaces({
        site: s || undefined,
        bridge: b !== 'all' ? b : undefined,
        mode: m || undefined,
        q: q || undefined
      }),
      true
    );
  };

  const filtered = useMemo(() => {
    const list = data?.interfaces ?? [];
    const q = search.trim().toLowerCase();
    return list.filter((i) => {
      if (siteFilter && i.site.toLowerCase() !== siteFilter.toLowerCase()) return false;
      if (bridgeFilter === 'only' && !i.isBridge) return false;
      if (bridgeFilter === 'members' && !i.bridgeName) return false;
      if (modeFilter && (i.mode ?? '').toLowerCase() !== modeFilter.toLowerCase()) return false;
      if (!q) return true;
      const vlanMatch =
        (i.pvid != null && (String(i.pvid) === q || `vlan ${i.pvid}`.includes(q))) ||
        i.taggedVlans.some((v) => String(v) === q || `vlan ${v}`.includes(q)) ||
        i.untaggedVlans.some((v) => String(v) === q || `vlan ${v}`.includes(q));

      return (
        vlanMatch ||
        i.name.toLowerCase().includes(q) ||
        i.deviceName.toLowerCase().includes(q) ||
        i.site.toLowerCase().includes(q) ||
        (i.mode ?? '').toLowerCase().includes(q) ||
        (i.cableType ?? '').toLowerCase().includes(q) ||
        (i.macAddress ?? '').toLowerCase().includes(q) ||
        (i.bridgeName ?? '').toLowerCase().includes(q) ||
        i.ipAddresses.some((ip) => ip.toLowerCase().includes(q)) ||
        (i.connectedToLabel ?? '').toLowerCase().includes(q)
      );
    });
  }, [data, search, siteFilter, bridgeFilter, modeFilter]);

  const resetKey = `${search}|${siteFilter}|${bridgeFilter}|${modeFilter}`;
  const pagination = usePagination(filtered, PAGE_SIZE, resetKey);

  const siteOptions = useMemo(() => {
    const sites = extractUniqueSites([
      ...(data?.locations ?? []).map((l) => l.name),
      ...(data?.interfaces ?? []).map((i) => i.site),
      siteFilter
    ]);
    return sites.map((s) => ({ value: s, label: s }));
  }, [data, siteFilter]);

  const columns: DataTableColumn<HierarchyInterface>[] = [
    {
      key: 'device',
      header: 'Location / Device',
      render: (iface) => (
        <div class="flex items-center gap-2">
          <DeviceIcon hint={{ vendorProfile: iface.vendorProfile, model: iface.model, name: iface.deviceName }} size={18} />
          <div>
            <EntityLink href={hrefFor.device(iface.deviceId)} class="font-medium text-slate-100 hover:text-sky-300 hover:underline">
              {iface.deviceName}
            </EntityLink>
            <div class="text-[11px]">
              <EntityLink href={hrefFor.location(iface.site)} class="text-slate-500 hover:text-sky-300">
                {iface.site}
              </EntityLink>
            </div>
          </div>
        </div>
      )
    },
    {
      key: 'interface',
      header: 'Interface / Bridge',
      class: 'font-mono',
      render: (iface) => (
        <div>
          <EntityLink href={hrefFor.interface(iface.deviceId, iface.name)} class="text-sky-300 hover:underline font-medium block">
            {iface.name}
          </EntityLink>
          {iface.bridgeName ? (
            <EntityLink href={hrefFor.interface(iface.deviceId, iface.bridgeName)} class="text-[10px] text-indigo-300 hover:underline">
              ⛁ {iface.bridgeName}
            </EntityLink>
          ) : iface.isBridge ? (
            <Badge variant="info" size="xs" class="uppercase">
              BRIDGE
            </Badge>
          ) : null}
        </div>
      )
    },
    {
      key: 'state',
      header: 'State / Speed',
      class: 'whitespace-nowrap',
      render: (iface) => (
        <div>
          <Badge variant={iface.operStatus === 'up' ? 'success' : 'neutral'} size="xs" dot>
            {iface.operStatus}
          </Badge>
          {iface.speedMbps > 0 && <div class="text-[11px] text-slate-400 font-mono mt-0.5">{iface.speedMbps} Mbps</div>}
        </div>
      )
    },
    {
      key: 'traffic',
      header: 'Rx / Tx & Util',
      class: 'font-mono min-w-[130px]',
      render: (iface) => {
        const util = iface.utilizationPercent;
        if (iface.rxBps == null && iface.txBps == null) {
          return <span class="text-slate-600">—</span>;
        }
        return (
          <div class="space-y-1">
            <TrafficCell rxBps={iface.rxBps} txBps={iface.txBps} compact />
            {util != null && (
              <div class="flex items-center gap-1.5">
                <div class="flex-1 h-1.5 rounded-full bg-slate-800 overflow-hidden">
                  <div
                    class={`h-full rounded-full ${getUtilBarClass(util)}`}
                    style={{ width: `${Math.min(100, Math.max(0, util))}%` }}
                  />
                </div>
                <span class={`text-[10px] w-9 text-right tabular-nums ${getUtilTextClass(util)}`}>
                  {util.toFixed(0)}%
                </span>
              </div>
            )}
          </div>
        );
      }
    },
    {
      key: 'errors',
      header: 'Err / Disc',
      class: 'font-mono text-[11px] whitespace-nowrap',
      render: (iface) => {
        const errTotal = iface.inErrors + iface.outErrors;
        const discTotal = (iface.inDiscards ?? 0) + (iface.outDiscards ?? 0);
        return (
          <>
            <span class={errTotal > 0 ? 'text-rose-400 font-semibold' : 'text-slate-500'}>{errTotal}</span>
            <span class="text-slate-600"> / </span>
            <span class={discTotal > 0 ? 'text-amber-300' : 'text-slate-500'}>{discTotal}</span>
          </>
        );
      }
    },
    {
      key: 'mode',
      header: 'Mode / Cable',
      class: 'whitespace-nowrap',
      render: (iface) => (
        <div>
          <Badge variant="neutral" size="xs" class="uppercase">
            {iface.mode || '—'}
          </Badge>
          {(iface.cableType || iface.mediaType) && (
            <div class="text-[10px] text-slate-400 mt-0.5">{iface.cableType ?? iface.mediaType}</div>
          )}
        </div>
      )
    },
    {
      key: 'vlans',
      header: 'VLANs & Filter',
      render: (iface) => (
        <div class="flex flex-wrap items-center gap-1" onClick={(e) => e.stopPropagation()}>
          {iface.pvid && (
            <EntityLink href={hrefFor.vlan(iface.pvid)}>
              <Badge variant="success" size="xs" class="font-mono hover:brightness-110">
                U:{iface.pvid}
              </Badge>
            </EntityLink>
          )}
          {iface.taggedVlans.slice(0, 4).map((v) => (
            <EntityLink key={v} href={hrefFor.vlan(v)}>
              <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                T:{v}
              </Badge>
            </EntityLink>
          ))}
          {iface.taggedVlans.length > 4 && (
            <span class="text-[10px] text-slate-500">+{iface.taggedVlans.length - 4}</span>
          )}
          <VlanFilterBadges frameTypes={iface.frameTypes} ingressFiltering={iface.ingressFiltering} />
        </div>
      )
    },
    {
      key: 'neighbor',
      header: 'Neighbor',
      render: (iface) =>
        iface.connectedToLabel ? (
          <div class="flex flex-wrap items-center gap-1" onClick={(e) => e.stopPropagation()}>
            {iface.connectedToDeviceId ? (
              <EntityLink href={hrefFor.device(iface.connectedToDeviceId)} class="text-amber-300 hover:underline">
                {iface.connectedToLabel}
              </EntityLink>
            ) : (
              <span class="text-slate-300">{iface.connectedToLabel}</span>
            )}
            {iface.connectedToInterface &&
              (iface.connectedToDeviceId ? (
                <EntityLink
                  href={hrefFor.interface(iface.connectedToDeviceId, iface.connectedToInterface)}
                  class="font-mono text-[11px] text-sky-300 hover:underline"
                >
                  ({iface.connectedToInterface})
                </EntityLink>
              ) : (
                <span class="font-mono text-[11px] text-slate-400">({iface.connectedToInterface})</span>
              ))}
          </div>
        ) : (
          <span class="text-slate-600">—</span>
        )
    }
  ];

  return (
    <div class="space-y-6">
      <PageHeader
        title="Bridges & Interfaces"
        subtitle="Fleet-wide physical ports, live Rx/Tx utilization, errors/discards, cable media, VLAN filter rules, and neighbors."
        actions={
          <Button variant="secondary" loading={loading} onClick={() => void load()}>
            Refresh
          </Button>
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

      <FilterBar count={filtered.length} countLabel="port(s)">
        <FilterSelect
          value={siteFilter}
          onChange={(v) => {
            setSiteFilter(v);
            syncUrl({ site: v });
          }}
          options={siteOptions}
          allLabel="All Locations"
          aria-label="Filter by location"
        />

        <FilterSelect
          value={modeFilter}
          onChange={(v) => {
            setModeFilter(v);
            syncUrl({ mode: v });
          }}
          options={MODE_OPTIONS}
          allLabel="All Modes"
          aria-label="Filter by port mode"
        />

        <SegmentedControl
          items={BRIDGE_TABS}
          value={bridgeFilter}
          onChange={(b) => {
            setBridgeFilter(b);
            syncUrl({ bridge: b });
          }}
        />

        <SearchInput
          value={search}
          onChange={(q) => {
            setSearch(q);
            syncUrl({ q });
          }}
          placeholder="Search port, VLAN ID, mode, MAC, IP..."
          aria-label="Search interfaces"
        />
      </FilterBar>

      <div class="space-y-3">
        <DataTable
          columns={columns}
          rows={pagination.pageItems}
          rowKey={(iface) => `${iface.deviceId}:${iface.name}`}
          loading={loading && !data}
          loadingLabel="Loading interfaces…"
          emptyTitle="No interfaces match your filter"
          emptyDescription="Adjust your location, mode, bridge, or search filters to see matching ports."
          onRowClick={(iface) => navigateTo(hrefFor.interface(iface.deviceId, iface.name))}
        />

        <PaginationBar
          page={pagination.page}
          totalPages={pagination.totalPages}
          total={pagination.total}
          startIdx={pagination.startIdx}
          endIdx={pagination.endIdx}
          onPageChange={pagination.setPage}
          itemLabel="port(s)"
        />
      </div>
    </div>
  );
}
