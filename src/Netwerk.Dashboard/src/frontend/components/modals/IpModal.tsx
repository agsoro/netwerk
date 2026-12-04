import { useEffect, useState } from 'preact/hooks';
import { api } from '../../api';
import { EntityLink, hrefFor } from '../../router';
import type { HierarchyOverview } from '../../types';
import { Badge, EmptyState, LoadingState, Modal } from '../ui';

export interface IpModalProps {
  ip: string;
  onClose: () => void;
}

export function IpModal({ ip, onClose }: IpModalProps) {
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    setHierarchy(null);
    api
      .get<HierarchyOverview>(`/hierarchy?q=${encodeURIComponent(ip)}&pageSize=100`)
      .then((hier) => setHierarchy(hier))
      .catch(() => setHierarchy(null))
      .finally(() => setLoading(false));
  }, [ip]);

  if (loading && !hierarchy) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title={ip}>
        <LoadingState label="Loading IP details..." />
      </Modal>
    );
  }

  const ipRec = (hierarchy?.ips ?? []).find((i) => i.ipAddress.toLowerCase() === ip.toLowerCase());

  return (
    <Modal
      open
      onClose={onClose}
      size="xl"
      layer="base"
      breadcrumb={
        <div class="flex flex-wrap items-center gap-1.5">
          {ipRec?.site && (
            <>
              <EntityLink href={hrefFor.location(ipRec.site)} class="text-sky-300 hover:underline">
                {ipRec.site}
              </EntityLink>
              <span>›</span>
            </>
          )}
          {ipRec?.deviceId && (
            <>
              <EntityLink href={hrefFor.device(ipRec.deviceId)} class="text-sky-300 hover:underline">
                {ipRec.deviceName}
              </EntityLink>
              <span>›</span>
            </>
          )}
          {ipRec?.deviceId && ipRec.interfaceName && (
            <>
              <EntityLink
                href={hrefFor.interface(ipRec.deviceId, ipRec.interfaceName)}
                class="text-sky-300 hover:underline font-mono"
              >
                {ipRec.interfaceName}
              </EntityLink>
              <span>›</span>
            </>
          )}
          <span class="text-slate-100 font-mono">{ip}</span>
        </div>
      }
      title={<span class="text-lg font-bold font-mono text-slate-100">{ip}</span>}
      headerActions={
        <EntityLink href={hrefFor.topology({ traceFrom: ipRec?.deviceId ?? ip })} class="btn-secondary text-[11px] px-2.5 py-1">
          Trace Path
        </EntityLink>
      }
    >
      <div class="space-y-4 text-xs">
        {!ipRec ? (
          <EmptyState icon="networks" title={`No inventory or ARP record found for ${ip}.`} compact />
        ) : (
          <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-3">
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">Device / Endpoint</div>
              <div class="mt-1">
                {ipRec.deviceId ? (
                  <EntityLink href={hrefFor.device(ipRec.deviceId)} class="text-sky-300 hover:underline font-medium">
                    {ipRec.deviceName}
                  </EntityLink>
                ) : (
                  <span class="text-slate-200">{ipRec.deviceName}</span>
                )}
              </div>
            </div>
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">Location</div>
              <EntityLink href={hrefFor.location(ipRec.site)} class="text-sky-300 hover:underline mt-1 block">
                {ipRec.site}
              </EntityLink>
            </div>
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">Subnet</div>
              <div class="mt-1 font-mono">
                {ipRec.networkCidr ? (
                  <EntityLink href={hrefFor.network(ipRec.networkCidr)}>
                    <Badge variant="subnet" size="xs" class="font-mono">
                      {ipRec.networkCidr}
                    </Badge>
                  </EntityLink>
                ) : (
                  '—'
                )}
              </div>
            </div>
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">VLAN</div>
              <div class="mt-1 font-mono">
                {ipRec.vlanId ? (
                  <EntityLink href={hrefFor.vlan(ipRec.vlanId)}>
                    <Badge variant="vlan" size="xs" class="font-mono">
                      VLAN {ipRec.vlanId}
                      {ipRec.vlanName ? ` — ${ipRec.vlanName}` : ''}
                    </Badge>
                  </EntityLink>
                ) : (
                  '—'
                )}
              </div>
            </div>
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">Interface / Bridge</div>
              <div class="mt-1 font-mono">
                {ipRec.deviceId && ipRec.interfaceName ? (
                  <EntityLink
                    href={hrefFor.interface(ipRec.deviceId, ipRec.interfaceName)}
                    class="text-sky-300 hover:underline"
                  >
                    {ipRec.interfaceName}
                  </EntityLink>
                ) : (
                  <span class="text-slate-300">{ipRec.interfaceName ?? '—'}</span>
                )}
              </div>
            </div>
            <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
              <div class="text-slate-500">MAC Addresses ({ipRec.macAddresses.length})</div>
              <div class="mt-1 font-mono text-slate-200 break-all">
                {ipRec.macAddresses.join(', ') || '—'}
              </div>
            </div>
          </div>
        )}
      </div>
    </Modal>
  );
}
