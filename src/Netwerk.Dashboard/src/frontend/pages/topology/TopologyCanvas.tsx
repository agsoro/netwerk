import cytoscape, { type Core, type ElementDefinition } from 'cytoscape';
import type { RefObject } from 'preact';
import { useEffect, useRef } from 'preact/hooks';
import { Button, EmptyState } from '../../components/ui';
import { hrefFor, navigateTo } from '../../router';
import type { TopologyNode, TopologyPath } from '../../types';
import { isManagedNodeId } from '../../utils/format';
import { buildCytoscapeStylesheet, type Point } from './topologyUtils';

export interface TopologyCanvasHandle {
  zoomBy: (factor: number) => void;
  fitView: () => void;
  runForceLayout: () => void;
  focusNode: (nodeId: string) => void;
  collectNodePositions: () => Record<string, Point>;
  resetInitialFit: () => void;
}

export interface TopologyCanvasProps {
  elements: ElementDefinition[];
  nodeCount: number;
  nodeMap: ReadonlyMap<string, TopologyNode>;
  selectedNodeId: string | null;
  selectedEdgeId: string | null;
  activePath: TopologyPath | null;
  activePathNodeIds: ReadonlySet<string>;
  activePathEdgeIds: ReadonlySet<string>;
  canvasRef?: RefObject<TopologyCanvasHandle | null>;
  onSelectNode: (nodeId: string) => void;
  onSelectEdge: (edgeId: string) => void;
  onClearSelection: () => void;
  onDrillSiteCluster: (siteName: string) => void;
  onSelectSiteGroup: (siteName: string) => void;
  onNodeDragged: (nodeId: string, point: Point) => void;
  onResetLayout: () => void;
  onSaveLayout: () => void | Promise<void>;
  savingLayout?: boolean;
}

