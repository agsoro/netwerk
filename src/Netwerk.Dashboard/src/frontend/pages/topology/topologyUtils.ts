import type { ElementDefinition, StylesheetStyle } from 'cytoscape';
import { CATEGORY_META, inferDeviceCategory, type DeviceCategory } from '../../components/DeviceIcon';
import { formatPortSpeed } from '../../components/DeviceFaceplate';
import {
  DOMAIN_COLORS,
  STATUS_COLORS,
  SURFACE_COLORS,
  UTIL_CRIT_PCT,
  UTIL_WARN_PCT,
  getUtilHexColor
} from '../../design/tokens';
import type { TopologyEdge, TopologyNode, TopologyPath } from '../../types';
import { formatBps, isManagedNodeId } from '../../utils/format';

export const TOPOLOGY_POSITIONS_KEY = 'netwerk.topology.positions.v2';

export type TopologyViewMode = 'map' | 'tree' | 'cabling';
export type HopRadius = 0 | 1 | 2 | 3;

export interface Point {
  x: number;
  y: number;
}

export interface TopologyNodePositionDto {
  nodeId: string;
  viewKey?: string;
  x: number;
  y: number;
  pinned?: boolean;
}

export interface EffectiveTopologyGraph {
  nodes: TopologyNode[];
  edges: TopologyEdge[];
  isClustered: boolean;
}

export interface ManualLinkFormState {
  sourceDeviceId: string;
  sourceInterface: string;
  targetDeviceId: string;
  targetInterface: string;
  cableType: string;
  label: string;
}

export const INITIAL_MANUAL_LINK_FORM: ManualLinkFormState = {
  sourceDeviceId: '',
  sourceInterface: 'sfp-sfpplus1',
  targetDeviceId: '',
  targetInterface: 'ether1',
  cableType: 'copper',
  label: ''
};

export function loadLocalPositions(): Record<string, Point> {
  try {
    const raw = window.localStorage.getItem(TOPOLOGY_POSITIONS_KEY);
    return raw ? (JSON.parse(raw) as Record<string, Point>) : {};
  } catch {
    return {};
  }
}

export function saveLocalPositions(map: Record<string, Point>): void {
  try {
    window.localStorage.setItem(TOPOLOGY_POSITIONS_KEY, JSON.stringify(map));
  } catch {
    // ignore quota errors
  }
}

export function isClusterNode(node: TopologyNode): boolean {
  return node.id.startsWith('cluster:') || node.vendorProfile === 'site-cluster';
}

export function isManagedNode(node: TopologyNode | null | undefined, fallbackId?: string): boolean {
  if (node) return node.isManaged;
  return isManagedNodeId(fallbackId);
}

export function roleTier(cat: DeviceCategory, isManaged: boolean, isProxmoxHost: boolean): number {
  if (!isManaged) return 3;
  if (cat === 'firewall' || cat === 'router') return 0;
  if (cat === 'switch' || isProxmoxHost) return 1;
  if (cat === 'ap' || cat === 'server') return 2;
  return 3;
}

export function normalizeCableType(edge: TopologyEdge): string {
  const ct = (edge.cableType ?? '').toLowerCase();
  if (ct) return ct;
  const proto = (edge.protocol ?? '').toLowerCase();
  if (proto === 'manual') return 'manual';
  if (proto === 'proxmox-bridge' || proto === 'virtual') return 'virtual';
  if (proto === 'wireless' || proto === 'wifi') return 'wireless';
  const ifs = `${edge.sourceInterface} ${edge.targetInterface}`.toLowerCase();
  if (/\b(sfp|qsfp|xg|fiber)\b/.test(ifs) || (edge.speedMbps ?? 0) >= 10000) return 'fiber';
  if (/\b(bond|lag|ae\d|po\d|trunk\d)\b/.test(ifs)) return 'lag';
  if (/\b(vmbr|veth|tap|net\d|virbr|vlan)\b/.test(ifs)) return 'virtual';
  if (/\b(wlan|wifi|cap)\b/.test(ifs)) return 'wireless';
  return 'copper';
}

