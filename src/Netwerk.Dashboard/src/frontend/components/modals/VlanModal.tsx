import { useEffect, useState } from 'preact/hooks';
import { api } from '../../api';
import { EntityLink, hrefFor } from '../../router';
import type { HierarchyInterface, HierarchyOverview, NetworksOverview } from '../../types';
import { VlanFilterBadges } from '../VlanFilterBadges';
import { Badge, LoadingState, Modal } from '../ui';

export interface VlanModalProps {
  vlanId: number;
  onClose: () => void;
}

export function VlanModal({ vlanId, onClose }: VlanModalProps) {
  const [networks, setNetworks] = useState<NetworksOverview | null>(null);
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    setNetworks(null);
    setHierarchy(null);

    Promise.all([
      api.get<NetworksOverview>('/networks').catch(() => null),
      api.get<HierarchyOverview>(`/hierarchy?vlan=${vlanId}&pageSize=500`).catch(() => null)
    ])
      .then(([nets, hier]) => {
        setNetworks(nets);
        setHierarchy(hier);
      })
      .finally(() => setLoading(false));
  }, [vlanId]);

  if (loading && !networks && !hierarchy) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title={`VLAN ${vlanId}`}>
        <LoadingState label="Loading VLAN details..." />
      </Modal>
    );
  }

  const vlan = networks?.vlans.find((v) => v.vlanId === vlanId);
  const linkedNets = (networks?.networks ?? []).filter((n) => n.vlanId === vlanId);
  const linkedIps = (hierarchy?.ips ?? []).filter((ip) => ip.vlanId === vlanId);
  const ifaceLookup = new Map<string, HierarchyInterface>();
  for (const i of hierarchy?.interfaces ?? []) {
    ifaceLookup.set(`${i.deviceId}:${i.name.toLowerCase()}`, i);
  }

  return (
    <Modal
      open
      onClose={onClose}
      size="xl"
      layer="base"
      breadcrumb={
        <div class="flex items-center gap-1.5">
          <EntityLink href={hrefFor.vlans()} class="hover:text-sky-400">VLANs</EntityLink>
          <span>›</span>
          <span class="text-slate-200 font-mono">VLAN {vlanId}</span>
        </div>
      }
      title={
        <span class="flex items-center gap-2 flex-wrap">
          <Badge variant="vlan" size="sm" class="font-mono">
            VLAN {vlanId}
          </Badge>
          {vlan?.vlanName && vlan.vlanName !== `VLAN ${vlanId}` && (
            <span class="text-lg font-bold text-slate-100">{vlan.vlanName}</span>
          )}
        </span>
      }
      headerActions={
        <EntityLink href={hrefFor.topology({ vlan: String(vlanId) })} class="btn-secondary text-[11px] px-2.5 py-1">
          View in Topology
        </EntityLink>
      }
    >
      <div class="space-y-5 text-xs">
        <div class="grid grid-cols-2 sm:grid-cols-4 gap-3">
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Devices</div>
            <div class="text-lg font-bold text-slate-100 tabular">{vlan?.deviceCount ?? 0}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Ports / Interfaces</div>
            <div class="text-lg font-bold text-slate-100 tabular">{vlan?.portCount ?? 0}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Subnets</div>
            <div class="text-lg font-bold text-cyan-300 tabular">{linkedNets.length}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">IPs in VLAN</div>
            <div class="text-lg font-bold text-emerald-300 tabular">{linkedIps.length}</div>
          </div>
        </div>

        {linkedNets.length > 0 && (
          <div class="space-y-2">
            <h4 class="font-semibold text-slate-300">Linked Subnets</h4>
            <div class="flex flex-wrap gap-2">
              {linkedNets.map((n) => (
                <EntityLink
                  key={n.cidr}
                  href={hrefFor.network(n.cidr)}
                  class="px-3 py-1.5 rounded-lg bg-slate-950 border border-cyan-500/30 hover:border-cyan-400 font-mono text-cyan-300"
                >
                  {n.cidr} <span class="text-slate-400 font-sans ml-1">({n.activeHostCount} hosts)</span>
                </EntityLink>
              ))}
            </div>
          </div>
        )}

        <div class="space-y-2">
          <h4 class="font-semibold text-slate-300">Port Memberships ({(vlan?.memberships ?? []).length})</h4>
          <div class="overflow-x-auto rounded-xl border border-slate-800">
            <table class="w-full text-left text-xs">
              <thead class="table-head">
                <tr>
                  <th class="px-3 py-2.5">Device / Site</th>
                  <th class="px-3 py-2.5">Bridge</th>
                  <th class="px-3 py-2.5">Interface</th>
                  <th class="px-3 py-2.5">Status / Speed</th>
                  <th class="px-3 py-2.5">Mode / Tagging</th>
                  <th class="px-3 py-2.5">Neighbor</th>
                  <th class="px-3 py-2.5">Filter Rules</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800">
                {(vlan?.memberships ?? []).map((m, idx) => {
                  const hi = ifaceLookup.get(`${m.deviceId}:${m.interfaceName.toLowerCase()}`);
                  return (
                    <tr key={idx} class="hover:bg-slate-900/60">
                      <td class="px-3 py-2">
                        <EntityLink href={hrefFor.device(m.deviceId)} class="text-sky-300 hover:underline font-medium block">
                          {m.deviceName}
                        </EntityLink>
                        {hi?.site && (
                          <EntityLink href={hrefFor.location(hi.site)} class="text-[10px] text-slate-500 hover:text-sky-300">
                            {hi.site}
                          </EntityLink>
                        )}
                      </td>
                      <td class="px-3 py-2 font-mono text-indigo-300">
                        {hi?.bridgeName ? (
                          <EntityLink href={hrefFor.interface(m.deviceId, hi.bridgeName)} class="hover:underline">
                            {hi.bridgeName}
                          </EntityLink>
                        ) : hi?.isBridge ? (
                          <Badge variant="vlan" size="xs">BRIDGE</Badge>
                        ) : (
                          <span class="text-slate-600">—</span>
                        )}
                      </td>
                      <td class="px-3 py-2 font-mono">
                        <EntityLink
                          href={hrefFor.interface(m.deviceId, m.interfaceName)}
                          class="text-slate-200 hover:text-sky-300 hover:underline"
                        >
                          {m.interfaceName}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2">
                        {hi ? (
                          <>
                            <Badge variant={hi.operStatus === 'up' ? 'success' : 'neutral'} size="xs">
                              {hi.operStatus}
                            </Badge>
                            {hi.speedMbps > 0 && <span class="text-slate-400 ml-1 tabular">{hi.speedMbps}M</span>}
                          </>
                        ) : (
                          <span class="text-slate-600">—</span>
                        )}
                      </td>
                      <td class="px-3 py-2">
                        <span class="uppercase text-[10px] text-slate-400 mr-1.5">{m.mode}</span>
                        <Badge variant={m.isTagged ? 'vlan' : 'success'} size="xs">
                          {m.isTagged ? 'Tagged' : m.isPvid ? 'Untagged (PVID)' : 'Untagged'}
                        </Badge>
                      </td>
                      <td class="px-3 py-2">
                        {hi?.connectedToLabel ? (
                          <div class="flex flex-wrap items-center gap-1">
                            {hi.connectedToDeviceId ? (
                              <EntityLink href={hrefFor.device(hi.connectedToDeviceId)} class="text-amber-300 hover:underline">
                                {hi.connectedToLabel}
                              </EntityLink>
                            ) : (
                              <span class="text-slate-300">{hi.connectedToLabel}</span>
                            )}
                            {hi.connectedToInterface &&
                              (hi.connectedToDeviceId ? (
                                <EntityLink
                                  href={hrefFor.interface(hi.connectedToDeviceId, hi.connectedToInterface)}
                                  class="font-mono text-sky-300 hover:underline"
                                >
                                  ({hi.connectedToInterface})
                                </EntityLink>
                              ) : (
                                <span class="font-mono text-slate-400">({hi.connectedToInterface})</span>
                              ))}
                          </div>
                        ) : (
                          <span class="text-slate-600">—</span>
                        )}
                      </td>
                      <td class="px-3 py-2">
                        <VlanFilterBadges frameTypes={m.frameTypes} ingressFiltering={m.ingressFiltering} />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>

        {linkedIps.length > 0 && (
          <div class="space-y-2">
            <h4 class="font-semibold text-slate-300">IPs in VLAN {vlanId} ({linkedIps.length})</h4>
            <div class="overflow-x-auto rounded-xl border border-slate-800">
              <table class="w-full text-left text-xs">
                <thead class="table-head">
                  <tr>
                    <th class="px-3 py-2.5">IP Address</th>
                    <th class="px-3 py-2.5">Device / Endpoint</th>
                    <th class="px-3 py-2.5">Location</th>
                    <th class="px-3 py-2.5">Interface</th>
                    <th class="px-3 py-2.5">MAC(s)</th>
                  </tr>
                </thead>
                <tbody class="divide-y divide-slate-800">
                  {linkedIps.map((ip) => (
                    <tr key={`${ip.ipAddress}-${ip.deviceId ?? ''}`} class="hover:bg-slate-900/60">
                      <td class="px-3 py-2 font-mono">
                        <EntityLink href={hrefFor.ip(ip.ipAddress)} class="text-sky-300 hover:underline">
                          {ip.ipAddress}
                          {ip.prefixLength ? `/${ip.prefixLength}` : ''}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2">
                        {ip.deviceId ? (
                          <EntityLink href={hrefFor.device(ip.deviceId)} class="text-slate-100 hover:text-sky-300 hover:underline font-medium">
                            {ip.deviceName}
                          </EntityLink>
                        ) : (
                          <span class="text-slate-300">{ip.deviceName}</span>
                        )}
                      </td>
                      <td class="px-3 py-2">
                        <EntityLink href={hrefFor.location(ip.site)} class="text-slate-400 hover:text-sky-300">
                          {ip.site}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2 font-mono">
                        {ip.deviceId && ip.interfaceName ? (
                          <EntityLink
                            href={hrefFor.interface(ip.deviceId, ip.interfaceName)}
                            class="text-slate-300 hover:text-sky-300 hover:underline"
                          >
                            {ip.interfaceName}
                          </EntityLink>
                        ) : (
                          <span class="text-slate-500">{ip.interfaceName ?? '—'}</span>
                        )}
                      </td>
                      <td class="px-3 py-2 font-mono text-slate-400">{ip.macAddresses.join(', ') || '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </Modal>
  );
}
