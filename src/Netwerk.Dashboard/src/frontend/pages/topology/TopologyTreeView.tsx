import { useMemo, useState } from 'preact/hooks';
import { DeviceIcon, getLocationMeta, HierarchyIcon, LocationIcon } from '../../components/DeviceIcon';
import { Badge, Button, EmptyState, EntityLink, TrafficCell } from '../../components/ui';
import { hrefFor } from '../../router';
import type { HierarchyOverview, TopologyNode } from '../../types';
import { isManagedNodeId } from '../../utils/format';

export interface TopologyTreeViewProps {
  hierarchy: HierarchyOverview;
  nodes: TopologyNode[];
  activeSite: string;
  activeVlan: number | null;
}

export function TopologyTreeView({
  hierarchy,
  nodes,
  activeSite,
  activeVlan
}: TopologyTreeViewProps) {
  const [expandedDevices, setExpandedDevices] = useState<Record<string, boolean>>({});

  const treeLocations = useMemo(() => {
    return hierarchy.locations
      .filter((l) => !activeSite || l.name.toLowerCase() === activeSite.toLowerCase())
      .map((loc) => {
        const devices = nodes.filter((n) => {
          if (!n.isManaged) return false;
          if ((n.site || 'default').toLowerCase() !== loc.name.toLowerCase()) return false;
          if (activeVlan != null && !n.vlanIds.includes(activeVlan)) return false;
          return true;
        });
        return { loc, devices };
      })
      .filter((entry) => entry.devices.length > 0 || !activeVlan);
  }, [hierarchy.locations, nodes, activeSite, activeVlan]);

  if (treeLocations.length === 0) {
    return (
      <div class="card">
        <EmptyState
          icon="locations"
          title="No locations or devices match the active Site / VLAN filter"
          description="Clear or adjust the site or VLAN filter above to view the hierarchy tree."
        />
      </div>
    );
  }

  return (
    <div class="space-y-4">
      {treeLocations.map(({ loc, devices }) => (
        <div key={loc.name} class="card p-4 space-y-3">
          <div class="flex flex-wrap items-center justify-between gap-2 pb-2 border-b border-slate-800">
            <EntityLink
              href={hrefFor.location(loc.name)}
              class="flex items-center gap-2.5 text-base font-semibold text-slate-100 hover:text-sky-300"
            >
              <LocationIcon type={loc.locationType} size={22} />
              <span>{loc.name}</span>
              <span
                class={`px-2 py-0.5 rounded-full text-[10px] uppercase border ${getLocationMeta(loc.locationType).badgeClass}`}
              >
                {loc.locationType}
              </span>
            </EntityLink>
            <div class="text-xs text-slate-400 tabular-nums">
              {devices.length} devices · {loc.interfaceCount} interfaces · {loc.vlanCount} VLANs · {loc.ipCount} IPs
            </div>
          </div>

          <div class="pl-4 border-l-2 border-slate-800 space-y-3">
            {devices.length === 0 ? (
              <div class="text-xs text-slate-500">No managed devices matching filter in this location.</div>
            ) : (
              devices.map((dev) => {
                const allDevIfs = hierarchy.interfaces.filter((i) => {
                  if (i.deviceId !== dev.id) return false;
                  if (activeVlan != null) {
                    const hasV =
                      i.pvid === activeVlan ||
                      i.taggedVlans.includes(activeVlan) ||
                      i.untaggedVlans.includes(activeVlan);
                    if (!hasV && !i.isBridge) return false;
                  }
                  return true;
                });
                const bridges = allDevIfs.filter((i) => i.isBridge);
                const standaloneIfs = allDevIfs.filter((i) => !i.isBridge && !i.bridgeName);
                const isExpanded = !!expandedDevices[dev.id];
                const shownStandalone = isExpanded ? standaloneIfs : standaloneIfs.slice(0, 12);
                const hiddenCount = standaloneIfs.length - shownStandalone.length;

                return (
                  <div key={dev.id} class="space-y-2">
                    <div class="flex flex-wrap items-center gap-2">
                      <DeviceIcon
                        hint={{
                          name: dev.label,
                          model: dev.model,
                          vendorProfile: dev.vendorProfile,
                          interfaceCount: dev.interfaceCount,
                          isManaged: true
                        }}
                        size={18}
                      />
                      <EntityLink href={hrefFor.device(dev.id)} class="font-semibold text-slate-100 hover:text-sky-300 text-sm">
                        {dev.label}
                      </EntityLink>
                      <EntityLink href={hrefFor.ip(dev.host)} class="font-mono text-xs text-sky-300 hover:underline">
                        {dev.host}
                      </EntityLink>
                      {dev.model && <span class="text-xs text-slate-500">({dev.model})</span>}
                      <Badge variant={dev.isOnline ? 'success' : 'danger'} size="xs" dot>
                        {dev.isOnline ? 'Online' : 'Offline'}
                      </Badge>
                    </div>

                    <div class="pl-6 border-l border-slate-800 space-y-2 text-xs">
                      {bridges.map((br) => {
                        const members = allDevIfs.filter(
                          (m) => !m.isBridge && m.bridgeName?.toLowerCase() === br.name.toLowerCase()
                        );
                        return (
                          <div key={br.name} class="space-y-1.5">
                            <div class="flex flex-wrap items-center gap-2">
                              <HierarchyIcon kind="bridge" size={15} />
                              <EntityLink
                                href={hrefFor.interface(dev.id, br.name)}
                                class="font-mono font-semibold text-indigo-300 hover:underline"
                              >
                                {br.name}
                              </EntityLink>
                              {br.ipAddresses.map((ip) => (
                                <EntityLink key={ip} href={hrefFor.ip(ip)}>
                                  <Badge variant="success" size="xs" class="font-mono hover:brightness-110">
                                    <HierarchyIcon kind="ip" size={11} /> {ip}
                                  </Badge>
                                </EntityLink>
                              ))}
                            </div>
                            {members.length > 0 && (
                              <div class="pl-5 border-l border-slate-800/80 space-y-1">
                                {members.map((m) => (
                                  <div key={m.name} class="flex flex-wrap items-center gap-2">
                                    <HierarchyIcon kind="interface" size={14} />
                                    <EntityLink
                                      href={hrefFor.interface(dev.id, m.name)}
                                      class="font-mono text-sky-300 hover:underline"
                                    >
                                      {m.name}
                                    </EntityLink>
                                    {m.pvid && (
                                      <EntityLink href={hrefFor.vlan(m.pvid)}>
                                        <Badge variant="subnet" size="xs" class="font-mono hover:brightness-110">
                                          U:{m.pvid}
                                        </Badge>
                                      </EntityLink>
                                    )}
                                    {m.taggedVlans.map((v) => (
                                      <EntityLink key={v} href={hrefFor.vlan(v)}>
                                        <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                                          T:{v}
                                        </Badge>
                                      </EntityLink>
                                    ))}
                                    {(m.rxBps != null || m.txBps != null) && (
                                      <TrafficCell rxBps={m.rxBps} txBps={m.txBps} compact />
                                    )}
                                    {m.connectedToLabel && (
                                      <span class="font-mono text-[10px] text-amber-300">
                                        →{' '}
                                        {isManagedNodeId(m.connectedToDeviceId) && m.connectedToInterface ? (
                                          <EntityLink
                                            href={hrefFor.interface(m.connectedToDeviceId!, m.connectedToInterface)}
                                            class="hover:underline"
                                          >
                                            {m.connectedToLabel}:{m.connectedToInterface}
                                          </EntityLink>
                                        ) : (
                                          <span>
                                            {m.connectedToLabel}
                                            {m.connectedToInterface ? `:${m.connectedToInterface}` : ''}
                                          </span>
                                        )}
                                      </span>
                                    )}
                                  </div>
                                ))}
                              </div>
                            )}
                          </div>
                        );
                      })}

                      {shownStandalone.map((iface) => (
                        <div key={iface.name} class="flex flex-wrap items-center gap-2">
                          <HierarchyIcon kind="interface" size={14} />
                          <EntityLink
                            href={hrefFor.interface(dev.id, iface.name)}
                            class="font-mono text-sky-300 hover:underline"
                          >
                            {iface.name}
                          </EntityLink>
                          {iface.pvid && (
                            <EntityLink href={hrefFor.vlan(iface.pvid)}>
                              <Badge variant="subnet" size="xs" class="font-mono hover:brightness-110">
                                U:{iface.pvid}
                              </Badge>
                            </EntityLink>
                          )}
                          {iface.taggedVlans.map((v) => (
                            <EntityLink key={v} href={hrefFor.vlan(v)}>
                              <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                                T:{v}
                              </Badge>
                            </EntityLink>
                          ))}
                          {iface.ipAddresses.map((ip) => (
                            <EntityLink key={ip} href={hrefFor.ip(ip)}>
                              <Badge variant="success" size="xs" class="font-mono hover:brightness-110">
                                {ip}
                              </Badge>
                            </EntityLink>
                          ))}
                          {(iface.rxBps != null || iface.txBps != null) && (
                            <TrafficCell rxBps={iface.rxBps} txBps={iface.txBps} compact />
                          )}
                          {iface.connectedToLabel && (
                            <span class="font-mono text-[10px] text-amber-300">
                              →{' '}
                              {isManagedNodeId(iface.connectedToDeviceId) && iface.connectedToInterface ? (
                                <EntityLink
                                  href={hrefFor.interface(iface.connectedToDeviceId!, iface.connectedToInterface)}
                                  class="hover:underline"
                                >
                                  {iface.connectedToLabel}:{iface.connectedToInterface}
                                </EntityLink>
                              ) : (
                                <span>
                                  {iface.connectedToLabel}
                                  {iface.connectedToInterface ? `:${iface.connectedToInterface}` : ''}
                                </span>
                              )}
                            </span>
                          )}
                        </div>
                      ))}

                      {hiddenCount > 0 && (
                        <Button
                          variant="ghost"
                          size="sm"
                          onClick={() => setExpandedDevices((prev) => ({ ...prev, [dev.id]: true }))}
                          class="font-mono text-sky-400 hover:text-sky-300 px-1 py-0.5"
                        >
                          +{hiddenCount} more interface{hiddenCount === 1 ? '' : 's'}…
                        </Button>
                      )}
                      {isExpanded && standaloneIfs.length > 12 && (
                        <Button
                          variant="ghost"
                          size="sm"
                          onClick={() => setExpandedDevices((prev) => ({ ...prev, [dev.id]: false }))}
                          class="font-mono text-slate-400 hover:text-slate-300 px-1 py-0.5"
                        >
                          Show fewer interfaces
                        </Button>
                      )}
                    </div>
                  </div>
                );
              })
            )}
          </div>
        </div>
      ))}
    </div>
  );
}