export function isVirtualEdge(edge: TopologyEdge): boolean {
  const ct = normalizeCableType(edge);
  return ct === 'virtual' || edge.protocol.toLowerCase() === 'proxmox-bridge';
}

export function isDownEdge(edge: TopologyEdge): boolean {
  return !!edge.operStatus && edge.operStatus.toLowerCase() !== 'up';
}

export function edgeColorForStyle(
  edge: TopologyEdge,
  trafficOverlay: boolean
): { color: string; width: number; lineStyle: 'solid' | 'dashed' | 'dotted' } {
  if (isDownEdge(edge)) {
    return { color: STATUS_COLORS.offline.hex, width: 2.6, lineStyle: 'dashed' };
  }
  if (trafficOverlay && edge.utilizationPercent != null) {
    const u = edge.utilizationPercent;
    const width = u >= UTIL_CRIT_PCT ? 4 : u >= UTIL_WARN_PCT ? 3.4 : 2.8;
    return { color: getUtilHexColor(u), width, lineStyle: 'solid' };
  }
  if (edge.vlanMismatch) {
    return { color: STATUS_COLORS.offline.hex, width: 3.6, lineStyle: 'solid' };
  }
  const ct = normalizeCableType(edge);
  if (edge.isAggregated) {
    return {
      color: DOMAIN_COLORS.interface.hex,
      width: Math.min(6, 2.5 + Math.log2((edge.aggregatedLinkCount ?? 1) + 1)),
      lineStyle: 'solid'
    };
  }
  switch (ct) {
    case 'fiber':
    case 'optical':
      return { color: DOMAIN_COLORS.subnet.hex, width: 3.8, lineStyle: 'solid' };
    case 'lag':
    case 'bond':
      return { color: DOMAIN_COLORS.virtual.hex, width: 4.6, lineStyle: 'solid' };
    case 'virtual':
      return { color: DOMAIN_COLORS.vlan.hex, width: 2.2, lineStyle: 'dashed' };
    case 'wireless':
      return { color: STATUS_COLORS.online.hex, width: 2.2, lineStyle: 'dotted' };
    case 'manual':
      return { color: '#2dd4bf', width: 2.6, lineStyle: 'dashed' };
    default:
      return { color: DOMAIN_COLORS.interface.hex, width: 2.4, lineStyle: 'solid' };
  }
}

export function formatEdgeCompactLabel(edge: TopologyEdge, trafficOverlay: boolean): string {
  if (edge.isAggregated) {
    const parts: string[] = [`${edge.aggregatedLinkCount ?? 1} links`];
    const spd = formatPortSpeed(edge.speedMbps);
    if (spd) parts.push(spd);
    if (edge.vlans.length > 0) parts.push(`${edge.vlans.length} VLANs`);
    return parts.join(' · ');
  }
  if (trafficOverlay && (edge.rxBps != null || edge.txBps != null)) {
    const util = edge.utilizationPercent != null ? ` (${edge.utilizationPercent.toFixed(0)}%)` : '';
    return `↓${formatBps(edge.rxBps)} ↑${formatBps(edge.txBps)}${util}`;
  }
  const parts: string[] = [];
  const spd = formatPortSpeed(edge.speedMbps);
  if (spd) parts.push(spd);
  if (edge.vlans.length > 0) {
    const shown = edge.vlans.slice(0, 3).join(',');
    parts.push(`V${shown}${edge.vlans.length > 3 ? `+${edge.vlans.length - 3}` : ''}`);
  } else if (edge.sourcePvid || edge.targetPvid) {
    parts.push(`V${edge.sourcePvid ?? edge.targetPvid}`);
  }
  if (edge.vlanMismatch) parts.push('⚠');
  return parts.join(' · ');
}

export function formatEdgePortLabel(edge: TopologyEdge, trafficOverlay: boolean): string {
  if (edge.isAggregated) return formatEdgeCompactLabel(edge, trafficOverlay);
  const endpoints = `${edge.sourceInterface || '?'} ↔ ${edge.targetInterface || '?'}`;
  const compact = formatEdgeCompactLabel(edge, trafficOverlay);
  return compact ? `${endpoints}\n${compact}` : endpoints;
}

