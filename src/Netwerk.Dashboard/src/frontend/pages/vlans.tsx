import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  EntityLink,
  FilterBar,
  FilterSelect,
  LoadingState,
  NoticeBanner,
  PageHeader,
  PaginationBar,
  SearchInput,
  SegmentedControl,
  type TabItem
} from '../components/ui';
import { VlanFilterBadges } from '../components/VlanFilterBadges';
import { usePagination, useSseReload } from '../hooks';
import { hrefFor, navigateTo } from '../router';
import type { LocationSummary, NetworksOverview, PortVlanMembership, VlanMatrixRow } from '../types';
import { extractUniqueSites } from '../utils/format';

type ViewMode = 'cards' | 'matrix';

interface MatrixPortRow {
  key: string;
  deviceId: string;
  deviceName: string;
  interfaceName: string;
  cells: Map<number, PortVlanMembership>;
}

const MATRIX_PAGE_SIZE = 100;

const VIEW_TABS: TabItem<ViewMode>[] = [
  { id: 'cards', label: 'Cards' },
  { id: 'matrix', label: 'Port × VLAN Matrix' }
];

export function VlansPage() {
  const [overview, setOverview] = useState<NetworksOverview | null>(null);
  const [siteVlans, setSiteVlans] = useState<VlanMatrixRow[] | null>(null);
  const [locations, setLocations] = useState<LocationSummary[]>([]);
  const [siteFilter, setSiteFilter] = useState('');
  const [viewMode, setViewMode] = useState<ViewMode>('cards');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState('');

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const [netRes, locRes, siteRes] = await Promise.all([
        api.get<NetworksOverview>('/networks'),
        api.get<LocationSummary[]>('/locations'),
        siteFilter
          ? api.get<VlanMatrixRow[]>(`/vlans?site=${encodeURIComponent(siteFilter)}`)
          : Promise.resolve(null)
      ]);
      setOverview(netRes);
      setLocations(Array.isArray(locRes) ? locRes : []);
      setSiteVlans(siteRes);
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load VLANs.');
    } finally {
      setLoading(false);
    }
  }, [siteFilter]);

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

  const activeVlans = siteFilter ? (siteVlans ?? []) : (overview?.vlans ?? []);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return activeVlans;
    return activeVlans.filter(
      (v) =>
        String(v.vlanId).includes(q) ||
        `vlan ${v.vlanId}`.includes(q) ||
        v.vlanName.toLowerCase().includes(q) ||
        v.memberships.some(
          (m) => m.deviceName.toLowerCase().includes(q) || m.interfaceName.toLowerCase().includes(q)
        )
    );
  }, [activeVlans, search]);

  const matrixRows = useMemo(() => {
    const rowMap = new Map<string, MatrixPortRow>();
    const q = search.trim().toLowerCase();
    for (const v of filtered) {
      for (const m of v.memberships) {
        const key = `${m.deviceId}:${m.interfaceName}`;
        let row = rowMap.get(key);
        if (!row) {
          row = {
            key,
            deviceId: m.deviceId,
            deviceName: m.deviceName,
            interfaceName: m.interfaceName,
            cells: new Map<number, PortVlanMembership>()
          };
          rowMap.set(key, row);
        }
        row.cells.set(v.vlanId, m);
      }
    }
    let rows = Array.from(rowMap.values());
    if (q) {
      const vlanMatched = filtered.some(
        (v) => String(v.vlanId).includes(q) || `vlan ${v.vlanId}`.includes(q) || v.vlanName.toLowerCase().includes(q)
      );
      if (!vlanMatched) {
        rows = rows.filter(
          (r) => r.deviceName.toLowerCase().includes(q) || r.interfaceName.toLowerCase().includes(q)
        );
      }
    }
    rows.sort(
      (a, b) =>
        a.deviceName.localeCompare(b.deviceName, undefined, { sensitivity: 'base' }) ||
        a.interfaceName.localeCompare(b.interfaceName, undefined, { numeric: true })
    );
    return rows;
  }, [filtered, search]);

  const matrixPagination = usePagination(matrixRows, MATRIX_PAGE_SIZE, `${search}|${siteFilter}|${viewMode}`);

  const siteOptions = useMemo(() => {
    const sites = extractUniqueSites([...locations.map((l) => l.name), siteFilter]);
    return sites.map((s) => ({ value: s, label: s }));
  }, [locations, siteFilter]);

  return (
    <div class="space-y-6">
      <PageHeader
        title="VLANs"
        subtitle="802.1Q Layer 2 VLAN domains across all locations, devices, interfaces, and linked IP subnets."
        actions={
          <>
            <SegmentedControl items={VIEW_TABS} value={viewMode} onChange={setViewMode} />
            <EntityLink href={hrefFor.networks()} class="btn-secondary">
              Networks &amp; IPs →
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

      <FilterBar
        count={filtered.length}
        countLabel={
          viewMode === 'matrix'
            ? `of ${activeVlans.length} VLAN(s) · ${matrixRows.length} port(s)`
            : `of ${activeVlans.length} VLAN(s)`
        }
      >
        <FilterSelect
          value={siteFilter}
          onChange={setSiteFilter}
          options={siteOptions}
          allLabel="All Sites"
          aria-label="Filter by site"
        />
        <SearchInput
          value={search}
          onChange={setSearch}
          placeholder="Filter by VLAN ID, name, device, interface..."
          aria-label="Filter VLANs"
          class="max-w-sm"
        />
      </FilterBar>

      {loading && !overview ? (
        <Card>
          <LoadingState label="Loading VLANs…" />
        </Card>
      ) : filtered.length === 0 ? (
        <Card>
          <EmptyState
            icon="vlans"
            title="No 802.1Q VLANs discovered yet"
            description="Poll your switches or routers via SNMP/SSH to populate VLAN memberships."
          />
        </Card>
      ) : viewMode === 'cards' ? (
        <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {filtered.map((v) => {
            const linkedNets = (overview?.networks ?? []).filter((n) => n.vlanId === v.vlanId);
            return (
              <Card
                key={v.vlanId}
                padding="lg"
                class="space-y-3 hover:border-sky-500/40"
                onClick={() => navigateTo(hrefFor.vlan(v.vlanId))}
              >
                <div class="flex items-start justify-between gap-3">
                  <div>
                    <EntityLink
                      href={hrefFor.vlan(v.vlanId)}
                      class="text-base font-semibold text-slate-100 hover:text-sky-300 flex items-center gap-2"
                    >
                      <Badge variant="vlan" class="font-mono font-semibold">
                        VLAN {v.vlanId}
                      </Badge>
                      <span>{v.vlanName !== `VLAN ${v.vlanId}` ? v.vlanName : ''}</span>
                    </EntityLink>
                    <div class="text-xs text-slate-400 mt-1">
                      {v.deviceCount} device(s) · {v.portCount} interface(s)
                    </div>
                  </div>
                  <div class="flex items-center gap-1.5" onClick={(e) => e.stopPropagation()}>
                    <EntityLink href={hrefFor.topology({ vlan: String(v.vlanId) })} class="btn-secondary">
                      Topology
                    </EntityLink>
                    <EntityLink href={hrefFor.vlan(v.vlanId)} class="btn-secondary">
                      Details →
                    </EntityLink>
                  </div>
                </div>

                {linkedNets.length > 0 && (
                  <div class="flex flex-wrap gap-1.5" onClick={(e) => e.stopPropagation()}>
                    {linkedNets.map((n) => (
                      <EntityLink key={n.cidr} href={hrefFor.network(n.cidr)}>
                        <Badge variant="subnet" size="xs" class="font-mono hover:brightness-110">
                          {n.cidr} ({n.activeHostCount} hosts)
                        </Badge>
                      </EntityLink>
                    ))}
                  </div>
                )}

                <div class="flex flex-wrap gap-1.5 pt-1 border-t border-slate-800/80" onClick={(e) => e.stopPropagation()}>
                  {v.memberships.slice(0, 8).map((m, idx) => (
                    <EntityLink
                      key={`${m.deviceId}-${m.interfaceName}-${idx}`}
                      href={hrefFor.interface(m.deviceId, m.interfaceName)}
                      class="px-2 py-1 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500 text-[11px] inline-flex items-center gap-1.5"
                    >
                      <span class="font-medium text-slate-200">{m.deviceName}</span>
                      <span class="font-mono text-slate-400">{m.interfaceName}</span>
                      <Badge variant={m.isTagged ? 'info' : 'success'} size="xs" class="font-mono font-semibold">
                        {m.isTagged ? 'T' : 'U'}
                      </Badge>
                      {m.isPvid && (
                        <Badge variant="warning" size="xs" class="font-mono font-semibold">
                          PVID
                        </Badge>
                      )}
                      <VlanFilterBadges frameTypes={m.frameTypes} ingressFiltering={m.ingressFiltering} />
                    </EntityLink>
                  ))}
                  {v.memberships.length > 8 && (
                    <EntityLink href={hrefFor.vlan(v.vlanId)} class="px-2 py-1 text-[11px] text-sky-400 hover:underline">
                      +{v.memberships.length - 8} more ports
                    </EntityLink>
                  )}
                </div>
              </Card>
            );
          })}
        </div>
      ) : (
        <div class="space-y-3">
          <Card padding="none" class="overflow-hidden">
            <div class="px-4 py-2.5 border-b border-slate-800 bg-slate-900/60 flex flex-wrap items-center justify-between gap-2 text-[11px] text-slate-400">
              <div class="flex items-center gap-3">
                <span class="inline-flex items-center gap-1">
                  <Badge variant="info" size="xs" class="font-mono font-bold">T</Badge> Tagged
                </span>
                <span class="inline-flex items-center gap-1">
                  <Badge variant="success" size="xs" class="font-mono font-bold">U</Badge> Untagged
                </span>
                <span class="inline-flex items-center gap-1">
                  <Badge variant="warning" size="xs" class="font-mono font-bold">PVID</Badge> Native / PVID
                </span>
              </div>
              <span>Click any VLAN header or port cell to drill down</span>
            </div>
            <div class="overflow-x-auto">
              <table class="w-full text-left text-xs border-collapse">
                <thead class="table-head">
                  <tr>
                    <th class="px-3 py-2.5 sticky left-0 z-10 bg-slate-900 border-r border-slate-800 min-w-[210px]">
                      Device / Port
                    </th>
                    {filtered.map((v) => (
                      <th key={v.vlanId} class="px-2 py-2.5 text-center font-mono whitespace-nowrap">
                        <EntityLink
                          href={hrefFor.vlan(v.vlanId)}
                          class="text-violet-300 hover:underline block"
                          title={v.vlanName}
                        >
                          VLAN {v.vlanId}
                        </EntityLink>
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody class="divide-y divide-slate-800/80">
                  {matrixPagination.pageItems.map((row) => (
                    <tr key={row.key} class="hover:bg-slate-900/50">
                      <td class="px-3 py-2 sticky left-0 z-10 bg-slate-950 border-r border-slate-800 whitespace-nowrap">
                        <EntityLink href={hrefFor.device(row.deviceId)} class="font-medium text-slate-200 hover:text-sky-300 hover:underline">
                          {row.deviceName}
                        </EntityLink>
                        <span class="text-slate-600 mx-1">/</span>
                        <EntityLink href={hrefFor.interface(row.deviceId, row.interfaceName)} class="font-mono text-sky-300 hover:underline">
                          {row.interfaceName}
                        </EntityLink>
                      </td>
                      {filtered.map((v) => {
                        const m = row.cells.get(v.vlanId);
                        return (
                          <td key={v.vlanId} class="px-1.5 py-2 text-center">
                            {m ? (
                              <EntityLink
                                href={hrefFor.interface(row.deviceId, row.interfaceName)}
                                title={`${row.deviceName} ${row.interfaceName} — VLAN ${v.vlanId} (${m.isTagged ? 'Tagged' : m.isPvid ? 'Untagged PVID' : 'Untagged'})`}
                              >
                                <Badge
                                  variant={m.isPvid ? 'warning' : m.isTagged ? 'info' : 'success'}
                                  size="xs"
                                  class="font-mono font-bold hover:brightness-110"
                                >
                                  {m.isPvid ? 'PVID' : m.isTagged ? 'T' : 'U'}
                                </Badge>
                              </EntityLink>
                            ) : (
                              <span class="text-slate-800">·</span>
                            )}
                          </td>
                        );
                      })}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Card>

          <PaginationBar
            page={matrixPagination.page}
            totalPages={matrixPagination.totalPages}
            total={matrixPagination.total}
            startIdx={matrixPagination.startIdx}
            endIdx={matrixPagination.endIdx}
            onPageChange={matrixPagination.setPage}
            itemLabel="port(s)"
          />
        </div>
      )}
    </div>
  );
}
