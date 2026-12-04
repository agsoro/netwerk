import { useMemo, useState } from 'preact/hooks';
import { formatPortSpeed } from '../../components/DeviceFaceplate';
import {
  Badge,
  Button,
  EntityLink,
  FilterSelect,
  NavIcon,
  SegmentedControl,
  StatusDot,
  TrafficCell,
  type TabItem
} from '../../components/ui';
import { hrefFor } from '../../router';
import type {
  TopologyEdge,
  TopologyNode,
  TopologyPath,
  TopologyPathResponse,
  TopologyVlanSummary
} from '../../types';
import { isManagedNodeId } from '../../utils/format';
import type { HopRadius, TopologyViewMode } from './topologyUtils';

export interface TopologyToolbarProps {
  nodes: TopologyNode[];
  availableVlans: TopologyVlanSummary[];
  allSites: string[];
  hiddenHostCount: number;
  mismatchCount: number;
  downCount: number;
  virtualCount: number;
  viewMode: TopologyViewMode;
  onChangeViewMode: (mode: TopologyViewMode) => void;
  // Filters & scale controls
  activeSite: string;
  onChangeSite: (site: string) => void;
  activeVlan: number | null;
  onChangeVlan: (vlan: number | null) => void;
  clusterSites: boolean;
  onToggleClusterSites: () => void;
  hideHosts: boolean;
  onToggleHideHosts: () => void;
  onlyMismatches: boolean;
  onToggleOnlyMismatches: () => void;
  onlyDownLinks: boolean;
  onToggleOnlyDownLinks: () => void;
  onlyVirtualLinks: boolean;
  onToggleOnlyVirtualLinks: () => void;
  trafficOverlay: boolean;
  onToggleTrafficOverlay: () => void;
  // Search-to-focus & N-hop
  selectedNodeId: string | null;
  hopRadius: HopRadius;
  onChangeHopRadius: (radius: HopRadius) => void;
  onFocusNode: (node: TopologyNode) => void;
  // A-to-B Path Tracer
  traceFrom: string;
  onChangeTraceFrom: (v: string) => void;
  traceTo: string;
  onChangeTraceTo: (v: string) => void;
  traceVlan: string;
  onChangeTraceVlan: (v: string) => void;
  traceLoading: boolean;
  traceResult: TopologyPathResponse | null;
  activePath: TopologyPath | null;
  activePathIndex: number;
  onChangeActivePathIndex: (idx: number) => void;
  isolateTrace: boolean;
  onToggleIsolateTrace: () => void;
  onRunTrace: () => void | Promise<void>;
  onClearTrace: () => void;
  onSwapTrace: () => void;
  edgeMap: ReadonlyMap<string, TopologyEdge>;
  onSelectEdge: (edgeId: string) => void;
}

const HOP_ITEMS: TabItem<string>[] = [
  { id: '0', label: 'All' },
  { id: '1', label: '1-hop' },
  { id: '2', label: '2-hop' },
  { id: '3', label: '3-hop' }
];