/**
 * Compute clean site-grouped tiered grid positions for nodes that do not have saved positions.
 */
export function computeTieredSitePositions(nodes: TopologyNode[]): Map<string, Point> {
  const pos = new Map<string, Point>();
  const bySite = new Map<string, TopologyNode[]>();
  for (const n of nodes) {
    const site = n.site || 'default';
    const list = bySite.get(site) ?? [];
    list.push(n);
    bySite.set(site, list);
  }

  const sites = Array.from(bySite.keys()).sort((a, b) => a.localeCompare(b));
  const colW = 215;
  const rowH = 115;
  const siteGapX = 110;
  const siteGapY = 110;
  const maxNodesPerRow = 6;
  const maxRowWidth = 1800;

  let cursorX = 60;
  let cursorY = 60;
  let rowMaxH = 0;

  for (const site of sites) {
    const members = bySite.get(site)!;
    const tiers = new Map<number, TopologyNode[]>();
    for (const m of members) {
      const cat = inferDeviceCategory({
        name: m.label,
        model: m.model,
        vendorProfile: m.vendorProfile,
        interfaceCount: m.interfaceCount,
        isManaged: m.isManaged
      });
      const t = roleTier(cat, m.isManaged, m.vendorProfile.toLowerCase() === 'proxmox');
      const list = tiers.get(t) ?? [];
      list.push(m);
      tiers.set(t, list);
    }

    const sortedTiers = Array.from(tiers.entries()).sort((a, b) => a[0] - b[0]);
    let totalRows = 0;
    let maxCols = 1;
    sortedTiers.forEach(([, list]) => {
      list.sort((a, b) => a.label.localeCompare(b.label));
      totalRows += Math.ceil(list.length / maxNodesPerRow);
      maxCols = Math.max(maxCols, Math.min(maxNodesPerRow, list.length));
    });

    const boxW = maxCols * colW + 40;
    const boxH = Math.max(1, totalRows) * rowH + 40;

    if (cursorX > 60 && cursorX + boxW > maxRowWidth) {
      cursorX = 60;
      cursorY += rowMaxH + siteGapY;
      rowMaxH = 0;
    }

    let innerY = cursorY + 40;
    for (const [, list] of sortedTiers) {
      const rows = Math.ceil(list.length / maxNodesPerRow);
      for (let r = 0; r < rows; r++) {
        const slice = list.slice(r * maxNodesPerRow, (r + 1) * maxNodesPerRow);
        const spanW = slice.length * colW;
        const startX = cursorX + (boxW - spanW) / 2 + colW / 2;
        slice.forEach((node, idx) => {
          pos.set(node.id, {
            x: Math.round(startX + idx * colW),
            y: Math.round(innerY)
          });
        });
        innerY += rowH;
      }
    }

    rowMaxH = Math.max(rowMaxH, boxH);
    cursorX += boxW + siteGapX;
  }

  return pos;
}

export interface EffectiveGraphFilters {
  nodes: TopologyNode[];
  edges: TopologyEdge[];
  clusterSites: boolean;
  activeSite: string;
  onlyMismatches: boolean;
  onlyDownLinks: boolean;
  onlyVirtualLinks: boolean;
  hopRadius: HopRadius;
  selectedNodeId: string | null;
  isolateTrace: boolean;
  activePath: TopologyPath | null;
  activePathNodeIds: ReadonlySet<string>;
  activePathEdgeIds: ReadonlySet<string>;
}

/**
 * Compute visible nodes & edges applying site clustering fallback, quick edge filters,
 * N-hop neighborhood BFS, and trace isolation.
 */
