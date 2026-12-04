import { useEffect, useState } from 'preact/hooks';
import { api } from '../../api';
import { EntityLink, hrefFor } from '../../router';
import type { HierarchyOverview, NetworksOverview } from '../../types';
import { Badge, LoadingState, Modal } from '../ui';

export interface NetworkModalProps {
  cidr: string;
  onClose: () => void;
}

export function NetworkModal({ cidr, onClose }: NetworkModalProps) {
  const [networks, setNetworks] = useState<NetworksOverview | null>(null);
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    setNetworks(null);
    setHierarchy(null);

    Promise.all([
      api.get<NetworksOverview>('/networks').catch(() => null),
      api.get<HierarchyOverview>(`/hierarchy?q=${encodeURIComponent(cidr)}&pageSize=500`).catch(() => null)
    ])
      .then(([nets, hier]) => {
        setNetworks(nets);
        setHierarchy(hier);
      })
      .finally(() => setLoading(false));
  }, [cidr]);

  if (loading && !networks && !hierarchy) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title={cidr}>
        <LoadingState label="Loading subnet details..." />
      </Modal>
    );
  }

  const net = networks?.networks.find((n) => n.cidr.toLowerCase() === cidr.toLowerCase());
  const subnetIps = (hierarchy?.ips ?? []).filter((ip) => ip.networkCidr?.toLowerCase() === cidr.toLowerCase());

  return (
    <Modal
      open
      onClose={onClose}
      size="xl"
      layer="base"
      breadcrumb={
        <div class="flex items-center gap-1.5">
          <EntityLink href={hrefFor.networks()} class="hover:text-sky-400">Networks &amp; IPs</EntityLink>
          <span>›</span>
          <span class="text-slate-200 font-mono">{cidr}</span>
        </div>
      }
      title={
        <span class="flex items-center gap-2 flex-wrap font-mono">
          <Badge variant="subnet" size="sm" class="font-mono">
            {cidr}
          </Badge>
          {net?.name && net.name !== cidr && (
            <span class="text-base font-sans font-normal text-slate-400">— {net.name}</span>
          )}
        </span>
      }
    >
      <div class="space-y-5 text-xs">
        <div class="grid grid-cols-2 sm:grid-cols-4 gap-3">
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">VLAN</div>
            <div class="mt-1 font-mono">
              {net?.vlanId ? (
                <EntityLink href={hrefFor.vlan(net.vlanId)}>
                  <Badge variant="vlan" size="xs" class="font-mono">
                    VLAN {net.vlanId}
                  </Badge>
                </EntityLink>
              ) : (
                '—'
              )}
            </div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Gateways</div>
            <div class="mt-1 font-mono text-slate-200">{net?.gateways.join(', ') || '—'}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Devices</div>
            <div class="mt-1 text-slate-200">{net?.deviceNames.join(', ') || '—'}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Active IPs</div>
            <div class="mt-1 text-lg font-bold text-emerald-300 tabular">{subnetIps.length}</div>
          </div>
        </div>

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
              {subnetIps.map((ip) => (
                <tr key={ip.ipAddress} class="hover:bg-slate-900/60">
                  <td class="px-3 py-2 font-mono">
                    <EntityLink href={hrefFor.ip(ip.ipAddress)} class="text-sky-300 hover:underline">
                      {ip.ipAddress}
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
    </Modal>
  );
}
