import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { api } from '../api';
import {
  CATEGORY_META,
  DeviceIcon,
  getLocationMeta,
  HierarchyIcon,
  inferDeviceCategory,
  LocationIcon,
  SvgDeviceIcon,
  SvgLocationIcon,
  type DeviceCategory
} from '../components/DeviceIcon';
import { EntityLink, hrefFor, navigateTo } from '../router';
import { sseClient } from '../sse';
import type {
  HierarchyOverview,
  TopologyEdge,
  TopologyGraph,
  TopologyNode,
  UserIdentity
} from '../types';

const LAYOUT_STORAGE_KEY = 'netwerk.topology.positions.v1';

function formatSpeed(mbps?: number | null): string {
  if (!mbps || mbps <= 0) return '';
  if (mbps >= 1000) return `${mbps / 1000}G`;
  return `${mbps}M`;
}

function formatVlanBadge(edge: TopologyEdge): string {
  const parts: string[] = [];
  const spd = formatSpeed(edge.speedMbps);
  if (spd) parts.push(spd);

  if (edge.vlans.length > 0) {
    const shown = edge.vlans.slice(0, 3).join(',');
    const suffix = edge.vlans.length > 3 ? `+${edge.vlans.length - 3}` : '';
    parts.push(`V${shown}${suffix}`);
  } else if (edge.sourcePvid || edge.targetPvid) {
    parts.push(`V${edge.sourcePvid ?? edge.targetPvid}`);
  } else if (edge.protocol === 'proxmox-bridge') {
    parts.push('vmbr');
  } else {
    parts.push(edge.protocol.toUpperCase());
  }

  if (edge.vlanMismatch) parts.push('⚠');
  return parts.join(' · ');
}

function classifyEdgeTagging(edge: TopologyEdge): { kind: 'mismatch' | 'tagged' | 'hybrid' | 'untagged' | 'none'; label: string; color: string } {
  if (edge.vlanMismatch) {
    return { kind: 'mismatch', label: 'VLAN mismatch', color: '#f43f5e' };
  }
  const src = (edge.sourcePortMode ?? '').toLowerCase();
  const dst = (edge.targetPortMode ?? '').toLowerCase();

  if (src === 'hybrid' || dst === 'hybrid') {
    return { kind: 'hybrid', label: 'Hybrid (T+U)', color: '#a78bfa' };
  }
  if (src === 'trunk' || dst === 'trunk') {
    return { kind: 'tagged', label: 'Tagged (Trunk)', color: '#38bdf8' };
  }
  if (src === 'access' || dst === 'access' || edge.sourcePvid != null || edge.targetPvid != null) {
    return { kind: 'untagged', label: 'Untagged (Access)', color: '#34d399' };
  }
  if (edge.vlans.length > 1) {
    return { kind: 'tagged', label: 'Tagged (Trunk)', color: '#38bdf8' };
  }
  if (edge.vlans.length === 1) {
    return { kind: 'untagged', label: 'Untagged', color: '#34d399' };
  }
  return { kind: 'none', label: 'Routed / None', color: '#64748b' };
}

function roleTier(cat: DeviceCategory, isManaged: boolean, isProxmoxHost: boolean): number {
  if (!isManaged) return 3;
  if (cat === 'firewall' || cat === 'router') return 0;
  if (cat === 'switch' || isProxmoxHost) return 1;
  if (cat === 'ap' || cat === 'server') return 2;
  return 3;
}

interface Point {
  x: number;
  y: number;
}

interface LocationBoxLayout {
  name: string;
  locationType: string;
  x: number;
  y: number;
  w: number;
  h: number;
  nodeCount: number;
  vlanCount: number;
}

function loadSavedPositions(): Record<string, Point> {
  try {
    const raw = window.localStorage.getItem(LAYOUT_STORAGE_KEY);
    return raw ? (JSON.parse(raw) as Record<string, Point>) : {};
  } catch {
    return {};
  }
}

function savePositions(map: Record<string, Point>) {
  try {
    window.localStorage.setItem(LAYOUT_STORAGE_KEY, JSON.stringify(map));
  } catch {
    // Ignore storage quota errors
  }
}

type AnchorSide = 'top' | 'bottom' | 'left' | 'right';

function pickAnchorSides(src: Point, dst: Point, cardW: number, cardH: number): { srcSide: AnchorSide; dstSide: AnchorSide; arch: boolean } {
  const dx = dst.x - src.x;
  const dy = dst.y - src.y;

  // Same-row non-adjacent cards: arch cleanly over the top instead of slicing through cards between them
  if (Math.abs(dy) < cardH * 0.65 && Math.abs(dx) > cardW + 56) {
    return { srcSide: 'top', dstSide: 'top', arch: true };
  }

  if (Math.abs(dy) >= Math.abs(dx) * 0.65) {
    return dy >= 0
      ? { srcSide: 'bottom', dstSide: 'top', arch: false }
      : { srcSide: 'top', dstSide: 'bottom', arch: false };
  }

  return dx >= 0
    ? { srcSide: 'right', dstSide: 'left', arch: false }
    : { srcSide: 'left', dstSide: 'right', arch: false };
}

function anchorPoint(center: Point, side: AnchorSide, cardW: number, cardH: number, slotIndex: number, slotCount: number): Point {
  const frac = slotCount <= 1 ? 0 : (slotIndex / (slotCount - 1) - 0.5) * 2; // -1 .. +1
  const maxX = cardW * 0.36;
  const maxY = cardH * 0.34;
  switch (side) {
    case 'top':
      return { x: center.x + frac * maxX, y: center.y - cardH / 2 };
    case 'bottom':
      return { x: center.x + frac * maxX, y: center.y + cardH / 2 };
    case 'left':
      return { x: center.x - cardW / 2, y: center.y + frac * maxY };
    case 'right':
      return { x: center.x + cardW / 2, y: center.y + frac * maxY };
  }
}

/**
 * Compute smooth cubic Bezier curve between sorted perimeter anchor points on both cards,
 * arching over intermediate cards for same-row long links.
 */
function routeEdgeAnchored(
  start: Point,
  end: Point,
  srcSide: AnchorSide,
  dstSide: AnchorSide,
  arch: boolean,
  parallelIndex: number,
  parallelCount: number
): { path: string; labelPos: Point } {
  let c1x = start.x;
  let c1y = start.y;
  let c2x = end.x;
  let c2y = end.y;

  if (arch) {
    const span = Math.abs(end.x - start.x);
    const lift = Math.min(130, Math.max(44, span * 0.16)) + parallelIndex * 16;
    const apexY = Math.min(start.y, end.y) - lift;
    c1x = start.x + (end.x - start.x) * 0.18;
    c1y = apexY;
    c2x = end.x - (end.x - start.x) * 0.18;
    c2y = apexY;
  } else if (srcSide === 'bottom' || srcSide === 'top') {
    const dir = srcSide === 'bottom' ? 1 : -1;
    const bend = Math.max(40, Math.abs(end.y - start.y) * 0.46);
    c1x = start.x;
    c1y = start.y + dir * bend;
    c2x = end.x;
    c2y = end.y - dir * bend;
  } else {
    const dir = srcSide === 'right' ? 1 : -1;
    const bend = Math.max(40, Math.abs(end.x - start.x) * 0.44);
    c1x = start.x + dir * bend;
    c1y = start.y;
    c2x = end.x - dir * bend;
    c2y = end.y;
  }

  const t = parallelCount > 1 ? 0.4 + ((parallelIndex % 3) * 0.1) : 0.5;
  const mt = 1 - t;
  const lx = mt * mt * mt * start.x + 3 * mt * mt * t * c1x + 3 * mt * t * t * c2x + t * t * t * end.x;
  const ly = mt * mt * mt * start.y + 3 * mt * mt * t * c1y + 3 * mt * t * t * c2y + t * t * t * end.y;

  return {
    path: `M ${start.x.toFixed(1)} ${start.y.toFixed(1)} C ${c1x.toFixed(1)} ${c1y.toFixed(1)}, ${c2x.toFixed(1)} ${c2y.toFixed(1)}, ${end.x.toFixed(1)} ${end.y.toFixed(1)}`,
    labelPos: { x: lx, y: ly }
  };
}