export function computeEffectiveGraph(filters: EffectiveGraphFilters): EffectiveTopologyGraph {
  const {
    clusterSites,
    activeSite,
    onlyMismatches,
    onlyDownLinks,
    onlyVirtualLinks,
    hopRadius,
    selectedNodeId,
    isolateTrace,
    activePath,
    activePathNodeIds,
    activePathEdgeIds
  } = filters;

  let nodes = filters.nodes;
  let edges = filters.edges;

  const backendClustered = nodes.some((n) => isClusterNode(n));
  if (clusterSites && !activeSite && !backendClustered && nodes.length > 0) {
    const bySite = new Map<string, TopologyNode[]>();
    nodes.forEach((n) => {
      const s = n.site || 'default';
      const list = bySite.get(s) ?? [];
      list.push(n);
      bySite.set(s, list);
    });

    const clusterNodes: TopologyNode[] = Array.from(bySite.entries()).map(([site, members]) => {
      const vlans = new Set<number>();
      members.forEach((m) => m.vlanIds.forEach((v) => vlans.add(v)));
      const online = members.filter((m) => m.isOnline).length;
      return {
        id: `cluster:${site}`,
        label: site,
        host: `${online}/${members.length} online`,
        site,
        vendorProfile: 'site-cluster',
        model: `${members.length} devices`,
        isOnline: online > 0,
        isManaged: true,
        interfaceCount: members.length,
        interfacesUp: online,
        vlanIds: Array.from(vlans),
        ports: []
      };
    });

    const nodeToSite = new Map<string, string>();
    nodes.forEach((n) => nodeToSite.set(n.id, n.site || 'default'));

    const aggMap = new Map<
      string,
      { s1: string; s2: string; count: number; speedSum: number; vlans: Set<number>; mismatch: boolean; down: boolean }
    >();
    edges.forEach((e) => {
      const s1 = nodeToSite.get(e.source);
      const s2 = nodeToSite.get(e.target);
      if (!s1 || !s2 || s1 === s2) return;
      const [a, b] = s1 < s2 ? [s1, s2] : [s2, s1];
      const key = `${a}||${b}`;
      const rec = aggMap.get(key) ?? {
        s1: a,
        s2: b,
        count: 0,
        speedSum: 0,
        vlans: new Set<number>(),
        mismatch: false,
        down: false
      };
      rec.count += 1;
      rec.speedSum += e.speedMbps ?? 0;
      e.vlans.forEach((v) => rec.vlans.add(v));
      if (e.vlanMismatch) rec.mismatch = true;
      if (isDownEdge(e)) rec.down = true;
      aggMap.set(key, rec);
    });

    const clusterEdges: TopologyEdge[] = Array.from(aggMap.entries()).map(([key, rec]) => ({
      id: `cluster-edge:${key}`,
      source: `cluster:${rec.s1}`,
      target: `cluster:${rec.s2}`,
      sourceInterface: `${rec.count} links`,
      targetInterface: `${rec.count} links`,
      protocol: 'inter-site',
      cableType: 'fiber',
      sourceVlans: Array.from(rec.vlans),
      targetVlans: Array.from(rec.vlans),
      vlans: Array.from(rec.vlans),
      vlanMismatch: rec.mismatch,
      speedMbps: rec.speedSum > 0 ? rec.speedSum : null,
      operStatus: rec.down ? 'degraded' : 'up',
      isAggregated: true,
      aggregatedLinkCount: rec.count
    }));

    return { nodes: clusterNodes, edges: clusterEdges, isClustered: true };
  }

  if (onlyMismatches) {
    edges = edges.filter((e) => e.vlanMismatch);
  }
  if (onlyDownLinks) {
    edges = edges.filter((e) => isDownEdge(e));
  }
  if (onlyVirtualLinks) {
    edges = edges.filter((e) => isVirtualEdge(e));
  }
  if (onlyMismatches || onlyDownLinks || onlyVirtualLinks) {
    const keep = new Set<string>();
    edges.forEach((e) => {
      keep.add(e.source);
      keep.add(e.target);
    });
    nodes = nodes.filter((n) => keep.has(n.id));
  }

  if (hopRadius > 0 && selectedNodeId && nodes.some((n) => n.id === selectedNodeId)) {
    const adj = new Map<string, string[]>();
    edges.forEach((e) => {
      const a = adj.get(e.source) ?? [];
      a.push(e.target);
      adj.set(e.source, a);
      const b = adj.get(e.target) ?? [];
      b.push(e.source);
      adj.set(e.target, b);
    });

    const visited = new Set<string>([selectedNodeId]);
    let frontier = [selectedNodeId];
    for (let step = 0; step < hopRadius; step++) {
      const next: string[] = [];
      for (const id of frontier) {
        for (const nb of adj.get(id) ?? []) {
          if (!visited.has(nb)) {
            visited.add(nb);
            next.push(nb);
          }
        }
      }
      frontier = next;
      if (frontier.length === 0) break;
    }
    nodes = nodes.filter((n) => visited.has(n.id));
    edges = edges.filter((e) => visited.has(e.source) && visited.has(e.target));
  }

  if (isolateTrace && activePath && activePathNodeIds.size > 0) {
    nodes = nodes.filter((n) => activePathNodeIds.has(n.id));
    edges = edges.filter((e) => activePathEdgeIds.has(e.id));
  }

  return { nodes, edges, isClustered: backendClustered };
}

