import { useCallback, useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Button,
  ConfirmDialog,
  LoadingState,
  NavIcon,
  NoticeBanner,
  PageHeader,
  SegmentedControl,
  useToast,
  type NoticeTone,
  type TabItem
} from '../components/ui';
import { useConfirm, usePermissions, useSseReload } from '../hooks';
import { hrefFor, navigateTo } from '../router';
import type {
  HierarchyOverview,
  TopologyEdge,
  TopologyGraph,
  TopologyNode,
  TopologyPathResponse,
  UserIdentity
} from '../types';
import { ManualLinkModal } from './topology/ManualLinkModal';
import { TopologyCablingView } from './topology/TopologyCablingView';
import { TopologyCanvas, type TopologyCanvasHandle } from './topology/TopologyCanvas';
import { TopologyDetailDrawer } from './topology/TopologyDetailDrawer';
import { TopologyToolbar } from './topology/TopologyToolbar';
import { TopologyTreeView } from './topology/TopologyTreeView';
import {
  buildCytoscapeElements,
  computeEffectiveGraph,
  isDownEdge,
  isVirtualEdge,
  loadLocalPositions,
  saveLocalPositions,
  type HopRadius,
  type ManualLinkFormState,
  type Point,
  type TopologyNodePositionDto,
  type TopologyViewMode
} from './topology/topologyUtils';

const SSE_TOPICS = ['poll_cycle_complete', 'device_summary'] as const;