export function TopologyToolbar({
  nodes,
  availableVlans,
  allSites,
  hiddenHostCount,
  mismatchCount,
  downCount,
  virtualCount,
  viewMode,
  onChangeViewMode,
  activeSite,
  onChangeSite,
  activeVlan,
  onChangeVlan,
  clusterSites,
  onToggleClusterSites,
  hideHosts,
  onToggleHideHosts,
  onlyMismatches,
  onToggleOnlyMismatches,
  onlyDownLinks,
  onToggleOnlyDownLinks,
  onlyVirtualLinks,
  onToggleOnlyVirtualLinks,
  trafficOverlay,
  onToggleTrafficOverlay,
  selectedNodeId,
  hopRadius,
  onChangeHopRadius,
  onFocusNode,
  traceFrom,
  onChangeTraceFrom,
  traceTo,
  onChangeTraceTo,
  traceVlan,
  onChangeTraceVlan,
  traceLoading,
  traceResult,
  activePath,
  activePathIndex,
  onChangeActivePathIndex,
  isolateTrace,
  onToggleIsolateTrace,
  onRunTrace,
  onClearTrace,
  onSwapTrace,
  edgeMap,
  onSelectEdge
}: TopologyToolbarProps) {
  const [focusSearch, setFocusSearch] = useState('');
  const [focusDropdownOpen, setFocusDropdownOpen] = useState(false);
  const [vlanQuery, setVlanQuery] = useState('');
  const [vlanMenuOpen, setVlanMenuOpen] = useState(false);

  const filteredVlans = useMemo(() => {
    const q = vlanQuery.trim().toLowerCase();
    if (!q) return availableVlans;
    return availableVlans.filter(
      (v) => String(v.vlanId).includes(q) || (v.vlanName ?? '').toLowerCase().includes(q)
    );
  }, [availableVlans, vlanQuery]);

  const searchMatches = useMemo(() => {
    const q = focusSearch.trim().toLowerCase();
    if (!q) return [];
    return nodes
      .filter((n) => {
        const hay = [
          n.label,
          n.host,
          n.model ?? '',
          n.site,
          ...(n.ipAddresses ?? []),
          ...(n.macAddresses ?? [])
        ]
          .join(' ')
          .toLowerCase();
        return hay.includes(q);
      })
      .slice(0, 12);
  }, [nodes, focusSearch]);

  const hopItems = useMemo<TabItem<string>[]>(
    () =>
      HOP_ITEMS.map((item) => ({
        ...item,
        disabled: item.id !== '0' && !selectedNodeId
      })),
    [selectedNodeId]
  );

  const siteOptions = useMemo(
    () => allSites.map((s) => ({ value: s, label: `Site: ${s}` })),
    [allSites]
  );

  return (
    <div class="space-y-3">
      {/* A-to-B Machine Link Tracer Bar */}
      <div class="card p-2.5 flex flex-wrap items-center gap-2 text-xs">
        <span class="font-semibold text-cyan-300 uppercase tracking-wide text-[11px] px-1 inline-flex items-center gap-1.5">
          <NavIcon name="topology" size={14} class="text-cyan-400" />
          Trace Path (A ↔ B)
        </span>
        <input
          list="topology-nodes-list"
          type="text"
          value={traceFrom}
          onInput={(e) => onChangeTraceFrom((e.target as HTMLInputElement).value)}
          onKeyDown={(e) => e.key === 'Enter' && void onRunTrace()}
          placeholder="From machine / IP / MAC…"
          class="flex-1 min-w-[170px] max-w-[260px] rounded-md border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100 placeholder-slate-500 focus:border-cyan-500 focus:outline-none"
        />
        <Button
          variant="secondary"
          size="sm"
          title="Swap source and destination"
          onClick={onSwapTrace}
          class="px-2"
        >
          ⇄
        </Button>
        <input
          list="topology-nodes-list"
          type="text"
          value={traceTo}
          onInput={(e) => onChangeTraceTo((e.target as HTMLInputElement).value)}
          onKeyDown={(e) => e.key === 'Enter' && void onRunTrace()}
          placeholder="To machine / IP / MAC…"
          class="flex-1 min-w-[170px] max-w-[260px] rounded-md border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100 placeholder-slate-500 focus:border-cyan-500 focus:outline-none"
        />
        <input
          type="number"
          min="1"
          max="4094"
          value={traceVlan}
          onInput={(e) => onChangeTraceVlan((e.target as HTMLInputElement).value)}
          placeholder="VLAN (opt)"
          class="w-24 rounded-md border border-slate-700 bg-slate-950 px-2 py-1.5 text-xs text-slate-100 placeholder-slate-500 focus:border-cyan-500 focus:outline-none font-mono"
        />
        <Button
          variant="primary"
          size="sm"
          loading={traceLoading}
          onClick={() => void onRunTrace()}
          class="bg-cyan-600 hover:bg-cyan-500 border-cyan-500/40"
        >
          {traceLoading ? 'Tracing…' : 'Trace'}
        </Button>
        {(traceResult || traceFrom || traceTo) && (
          <Button variant="secondary" size="sm" onClick={onClearTrace}>
            <NavIcon name="close" size={12} />
            Clear
          </Button>
        )}
        <datalist id="topology-nodes-list">
          {nodes.map((n) => (
            <option key={n.id} value={n.label}>
              {n.host ? `${n.label} (${n.host})` : n.label}
            </option>
          ))}
        </datalist>
      </div>

      {/* Scale, Filter, Search & N-Hop Toolbar */}
      <div class="card p-2.5 flex flex-wrap items-center gap-2 text-xs">
        {/* Search-to-Focus */}
        <div class="relative min-w-[190px] flex-1 max-w-[250px]">
          <NavIcon
            name="search"
            size={13}
            class="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-slate-500"
          />
          <input
            type="text"
            value={focusSearch}
            onFocus={() => setFocusDropdownOpen(true)}
            onBlur={() => setTimeout(() => setFocusDropdownOpen(false), 180)}
            onInput={(e) => {
              setFocusSearch((e.target as HTMLInputElement).value);
              setFocusDropdownOpen(true);
            }}
            placeholder="Focus device / IP / MAC / model…"
            class="w-full rounded-md border border-slate-700 bg-slate-950 pl-8 pr-2.5 py-1.5 text-xs text-slate-100 placeholder-slate-500 focus:border-sky-500 focus:outline-none"
          />
          {focusDropdownOpen && searchMatches.length > 0 && (
            <div class="absolute left-0 right-0 top-full mt-1 z-40 max-h-64 overflow-y-auto rounded-lg border border-slate-700 bg-slate-900 shadow-2xl divide-y divide-slate-800">
              {searchMatches.map((m) => (
                <button
                  key={m.id}
                  type="button"
                  onMouseDown={(e) => {
                    e.preventDefault();
                    setFocusSearch(m.label);
                    setFocusDropdownOpen(false);
                    onFocusNode(m);
                  }}
                  class="w-full px-2.5 py-1.5 text-left hover:bg-slate-800 flex items-center justify-between gap-2"
                >
                  <div class="min-w-0">
                    <div class="text-slate-100 font-medium truncate">{m.label}</div>
                    <div class="text-[10px] font-mono text-slate-400 truncate">
                      {m.host || m.model || m.site}
                    </div>
                  </div>
                  <StatusDot online={m.isOnline} size="sm" />
                </button>
              ))}
            </div>
          )}
        </div>

        {/* N-Hop Neighborhood Filter */}
        <div title="Isolate N-hop neighborhood around selected device">
          <SegmentedControl
            size="xs"
            items={hopItems}
            value={String(hopRadius)}
            onChange={(id) => onChangeHopRadius(Number(id) as HopRadius)}
          />
        </div>

        {/* Site Selector */}
        <FilterSelect
          value={activeSite}
          onChange={onChangeSite}
          options={siteOptions}
          allLabel={`All Sites (${allSites.length})`}
          aria-label="Filter by site"
          class="text-xs py-1.5"
        />

        {/* Searchable VLAN Combobox */}
        <div class="relative">
          <button
            type="button"
            onClick={() => setVlanMenuOpen((o) => !o)}
            class={`px-2.5 py-1.5 rounded-md border text-xs font-mono inline-flex items-center gap-1.5 transition-colors ${
              activeVlan != null
                ? 'border-sky-500/60 bg-sky-500/15 text-sky-200'
                : 'border-slate-700 bg-slate-950 text-slate-200 hover:border-slate-600'
            }`}
          >
            <NavIcon name="vlans" size={13} class="opacity-80" />
            <span>{activeVlan != null ? `VLAN ${activeVlan}` : `VLANs (${availableVlans.length})`}</span>
            <NavIcon name="chevronDown" size={12} class="text-slate-500" />
          </button>
          {vlanMenuOpen && (
            <div class="absolute left-0 top-full mt-1 z-40 w-64 rounded-lg border border-slate-700 bg-slate-900 shadow-2xl p-2 space-y-1.5">
              <input
                type="text"
                value={vlanQuery}
                onInput={(e) => setVlanQuery((e.target as HTMLInputElement).value)}
                placeholder="Search VLAN ID or name…"
                class="w-full rounded border border-slate-700 bg-slate-950 px-2 py-1 text-xs text-slate-100 focus:border-sky-500 focus:outline-none"
                autoFocus
              />
              <div class="max-h-56 overflow-y-auto divide-y divide-slate-800/80">
                <button
                  type="button"
                  onClick={() => {
                    onChangeVlan(null);
                    setVlanMenuOpen(false);
                  }}
                  class={`w-full px-2 py-1.5 text-left text-xs hover:bg-slate-800 ${
                    activeVlan == null ? 'text-sky-300 font-semibold' : 'text-slate-300'
                  }`}
                >
                  All VLANs
                </button>
                {filteredVlans.map((v) => (
                  <button
                    key={v.vlanId}
                    type="button"
                    onClick={() => {
                      onChangeVlan(v.vlanId);
                      setVlanMenuOpen(false);
                    }}
                    class={`w-full px-2 py-1.5 text-left text-xs hover:bg-slate-800 flex items-center justify-between gap-2 ${
                      activeVlan === v.vlanId ? 'bg-sky-500/15 text-sky-200 font-semibold' : 'text-slate-200'
                    }`}
                  >
                    <span class="truncate">
                      <span class="font-mono text-sky-300">V{v.vlanId}</span> {v.vlanName}
                    </span>
                    <span class="font-mono text-[10px] text-slate-400 shrink-0">
                      {v.nodeCount}n/{v.linkCount}l
                    </span>
                  </button>
                ))}
                {filteredVlans.length === 0 && (
                  <div class="py-2 text-center text-[11px] text-slate-500">No matching VLANs</div>
                )}
              </div>
            </div>
          )}
        </div>

        {/* Scale Toggles */}
        <button
          type="button"
          onClick={onToggleClusterSites}
          class={`px-2.5 py-1.5 rounded-md border text-xs transition ${
            clusterSites && !activeSite
              ? 'border-indigo-500/60 bg-indigo-500/20 text-indigo-200'
              : 'border-slate-700 bg-slate-950 text-slate-300 hover:border-slate-600'
          }`}
        >
          Cluster Sites
        </button>

        <button
          type="button"
          onClick={onToggleHideHosts}
          class={`px-2.5 py-1.5 rounded-md border text-xs transition inline-flex items-center gap-1.5 ${
            hideHosts
              ? 'border-amber-500/60 bg-amber-500/15 text-amber-200'
              : 'border-slate-700 bg-slate-950 text-slate-300 hover:border-slate-600'
          }`}
        >
          <span>Hide unmanaged hosts</span>
          {hiddenHostCount > 0 && (
            <Badge variant="warning" size="xs" class="font-mono">
              Hiding {hiddenHostCount}
            </Badge>
          )}
        </button>

        {/* Quick Filter Pills */}
        <button
          type="button"
          onClick={onToggleOnlyMismatches}
          class={`px-2 py-1.5 rounded-md border text-[11px] font-mono inline-flex items-center gap-1 ${
            onlyMismatches
              ? 'border-rose-500/70 bg-rose-500/20 text-rose-200'
              : 'border-slate-700 bg-slate-950 text-slate-400 hover:text-slate-200'
          }`}
        >
          <NavIcon name="alert" size={12} />
          Mismatches ({mismatchCount})
        </button>
        <button
          type="button"
          onClick={onToggleOnlyDownLinks}
          class={`px-2 py-1.5 rounded-md border text-[11px] font-mono ${
            onlyDownLinks
              ? 'border-rose-500/70 bg-rose-500/20 text-rose-200'
              : 'border-slate-700 bg-slate-950 text-slate-400 hover:text-slate-200'
          }`}
        >
          Down ({downCount})
        </button>
        <button
          type="button"
          onClick={onToggleOnlyVirtualLinks}
          class={`px-2 py-1.5 rounded-md border text-[11px] font-mono ${
            onlyVirtualLinks
              ? 'border-purple-500/70 bg-purple-500/20 text-purple-200'
              : 'border-slate-700 bg-slate-950 text-slate-400 hover:text-slate-200'
          }`}
        >
          Virtual ({virtualCount})
        </button>
        <button
          type="button"
          onClick={onToggleTrafficOverlay}
          class={`px-2 py-1.5 rounded-md border text-[11px] font-mono ${
            trafficOverlay
              ? 'border-emerald-500/70 bg-emerald-500/20 text-emerald-200'
              : 'border-slate-700 bg-slate-950 text-slate-400 hover:text-slate-200'
          }`}
        >
          Traffic Overlay
        </button>
      </div>

      {/* Docked A-to-B Hop-by-Hop Inspector Strip */}
      {traceResult && traceResult.paths.length > 0 && activePath && (
        <div class="card p-3 border-cyan-500/40 bg-slate-900/95 space-y-2.5">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <div class="flex flex-wrap items-center gap-2">
              <span class="text-xs font-semibold text-cyan-300">
                Traced Path: {traceResult.fromNode?.label ?? traceResult.fromQuery} →{' '}
                {traceResult.toNode?.label ?? traceResult.toQuery}
              </span>
              {traceResult.paths.length > 1 && (
                <SegmentedControl
                  size="xs"
                  items={traceResult.paths.map((p, i) => ({
                    id: String(i),
                    label: `Path ${i + 1} (${p.hops.length}h)`
                  }))}
                  value={String(activePathIndex)}
                  onChange={(id) => onChangeActivePathIndex(Number(id))}
                />
              )}
              {activePath.minSpeedMbps != null && activePath.minSpeedMbps > 0 && (
                <Badge variant="neutral" size="xs" class="font-mono">
                  Min {formatPortSpeed(activePath.minSpeedMbps)}
                </Badge>
              )}
              {activePath.bottleneckHopIndex != null && (
                <Badge variant="warning" size="xs" class="font-mono">
                  ⚡ Bottleneck: Hop {activePath.bottleneckHopIndex + 1}
                </Badge>
              )}
            </div>

            <div class="flex flex-wrap items-center gap-2">
              <Button
                variant={isolateTrace ? 'primary' : 'secondary'}
                size="sm"
                onClick={onToggleIsolateTrace}
              >
                {isolateTrace ? 'Show Full Graph' : 'Isolate Path'}
              </Button>
              <Button
                variant="primary"
                size="sm"
                onClick={() => onChangeViewMode(viewMode === 'cabling' ? 'map' : 'cabling')}
                class="bg-cyan-600 hover:bg-cyan-500 border-cyan-500/40"
              >
                {viewMode === 'cabling' ? 'Back to Map' : 'Cabling / Faceplate View'}
              </Button>
            </div>
          </div>

          {/* End-to-End & Dropped VLANs */}
          <div class="flex flex-wrap items-center gap-2 text-[11px]">
            <span class="text-slate-400">End-to-End VLANs:</span>
            {activePath.endToEndVlans.length > 0 ? (
              activePath.endToEndVlans.map((vid) => (
                <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                  <Badge variant="success" size="xs" class="font-mono hover:brightness-110">
                    V{vid}
                  </Badge>
                </EntityLink>
              ))
            ) : (
              <span class="text-slate-500">None (L3 transition or untagged)</span>
            )}
            {activePath.droppedVlans.length > 0 && (
              <>
                <span class="text-slate-600">|</span>
                <span class="text-amber-300 font-semibold">Dropped:</span>
                {activePath.droppedVlans.map((dv) => (
                  <Badge
                    key={`${dv.vlanId}-${dv.droppedAtHopIndex}`}
                    variant="warning"
                    size="xs"
                    class="font-mono"
                    title={dv.reason}
                  >
                    V{dv.vlanId} @ Hop {dv.droppedAtHopIndex + 1} ({dv.reason})
                  </Badge>
                ))}
              </>
            )}
          </div>

          {/* Horizontal Hop-by-Hop Strip */}
          <div class="flex items-stretch gap-2 overflow-x-auto pb-1">
            {activePath.hops.map((hop) => {
              const isBottleneck = activePath.bottleneckHopIndex === hop.hopIndex;
              const fromManaged = isManagedNodeId(hop.fromNodeId);
              const toManaged = isManagedNodeId(hop.toNodeId);
              return (
                <div
                  key={hop.edgeId || hop.hopIndex}
                  onClick={() => {
                    if (edgeMap.has(hop.edgeId)) {
                      onSelectEdge(hop.edgeId);
                    }
                  }}
                  class={`shrink-0 rounded-lg border px-2.5 py-2 text-[11px] cursor-pointer transition min-w-[230px] ${
                    hop.vlanMismatch
                      ? 'border-rose-500/60 bg-rose-950/30'
                      : isBottleneck
                        ? 'border-amber-500/60 bg-amber-950/25'
                        : 'border-slate-700/80 bg-slate-950/80 hover:border-cyan-500/50'
                  }`}
                >
                  <div class="flex items-center justify-between gap-2 mb-1">
                    <span class="font-mono text-[10px] text-cyan-300 font-semibold">
                      HOP {hop.hopIndex + 1} · {(hop.cableType || hop.protocol).toUpperCase()}
                    </span>
                    <span class="font-mono text-[10px] text-slate-300">
                      {formatPortSpeed(hop.speedMbps) || '—'}
                    </span>
                  </div>
                  <div class="font-mono text-[11px] text-slate-100 flex items-center gap-1 flex-wrap">
                    {fromManaged ? (
                      <EntityLink href={hrefFor.interface(hop.fromNodeId, hop.egressPort)} class="text-sky-300 hover:underline">
                        {hop.fromLabel}:{hop.egressPort}
                      </EntityLink>
                    ) : (
                      <span>
                        {hop.fromLabel}:{hop.egressPort}
                      </span>
                    )}
                    <span class="text-slate-500">→</span>
                    {toManaged ? (
                      <EntityLink href={hrefFor.interface(hop.toNodeId, hop.ingressPort)} class="text-sky-300 hover:underline">
                        {hop.toLabel}:{hop.ingressPort}
                      </EntityLink>
                    ) : (
                      <span>
                        {hop.toLabel}:{hop.ingressPort}
                      </span>
                    )}
                  </div>
                  <div class="mt-1 flex flex-wrap items-center gap-1.5 text-[10px] text-slate-400 font-mono">
                    {hop.sharedVlans.length > 0 && <span>V{hop.sharedVlans.slice(0, 4).join(',')}</span>}
                    {hop.rxBps != null && <TrafficCell rxBps={hop.rxBps} txBps={hop.txBps} compact />}
                    {hop.vlanMismatch && (
                      <span class="text-rose-400 font-semibold">
                        ⚠ {hop.vlanMismatchReason || 'VLAN mismatch'}
                      </span>
                    )}
                    {hop.isL3Transition && <span class="text-purple-300">L3 {hop.gatewayIp ?? ''}</span>}
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
}