export function buildCytoscapeElements(
  effectiveGraph: EffectiveTopologyGraph,
  savedPositions: Record<string, Point>,
  trafficOverlay: boolean
): ElementDefinition[] {
  const autoPos = computeTieredSitePositions(effectiveGraph.nodes);
  const elements: ElementDefinition[] = [];
  const sitesSeen = new Set<string>();

  if (!effectiveGraph.isClustered) {
    const counts = new Map<string, number>();
    effectiveGraph.nodes.forEach((n) => {
      const s = n.site || 'default';
      counts.set(s, (counts.get(s) ?? 0) + 1);
    });
    counts.forEach((count, site) => {
      sitesSeen.add(site);
      elements.push({
        group: 'nodes',
        data: {
          id: `site:${site}`,
          displayLabel: `${site} (${count})`,
          isSiteGroup: true,
          siteName: site
        }
      });
    });
  }

  for (const node of effectiveGraph.nodes) {
    const isCluster = isClusterNode(node);
    const cat = inferDeviceCategory({
      name: node.label,
      model: node.model,
      vendorProfile: node.vendorProfile,
      interfaceCount: node.interfaceCount,
      isManaged: node.isManaged
    });
    const catMeta = CATEGORY_META[cat];
    const pos = savedPositions[node.id] ?? autoPos.get(node.id) ?? { x: 100, y: 100 };

    const shortTitle = node.label.length > 22 ? `${node.label.slice(0, 21)}…` : node.label;
    const sub = isCluster
      ? `${node.model ?? ''} · ${node.host}`
      : `${node.host || catMeta.label}\n${node.interfacesUp}/${node.interfaceCount} ports · ${node.vlanIds.length}V`;

    elements.push({
      group: 'nodes',
      data: {
        id: node.id,
        parent:
          !effectiveGraph.isClustered && sitesSeen.has(node.site || 'default')
            ? `site:${node.site || 'default'}`
            : undefined,
        displayLabel: `${shortTitle}\n${sub}`,
        borderColor: node.isOnline ? catMeta.color : STATUS_COLORS.offline.hex,
        isOffline: !node.isOnline,
        isSiteCluster: isCluster,
        siteName: node.site || 'default'
      },
      position: { x: pos.x, y: pos.y }
    });
  }

  const validIds = new Set(effectiveGraph.nodes.map((n) => n.id));
  for (const edge of effectiveGraph.edges) {
    if (!validIds.has(edge.source) || !validIds.has(edge.target)) continue;
    const st = edgeColorForStyle(edge, trafficOverlay);
    elements.push({
      group: 'edges',
      data: {
        id: edge.id,
        source: edge.source,
        target: edge.target,
        color: st.color,
        width: st.width,
        lineStyle: st.lineStyle,
        compactLabel: formatEdgeCompactLabel(edge, trafficOverlay),
        portLabel: formatEdgePortLabel(edge, trafficOverlay)
      }
    });
  }

  return elements;
}

