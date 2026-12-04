import { DeviceFaceplate, formatPortSpeed } from '../../components/DeviceFaceplate';
import { DeviceIcon } from '../../components/DeviceIcon';
import { Badge, Button, EntityLink, NavIcon, TrafficCell } from '../../components/ui';
import { getUtilTextClass } from '../../design/tokens';
import { hrefFor } from '../../router';
import type { TopologyEdge, TopologyNode } from '../../types';
import { isManagedNodeId } from '../../utils/format';
import { isDownEdge, isManagedNode, normalizeCableType } from './topologyUtils';

export interface TopologyDetailDrawerProps {
  selectedNode: TopologyNode | null;
  selectedEdge: TopologyEdge | null;
  selectedFaceplatePort: string | null;
  onSelectFaceplatePort: (portName: string | null) => void;
  nodeMap: ReadonlyMap<string, TopologyNode>;
  canManage: boolean;
  onClose: () => void;
  onTraceFromNode: (node: TopologyNode) => void;
  onTraceToNode: (node: TopologyNode) => void;
  onRequestDeleteManualLink: (edge: TopologyEdge) => void;
}

export function TopologyDetailDrawer({
  selectedNode,
  selectedEdge,
  selectedFaceplatePort,
  onSelectFaceplatePort,
  nodeMap,
  canManage,
  onClose,
  onTraceFromNode,
  onTraceToNode,
  onRequestDeleteManualLink
}: TopologyDetailDrawerProps) {
  if (!selectedNode && !selectedEdge) return null;

  return (
    <div class="lg:col-span-4 card p-4 space-y-4 max-h-[calc(100vh-14rem)] min-h-[540px] overflow-y-auto">
      {/* NODE DETAILS DRAWER */}
      {selectedNode && (
        <>
          <div class="flex items-start justify-between gap-2 border-b border-slate-800 pb-3">
            <div class="flex items-center gap-2.5 min-w-0">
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
                <h3 class="text-sm font-semibold text-slate-100 truncate">{selectedNode.label}</h3>
                <div class="text-[11px] font-mono text-slate-400 truncate">
                  {selectedNode.host || 'No IP'} · {selectedNode.site || 'default'}
                </div>
              </div>
            </div>
            <Button variant="ghost" size="icon" onClick={onClose} aria-label="Close drawer">
              <NavIcon name="close" size={14} />
            </Button>
          </div>

          {/* Quick Actions: Trace From / Trace To / Open Device */}
          <div class="flex flex-wrap items-center gap-2">
            <Button
              variant="secondary"
              size="sm"
              onClick={() => onTraceFromNode(selectedNode)}
              class="border-cyan-500/50 bg-cyan-500/15 text-cyan-200 hover:bg-cyan-500/25"
            >
              Trace from here
            </Button>
            <Button
              variant="secondary"
              size="sm"
              onClick={() => onTraceToNode(selectedNode)}
              class="border-sky-500/50 bg-sky-500/15 text-sky-200 hover:bg-sky-500/25"
            >
              Trace to here
            </Button>
            {selectedNode.isManaged && isManagedNodeId(selectedNode.id) ? (
              <EntityLink
                href={hrefFor.device(selectedNode.id)}
                class="px-2.5 py-1 rounded-md border border-slate-700 bg-slate-800 hover:bg-slate-700 text-slate-100 text-[11px] font-medium"
              >
                Open Device →
              </EntityLink>
            ) : (
              selectedNode.host && (
                <EntityLink
                  href={hrefFor.ip(selectedNode.host)}
                  class="px-2.5 py-1 rounded-md border border-slate-700 bg-slate-800 hover:bg-slate-700 text-slate-100 text-[11px] font-medium"
                >
                  Inspect IP →
                </EntityLink>
              )
            )}
          </div>

          {/* Summary Metadata */}
          <div class="grid grid-cols-2 gap-2 text-xs bg-slate-950/70 rounded-lg p-2.5 border border-slate-800">
            <div>
              <div class="text-[10px] text-slate-500 uppercase mb-0.5">Status</div>
              <Badge variant={selectedNode.isOnline ? 'success' : 'danger'} size="xs" dot>
                {selectedNode.isOnline ? 'Online' : 'Offline'}
              </Badge>
            </div>
            <div>
              <div class="text-[10px] text-slate-500 uppercase">Vendor / Model</div>
              <div class="text-slate-200 font-mono truncate">
                {selectedNode.model || selectedNode.vendorProfile || '—'}
              </div>
            </div>
            <div>
              <div class="text-[10px] text-slate-500 uppercase">Interfaces</div>
              <div class="text-slate-200 font-mono">
                {selectedNode.interfacesUp} / {selectedNode.interfaceCount} up
              </div>
            </div>
            <div>
              <div class="text-[10px] text-slate-500 uppercase">VLANs</div>
              <div class="text-slate-200 font-mono">{selectedNode.vlanIds.length}</div>
            </div>
          </div>

          {/* Interactive Vendor-Accurate Device Faceplate */}
          {selectedNode.ports.length > 0 && (
            <div class="space-y-2">
              <DeviceFaceplate
                deviceId={selectedNode.id}
                deviceName={selectedNode.label}
                vendorProfile={selectedNode.vendorProfile}
                model={selectedNode.model}
                ports={selectedNode.ports}
                selectedPort={selectedFaceplatePort}
                compact={true}
                onSelectPort={(portName) => onSelectFaceplatePort(portName)}
              />

              {/* Selected Faceplate Port Quick Inspector */}
              {selectedFaceplatePort &&
                (() => {
                  const port = selectedNode.ports.find(
                    (p) => p.name.toLowerCase() === selectedFaceplatePort.toLowerCase()
                  );
                  if (!port) return null;
                  return (
                    <div class="rounded-lg border border-amber-500/40 bg-slate-950 p-2.5 text-xs space-y-1.5">
                      <div class="flex items-center justify-between gap-2">
                        <span class="font-mono font-semibold text-amber-300">{port.name}</span>
                        {selectedNode.isManaged && isManagedNodeId(selectedNode.id) && (
                          <EntityLink
                            href={hrefFor.interface(selectedNode.id, port.name)}
                            class="text-[11px] text-sky-300 hover:underline"
                          >
                            Full Port Modal →
                          </EntityLink>
                        )}
                      </div>
                      <div class="flex flex-wrap items-center gap-2 text-[11px] font-mono text-slate-300">
                        <Badge
                          variant={port.operStatus.toLowerCase() === 'up' ? 'success' : 'danger'}
                          size="xs"
                          dot
                        >
                          {port.operStatus}
                        </Badge>
                        {port.speedMbps > 0 && <span>{formatPortSpeed(port.speedMbps)}</span>}
                        <span class="capitalize">{port.mode}</span>
                        {port.pvid != null && (
                          <Badge variant="subnet" size="xs" class="font-mono">
                            PVID {port.pvid}
                          </Badge>
                        )}
                        {(port.rxBps != null || port.txBps != null) && (
                          <TrafficCell rxBps={port.rxBps} txBps={port.txBps} compact />
                        )}
                      </div>
                      {port.taggedVlans.length > 0 && (
                        <div class="text-[10px] font-mono text-sky-300">
                          Tagged: {port.taggedVlans.join(', ')}
                        </div>
                      )}
                      {port.connectedToLabel && (
                        <div class="text-[11px] text-slate-300">
                          Peer:{' '}
                          {isManagedNodeId(port.connectedToNodeId) && port.connectedToInterface ? (
                            <EntityLink
                              href={hrefFor.interface(port.connectedToNodeId!, port.connectedToInterface)}
                              class="font-mono text-sky-300 hover:underline"
                            >
                              {port.connectedToLabel}:{port.connectedToInterface}
                            </EntityLink>
                          ) : (
                            <span class="font-mono text-amber-300">
                              {port.connectedToLabel}
                              {port.connectedToInterface ? `:${port.connectedToInterface}` : ''}
                            </span>
                          )}
                        </div>
                      )}
                    </div>
                  );
                })()}
            </div>
          )}

          {/* VLAN Badges */}
          {selectedNode.vlanIds.length > 0 && (
            <div class="space-y-1">
              <div class="text-[11px] font-semibold text-slate-400 uppercase">VLANs on Device</div>
              <div class="flex flex-wrap gap-1">
                {selectedNode.vlanIds.slice(0, 24).map((vid) => (
                  <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                    <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                      V{vid}
                    </Badge>
                  </EntityLink>
                ))}
                {selectedNode.vlanIds.length > 24 && (
                  <span class="text-[10px] text-slate-500">+{selectedNode.vlanIds.length - 24} more</span>
                )}
              </div>
            </div>
          )}
        </>
      )}

      {/* EDGE / LINK DETAILS DRAWER */}
      {selectedEdge &&
        (() => {
          const srcNode = nodeMap.get(selectedEdge.source);
          const dstNode = nodeMap.get(selectedEdge.target);
          const srcManaged = isManagedNode(srcNode, selectedEdge.source);
          const dstManaged = isManagedNode(dstNode, selectedEdge.target);
          const cableType = normalizeCableType(selectedEdge);
          const down = isDownEdge(selectedEdge);

          return (
            <>
              <div class="flex items-start justify-between gap-2 border-b border-slate-800 pb-3">
                <div class="min-w-0">
                  <h3 class="text-sm font-semibold text-slate-100">Link & Cabling Details</h3>
                  <div class="text-[11px] font-mono text-slate-400 uppercase">
                    {cableType} · {selectedEdge.protocol}
                    {selectedEdge.speedMbps ? ` · ${formatPortSpeed(selectedEdge.speedMbps)}` : ''}
                  </div>
                </div>
                <Button variant="ghost" size="icon" onClick={onClose} aria-label="Close drawer">
                  <NavIcon name="close" size={14} />
                </Button>
              </div>

              {/* Endpoints */}
              <div class="grid grid-cols-1 gap-2 text-xs">
                <div class="rounded-lg border border-slate-800 bg-slate-950 p-2.5">
                  <div class="text-[10px] text-slate-500 uppercase mb-0.5">Source Endpoint</div>
                  <div class="font-mono flex items-center justify-between gap-2">
                    {srcManaged ? (
                      <EntityLink
                        href={hrefFor.device(selectedEdge.source)}
                        class="text-slate-100 font-semibold hover:text-sky-300"
                      >
                        {srcNode?.label ?? selectedEdge.source}
                      </EntityLink>
                    ) : (
                      <span class="text-slate-200 font-semibold">{srcNode?.label ?? selectedEdge.source}</span>
                    )}
                    {srcManaged && selectedEdge.sourceInterface ? (
                      <EntityLink
                        href={hrefFor.interface(selectedEdge.source, selectedEdge.sourceInterface)}
                        class="text-amber-300 hover:underline"
                      >
                        {selectedEdge.sourceInterface}
                      </EntityLink>
                    ) : (
                      <span class="text-amber-300">{selectedEdge.sourceInterface || '—'}</span>
                    )}
                  </div>
                </div>

                <div class="rounded-lg border border-slate-800 bg-slate-950 p-2.5">
                  <div class="text-[10px] text-slate-500 uppercase mb-0.5">Target Endpoint</div>
                  <div class="font-mono flex items-center justify-between gap-2">
                    {dstManaged ? (
                      <EntityLink
                        href={hrefFor.device(selectedEdge.target)}
                        class="text-slate-100 font-semibold hover:text-sky-300"
                      >
                        {dstNode?.label ?? selectedEdge.target}
                      </EntityLink>
                    ) : (
                      <span class="text-slate-200 font-semibold">{dstNode?.label ?? selectedEdge.target}</span>
                    )}
                    {dstManaged && selectedEdge.targetInterface ? (
                      <EntityLink
                        href={hrefFor.interface(selectedEdge.target, selectedEdge.targetInterface)}
                        class="text-amber-300 hover:underline"
                      >
                        {selectedEdge.targetInterface}
                      </EntityLink>
                    ) : (
                      <span class="text-amber-300">{selectedEdge.targetInterface || '—'}</span>
                    )}
                  </div>
                </div>
              </div>

              {/* Cabling & Live Traffic Metrics */}
              <div class="grid grid-cols-2 gap-2 text-xs bg-slate-950/70 rounded-lg p-2.5 border border-slate-800">
                <div>
                  <div class="text-[10px] text-slate-500 uppercase mb-0.5">Oper Status</div>
                  <Badge variant={down ? 'danger' : 'success'} size="xs" dot class="font-mono">
                    {selectedEdge.operStatus || 'up'}
                  </Badge>
                </div>
                <div>
                  <div class="text-[10px] text-slate-500 uppercase">Speed / Cable</div>
                  <div class="font-mono text-slate-200">
                    {formatPortSpeed(selectedEdge.speedMbps) || '—'} · {cableType}
                  </div>
                </div>
                <div>
                  <div class="text-[10px] text-slate-500 uppercase">Live Rx / Tx</div>
                  <TrafficCell rxBps={selectedEdge.rxBps} txBps={selectedEdge.txBps} compact />
                </div>
                <div>
                  <div class="text-[10px] text-slate-500 uppercase">Utilization / Errors</div>
                  <div class="font-mono text-slate-200">
                    <span class={getUtilTextClass(selectedEdge.utilizationPercent)}>
                      {selectedEdge.utilizationPercent != null
                        ? `${selectedEdge.utilizationPercent.toFixed(1)}%`
                        : '—'}
                    </span>
                    {' · '}
                    <span class={(selectedEdge.errorCount ?? 0) > 0 ? 'text-rose-400' : 'text-slate-400'}>
                      {selectedEdge.errorCount ?? 0} err
                    </span>
                  </div>
                </div>
              </div>

              {/* Exact Side-by-Side VLAN Diff */}
              <div
                class={`rounded-lg border p-3 space-y-2 text-xs ${
                  selectedEdge.vlanMismatch
                    ? 'border-rose-500/60 bg-rose-950/25'
                    : 'border-slate-800 bg-slate-950/70'
                }`}
              >
                <div class="flex items-center justify-between gap-2">
                  <span class="font-semibold text-slate-200">
                    {selectedEdge.vlanMismatch ? '⚠ VLAN Mismatch Comparison' : 'VLAN Configuration'}
                  </span>
                  <span class="font-mono text-[10px] text-slate-400">
                    {selectedEdge.sourcePortMode ?? '?'} ↔ {selectedEdge.targetPortMode ?? '?'}
                  </span>
                </div>
                {selectedEdge.vlanMismatchReason && (
                  <div class="text-[11px] text-rose-300 font-medium">{selectedEdge.vlanMismatchReason}</div>
                )}
                <div class="grid grid-cols-2 gap-2 text-[11px] font-mono">
                  <div class="rounded bg-slate-900/90 p-2 border border-slate-800">
                    <div class="text-[10px] text-slate-400 mb-1 truncate">{srcNode?.label ?? 'Source'}</div>
                    <div>
                      PVID: <span class="text-cyan-300">{selectedEdge.sourcePvid ?? '—'}</span>
                    </div>
                    <div class="mt-0.5 text-sky-300 break-all">
                      Tagged: {(selectedEdge.sourceTaggedVlans ?? selectedEdge.sourceVlans).join(', ') || '—'}
                    </div>
                  </div>
                  <div class="rounded bg-slate-900/90 p-2 border border-slate-800">
                    <div class="text-[10px] text-slate-400 mb-1 truncate">{dstNode?.label ?? 'Target'}</div>
                    <div>
                      PVID: <span class="text-cyan-300">{selectedEdge.targetPvid ?? '—'}</span>
                    </div>
                    <div class="mt-0.5 text-sky-300 break-all">
                      Tagged: {(selectedEdge.targetTaggedVlans ?? selectedEdge.targetVlans).join(', ') || '—'}
                    </div>
                  </div>
                </div>
              </div>

              {/* Delete manual link (confirmed via ConfirmDialog) */}
              {canManage && selectedEdge.protocol.toLowerCase() === 'manual' && (
                <Button
                  variant="danger"
                  size="md"
                  onClick={() => onRequestDeleteManualLink(selectedEdge)}
                  class="w-full"
                >
                  <NavIcon name="trash" size={14} />
                  Delete Manual Link
                </Button>
              )}
            </>
          );
        })()}
    </div>
  );
}