export function TopologyPage({
  identity,
  params = {}
}: {
  identity: UserIdentity;
  params?: Record<string, string>;
}) {
  const { canManageInventory: canManage } = usePermissions(identity);
  const { confirmState, requestConfirm } = useConfirm();
  const toast = useToast();

  const [graph, setGraph] = useState<TopologyGraph>({ nodes: [], edges: [], availableVlans: [] });
  const [hierarchy, setHierarchy] = useState<HierarchyOverview>({ locations: [], interfaces: [], ips: [] });
  const [initialLoading, setInitialLoading] = useState<boolean>(true);
  const [viewMode, setViewMode] = useState<TopologyViewMode>(
    params.view === 'tree' ? 'tree' : params.view === 'cabling' ? 'cabling' : 'map'
  );

  // Filters & Scale Controls
  const [activeVlan, setActiveVlan] = useState<number | null>(
    params.vlan ? parseInt(params.vlan, 10) || null : null
  );
  const [activeSite, setActiveSite] = useState<string>(params.site ?? '');
  const [hideHosts, setHideHosts] = useState<boolean>(false);
  const [hideHostsUserSet, setHideHostsUserSet] = useState<boolean>(false);
  const [clusterSites, setClusterSites] = useState<boolean>(false);
  const [clusterUserSet, setClusterUserSet] = useState<boolean>(false);
  const [onlyMismatches, setOnlyMismatches] = useState<boolean>(false);
  const [onlyDownLinks, setOnlyDownLinks] = useState<boolean>(false);
  const [onlyVirtualLinks, setOnlyVirtualLinks] = useState<boolean>(false);
  const [trafficOverlay, setTrafficOverlay] = useState<boolean>(false);
  const [hopRadius, setHopRadius] = useState<HopRadius>(0);

  // Selection & Details Drawer
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(params.node ?? null);
  const [selectedEdgeId, setSelectedEdgeId] = useState<string | null>(null);
  const [selectedFaceplatePort, setSelectedFaceplatePort] = useState<string | null>(null);

  // Saved positions (server + localStorage mirror)
  const [savedPositions, setSavedPositions] = useState<Record<string, Point>>(loadLocalPositions);
  const [savingLayout, setSavingLayout] = useState<boolean>(false);
  const [notice, setNotice] = useState<{ text: string; tone: NoticeTone } | null>(null);

  // A-to-B Path Tracer
  const [traceFrom, setTraceFrom] = useState<string>(params.traceFrom ?? '');
  const [traceTo, setTraceTo] = useState<string>(params.traceTo ?? '');
  const [traceVlan, setTraceVlan] = useState<string>(params.traceVlan ?? '');
  const [traceLoading, setTraceLoading] = useState<boolean>(false);
  const [traceResult, setTraceResult] = useState<TopologyPathResponse | null>(null);
  const [activePathIndex, setActivePathIndex] = useState<number>(0);
  const [isolateTrace, setIsolateTrace] = useState<boolean>(false);

  // Manual Link Modal
  const [showAddLink, setShowAddLink] = useState<boolean>(false);

  const canvasRef = useRef<TopologyCanvasHandle | null>(null);
  const didAutoTraceRef = useRef<boolean>(false);
  const viewKey = activeSite ? `site:${activeSite}` : clusterSites ? 'clusters' : 'default';

  // Sync URL params into local state
  useEffect(() => {
    if (params.node) setSelectedNodeId(params.node);
    if (params.site !== undefined) setActiveSite(params.site);
    if (params.vlan) {
      const v = parseInt(params.vlan, 10);
      setActiveVlan(Number.isFinite(v) ? v : null);
    }
    if (params.view === 'tree' || params.view === 'map' || params.view === 'cabling') {
      setViewMode(params.view);
    }
    if (params.traceFrom !== undefined) setTraceFrom(params.traceFrom);
    if (params.traceTo !== undefined) setTraceTo(params.traceTo);
    if (params.traceVlan !== undefined) setTraceVlan(params.traceVlan);
  }, [params.node, params.site, params.vlan, params.view, params.traceFrom, params.traceTo, params.traceVlan]);

  const updateUrl = useCallback(
    (
      next: Partial<
        Record<'site' | 'vlan' | 'node' | 'view' | 'traceFrom' | 'traceTo' | 'traceVlan', string>
      >
    ) => {
      const merged: Record<string, string | undefined> = {
        site: next.site !== undefined ? next.site : activeSite || undefined,
        vlan: next.vlan !== undefined ? next.vlan : activeVlan != null ? String(activeVlan) : undefined,
        node: next.node !== undefined ? next.node : selectedNodeId || undefined,
        view: next.view !== undefined ? next.view : viewMode !== 'map' ? viewMode : undefined,
        traceFrom: next.traceFrom !== undefined ? next.traceFrom : traceFrom || undefined,
        traceTo: next.traceTo !== undefined ? next.traceTo : traceTo || undefined,
        traceVlan: next.traceVlan !== undefined ? next.traceVlan : traceVlan || undefined
      };
      navigateTo(hrefFor.topology(merged), true);
    },
    [activeSite, activeVlan, selectedNodeId, viewMode, traceFrom, traceTo, traceVlan]
  );

  // Fetch topology & hierarchy
  const loadTopology = useCallback(() => {
    const qs = new URLSearchParams();
    if (activeSite) qs.set('site', activeSite);
    if (activeVlan != null) qs.set('vlan', String(activeVlan));
    if (hideHosts) qs.set('includeHosts', 'false');
    if (clusterSites && !activeSite) qs.set('clusterSites', 'true');
    const qStr = qs.toString();

    const hQs = new URLSearchParams();
    if (activeSite) hQs.set('site', activeSite);
    if (activeVlan != null) hQs.set('vlan', String(activeVlan));
    const hStr = hQs.toString();

    Promise.all([
      api.get<TopologyGraph>(`/topology${qStr ? `?${qStr}` : ''}`),
      api.get<HierarchyOverview>(`/hierarchy${hStr ? `?${hStr}` : ''}`)
    ])
      .then(([g, h]) => {
        const nextGraph: TopologyGraph = {
          nodes: g.nodes ?? [],
          edges: g.edges ?? [],
          availableVlans: g.availableVlans ?? [],
          siteClusters: g.siteClusters ?? [],
          totalDeviceCount: g.totalDeviceCount ?? (g.nodes?.length ?? 0),
          hiddenHostCount: g.hiddenHostCount ?? 0
        };
        setGraph(nextGraph);
        setHierarchy({
          locations: h.locations ?? [],
          interfaces: h.interfaces ?? [],
          ips: h.ips ?? []
        });

        // Auto-enable scale guardrails on >60 / >80 devices if user hasn't manually overridden
        const total = nextGraph.totalDeviceCount ?? nextGraph.nodes.length;
        if (!hideHostsUserSet && total > 80 && !hideHosts) {
          setHideHosts(true);
        }
        if (
          !clusterUserSet &&
          total > 60 &&
          !activeSite &&
          !clusterSites &&
          (nextGraph.siteClusters?.length ?? 0) > 1
        ) {
          setClusterSites(true);
        }
      })
      .catch(() => {
        // Keep current graph on transient fetch error
      })
      .finally(() => {
        setInitialLoading(false);
      });
  }, [activeSite, activeVlan, hideHosts, clusterSites, hideHostsUserSet, clusterUserSet]);

  useEffect(() => {
    loadTopology();
  }, [loadTopology]);

  useSseReload(SSE_TOPICS, loadTopology, { debounceMs: 2500 });

  // Load saved positions from server for current viewKey
  useEffect(() => {
    api
      .get<TopologyNodePositionDto[]>(`/topology/positions?viewKey=${encodeURIComponent(viewKey)}`)
      .then((rows) => {
        if (!Array.isArray(rows) || rows.length === 0) return;
        const map: Record<string, Point> = { ...loadLocalPositions() };
        for (const r of rows) {
          if (r.nodeId && Number.isFinite(r.x) && Number.isFinite(r.y)) {
            map[r.nodeId] = { x: r.x, y: r.y };
          }
        }
        setSavedPositions(map);
      })
      .catch(() => {
        // Fallback silently to localStorage positions
      });
  }, [viewKey]);

  // Path tracer request
  const runTrace = useCallback(
    async (fromOverride?: string, toOverride?: string, vlanOverride?: string) => {
      const f = (fromOverride ?? traceFrom).trim();
      const t = (toOverride ?? traceTo).trim();
      const v = (vlanOverride ?? traceVlan).trim();
      if (!f || !t) {
        setNotice({
          text: 'Enter both a source (From) and destination (To) device, IP, or MAC to trace a path.',
          tone: 'info'
        });
        return;
      }
      setTraceLoading(true);
      setNotice(null);
      try {
        const sp = new URLSearchParams({ from: f, to: t, maxPaths: '3' });
        if (v) sp.set('vlan', v);
        const res = await api.get<TopologyPathResponse>(`/topology/path?${sp.toString()}`);
        setTraceResult(res);
        setActivePathIndex(0);
        updateUrl({ traceFrom: f, traceTo: t, traceVlan: v });
        if (!res.paths || res.paths.length === 0) {
          setNotice({ text: res.message || `No path found between "${f}" and "${t}".`, tone: 'error' });
        }
      } catch (err) {
        setNotice({ text: err instanceof Error ? err.message : 'Path trace failed.', tone: 'error' });
      } finally {
        setTraceLoading(false);
      }
    },
    [traceFrom, traceTo, traceVlan, updateUrl]
  );

  const clearTrace = () => {
    setTraceResult(null);
    setTraceFrom('');
    setTraceTo('');
    setTraceVlan('');
    setIsolateTrace(false);
    setActivePathIndex(0);
    if (viewMode === 'cabling') setViewMode('map');
    updateUrl({ traceFrom: '', traceTo: '', traceVlan: '' });
  };

  // Auto-trace if deep-linked with ?traceFrom=...&traceTo=...
  useEffect(() => {
    if (!didAutoTraceRef.current && params.traceFrom && params.traceTo) {
      didAutoTraceRef.current = true;
      void runTrace(params.traceFrom, params.traceTo, params.traceVlan ?? '');
    }
  }, [params.traceFrom, params.traceTo, params.traceVlan, runTrace]);

  const activePath = traceResult?.paths?.[activePathIndex] ?? null;
  const activePathNodeIds = useMemo(() => new Set(activePath?.nodeIds ?? []), [activePath]);
  const activePathEdgeIds = useMemo(() => new Set(activePath?.edgeIds ?? []), [activePath]);

  const nodeMap = useMemo(() => {
    const m = new Map<string, TopologyNode>();
    graph.nodes.forEach((n) => m.set(n.id, n));
    traceResult?.pathNodes?.forEach((n) => {
      if (!m.has(n.id)) m.set(n.id, n);
    });
    return m;
  }, [graph.nodes, traceResult]);

  const edgeMap = useMemo(() => {
    const m = new Map<string, TopologyEdge>();
    graph.edges.forEach((e) => m.set(e.id, e));
    return m;
  }, [graph.edges]);

  const allSites = useMemo(() => {
    const set = new Set<string>();
    graph.siteClusters?.forEach((c) => set.add(c.site || 'default'));
    graph.nodes.forEach((n) => set.add(n.site || 'default'));
    hierarchy.locations.forEach((l) => set.add(l.name || 'default'));
    return Array.from(set).sort((a, b) => a.localeCompare(b));
  }, [graph.siteClusters, graph.nodes, hierarchy.locations]);

  const effectiveGraph = useMemo(
    () =>
      computeEffectiveGraph({
        nodes: graph.nodes,
        edges: graph.edges,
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
      }),
    [
      graph.nodes,
      graph.edges,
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
    ]
  );

  const cyElements = useMemo(
    () => buildCytoscapeElements(effectiveGraph, savedPositions, trafficOverlay),
    [effectiveGraph, savedPositions, trafficOverlay]
  );

  const handleResetLayout = () => {
    setSavedPositions({});
    saveLocalPositions({});
    canvasRef.current?.resetInitialFit();
    toast.info('Layout reset to default site-tiered positions.');
  };

  const handleSaveLayout = async () => {
    const collected = canvasRef.current?.collectNodePositions();
    if (!collected) return;
    const entries = Object.entries(collected);
    const localNext: Record<string, Point> = { ...savedPositions, ...collected };
    const payload: TopologyNodePositionDto[] = entries.map(([nodeId, pt]) => ({
      nodeId,
      viewKey,
      x: pt.x,
      y: pt.y,
      pinned: true
    }));

    setSavedPositions(localNext);
    saveLocalPositions(localNext);
    setSavingLayout(true);
    try {
      await api.put('/topology/positions', payload);
      toast.success(`Saved ${payload.length} node positions for "${viewKey}".`);
    } catch {
      toast.info(`Saved ${payload.length} positions locally (server persistence unavailable).`);
    } finally {
      setSavingLayout(false);
    }
  };

  const handleFocusNode = (node: TopologyNode) => {
    setSelectedNodeId(node.id);
    setSelectedEdgeId(null);
    setSelectedFaceplatePort(null);
    updateUrl({ node: node.id });
    if (viewMode === 'map') {
      canvasRef.current?.focusNode(node.id);
    }
  };

  const handleSubmitManualLink = async (form: ManualLinkFormState) => {
    await api.post('/topology/links', form);
    toast.success('Manual link added.');
    loadTopology();
  };

  const handleRequestDeleteManualLink = (edge: TopologyEdge) => {
    const srcLabel = nodeMap.get(edge.source)?.label ?? edge.source;
    const dstLabel = nodeMap.get(edge.target)?.label ?? edge.target;
    requestConfirm({
      title: 'Delete Manual Link',
      message: (
        <span>
          Remove the manual link between{' '}
          <strong class="text-slate-100 font-mono">
            {srcLabel}:{edge.sourceInterface || '?'}
          </strong>{' '}
          and{' '}
          <strong class="text-slate-100 font-mono">
            {dstLabel}:{edge.targetInterface || '?'}
          </strong>
          ?
        </span>
      ),
      confirmLabel: 'Delete Link',
      tone: 'danger',
      onConfirm: async () => {
        const rawId = edge.id.replace(/^manual:/i, '');
        try {
          await api.del(`/topology/links/${encodeURIComponent(rawId)}`);
          setSelectedEdgeId(null);
          toast.success('Manual link deleted.');
          loadTopology();
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to delete manual link.';
          setNotice({ text: msg, tone: 'error' });
          toast.error(msg);
        }
      }
    });
  };

  const selectedNode = selectedNodeId ? nodeMap.get(selectedNodeId) ?? null : null;
  const selectedEdge = selectedEdgeId ? edgeMap.get(selectedEdgeId) ?? null : null;
  const managedNodes = useMemo(
    () => graph.nodes.filter((n) => n.isManaged).sort((a, b) => a.label.localeCompare(b.label)),
    [graph.nodes]
  );

  const mismatchCount = useMemo(() => graph.edges.filter((e) => e.vlanMismatch).length, [graph.edges]);
  const downCount = useMemo(() => graph.edges.filter((e) => isDownEdge(e)).length, [graph.edges]);
  const virtualCount = useMemo(() => graph.edges.filter((e) => isVirtualEdge(e)).length, [graph.edges]);

  const viewModeItems = useMemo<TabItem<TopologyViewMode>[]>(
    () => [
      { id: 'map', label: 'Map (Cytoscape)' },
      { id: 'tree', label: 'Tree' },
      { id: 'cabling', label: 'Cabling (Faceplates)', count: activePath?.hops.length }
    ],
    [activePath]
  );

  const handleChangeViewMode = (mode: TopologyViewMode) => {
    setViewMode(mode);
    updateUrl({ view: mode === 'map' ? '' : mode });
  };

  return (
    <div class="space-y-3">
      <PageHeader
        title="Network Topology & Cabling"
        subtitle={`${effectiveGraph.nodes.length} nodes · ${effectiveGraph.edges.length} links${
          (graph.hiddenHostCount ?? 0) > 0 ? ` · Hiding ${graph.hiddenHostCount} unmanaged hosts` : ''
        }`}
        actions={
          <div class="flex flex-wrap items-center gap-2">
            <SegmentedControl
              items={viewModeItems}
              value={viewMode}
              onChange={handleChangeViewMode}
            />
            {canManage && (
              <Button variant="primary" size="md" onClick={() => setShowAddLink(true)}>
                <NavIcon name="plus" size={14} />
                Manual Link
              </Button>
            )}
          </div>
        }
      />

      {notice && (
        <NoticeBanner message={notice.text} tone={notice.tone} onDismiss={() => setNotice(null)} />
      )}

      <TopologyToolbar
        nodes={graph.nodes}
        availableVlans={graph.availableVlans}
        allSites={allSites}
        hiddenHostCount={graph.hiddenHostCount ?? 0}
        mismatchCount={mismatchCount}
        downCount={downCount}
        virtualCount={virtualCount}
        viewMode={viewMode}
        onChangeViewMode={handleChangeViewMode}
        activeSite={activeSite}
        onChangeSite={(val) => {
          setActiveSite(val);
          if (val) setClusterSites(false);
          updateUrl({ site: val });
        }}
        activeVlan={activeVlan}
        onChangeVlan={(vid) => {
          setActiveVlan(vid);
          updateUrl({ vlan: vid != null ? String(vid) : '' });
        }}
        clusterSites={clusterSites}
        onToggleClusterSites={() => {
          setClusterUserSet(true);
          setClusterSites((v) => !v);
          if (!clusterSites) setActiveSite('');
        }}
        hideHosts={hideHosts}
        onToggleHideHosts={() => {
          setHideHostsUserSet(true);
          setHideHosts((v) => !v);
        }}
        onlyMismatches={onlyMismatches}
        onToggleOnlyMismatches={() => setOnlyMismatches((v) => !v)}
        onlyDownLinks={onlyDownLinks}
        onToggleOnlyDownLinks={() => setOnlyDownLinks((v) => !v)}
        onlyVirtualLinks={onlyVirtualLinks}
        onToggleOnlyVirtualLinks={() => setOnlyVirtualLinks((v) => !v)}
        trafficOverlay={trafficOverlay}
        onToggleTrafficOverlay={() => setTrafficOverlay((v) => !v)}
        selectedNodeId={selectedNodeId}
        hopRadius={hopRadius}
        onChangeHopRadius={setHopRadius}
        onFocusNode={handleFocusNode}
        traceFrom={traceFrom}
        onChangeTraceFrom={setTraceFrom}
        traceTo={traceTo}
        onChangeTraceTo={setTraceTo}
        traceVlan={traceVlan}
        onChangeTraceVlan={setTraceVlan}
        traceLoading={traceLoading}
        traceResult={traceResult}
        activePath={activePath}
        activePathIndex={activePathIndex}
        onChangeActivePathIndex={setActivePathIndex}
        isolateTrace={isolateTrace}
        onToggleIsolateTrace={() => setIsolateTrace((v) => !v)}
        onRunTrace={() => void runTrace()}
        onClearTrace={clearTrace}
        onSwapTrace={() => {
          const tmp = traceFrom;
          setTraceFrom(traceTo);
          setTraceTo(tmp);
        }}
        edgeMap={edgeMap}
        onSelectEdge={(edgeId) => {
          setSelectedEdgeId(edgeId);
          setSelectedNodeId(null);
        }}
      />

      {initialLoading ? (
        <div class="card">
          <LoadingState label="Loading network topology…" />
        </div>
      ) : (
        <>
          {viewMode === 'map' && (
            <div class="grid grid-cols-1 lg:grid-cols-12 gap-3 items-start">
              <div class={selectedNode || selectedEdge ? 'lg:col-span-8' : 'lg:col-span-12'}>
                <TopologyCanvas
                  elements={cyElements}
                  nodeCount={effectiveGraph.nodes.length}
                  nodeMap={nodeMap}
                  selectedNodeId={selectedNodeId}
                  selectedEdgeId={selectedEdgeId}
                  activePath={activePath}
                  activePathNodeIds={activePathNodeIds}
                  activePathEdgeIds={activePathEdgeIds}
                  canvasRef={canvasRef}
                  onSelectNode={(id) => {
                    setSelectedNodeId(id);
                    setSelectedEdgeId(null);
                    setSelectedFaceplatePort(null);
                    updateUrl({ node: id });
                  }}
                  onSelectEdge={(id) => {
                    setSelectedEdgeId(id);
                    setSelectedNodeId(null);
                  }}
                  onClearSelection={() => {
                    setSelectedNodeId(null);
                    setSelectedEdgeId(null);
                  }}
                  onDrillSiteCluster={(siteName) => {
                    setActiveSite(siteName);
                    setClusterSites(false);
                    setClusterUserSet(true);
                    updateUrl({ site: siteName });
                  }}
                  onSelectSiteGroup={(siteName) => {
                    setActiveSite(siteName);
                    updateUrl({ site: siteName });
                  }}
                  onNodeDragged={(id, pt) => {
                    setSavedPositions((prev) => {
                      const next = { ...prev, [id]: pt };
                      saveLocalPositions(next);
                      return next;
                    });
                  }}
                  onResetLayout={handleResetLayout}
                  onSaveLayout={handleSaveLayout}
                  savingLayout={savingLayout}
                />
              </div>

              <TopologyDetailDrawer
                selectedNode={selectedNode}
                selectedEdge={selectedEdge}
                selectedFaceplatePort={selectedFaceplatePort}
                onSelectFaceplatePort={setSelectedFaceplatePort}
                nodeMap={nodeMap}
                canManage={canManage}
                onClose={() => {
                  setSelectedNodeId(null);
                  setSelectedEdgeId(null);
                }}
                onTraceFromNode={(node) => {
                  setTraceFrom(node.label);
                  if (traceTo) void runTrace(node.label, traceTo);
                }}
                onTraceToNode={(node) => {
                  setTraceTo(node.label);
                  if (traceFrom) void runTrace(traceFrom, node.label);
                }}
                onRequestDeleteManualLink={handleRequestDeleteManualLink}
              />
            </div>
          )}

          {viewMode === 'cabling' && (
            <TopologyCablingView
              activePath={activePath}
              pathNodes={traceResult?.pathNodes ?? graph.nodes}
            />
          )}

          {viewMode === 'tree' && (
            <TopologyTreeView
              hierarchy={hierarchy}
              nodes={graph.nodes}
              activeSite={activeSite}
              activeVlan={activeVlan}
            />
          )}
        </>
      )}

      <ManualLinkModal
        open={showAddLink}
        managedNodes={managedNodes}
        onClose={() => setShowAddLink(false)}
        onSubmit={handleSubmitManualLink}
      />

      <ConfirmDialog {...confirmState} />
    </div>
  );
}