export function buildCytoscapeStylesheet(): StylesheetStyle[] {
  return [
    {
      selector: 'node',
      style: {
        shape: 'round-rectangle',
        width: 168,
        height: 58,
        'background-color': SURFACE_COLORS.surface,
        'border-width': 1.8,
        'border-color': 'data(borderColor)',
        color: SURFACE_COLORS.textPrimary,
        'font-size': 10.5,
        'font-family': 'ui-monospace, SFMono-Regular, Menlo, monospace',
        'text-wrap': 'wrap',
        'text-max-width': '152px',
        'text-valign': 'center',
        'text-halign': 'center',
        label: 'data(displayLabel)',
        'overlay-padding': 4
      }
    },
    {
      selector: 'node[?isSiteGroup]',
      style: {
        shape: 'round-rectangle',
        'background-color': '#0c1929',
        'background-opacity': 0.55,
        'border-width': 1.4,
        'border-style': 'dashed',
        'border-color': '#1e3a5f',
        'text-valign': 'top',
        'text-halign': 'left',
        'text-margin-x': 10,
        'text-margin-y': -6,
        color: '#7dd3fc',
        'font-size': 12,
        'font-weight': 'bold',
        padding: '26px',
        label: 'data(displayLabel)'
      }
    },
    {
      selector: 'node[?isSiteCluster]',
      style: {
        shape: 'round-rectangle',
        width: 220,
        height: 82,
        'background-color': '#111c33',
        'border-width': 2.4,
        'border-color': DOMAIN_COLORS.interface.hex,
        color: '#f8fafc',
        'font-size': 12,
        'font-weight': 'bold',
        'text-wrap': 'wrap',
        'text-max-width': '200px',
        label: 'data(displayLabel)'
      }
    },
    {
      selector: 'node[?isOffline]',
      style: {
        'border-color': STATUS_COLORS.offline.hex,
        'background-color': '#1f0d15'
      }
    },
    {
      selector: 'node:selected',
      style: {
        'border-width': 3.2,
        'border-color': DOMAIN_COLORS.interface.hex,
        'background-color': '#172554'
      }
    },
    {
      selector: 'node.traced',
      style: {
        'border-width': 3.4,
        'border-color': DOMAIN_COLORS.subnet.hex,
        'background-color': '#083344',
        'z-index': 30
      }
    },
    {
      selector: 'node.dimmed',
      style: {
        opacity: 0.15
      }
    },
    {
      selector: 'edge',
      style: {
        width: 'data(width)',
        'line-color': 'data(color)',
        'line-style': 'solid',
        'curve-style': 'bezier',
        'control-point-step-size': 36,
        color: '#e2e8f0',
        'font-size': 9,
        'font-family': 'ui-monospace, SFMono-Regular, Menlo, monospace',
        'text-wrap': 'wrap',
        'text-background-color': SURFACE_COLORS.canvas,
        'text-background-opacity': 0.88,
        'text-background-padding': '3px',
        'text-background-shape': 'roundrectangle',
        'text-border-color': SURFACE_COLORS.borderDefault,
        'text-border-width': 0.8,
        'text-border-opacity': 0.8,
        label: 'data(compactLabel)',
        'overlay-padding': 6
      }
    },
    {
      selector: 'edge[lineStyle = "dashed"]',
      style: {
        'line-style': 'dashed'
      }
    },
    {
      selector: 'edge[lineStyle = "dotted"]',
      style: {
        'line-style': 'dotted'
      }
    },
    {
      selector: 'edge.port-detail',
      style: {
        label: 'data(portLabel)',
        'font-size': 8.5
      }
    },
    {
      selector: 'edge:selected',
      style: {
        width: 4.5,
        'line-color': STATUS_COLORS.warning.hex,
        'text-border-color': STATUS_COLORS.warning.hex,
        label: 'data(portLabel)',
        'z-index': 40
      }
    },
    {
      selector: 'edge.traced',
      style: {
        width: 4.8,
        'line-color': DOMAIN_COLORS.subnet.hex,
        'text-border-color': DOMAIN_COLORS.subnet.hex,
        label: 'data(portLabel)',
        'z-index': 35
      }
    },
    {
      selector: 'edge.traced-mismatch',
      style: {
        'line-color': STATUS_COLORS.offline.hex,
        'text-border-color': STATUS_COLORS.offline.hex
      }
    },
    {
      selector: 'edge.dimmed',
      style: {
        opacity: 0.14
      }
    }
  ];
}