export function TopologyCanvas({
  elements,
  nodeCount,
  nodeMap,
  selectedNodeId,
  selectedEdgeId,
  activePath,
  activePathNodeIds,
  activePathEdgeIds,
  canvasRef,
  onSelectNode,
  onSelectEdge,
  onClearSelection,
  onDrillSiteCluster,
  onSelectSiteGroup,
  onNodeDragged,
  onResetLayout,
  onSaveLayout,
  savingLayout = false
}: TopologyCanvasProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const cyRef = useRef<Core | null>(null);
  const isZoomedInRef = useRef<boolean>(false);
  const didInitialFitRef = useRef<boolean>(false);

  // Keep latest nodeMap and callbacks in refs so Cytoscape event handlers never capture stale closures
  const nodeMapRef = useRef<ReadonlyMap<string, TopologyNode>>(nodeMap);
  nodeMapRef.current = nodeMap;

  const callbacksRef = useRef({
    onSelectNode,
    onSelectEdge,
    onClearSelection,
    onDrillSiteCluster,
    onSelectSiteGroup,
    onNodeDragged
  });
  callbacksRef.current = {
    onSelectNode,
    onSelectEdge,
    onClearSelection,
    onDrillSiteCluster,
    onSelectSiteGroup,
    onNodeDragged
  };

  const zoomBy = (factor: number) => {
    const cy = cyRef.current;
    if (!cy) return;
    cy.zoom({
      level: Math.max(0.15, Math.min(3.0, cy.zoom() * factor)),
      renderedPosition: { x: cy.width() / 2, y: cy.height() / 2 }
    });
  };

  const fitView = () => {
    cyRef.current?.fit(undefined, 36);
  };

  const runForceLayout = () => {
    const cy = cyRef.current;
    if (!cy) return;
    cy.layout({
      name: 'cose',
      animate: false,
      nodeDimensionsIncludeLabels: true,
      idealEdgeLength: () => 140,
      nodeRepulsion: () => 9000,
      padding: 40
    }).run();
    cy.fit(undefined, 36);
  };

  const focusNode = (nodeId: string) => {
    const cy = cyRef.current;
    if (!cy) return;
    const ele = cy.getElementById(nodeId);
    if (ele.length > 0) {
      cy.elements().unselect();
      ele.select();
      cy.animate({ center: { eles: ele }, zoom: Math.max(cy.zoom(), 1.25) }, { duration: 280 });
    }
  };

  const collectNodePositions = (): Record<string, Point> => {
    const cy = cyRef.current;
    const result: Record<string, Point> = {};
    if (!cy) return result;
    cy.nodes().forEach((n) => {
      if (n.data('isSiteGroup')) return;
      const p = n.position();
      result[n.id()] = { x: Math.round(p.x), y: Math.round(p.y) };
    });
    return result;
  };

  const resetInitialFit = () => {
    didInitialFitRef.current = false;
  };

  useEffect(() => {
    if (!canvasRef) return;
    canvasRef.current = {
      zoomBy,
      fitView,
      runForceLayout,
      focusNode,
      collectNodePositions,
      resetInitialFit
    };
    return () => {
      canvasRef.current = null;
    };
  }, [canvasRef]);

  // Initialize Cytoscape instance once on mount
  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;

    const cy = cytoscape({
      container,
      elements: [],
      style: buildCytoscapeStylesheet(),
      layout: { name: 'preset' },
      minZoom: 0.12,
      maxZoom: 3.2,
      wheelSensitivity: 0.22,
      boxSelectionEnabled: false
    });

    cy.on('tap', 'node', (evt) => {
      const target = evt.target;
      if (target.data('isSiteGroup')) return;
      if (target.data('isSiteCluster')) {
        const siteName = target.data('siteName') as string;
        if (siteName) {
          callbacksRef.current.onDrillSiteCluster(siteName);
        }
        return;
      }
      callbacksRef.current.onSelectNode(target.id());
    });

    cy.on('dbltap', 'node', (evt) => {
      const target = evt.target;
      if (target.data('isSiteGroup')) {
        const siteName = target.data('siteName') as string;
        if (siteName) {
          callbacksRef.current.onSelectSiteGroup(siteName);
        }
        return;
      }
      if (target.data('isSiteCluster')) {
        const siteName = target.data('siteName') as string;
        if (siteName) {
          callbacksRef.current.onDrillSiteCluster(siteName);
        }
        return;
      }
      const node = nodeMapRef.current.get(target.id());
      if (node?.isManaged && isManagedNodeId(node.id)) {
        navigateTo(hrefFor.device(node.id));
      } else if (node?.host) {
        navigateTo(hrefFor.ip(node.host));
      }
    });

    cy.on('tap', 'edge', (evt) => {
      callbacksRef.current.onSelectEdge(evt.target.id());
    });

    cy.on('tap', (evt) => {
      if (evt.target === cy) {
        callbacksRef.current.onClearSelection();
      }
    });

    cy.on('dragfree', 'node', (evt) => {
      const n = evt.target;
      if (n.data('isSiteGroup')) return;
      const p = n.position();
      callbacksRef.current.onNodeDragged(n.id(), {
        x: Math.round(p.x),
        y: Math.round(p.y)
      });
    });

    cy.on('zoom', () => {
      const zoomed = cy.zoom() >= 1.15;
      if (zoomed !== isZoomedInRef.current) {
        isZoomedInRef.current = zoomed;
        if (zoomed) {
          cy.edges().addClass('port-detail');
        } else {
          cy.edges().removeClass('port-detail');
        }
      }
    });

    cyRef.current = cy;
    didInitialFitRef.current = false;

    return () => {
      cy.destroy();
      cyRef.current = null;
    };
  }, []);

  // Synchronize elements & trace highlights into Cytoscape
  useEffect(() => {
    const cy = cyRef.current;
    if (!cy) return;

    cy.batch(() => {
      cy.elements().remove();
      cy.add(elements);
      if (isZoomedInRef.current) {
        cy.edges().addClass('port-detail');
      }

      if (activePath && activePathNodeIds.size > 0) {
        cy.nodes().forEach((n) => {
          if (n.data('isSiteGroup')) return;
          if (activePathNodeIds.has(n.id())) {
            n.addClass('traced');
          } else {
            n.addClass('dimmed');
          }
        });
        cy.edges().forEach((e) => {
          if (activePathEdgeIds.has(e.id())) {
            e.addClass('traced');
            const hop = activePath.hops.find((h) => h.edgeId === e.id());
            if (hop?.vlanMismatch) e.addClass('traced-mismatch');
          } else {
            e.addClass('dimmed');
          }
        });
      }

      if (selectedNodeId) {
        cy.getElementById(selectedNodeId).select();
      } else if (selectedEdgeId) {
        cy.getElementById(selectedEdgeId).select();
      }
    });

    if (!didInitialFitRef.current && elements.length > 0) {
      didInitialFitRef.current = true;
      cy.fit(undefined, 36);
    }
  }, [elements, activePath, activePathNodeIds, activePathEdgeIds, selectedNodeId, selectedEdgeId]);

  // Center on traced path when a new trace completes
  useEffect(() => {
    const cy = cyRef.current;
    if (!cy || !activePath || activePathNodeIds.size === 0) return;
    const tracedEles = cy.elements('.traced');
    if (tracedEles.length > 0) {
      cy.animate({ fit: { eles: tracedEles, padding: 64 } }, { duration: 300 });
    }
  }, [activePath, activePathNodeIds]);

  return (
    <div class="card relative overflow-hidden p-0">
      <div
        ref={containerRef}
        class="w-full h-[calc(100vh-14rem)] min-h-[540px] bg-slate-950"
      />

      {/* Floating Zoom / Layout Controls */}
      <div class="absolute top-3 right-3 z-20 flex flex-wrap items-center gap-1 rounded-lg border border-slate-700/80 bg-slate-900/90 p-1 backdrop-blur-sm">
        <Button variant="ghost" size="sm" onClick={() => zoomBy(1.25)} title="Zoom in" class="font-mono px-2">
          +
        </Button>
        <Button variant="ghost" size="sm" onClick={() => zoomBy(0.8)} title="Zoom out" class="font-mono px-2">
          −
        </Button>
        <Button variant="ghost" size="sm" onClick={fitView} title="Fit to screen">
          Fit
        </Button>
        <Button variant="ghost" size="sm" onClick={runForceLayout} title="Run force-directed layout">
          Auto
        </Button>
        <Button variant="ghost" size="sm" onClick={onResetLayout} title="Reset saved positions">
          Reset
        </Button>
        <Button
          variant="primary"
          size="sm"
          loading={savingLayout}
          onClick={() => void onSaveLayout()}
          title="Save node positions"
        >
          Save Layout
        </Button>
      </div>

      {/* Bottom Cabling Legend */}
      <div class="absolute bottom-3 left-3 z-20 flex flex-wrap items-center gap-3 rounded-lg border border-slate-800 bg-slate-900/90 px-3 py-1.5 text-[10px] font-mono text-slate-300 backdrop-blur-sm">
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 h-0.5 bg-sky-400" /> Copper
        </span>
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 h-1 bg-cyan-400 rounded" /> Fiber
        </span>
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 h-1 bg-indigo-400 rounded" /> LAG
        </span>
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 border-t-2 border-dashed border-purple-400" /> Virtual
        </span>
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 border-t-2 border-dotted border-emerald-400" /> Wireless
        </span>
        <span class="inline-flex items-center gap-1.5">
          <span class="w-4 border-t-2 border-dashed border-rose-500" /> Down / Mismatch
        </span>
        <span class="text-slate-500">Zoom in for port↔port labels</span>
      </div>

      {nodeCount === 0 && (
        <div class="absolute inset-0 flex items-center justify-center pointer-events-none">
          <EmptyState
            icon="topology"
            title="No topology nodes match the active filters"
            description="Adjust the site, VLAN, or link filters to view matching devices."
            compact
          />
        </div>
      )}
    </div>
  );
}