export function TopologyPage({
  identity,
  params = {}
}: {
  identity: UserIdentity;
  params?: Record<string, string>;
}) {
  const [graph, setGraph] = useState<TopologyGraph>({ nodes: [], edges: [], availableVlans: [] });
  const [hierarchy, setHierarchy] = useState<HierarchyOverview>({ locations: [], interfaces: [], ips: [] });
  const [viewMode, setViewMode] = useState<'graph' | 'tree'>(params.view === 'tree' ? 'tree' : 'graph');
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(params.node ?? null);
  const [selectedEdgeId, setSelectedEdgeId] = useState<string | null>(null);
  const [hoveredNodeId, setHoveredNodeId] = useState<string | null>(null);
  const [hoveredEdgeId, setHoveredEdgeId] = useState<string | null>(null);
  const [activeVlan, setActiveVlan] = useState<number | null>(params.vlan ? parseInt(params.vlan, 10) || null : null);
  const [activeSite, setActiveSite] = useState<string>(params.site ?? '');
  const [collapsedSites, setCollapsedSites] = useState<Record<string, boolean>>({});
  const [customPositions, setCustomPositions] = useState<Record<string, Point>>(loadSavedPositions);

  // Interactive pan/zoom viewport state
  const [pan, setPan] = useState<Point>({ x: 0, y: 0 });
  const [zoom, setZoom] = useState<number>(1);
  const [viewportWidth, setViewportWidth] = useState<number>(1400);
  const viewportRef = useRef<HTMLDivElement | null>(null);
  const dragStateRef = useRef<
    | { kind: 'pan'; startX: number; startY: number; origPan: Point }
    | { kind: 'node'; nodeId: string; startX: number; startY: number; origPos: Point; moved: boolean }
    | null
  >(null);

  useEffect(() => {
    const el = viewportRef.current;
    if (!el || typeof ResizeObserver === 'undefined') return;
    const update = () => {
      if (el.clientWidth > 0) setViewportWidth(el.clientWidth);
    };
    update();
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
  }, [viewMode]);

  const [showAddLink, setShowAddLink] = useState(false);
  const [linkForm, setLinkForm] = useState({
    sourceDeviceId: '',
    sourceInterface: 'sfp-sfpplus1',
    targetDeviceId: '',
    targetInterface: 'ether1',
    label: ''
  });

  useEffect(() => {
    if (params.node) setSelectedNodeId(params.node);
    if (params.site !== undefined) setActiveSite(params.site);
    if (params.vlan) {
      const v = parseInt(params.vlan, 10);
      setActiveVlan(Number.isFinite(v) ? v : null);
    }
    if (params.view === 'tree' || params.view === 'graph') {
      setViewMode(params.view);
    }
  }, [params.node, params.site, params.vlan, params.view]);

  const load = () => {
    Promise.all([
      api.get<TopologyGraph>('/topology'),
      api.get<HierarchyOverview>('/hierarchy')
    ])
      .then(([g, h]) => {
        setGraph({
          nodes: g.nodes ?? [],
          edges: g.edges ?? [],
          availableVlans: g.availableVlans ?? []
        });
        setHierarchy({
          locations: h.locations ?? [],
          interfaces: h.interfaces ?? [],
          ips: h.ips ?? []
        });
      })
      .catch(() => { });
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const canManage = !!identity.permissions.canManageInventory;

  const locationTypeByName = useMemo(() => {
    const map = new Map<string, string>();
    hierarchy.locations.forEach((l) => map.set(l.name.toLowerCase(), l.locationType));
    return map;
  }, [hierarchy.locations]);

  const bridgesByDevice = useMemo(() => {
    const map = new Map<string, string[]>();
    hierarchy.interfaces.forEach((i) => {
      if (i.isBridge) {
        const list = map.get(i.deviceId) ?? [];
        list.push(i.name);
        map.set(i.deviceId, list);
      }
    });
    return map;
  }, [hierarchy.interfaces]);

  const filteredNodes = useMemo(() => {
    return graph.nodes.filter((n) => {
      const site = n.site || 'default';
      if (activeSite && site.toLowerCase() !== activeSite.toLowerCase()) {
        return false;
      }
      if (activeVlan != null && !n.vlanIds.includes(activeVlan)) {
        const hasEdge = graph.edges.some(
          (e) => (e.source === n.id || e.target === n.id) && e.vlans.includes(activeVlan)
        );
        if (!hasEdge) return false;
      }
      return true;
    });
  }, [graph.nodes, graph.edges, activeSite, activeVlan]);

  const visibleNodeIds = useMemo(() => new Set(filteredNodes.map((n) => n.id)), [filteredNodes]);

  const visibleEdges = useMemo(() => {
    return graph.edges.filter((e) => {
      if (!visibleNodeIds.has(e.source) || !visibleNodeIds.has(e.target)) return false;
      if (activeVlan != null && !e.vlans.includes(activeVlan)) return false;
      return true;
    });
  }, [graph.edges, visibleNodeIds, activeVlan]);

  const nodeMap = useMemo(() => {
    const m = new Map<string, TopologyNode>();
    graph.nodes.forEach((n) => m.set(n.id, n));
    return m;
  }, [graph.nodes]);

  // 2D Wrapped Location Grid Layout with connectivity-ordered locations & Sugiyama barycenter tier ordering
  const layout = useMemo(() => {
    const cardW = 210;
    const cardH = 84;
    const hGap = 40;
    const vGap = 84;
    const boxPadX = 28;
    const boxHeaderH = 42;
    const boxPadBottom = 26;
    const boxGapX = 48;
    const boxGapY = 48;
    const outerPad = 28;
    const maxPerRow = viewportWidth >= 1450 ? 5 : 4;
    const maxRowWidth = Math.max(1120, viewportWidth - outerPad * 2);

    // Build undirected adjacency map from visible edges for crossing minimization
    const adj = new Map<string, Set<string>>();
    filteredNodes.forEach((n) => adj.set(n.id, new Set<string>()));
    visibleEdges.forEach((e) => {
      adj.get(e.source)?.add(e.target);
      adj.get(e.target)?.add(e.source);
    });

    const groups = new Map<string, TopologyNode[]>();
    const nodeSite = new Map<string, string>();
    filteredNodes.forEach((n) => {
      const site = n.site || 'default';
      nodeSite.set(n.id, site);
      const list = groups.get(site) ?? [];
      list.push(n);
      groups.set(site, list);
    });

    // Order location boxes greedily by inter-location link weight so connected sites sit adjacent
    const siteWeights = new Map<string, Map<string, number>>();
    const siteTotalCross = new Map<string, number>();
    groups.forEach((_, s) => {
      siteWeights.set(s, new Map());
      siteTotalCross.set(s, 0);
    });
    visibleEdges.forEach((e) => {
      const s1 = nodeSite.get(e.source);
      const s2 = nodeSite.get(e.target);
      if (!s1 || !s2 || s1 === s2) return;
      siteWeights.get(s1)!.set(s2, (siteWeights.get(s1)!.get(s2) ?? 0) + 1);
      siteWeights.get(s2)!.set(s1, (siteWeights.get(s2)!.get(s1) ?? 0) + 1);
      siteTotalCross.set(s1, (siteTotalCross.get(s1) ?? 0) + 1);
      siteTotalCross.set(s2, (siteTotalCross.get(s2) ?? 0) + 1);
    });

    const remainingSites = new Set(groups.keys());
    const sortedSites: string[] = [];
    while (remainingSites.size > 0) {
      let pick: string;
      if (sortedSites.length === 0) {
        pick = Array.from(remainingSites).sort((a, b) => {
          const diff = (siteTotalCross.get(b) ?? 0) - (siteTotalCross.get(a) ?? 0);
          return diff !== 0 ? diff : a.localeCompare(b);
        })[0];
      } else {
        const last = sortedSites[sortedSites.length - 1];
        const wMap = siteWeights.get(last)!;
        pick = Array.from(remainingSites).sort((a, b) => {
          const wDiff = (wMap.get(b) ?? 0) - (wMap.get(a) ?? 0);
          if (wDiff !== 0) return wDiff;
          const cDiff = (siteTotalCross.get(b) ?? 0) - (siteTotalCross.get(a) ?? 0);
          return cDiff !== 0 ? cDiff : a.localeCompare(b);
        })[0];
      }
      remainingSites.delete(pick);
      sortedSites.push(pick);
    }

    const orderTiersWithBarycenter = (members: TopologyNode[]): [number, TopologyNode[]][] => {
      const tiers = new Map<number, TopologyNode[]>();
      members.forEach((n) => {
        const cat = inferDeviceCategory({
          name: n.label,
          model: n.model,
          vendorProfile: n.vendorProfile,
          interfaceCount: n.interfaceCount,
          isManaged: n.isManaged
        });
        const isPve = n.vendorProfile.toLowerCase() === 'proxmox';
        const t = roleTier(cat, n.isManaged, isPve);
        const list = tiers.get(t) ?? [];
        list.push(n);
        tiers.set(t, list);
      });

      const orderedTiers = Array.from(tiers.entries())
        .sort((a, b) => a[0] - b[0])
        .map(([tier, list]): [number, TopologyNode[]] => [
          tier,
          [...list].sort((a, b) => {
            const degDiff = (adj.get(b.id)?.size ?? 0) - (adj.get(a.id)?.size ?? 0);
            return degDiff !== 0 ? degDiff : a.label.localeCompare(b.label);
          })
        ]);

      // Track relative horizontal index (0..1) per node and run 2 Sugiyama top-down + bottom-up barycenter sweeps
      const relPos = new Map<string, number>();
      const refreshRelPos = () => {
        orderedTiers.forEach(([, list]) => {
          const len = list.length;
          list.forEach((n, idx) => {
            relPos.set(n.id, len <= 1 ? 0.5 : idx / (len - 1));
          });
        });
      };
      refreshRelPos();

      const sortTierByNeighborLayer = (tierIdx: number, refTierIdx: number) => {
        const refIds = new Set(orderedTiers[refTierIdx][1].map((n) => n.id));
        const list = orderedTiers[tierIdx][1];
        const scored = list.map((n, origIdx) => {
          const neighbors = Array.from(adj.get(n.id) ?? []).filter((id) => refIds.has(id));
          if (neighbors.length === 0) {
            return { node: n, score: relPos.get(n.id) ?? 0.5, hasRef: false, origIdx };
          }
          const avg = neighbors.reduce((sum, id) => sum + (relPos.get(id) ?? 0.5), 0) / neighbors.length;
          return { node: n, score: avg, hasRef: true, origIdx };
        });
        scored.sort((a, b) => {
          if (Math.abs(a.score - b.score) > 0.001) return a.score - b.score;
          if (a.hasRef !== b.hasRef) return a.hasRef ? -1 : 1;
          return a.origIdx - b.origIdx;
        });
        orderedTiers[tierIdx][1] = scored.map((s) => s.node);
        refreshRelPos();
      };

      for (let sweep = 0; sweep < 2; sweep++) {
        for (let i = 1; i < orderedTiers.length; i++) {
          sortTierByNeighborLayer(i, i - 1);
        }
        for (let i = orderedTiers.length - 2; i >= 0; i--) {
          sortTierByNeighborLayer(i, i + 1);
        }
      }

      return orderedTiers;
    };

    const autoPositions = new Map<string, Point>();
    const rawBoxMeta: {
      name: string;
      locationType: string;
      members: TopologyNode[];
      orderedTiers: [number, TopologyNode[]][];
      collapsed: boolean;
      w: number;
      h: number;
    }[] = [];

    // First pass: measure each location container
    for (const site of sortedSites) {
      const members = groups.get(site)!;
      const collapsed = !!collapsedSites[site];
      if (collapsed) {
        rawBoxMeta.push({
          name: site,
          locationType: locationTypeByName.get(site.toLowerCase()) ?? 'site',
          members,
          orderedTiers: [],
          collapsed: true,
          w: 270,
          h: 58
        });
        continue;
      }

      const orderedTiers = orderTiersWithBarycenter(members);
      const maxCols = Math.max(1, ...orderedTiers.map(([, list]) => Math.min(maxPerRow, list.length)));
      const boxW = Math.max(276, maxCols * cardW + (maxCols - 1) * hGap + boxPadX * 2);

      let totalRows = 0;
      orderedTiers.forEach(([, list]) => {
        totalRows += Math.ceil(list.length / maxPerRow);
      });
      const boxH = Math.max(156, boxHeaderH + 20 + totalRows * cardH + Math.max(0, totalRows - 1) * vGap + boxPadBottom);

      rawBoxMeta.push({
        name: site,
        locationType: locationTypeByName.get(site.toLowerCase()) ?? 'site',
        members,
        orderedTiers,
        collapsed: false,
        w: boxW,
        h: boxH
      });
    }

    // Second pass: wrap location boxes into compact 2D rows
    let cursorX = outerPad;
    let cursorY = outerPad;
    let rowMaxH = 0;
    const boxes: LocationBoxLayout[] = [];

    for (const meta of rawBoxMeta) {
      if (cursorX > outerPad && cursorX + meta.w > maxRowWidth) {
        cursorX = outerPad;
        cursorY += rowMaxH + boxGapY;
        rowMaxH = 0;
      }

      const boxX = cursorX;
      const boxY = cursorY;

      if (!meta.collapsed) {
        let innerY = boxY + boxHeaderH + 20;
        for (const [, sortedList] of meta.orderedTiers) {
          const rows = Math.ceil(sortedList.length / maxPerRow);
          for (let r = 0; r < rows; r++) {
            const rowItems = sortedList.slice(r * maxPerRow, r * maxPerRow + maxPerRow);
            const rowSpan = rowItems.length * cardW + (rowItems.length - 1) * hGap;
            const rowStartX = boxX + (meta.w - rowSpan) / 2 + cardW / 2;
            rowItems.forEach((node, idx) => {
              autoPositions.set(node.id, {
                x: rowStartX + idx * (cardW + hGap),
                y: innerY + cardH / 2
              });
            });
            innerY += cardH + vGap;
          }
        }
      }

      const vlanSet = new Set<number>();
      meta.members.forEach((m) => m.vlanIds.forEach((v) => vlanSet.add(v)));

      boxes.push({
        name: meta.name,
        locationType: meta.locationType,
        x: boxX,
        y: boxY,
        w: meta.w,
        h: meta.h,
        nodeCount: meta.members.length,
        vlanCount: vlanSet.size
      });

      rowMaxH = Math.max(rowMaxH, meta.h);
      cursorX += meta.w + boxGapX;
    }

    // Merge user-dragged custom positions & auto-expand bounding Location boxes if dragged
    const positions = new Map<string, Point>();
    filteredNodes.forEach((n) => {
      const site = n.site || 'default';
      if (collapsedSites[site]) return;
      const custom = customPositions[n.id];
      const auto = autoPositions.get(n.id);
      if (custom) {
        positions.set(n.id, custom);
      } else if (auto) {
        positions.set(n.id, auto);
      }
    });

    // Recompute bounding boxes around custom-dragged nodes so containers stay wrapped cleanly
    const adjustedBoxes = boxes.map((box) => {
      if (collapsedSites[box.name]) return box;
      const members = (groups.get(box.name) ?? []).filter((m) => positions.has(m.id));
      if (members.length === 0) return box;
      let minX = box.x;
      let minY = box.y;
      let maxX = box.x + box.w;
      let maxY = box.y + box.h;
      for (const m of members) {
        const p = positions.get(m.id)!;
        minX = Math.min(minX, p.x - cardW / 2 - boxPadX);
        minY = Math.min(minY, p.y - cardH / 2 - boxHeaderH - 14);
        maxX = Math.max(maxX, p.x + cardW / 2 + boxPadX);
        maxY = Math.max(maxY, p.y + cardH / 2 + boxPadBottom);
      }
      return { ...box, x: minX, y: minY, w: maxX - minX, h: maxY - minY };
    });

    let maxX = 860;
    let maxY = 480;
    adjustedBoxes.forEach((b) => {
      maxX = Math.max(maxX, b.x + b.w + outerPad);
      maxY = Math.max(maxY, b.y + b.h + outerPad);
    });

    return { width: maxX, height: maxY, boxes: adjustedBoxes, positions, cardW, cardH };
  }, [filteredNodes, visibleEdges, locationTypeByName, collapsedSites, customPositions, viewportWidth]);

  const canvasHeight = Math.max(640, Math.ceil(layout.height + 48));

  // Fit-to-view helper
  const fitToView = () => {
    const el = viewportRef.current;
    if (!el) {
      setZoom(1);
      setPan({ x: 0, y: 0 });
      return;
    }
    const vw = Math.max(320, el.clientWidth - 16);
    const vh = Math.max(360, Math.max(el.clientHeight, canvasHeight) - 16);
    const scale = Math.min(1.1, Math.max(0.25, Math.min(vw / layout.width, vh / layout.height)));
    const offsetX = Math.max(0, (vw - layout.width * scale) / 2);
    const offsetY = Math.max(0, (vh - layout.height * scale) / 2);
    setZoom(Number(scale.toFixed(2)));
    setPan({ x: Math.round(offsetX), y: Math.round(offsetY) });
  };

  // Auto-fit once initial nodes load
  const didInitialFit = useRef(false);
  useEffect(() => {
    if (!didInitialFit.current && filteredNodes.length > 0 && viewMode === 'graph') {
      didInitialFit.current = true;
      setTimeout(fitToView, 30);
    }
  }, [filteredNodes.length, viewMode]);

  const resetLayout = () => {
    setCustomPositions({});
    savePositions({});
    setCollapsedSites({});
    setTimeout(fitToView, 20);
  };

  // Pointer handlers for interactive Pan & Node Dragging
  const onCanvasMouseDown = (e: MouseEvent) => {
    if (e.button !== 0) return;
    dragStateRef.current = {
      kind: 'pan',
      startX: e.clientX,
      startY: e.clientY,
      origPan: { ...pan }
    };
  };

  const onNodeMouseDown = (e: MouseEvent, nodeId: string) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    const pos = layout.positions.get(nodeId);
    if (!pos) return;
    dragStateRef.current = {
      kind: 'node',
      nodeId,
      startX: e.clientX,
      startY: e.clientY,
      origPos: { ...pos },
      moved: false
    };
  };

  const onCanvasMouseMove = (e: MouseEvent) => {
    const drag = dragStateRef.current;
    if (!drag) return;
    const dx = e.clientX - drag.startX;
    const dy = e.clientY - drag.startY;
    if (drag.kind === 'pan') {
      setPan({ x: drag.origPan.x + dx, y: drag.origPan.y + dy });
    } else if (drag.kind === 'node') {
      if (Math.abs(dx) > 3 || Math.abs(dy) > 3) {
        drag.moved = true;
      }
      const nextPos = {
        x: Math.round(drag.origPos.x + dx / zoom),
        y: Math.round(drag.origPos.y + dy / zoom)
      };
      setCustomPositions((prev) => ({ ...prev, [drag.nodeId]: nextPos }));
    }
  };

  const onCanvasMouseUp = () => {
    const drag = dragStateRef.current;
    if (drag?.kind === 'node' && drag.moved) {
      setCustomPositions((prev) => {
        savePositions(prev);
        return prev;
      });
    }
    dragStateRef.current = null;
  };

  const onCanvasWheel = (e: WheelEvent) => {
    e.preventDefault();
    const delta = e.deltaY < 0 ? 0.1 : -0.1;
    setZoom((z) => Number(Math.min(2.0, Math.max(0.25, z + delta)).toFixed(2)));
  };

  const selectedNode = selectedNodeId ? nodeMap.get(selectedNodeId) ?? null : null;
  const selectedEdge = selectedEdgeId ? graph.edges.find((e) => e.id === selectedEdgeId) ?? null : null;
  const hoveredEdge = hoveredEdgeId ? graph.edges.find((e) => e.id === hoveredEdgeId) ?? null : null;
  const activeEdge = hoveredEdge ?? selectedEdge;

  // Connected neighbor highlight set when hovering or selecting a node or edge
  const focusNodeId = hoveredNodeId ?? selectedNodeId;
  const connectedToFocus = useMemo(() => {
    if (hoveredEdge) {
      return {
        nodes: new Set<string>([hoveredEdge.source, hoveredEdge.target]),
        edges: new Set<string>([hoveredEdge.id])
      };
    }
    if (!focusNodeId) return null;
    const nodes = new Set<string>([focusNodeId]);
    const edges = new Set<string>();
    visibleEdges.forEach((e) => {
      if (e.source === focusNodeId || e.target === focusNodeId) {
        nodes.add(e.source);
        nodes.add(e.target);
        edges.add(e.id);
      }
    });
    return { nodes, edges };
  }, [focusNodeId, hoveredEdge, visibleEdges]);

  // Dual-endpoint sorted port-anchor fan-out + edge badge de-overlapping
  const edgeRouting = useMemo(() => {
    interface SideAttachment {
      edgeId: string;
      isSource: boolean;
      otherPos: Point;
    }

    const sideBuckets = new Map<string, SideAttachment[]>();
    const edgeSides = new Map<string, { srcSide: AnchorSide; dstSide: AnchorSide; arch: boolean }>();
    const pairBuckets = new Map<string, string[]>();

    visibleEdges.forEach((edge) => {
      const p1 = layout.positions.get(edge.source);
      const p2 = layout.positions.get(edge.target);
      if (!p1 || !p2) return;

      const sides = pickAnchorSides(p1, p2, layout.cardW, layout.cardH);
      edgeSides.set(edge.id, sides);

      const srcKey = `${edge.source}:${sides.srcSide}`;
      const dstKey = `${edge.target}:${sides.dstSide}`;
      const srcList = sideBuckets.get(srcKey) ?? [];
      srcList.push({ edgeId: edge.id, isSource: true, otherPos: p2 });
      sideBuckets.set(srcKey, srcList);

      const dstList = sideBuckets.get(dstKey) ?? [];
      dstList.push({ edgeId: edge.id, isSource: false, otherPos: p1 });
      sideBuckets.set(dstKey, dstList);

      const pairKey = edge.source < edge.target ? `${edge.source}|${edge.target}` : `${edge.target}|${edge.source}`;
      const pairList = pairBuckets.get(pairKey) ?? [];
      pairList.push(edge.id);
      pairBuckets.set(pairKey, pairList);
    });

    // Sort attachments along each card side by opposite endpoint coordinate so lines never cross at the card border
    const slotMap = new Map<string, { idx: number; count: number }>();
    sideBuckets.forEach((list, key) => {
      const side = key.split(':').pop() as AnchorSide;
      const horizontalSide = side === 'top' || side === 'bottom';
      list.sort((a, b) => (horizontalSide ? a.otherPos.x - b.otherPos.x : a.otherPos.y - b.otherPos.y));
      list.forEach((att, idx) => {
        slotMap.set(`${att.edgeId}:${att.isSource ? 's' : 'd'}`, { idx, count: list.length });
      });
    });

    const result = new Map<string, { path: string; labelPos: Point }>();
    const placedLabels: { edgeId: string; x: number; y: number }[] = [];

    visibleEdges.forEach((edge) => {
      const p1 = layout.positions.get(edge.source);
      const p2 = layout.positions.get(edge.target);
      const sides = edgeSides.get(edge.id);
      if (!p1 || !p2 || !sides) return;

      const sSlot = slotMap.get(`${edge.id}:s`) ?? { idx: 0, count: 1 };
      const dSlot = slotMap.get(`${edge.id}:d`) ?? { idx: 0, count: 1 };
      const start = anchorPoint(p1, sides.srcSide, layout.cardW, layout.cardH, sSlot.idx, sSlot.count);
      const end = anchorPoint(p2, sides.dstSide, layout.cardW, layout.cardH, dSlot.idx, dSlot.count);

      const pairKey = edge.source < edge.target ? `${edge.source}|${edge.target}` : `${edge.target}|${edge.source}`;
      const pairList = pairBuckets.get(pairKey) ?? [edge.id];
      const pairIdx = pairList.indexOf(edge.id);

      const routed = routeEdgeAnchored(start, end, sides.srcSide, sides.dstSide, sides.arch, Math.max(0, pairIdx), pairList.length);

      // Nudge badge vertically if it collides with an already-placed badge
      let lx = routed.labelPos.x;
      let ly = routed.labelPos.y;
      for (let attempt = 0; attempt < 6; attempt++) {
        const hit = placedLabels.some((o) => Math.abs(o.x - lx) < 62 && Math.abs(o.y - ly) < 20);
        if (!hit) break;
        ly += attempt % 2 === 0 ? 22 : -22 * Math.ceil((attempt + 1) / 2);
      }
      placedLabels.push({ edgeId: edge.id, x: lx, y: ly });
      result.set(edge.id, { path: routed.path, labelPos: { x: lx, y: ly } });
    });

    return result;
  }, [visibleEdges, layout]);

  const updateUrlFilters = (next: { site?: string; vlan?: number | null; view?: 'graph' | 'tree'; node?: string | null }) => {
    const siteVal = next.site !== undefined ? next.site : activeSite;
    const vlanVal = next.vlan !== undefined ? next.vlan : activeVlan;
    const viewVal = next.view !== undefined ? next.view : viewMode;
    const nodeVal = next.node !== undefined ? next.node : selectedNodeId;
    navigateTo(
      hrefFor.topology({
        site: siteVal || undefined,
        vlan: vlanVal != null ? String(vlanVal) : undefined,
        view: viewVal !== 'graph' ? viewVal : undefined,
        node: nodeVal || undefined
      }),
      true
    );
  };

  const addLink = async (e: Event) => {
    e.preventDefault();
    if (!linkForm.sourceDeviceId || !linkForm.targetDeviceId) return;
    await api.post('/topology/links', linkForm);
    setShowAddLink(false);
    load();
  };

  const deleteManualLink = async (edgeId: string) => {
    const rawId = edgeId.replace(/^manual:/, '');
    await api.del(`/topology/links/${rawId}`);
    if (selectedEdgeId === edgeId) setSelectedEdgeId(null);
    load();
  };

  const srcPortsForForm = linkForm.sourceDeviceId ? nodeMap.get(linkForm.sourceDeviceId)?.ports ?? [] : [];
  const dstPortsForForm = linkForm.targetDeviceId ? nodeMap.get(linkForm.targetDeviceId)?.ports ?? [] : [];

  return (
    <div class="space-y-4">
      {/* Row 1: Compact Toolbar/Filters + Details Box (in graph view) */}
      <div class={viewMode === 'graph' ? 'grid grid-cols-1 lg:grid-cols-12 gap-4 items-stretch' : ''}>
        {/* Toolbar & Filters */}
        <div class={`${viewMode === 'graph' ? 'lg:col-span-7' : ''} card p-3.5 space-y-2.5 flex flex-col justify-between`}>
          <div class="flex flex-wrap items-center justify-between gap-2">
            <h2 class="font-semibold text-sm text-slate-100 flex items-center gap-2">
              <span>Network Topology</span>
              <span class="text-[11px] font-normal text-slate-400">
                ({layout.boxes.length} loc · {filteredNodes.length} nodes · {visibleEdges.length} links)
              </span>
            </h2>

            <div class="flex flex-wrap items-center gap-1.5">
              <div class="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-xs">
                <button
                  onClick={() => {
                    setViewMode('graph');
                    updateUrlFilters({ view: 'graph' });
                  }}
                  class={`px-2.5 py-0.5 rounded-md font-medium ${viewMode === 'graph' ? 'bg-sky-500/20 text-sky-300' : 'text-slate-400 hover:text-slate-200'}`}
                >
                  Map
                </button>
                <button
                  onClick={() => {
                    setViewMode('tree');
                    updateUrlFilters({ view: 'tree' });
                  }}
                  class={`px-2.5 py-0.5 rounded-md font-medium ${viewMode === 'tree' ? 'bg-sky-500/20 text-sky-300' : 'text-slate-400 hover:text-slate-200'}`}
                >
                  Tree
                </button>
              </div>

              {viewMode === 'graph' && (
                <>
                  <div class="inline-flex items-center gap-0.5 rounded-lg border border-slate-700 bg-slate-950 px-1.5 py-0.5 text-xs">
                    <button onClick={() => setZoom((z) => Number(Math.max(0.25, z - 0.15).toFixed(2)))} class="px-1 text-slate-300 hover:text-sky-300">−</button>
                    <span class="font-mono text-slate-400 w-9 text-center text-[11px]">{Math.round(zoom * 100)}%</span>
                    <button onClick={() => setZoom((z) => Number(Math.min(2.0, z + 0.15).toFixed(2)))} class="px-1 text-slate-300 hover:text-sky-300">+</button>
                  </div>
                  <button onClick={fitToView} class="btn-secondary text-xs px-2.5 py-1" title="Fit diagram to screen">Fit</button>
                  {Object.keys(customPositions).length > 0 && (
                    <button onClick={resetLayout} class="btn-secondary text-xs px-2.5 py-1" title="Reset dragged positions">Reset</button>
                  )}
                </>
              )}

              {canManage && (
                <button onClick={() => setShowAddLink(!showAddLink)} class="btn-secondary text-xs px-2.5 py-1">
                  + Link
                </button>
              )}
              <button onClick={load} class="btn-secondary text-xs px-2.5 py-1">Refresh</button>
            </div>
          </div>

          {/* Compact Location & VLAN filters */}
          <div class="flex flex-wrap items-center gap-1.5 text-xs">
            <select
              value={activeSite}
              onChange={(e) => {
                const v = (e.target as HTMLSelectElement).value;
                setActiveSite(v);
                updateUrlFilters({ site: v });
                setTimeout(fitToView, 30);
              }}
              class="input-field !w-auto max-w-[180px] text-xs py-1 px-2"
            >
              <option value="">All Locations ({hierarchy.locations.length})</option>
              {hierarchy.locations.map((l) => (
                <option key={l.name} value={l.name}>
                  {l.name} ({l.locationType})
                </option>
              ))}
            </select>

            <button
              onClick={() => {
                setActiveVlan(null);
                updateUrlFilters({ vlan: null });
              }}
              class={`px-2 py-1 rounded-lg border text-[11px] ${activeVlan == null ? 'bg-sky-500/20 text-sky-300 border-sky-500/40' : 'bg-slate-950 text-slate-400 border-slate-800 hover:text-slate-200'}`}
            >
              All VLANs
            </button>
            {graph.availableVlans.map((v) => (
              <button
                key={v.vlanId}
                onClick={() => {
                  const next = activeVlan === v.vlanId ? null : v.vlanId;
                  setActiveVlan(next);
                  updateUrlFilters({ vlan: next });
                }}
                class={`px-2 py-1 rounded-lg border font-mono text-[11px] ${activeVlan === v.vlanId ? 'bg-sky-500/20 text-sky-300 border-sky-500/40' : 'bg-slate-950 text-slate-400 border-slate-800 hover:text-slate-200'}`}
              >
                V{v.vlanId}{v.vlanName && v.vlanName !== `VLAN ${v.vlanId}` ? ` · ${v.vlanName}` : ''}
              </button>
            ))}
          </div>

          {/* Manual Link Form */}
          {showAddLink && canManage && (
            <form onSubmit={addLink} class="pt-2.5 border-t border-slate-800 grid grid-cols-1 sm:grid-cols-6 gap-2 text-xs">
              <select
                class="input-field py-1 text-xs"
                value={linkForm.sourceDeviceId}
                onChange={(e) => setLinkForm({ ...linkForm, sourceDeviceId: (e.target as HTMLSelectElement).value })}
                required
              >
                <option value="">Source Device...</option>
                {graph.nodes.filter((n) => n.isManaged).map((n) => (
                  <option key={n.id} value={n.id}>{n.label}</option>
                ))}
              </select>
              <input
                class="input-field py-1 text-xs font-mono"
                list="src-ports"
                placeholder="Source Port"
                value={linkForm.sourceInterface}
                onInput={(e) => setLinkForm({ ...linkForm, sourceInterface: (e.target as HTMLInputElement).value })}
              />
              <datalist id="src-ports">
                {srcPortsForForm.map((p) => <option key={p.name} value={p.name} />)}
              </datalist>
              <select
                class="input-field py-1 text-xs"
                value={linkForm.targetDeviceId}
                onChange={(e) => setLinkForm({ ...linkForm, targetDeviceId: (e.target as HTMLSelectElement).value })}
                required
              >
                <option value="">Target Device...</option>
                {graph.nodes.filter((n) => n.isManaged).map((n) => (
                  <option key={n.id} value={n.id}>{n.label}</option>
                ))}
              </select>
              <input
                class="input-field py-1 text-xs font-mono"
                list="dst-ports"
                placeholder="Target Port"
                value={linkForm.targetInterface}
                onInput={(e) => setLinkForm({ ...linkForm, targetInterface: (e.target as HTMLInputElement).value })}
              />
              <datalist id="dst-ports">
                {dstPortsForForm.map((p) => <option key={p.name} value={p.name} />)}
              </datalist>
              <input
                class="input-field py-1 text-xs"
                placeholder="Label (optional)"
                value={linkForm.label}
                onInput={(e) => setLinkForm({ ...linkForm, label: (e.target as HTMLInputElement).value })}
              />
              <button type="submit" class="btn-primary py-1 text-xs justify-center">Add Link</button>
            </form>
          )}
        </div>

        {/* Details Box (First Row Right) */}
        {viewMode === 'graph' && (
          <div class="lg:col-span-5 card p-3.5 text-xs flex flex-col justify-between gap-2.5">
            {selectedNode ? (
              <>
                <div class="flex items-start justify-between gap-2">
                  <div class="flex items-center gap-2 min-w-0">
                    <DeviceIcon
                      hint={{
                        name: selectedNode.label,
                        model: selectedNode.model,
                        vendorProfile: selectedNode.vendorProfile,
                        interfaceCount: selectedNode.interfaceCount,
                        isManaged: selectedNode.isManaged
                      }}
                    />
                    <div class="min-w-0">
                      <div class="font-semibold text-slate-100 text-sm truncate">{selectedNode.label}</div>
                      <EntityLink href={hrefFor.location(selectedNode.site || 'default')} class="text-sky-400 hover:underline flex items-center gap-1">
                        <LocationIcon type={locationTypeByName.get((selectedNode.site || 'default').toLowerCase())} size={12} />
                        <span class="truncate">{selectedNode.site || 'default'}</span>
                      </EntityLink>
                    </div>
                  </div>
                  <div class="flex items-center gap-1.5 shrink-0">
                    {selectedNode.isManaged ? (
                      <EntityLink href={hrefFor.device(selectedNode.id)} class="btn-primary text-[11px] px-2.5 py-1">
                        Full Details →
                      </EntityLink>
                    ) : selectedNode.host ? (
                      <EntityLink href={hrefFor.ip(selectedNode.host)} class="btn-primary text-[11px] px-2.5 py-1">
                        IP Details →
                      </EntityLink>
                    ) : null}
                    <button
                      onClick={() => {
                        setSelectedNodeId(null);
                        updateUrlFilters({ node: null });
                      }}
                      class="px-1.5 py-1 rounded bg-slate-800 hover:bg-slate-700 text-slate-400 hover:text-slate-200 text-[11px]"
                      title="Clear selection"
                    >
                      ✕
                    </button>
                  </div>
                </div>

                <div class="flex flex-wrap items-center gap-1.5">
                  {(selectedNode.ipAddresses ?? []).map((ip) => (
                    <EntityLink key={ip} href={hrefFor.ip(ip)} class="px-1.5 py-0.5 rounded bg-slate-950 border border-slate-800 hover:border-sky-500 font-mono text-[11px] text-sky-300">
                      {ip}
                    </EntityLink>
                  ))}
                  {selectedNode.vlanIds.map((vid) => (
                    <EntityLink key={vid} href={hrefFor.vlan(vid)} class="px-1.5 py-0.5 rounded bg-sky-500/15 border border-sky-500/30 hover:bg-sky-500/25 font-mono text-[11px] text-sky-200">
                      V{vid}
                    </EntityLink>
                  ))}
                </div>

                {selectedNode.ports.length > 0 && (
                  <div class="max-h-24 overflow-y-auto flex flex-wrap gap-1 pt-1 border-t border-slate-800/80">
                    {selectedNode.ports.map((p) => {
                      const learned = p.learnedMacs ?? [];
                      return (
                        <EntityLink
                          key={p.name}
                          href={hrefFor.interface(selectedNode.id, p.name)}
                          title={learned.length > 0 ? `Learned MACs: ${learned.join(', ')}` : undefined}
                          class="px-1.5 py-0.5 rounded bg-slate-950 border border-slate-800 hover:border-sky-500 font-mono text-[10px] text-slate-300 inline-flex items-center gap-1"
                        >
                          <span class={`w-1.5 h-1.5 rounded-full ${p.operStatus === 'up' ? 'bg-emerald-400' : 'bg-slate-600'}`} />
                          <span class="text-sky-300">{p.name}</span>
                          {p.pvid && <span class="text-slate-500">U:{p.pvid}</span>}
                          {learned.length > 0 && (
                            <span class="text-amber-300/90">{learned.length} MAC{learned.length > 1 ? 's' : ''}</span>
                          )}
                        </EntityLink>
                      );
                    })}
                  </div>
                )}
              </>
            ) : activeEdge ? (
              <div class="space-y-2">
                <div class="flex items-center justify-between gap-2">
                  <div class="flex items-center gap-2 flex-wrap">
                    <span class="font-semibold text-slate-100 text-sm">Link Details</span>
                    {(() => {
                      const tag = classifyEdgeTagging(activeEdge);
                      return (
                        <span
                          class="px-1.5 py-0.5 rounded text-[10px] font-mono border"
                          style={{ color: tag.color, borderColor: `${tag.color}55`, backgroundColor: `${tag.color}18` }}
                        >
                          {tag.label}
                        </span>
                      );
                    })()}
                    <span class="px-1.5 py-0.5 rounded bg-slate-800 text-[10px] uppercase font-mono text-slate-300">
                      {activeEdge.protocol}
                    </span>
                    {formatSpeed(activeEdge.speedMbps) && (
                      <span class="px-1.5 py-0.5 rounded bg-emerald-500/15 text-[10px] font-mono text-emerald-300">
                        {formatSpeed(activeEdge.speedMbps)}
                      </span>
                    )}
                  </div>
                  <div class="flex items-center gap-1.5">
                    {selectedEdge && selectedEdge.id.startsWith('manual:') && canManage && (
                      <button onClick={() => deleteManualLink(selectedEdge.id)} class="btn-danger text-[11px] px-2 py-0.5">
                        Remove
                      </button>
                    )}
                    {selectedEdge && (
                      <button
                        onClick={() => setSelectedEdgeId(null)}
                        class="px-1.5 py-0.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-400 hover:text-slate-200 text-[11px]"
                        title="Clear selection"
                      >
                        ✕
                      </button>
                    )}
                  </div>
                </div>
                <div class="flex flex-wrap items-center gap-1.5 text-[11px]">
                  <EntityLink href={hrefFor.interface(activeEdge.source, activeEdge.sourceInterface)} class="font-mono text-sky-300 hover:underline">
                    {nodeMap.get(activeEdge.source)?.label ?? activeEdge.source}
                    <span class="text-slate-400">:</span>
                    <span class="text-amber-300">{activeEdge.sourceInterface}</span>
                  </EntityLink>
                  {activeEdge.sourcePortMode && (
                    <span class="text-[10px] text-slate-500">({activeEdge.sourcePortMode})</span>
                  )}
                  <span class="text-slate-500">↔</span>
                  <EntityLink href={hrefFor.interface(activeEdge.target, activeEdge.targetInterface)} class="font-mono text-sky-300 hover:underline">
                    {nodeMap.get(activeEdge.target)?.label ?? activeEdge.target}
                    <span class="text-slate-400">:</span>
                    <span class="text-amber-300">{activeEdge.targetInterface}</span>
                  </EntityLink>
                  {activeEdge.targetPortMode && (
                    <span class="text-[10px] text-slate-500">({activeEdge.targetPortMode})</span>
                  )}
                </div>
                {activeEdge.vlans.length > 0 && (
                  <div class="flex flex-wrap gap-1">
                    {activeEdge.vlans.map((vid) => (
                      <EntityLink key={vid} href={hrefFor.vlan(vid)} class="px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-200 font-mono text-[11px]">
                        VLAN {vid}
                      </EntityLink>
                    ))}
                  </div>
                )}
              </div>
            ) : (
              <div class="space-y-2 text-slate-400">
                <div class="flex items-center justify-between gap-2">
                  <span class="font-semibold text-slate-200">Details &amp; Legend</span>
                  <span class="text-[11px] text-slate-500">Click a device or link to inspect</span>
                </div>
                <div class="flex flex-wrap gap-x-3 gap-y-1 text-[11px]">
                  {(['firewall', 'router', 'switch', 'ap', 'server', 'host'] as DeviceCategory[]).map((cat) => (
                    <div key={cat} class="flex items-center gap-1.5">
                      <DeviceIcon category={cat} size={14} showBadge={false} />
                      <span class="text-slate-300">{CATEGORY_META[cat].label}</span>
                    </div>
                  ))}
                </div>
                <div class="flex flex-wrap gap-x-3 gap-y-1 pt-1.5 border-t border-slate-800/80 text-[11px]">
                  <div class="flex items-center gap-1.5" title="802.1Q tagged trunk link">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#38bdf8" stroke-width="2.2" /></svg>
                    <span class="text-sky-300">Tagged</span>
                  </div>
                  <div class="flex items-center gap-1.5" title="Hybrid link carrying both tagged and untagged (PVID) VLANs">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#a78bfa" stroke-width="2.2" /></svg>
                    <span class="text-violet-300">Hybrid (T+U)</span>
                  </div>
                  <div class="flex items-center gap-1.5" title="Untagged access port link">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#34d399" stroke-width="2.2" /></svg>
                    <span class="text-emerald-300">Untagged</span>
                  </div>
                  <div class="flex items-center gap-1.5" title="Routed or no L2 VLAN tagging detected">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#64748b" stroke-width="2.2" /></svg>
                    <span class="text-slate-400">Routed</span>
                  </div>
                  <div class="flex items-center gap-1.5" title="Configured VLANs do not match on both ends of the link">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#f43f5e" stroke-width="2.2" /></svg>
                    <span class="text-rose-300">Mismatch</span>
                  </div>
                  <span class="text-slate-700">|</span>
                  <div class="flex items-center gap-1.5" title="Physical connection (LLDP / MNDP / MAC-FDB / Manual)">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#cbd5e1" stroke-width="2.1" /></svg>
                    <span class="text-slate-400">Physical</span>
                  </div>
                  <div class="flex items-center gap-1.5" title="Virtual bridge link (Proxmox vmbr)">
                    <svg width="20" height="8" class="shrink-0"><line x1="0" y1="4" x2="20" y2="4" stroke="#cbd5e1" stroke-width="2.1" stroke-dasharray="6 3" /></svg>
                    <span class="text-slate-400">Virtual</span>
                  </div>
                </div>
                <div class="text-[11px] text-slate-500">
                  Drag cards to arrange · Drag canvas to pan · Scroll to zoom · Hover link for ports · Double-click for details
                </div>
              </div>
            )}
          </div>
        )}
      </div>

      {/* VIEW 1: INTERACTIVE HIERARCHY MAP (Full Width & Dynamic Height) */}
      {viewMode === 'graph' && (
        <div
          ref={viewportRef}
          style={{ height: `${canvasHeight}px` }}
          class="w-full card p-0 overflow-hidden bg-slate-950/95 relative cursor-grab active:cursor-grabbing select-none"
          onMouseDown={onCanvasMouseDown}
          onMouseMove={onCanvasMouseMove}
          onMouseUp={onCanvasMouseUp}
          onMouseLeave={onCanvasMouseUp}
          onWheel={onCanvasWheel}
        >
          {filteredNodes.length === 0 ? (
            <div class="h-full flex items-center justify-center text-xs text-slate-500">
              No topology nodes match the current filter.
            </div>
          ) : (
            <svg width="100%" height="100%" class="block">
              <defs>
                <pattern id="topo-grid" width="28" height="28" patternUnits="userSpaceOnUse">
                  <path d="M 28 0 L 0 0 0 28" fill="none" stroke="#1e293b" stroke-width="0.6" stroke-opacity="0.45" />
                </pattern>
              </defs>
              <rect width="100%" height="100%" fill="url(#topo-grid)" />

              <g transform={`translate(${pan.x}, ${pan.y}) scale(${zoom})`}>
                {/* 1. Location Container Swimlanes */}
                {layout.boxes.map((box) => {
                  const meta = getLocationMeta(box.locationType);
                  const isCollapsed = !!collapsedSites[box.name];
                  return (
                    <g key={box.name}>
                      <rect
                        x={box.x}
                        y={box.y}
                        width={box.w}
                        height={box.h}
                        rx="14"
                        fill={meta.bgFill}
                        fill-opacity="0.72"
                        stroke={meta.borderStroke}
                        stroke-opacity="0.55"
                        stroke-width="1.5"
                        stroke-dasharray="6 4"
                      />
                      <rect
                        x={box.x + 1}
                        y={box.y + 1}
                        width={box.w - 2}
                        height="38"
                        rx="13"
                        fill="#0f172a"
                        fill-opacity="0.88"
                      />
                      <g
                        class="cursor-pointer"
                        onMouseDown={(e) => e.stopPropagation()}
                        onClick={() => navigateTo(hrefFor.location(box.name))}
                      >
                        <SvgLocationIcon type={box.locationType} x={box.x + 12} y={box.y + 10} size={20} />
                        <text x={box.x + 40} y={box.y + 24} fill="#f1f5f9" font-size="13" font-weight="600">
                          {box.name.length > 26 ? `${box.name.slice(0, 25)}…` : box.name}
                        </text>
                      </g>
                      <text
                        x={box.x + box.w - 36}
                        y={box.y + 23}
                        text-anchor="end"
                        fill={meta.color}
                        font-size="10"
                        font-weight="600"
                      >
                        {meta.label.toUpperCase()} · {box.nodeCount}
                      </text>
                      <g
                        class="cursor-pointer"
                        onMouseDown={(e) => e.stopPropagation()}
                        onClick={() =>
                          setCollapsedSites((prev) => ({ ...prev, [box.name]: !prev[box.name] }))
                        }
                      >
                        <rect
                          x={box.x + box.w - 28}
                          y={box.y + 10}
                          width="18"
                          height="18"
                          rx="5"
                          fill="#1e293b"
                          stroke="#334155"
                        />
                        <text
                          x={box.x + box.w - 19}
                          y={box.y + 23}
                          text-anchor="middle"
                          fill="#cbd5e1"
                          font-size="12"
                          font-weight="700"
                        >
                          {isCollapsed ? '+' : '−'}
                        </text>
                      </g>
                    </g>
                  );
                })}

                {/* 2. Curved Perimeter-Routed Edges */}
                {visibleEdges.map((edge) => {
                  const routed = edgeRouting.get(edge.id);
                  if (!routed) return null;
                  const isSel = selectedEdgeId === edge.id || hoveredEdgeId === edge.id;
                  const dimmed = connectedToFocus && !connectedToFocus.edges.has(edge.id) && !isSel;
                  const stroke = classifyEdgeTagging(edge).color;

                  return (
                    <g
                      key={edge.id}
                      class="cursor-pointer"
                      opacity={dimmed ? 0.18 : 1}
                      onMouseDown={(e) => e.stopPropagation()}
                      onMouseEnter={() => setHoveredEdgeId(edge.id)}
                      onMouseLeave={() => setHoveredEdgeId(null)}
                      onClick={() => {
                        setSelectedEdgeId(edge.id);
                        setSelectedNodeId(null);
                      }}
                    >
                      {/* Invisible wide hit-target for effortless clicking */}
                      <path d={routed.path} fill="none" stroke="transparent" stroke-width="14" />
                      <path
                        d={routed.path}
                        fill="none"
                        stroke={stroke}
                        stroke-width={isSel ? 3 : 2.1}
                        stroke-dasharray={edge.protocol === 'proxmox-bridge' ? '6 3' : undefined}
                        stroke-opacity={isSel ? 1 : 0.85}
                      />
                    </g>
                  );
                })}

                {/* 3. Draggable Device Cards */}
                {filteredNodes.map((node) => {
                  const pos = layout.positions.get(node.id);
                  if (!pos) return null;
                  const x = pos.x - layout.cardW / 2;
                  const y = pos.y - layout.cardH / 2;
                  const cat = inferDeviceCategory({
                    name: node.label,
                    model: node.model,
                    vendorProfile: node.vendorProfile,
                    interfaceCount: node.interfaceCount,
                    isManaged: node.isManaged
                  });
                  const catMeta = CATEGORY_META[cat];
                  const isSel = selectedNodeId === node.id;
                  const dimmed = connectedToFocus && !connectedToFocus.nodes.has(node.id) && !isSel;
                  const bridges = bridgesByDevice.get(node.id) ?? [];

                  return (
                    <g
                      key={node.id}
                      class="cursor-move"
                      opacity={dimmed ? 0.28 : 1}
                      onMouseDown={(e) => onNodeMouseDown(e, node.id)}
                      onMouseEnter={() => setHoveredNodeId(node.id)}
                      onMouseLeave={() => setHoveredNodeId(null)}
                      onClick={(e) => {
                        e.stopPropagation();
                        setSelectedNodeId(node.id);
                        setSelectedEdgeId(null);
                        updateUrlFilters({ node: node.id });
                      }}
                      onDblClick={(e) => {
                        e.stopPropagation();
                        if (node.isManaged) {
                          navigateTo(hrefFor.device(node.id));
                        } else if (node.host) {
                          navigateTo(hrefFor.ip(node.host));
                        }
                      }}
                    >
                      <rect
                        x={x}
                        y={y}
                        width={layout.cardW}
                        height={layout.cardH}
                        rx="11"
                        fill="#0f172a"
                        stroke={isSel ? '#38bdf8' : node.isOnline ? catMeta.color : '#f43f5e'}
                        stroke-opacity={isSel ? 1 : 0.6}
                        stroke-width={isSel ? 2.4 : 1.3}
                      />
                      <SvgDeviceIcon category={cat} x={x + 11} y={y + 12} size={22} />
                      <circle
                        cx={x + layout.cardW - 13}
                        cy={y + 15}
                        r="4"
                        fill={node.isOnline ? '#34d399' : '#f43f5e'}
                      />
                      <text x={x + 44} y={y + 21} fill="#f8fafc" font-size="11.5" font-weight="600">
                        {node.label.length > 20 ? `${node.label.slice(0, 19)}…` : node.label}
                      </text>
                      <text x={x + 44} y={y + 35} fill="#94a3b8" font-size="9.5" font-family="monospace">
                        {node.host || node.model || catMeta.label}
                      </text>
                      <text x={x + 11} y={y + 58} fill="#cbd5e1" font-size="9.5">
                        {bridges.length > 0 ? `⛁ ${bridges[0]} · ` : ''}
                        {node.interfacesUp}/{node.interfaceCount} ports · {node.vlanIds.length} VLANs
                      </text>
                      <text x={x + 11} y={y + 73} fill="#64748b" font-size="9" font-family="monospace">
                        {node.vlanIds.length > 0
                          ? `VLANs: ${node.vlanIds.slice(0, 5).join(', ')}${node.vlanIds.length > 5 ? '…' : ''}`
                          : (node.macAddresses ?? []).length > 0
                            ? `${(node.macAddresses ?? []).length} MAC${(node.macAddresses ?? []).length > 1 ? 's' : ''}`
                            : catMeta.label}
                      </text>
                    </g>
                  );
                })}

                {/* 4. Edge Badges Rendered On Top (never hidden behind cards!) */}
                {visibleEdges.map((edge) => {
                  const routed = edgeRouting.get(edge.id);
                  if (!routed) return null;
                  const isSel = selectedEdgeId === edge.id || hoveredEdgeId === edge.id;
                  const dimmed = connectedToFocus && !connectedToFocus.edges.has(edge.id) && !isSel;
                  const badge = formatVlanBadge(edge);
                  const badgeW = Math.max(46, badge.length * 6.0 + 12);
                  const stroke = classifyEdgeTagging(edge).color;

                  return (
                    <g
                      key={`${edge.id}-badge`}
                      transform={`translate(${routed.labelPos.x.toFixed(1)}, ${routed.labelPos.y.toFixed(1)})`}
                      class="cursor-pointer"
                      opacity={dimmed ? 0.15 : 0.96}
                      onMouseDown={(e) => e.stopPropagation()}
                      onMouseEnter={() => setHoveredEdgeId(edge.id)}
                      onMouseLeave={() => setHoveredEdgeId(null)}
                      onClick={() => {
                        setSelectedEdgeId(edge.id);
                        setSelectedNodeId(null);
                      }}
                    >
                      <rect
                        x={-badgeW / 2}
                        y="-9"
                        width={badgeW}
                        height="18"
                        rx="5"
                        fill="#0f172a"
                        stroke={stroke}
                        stroke-opacity={isSel ? 1 : 0.65}
                        stroke-width={isSel ? 1.4 : 1}
                      />
                      <text text-anchor="middle" y="3" fill="#e2e8f0" font-size="9" font-family="monospace">
                        {badge}
                      </text>
                    </g>
                  );
                })}
              </g>
            </svg>
          )}

          {/* Floating Hover Tooltip for Connections */}
          {hoveredEdge && (() => {
            const routed = edgeRouting.get(hoveredEdge.id);
            if (!routed) return null;
            const sx = pan.x + routed.labelPos.x * zoom;
            const sy = pan.y + routed.labelPos.y * zoom;
            const flipBelow = sy < 110;
            const srcLabel = nodeMap.get(hoveredEdge.source)?.label ?? hoveredEdge.source;
            const dstLabel = nodeMap.get(hoveredEdge.target)?.label ?? hoveredEdge.target;
            const spd = formatSpeed(hoveredEdge.speedMbps);

            return (
              <div
                class="pointer-events-none absolute z-20 max-w-sm rounded-lg border border-sky-500/50 bg-slate-900/95 px-3 py-2 text-[11px] text-slate-200 shadow-xl backdrop-blur-sm"
                style={{
                  left: `${Math.round(sx)}px`,
                  top: `${Math.round(flipBelow ? sy + 18 : sy - 16)}px`,
                  transform: flipBelow ? 'translate(-50%, 0)' : 'translate(-50%, -100%)'
                }}
              >
                <div class="flex items-center gap-1.5 font-mono whitespace-nowrap">
                  <span class="text-slate-100 font-semibold">{srcLabel}</span>
                  <span class="text-amber-300">{hoveredEdge.sourceInterface}</span>
                  <span class="text-slate-500">↔</span>
                  <span class="text-slate-100 font-semibold">{dstLabel}</span>
                  <span class="text-amber-300">{hoveredEdge.targetInterface}</span>
                </div>
                <div class="mt-1 flex flex-wrap items-center gap-1.5 text-[10px] text-slate-400">
                  {(() => {
                    const tag = classifyEdgeTagging(hoveredEdge);
                    return (
                      <span
                        class="px-1.5 py-0.5 rounded font-mono border"
                        style={{ color: tag.color, borderColor: `${tag.color}55`, backgroundColor: `${tag.color}18` }}
                      >
                        {tag.label}
                      </span>
                    );
                  })()}
                  <span class="px-1.5 py-0.5 rounded bg-slate-800 uppercase font-mono text-slate-300">
                    {hoveredEdge.protocol}
                  </span>
                  {spd && (
                    <span class="px-1.5 py-0.5 rounded bg-emerald-500/15 font-mono text-emerald-300">
                      {spd}
                    </span>
                  )}
                  {(hoveredEdge.sourcePortMode || hoveredEdge.targetPortMode) && (
                    <span class="font-mono text-slate-300">
                      {hoveredEdge.sourcePortMode ?? '?'} ↔ {hoveredEdge.targetPortMode ?? '?'}
                    </span>
                  )}
                  {hoveredEdge.operStatus && (
                    <span class={hoveredEdge.operStatus === 'up' ? 'text-emerald-400' : 'text-rose-400'}>
                      ● {hoveredEdge.operStatus}
                    </span>
                  )}
                  {hoveredEdge.vlanMismatch && (
                    <span class="text-rose-400 font-semibold">⚠ VLAN mismatch</span>
                  )}
                </div>
                {(hoveredEdge.vlans.length > 0 || hoveredEdge.sourcePvid || hoveredEdge.targetPvid) && (
                  <div class="mt-1 flex flex-wrap items-center gap-1 font-mono text-[10px]">
                    {hoveredEdge.vlans.length > 0 ? (
                      hoveredEdge.vlans.map((vid) => (
                        <span key={vid} class="px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-200">
                          V{vid}
                        </span>
                      ))
                    ) : (
                      <span class="px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-200">
                        PVID {hoveredEdge.sourcePvid ?? hoveredEdge.targetPvid}
                      </span>
                    )}
                  </div>
                )}
              </div>
            );
          })()}
        </div>
      )}

      {/* VIEW 2: FULL HIERARCHY TREE */}
      {viewMode === 'tree' && (
        <div class="space-y-4">
          {hierarchy.locations
            .filter((l) => !activeSite || l.name.toLowerCase() === activeSite.toLowerCase())
            .map((loc) => {
              const locDevices = graph.nodes.filter(
                (n) => n.isManaged && (n.site || 'default').toLowerCase() === loc.name.toLowerCase()
              );
              return (
                <div key={loc.name} class="card p-4 space-y-3">
                  <div class="flex flex-wrap items-center justify-between gap-2 pb-2 border-b border-slate-800">
                    <EntityLink href={hrefFor.location(loc.name)} class="flex items-center gap-2.5 text-base font-semibold text-slate-100 hover:text-sky-300">
                      <LocationIcon type={loc.locationType} size={22} />
                      <span>{loc.name}</span>
                      <span class="px-2 py-0.5 rounded-full text-[10px] uppercase bg-slate-800 text-slate-300 border border-slate-700">
                        {loc.locationType}
                      </span>
                    </EntityLink>
                    <div class="text-xs text-slate-400">
                      {loc.deviceCount} devices · {loc.interfaceCount} interfaces · {loc.vlanCount} VLANs · {loc.ipCount} IPs
                    </div>
                  </div>

                  <div class="pl-4 border-l-2 border-slate-800 space-y-3">
                    {locDevices.length === 0 ? (
                      <div class="text-xs text-slate-500">No managed devices in this location.</div>
                    ) : (
                      locDevices.map((dev) => {
                        const devIfs = hierarchy.interfaces.filter((i) => i.deviceId === dev.id);
                        const bridges = devIfs.filter((i) => i.isBridge);
                        const standaloneIfs = devIfs.filter((i) => !i.isBridge && !i.bridgeName);
                        return (
                          <div key={dev.id} class="space-y-2">
                            <div class="flex flex-wrap items-center gap-2">
                              <DeviceIcon
                                hint={{ name: dev.label, model: dev.model, vendorProfile: dev.vendorProfile, interfaceCount: dev.interfaceCount, isManaged: true }}
                                size={18}
                              />
                              <EntityLink href={hrefFor.device(dev.id)} class="font-semibold text-slate-100 hover:text-sky-300 text-sm">
                                {dev.label}
                              </EntityLink>
                              <EntityLink href={hrefFor.ip(dev.host)} class="font-mono text-xs text-sky-300 hover:underline">
                                {dev.host}
                              </EntityLink>
                              {dev.model && <span class="text-xs text-slate-500">({dev.model})</span>}
                            </div>

                            <div class="pl-6 border-l border-slate-800 space-y-2 text-xs">
                              {bridges.map((br) => {
                                const members = devIfs.filter((m) => !m.isBridge && m.bridgeName?.toLowerCase() === br.name.toLowerCase());
                                return (
                                  <div key={br.name} class="space-y-1.5">
                                    <div class="flex flex-wrap items-center gap-2">
                                      <HierarchyIcon kind="bridge" size={15} />
                                      <EntityLink href={hrefFor.interface(dev.id, br.name)} class="font-mono font-semibold text-indigo-300 hover:underline">
                                        {br.name}
                                      </EntityLink>
                                      {br.macAddress && <span class="font-mono text-[11px] text-slate-500">{br.macAddress}</span>}
                                      {br.ipAddresses.map((ip) => (
                                        <EntityLink key={ip} href={hrefFor.ip(ip)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-mono text-[11px]">
                                          <HierarchyIcon kind="ip" size={11} /> {ip}
                                        </EntityLink>
                                      ))}
                                    </div>
                                    {members.length > 0 && (
                                      <div class="pl-5 border-l border-slate-800/80 space-y-1">
                                        {members.map((m) => (
                                          <div key={m.name} class="flex flex-wrap items-center gap-2">
                                            <HierarchyIcon kind="interface" size={14} />
                                            <EntityLink href={hrefFor.interface(dev.id, m.name)} class="font-mono text-sky-300 hover:underline">
                                              {m.name}
                                            </EntityLink>
                                            {m.macAddress && <span class="font-mono text-[10px] text-slate-500">{m.macAddress}</span>}
                                            {m.pvid && (
                                              <EntityLink href={hrefFor.vlan(m.pvid)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-cyan-500/15 text-cyan-300 font-mono text-[10px]">
                                                <HierarchyIcon kind="vlan" size={10} /> U:{m.pvid}
                                              </EntityLink>
                                            )}
                                            {m.taggedVlans.map((v) => (
                                              <EntityLink key={v} href={hrefFor.vlan(v)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-300 font-mono text-[10px]">
                                                <HierarchyIcon kind="vlan" size={10} /> T:{v}
                                              </EntityLink>
                                            ))}
                                            {m.ipAddresses.map((ip) => (
                                              <EntityLink key={ip} href={hrefFor.ip(ip)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-mono text-[10px]">
                                                <HierarchyIcon kind="ip" size={10} /> {ip}
                                              </EntityLink>
                                            ))}
                                          </div>
                                        ))}
                                      </div>
                                    )}
                                  </div>
                                );
                              })}

                              {standaloneIfs.slice(0, 12).map((iface) => (
                                <div key={iface.name} class="flex flex-wrap items-center gap-2">
                                  <HierarchyIcon kind="interface" size={14} />
                                  <EntityLink href={hrefFor.interface(dev.id, iface.name)} class="font-mono text-sky-300 hover:underline">
                                    {iface.name}
                                  </EntityLink>
                                  {iface.macAddress && <span class="font-mono text-[10px] text-slate-500">{iface.macAddress}</span>}
                                  {iface.pvid && (
                                    <EntityLink href={hrefFor.vlan(iface.pvid)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-cyan-500/15 text-cyan-300 font-mono text-[10px]">
                                      <HierarchyIcon kind="vlan" size={10} /> U:{iface.pvid}
                                    </EntityLink>
                                  )}
                                  {iface.taggedVlans.map((v) => (
                                    <EntityLink key={v} href={hrefFor.vlan(v)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-300 font-mono text-[10px]">
                                      <HierarchyIcon kind="vlan" size={10} /> T:{v}
                                    </EntityLink>
                                  ))}
                                  {iface.ipAddresses.map((ip) => (
                                    <EntityLink key={ip} href={hrefFor.ip(ip)} class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-mono text-[10px]">
                                      <HierarchyIcon kind="ip" size={10} /> {ip}
                                    </EntityLink>
                                  ))}
                                </div>
                              ))}
                            </div>
                          </div>
                        );
                      })
                    )}
                  </div>
                </div>
              );
            })}
        </div>
      )}
    </div>
  );
}
