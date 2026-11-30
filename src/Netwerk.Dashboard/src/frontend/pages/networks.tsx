import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import { sseClient } from '../sse';
import type { DetectedNetwork, NetworksOverview } from '../types';

export function NetworksPage() {
  const [networks, setNetworks] = useState<DetectedNetwork[]>([]);
  const [vlanCount, setVlanCount] = useState(0);
  const [loading, setLoading] = useState(true);
  const [filter, setFilter] = useState('');
  const [expandedCidr, setExpandedCidr] = useState<string | null>(null);

  const load = () => {
    setLoading(true);
    api
      .get<NetworksOverview>('/networks')
      .then((res) => {
        setNetworks(res.networks ?? []);
        setVlanCount((res.vlans ?? []).length);
      })
      .catch(() => {})
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const q = filter.trim().toLowerCase();

  const filteredNetworks = networks.filter((n) => {
    if (!q) return true;
    return (
      n.cidr.toLowerCase().includes(q) ||
      n.name.toLowerCase().includes(q) ||
      (n.vlanId != null && String(n.vlanId).includes(q)) ||
      n.gateways.some((g) => g.toLowerCase().includes(q)) ||
      n.deviceNames.some((d) => d.toLowerCase().includes(q)) ||
      n.activeHosts.some((h) => h.toLowerCase().includes(q)) ||
      n.vlanMemberships.some(
        (m) => m.deviceName.toLowerCase().includes(q) || m.interfaceName.toLowerCase().includes(q)
      )
    );
  });

  return (
    <div class="space-y-6">
      <PageHeader
        title="Networks & IPs"
        subtitle="Auto-detected IPv4/IPv6 subnets from router/switch IP tables, SNMP IP-MIB, and fleet ARP."
        actions={
          <>
            <EntityLink href={hrefFor.vlans()} class="btn-secondary">
              VLANs ({vlanCount}) →
            </EntityLink>
            <button onClick={load} class="btn-secondary">Refresh</button>
          </>
        }
      />

      <div class="flex flex-wrap items-center justify-between gap-3">
        <input
          type="text"
          class="input-field max-w-md"
          placeholder="Filter by CIDR, VLAN ID, network name, gateway, host, device, or port..."
          value={filter}
          onInput={(e) => setFilter((e.target as HTMLInputElement).value)}
        />
        <span class="text-xs text-slate-400">
          {filteredNetworks.length} of {networks.length} subnet(s)
        </span>
      </div>

      {loading && networks.length === 0 ? (
        <div class="card p-8 text-center text-xs text-slate-400">Loading networks...</div>
      ) : filteredNetworks.length === 0 ? (
        <div class="card p-8 text-center text-xs text-slate-400">
          No IP networks detected yet. Add and poll a router or switch on the{' '}
          <EntityLink href={hrefFor.devices()} class="text-sky-400 hover:underline">Devices</EntityLink> page to discover subnets automatically.
        </div>
      ) : (
        <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {filteredNetworks.map((net) => {
            const isExpanded = expandedCidr === net.cidr;
            return (
              <div key={net.cidr} class="card p-4 space-y-3 hover:border-sky-500/30 transition-colors">
                <div class="flex flex-wrap items-start justify-between gap-2">
                  <div class="flex flex-wrap items-center gap-2">
                    <EntityLink
                      href={hrefFor.network(net.cidr)}
                      class="px-2.5 py-1 rounded-lg bg-emerald-500/15 border border-emerald-500/30 hover:bg-emerald-500/25 font-mono text-sm font-bold text-emerald-300"
                    >
                      {net.cidr}
                    </EntityLink>
                    {net.vlanId != null && (
                      <EntityLink
                        href={hrefFor.vlan(net.vlanId)}
                        class="px-2 py-0.5 rounded-lg bg-sky-500/20 border border-sky-500/30 hover:bg-sky-500/30 font-mono text-xs font-semibold text-sky-300"
                      >
                        VLAN {net.vlanId}
                      </EntityLink>
                    )}
                    <EntityLink href={hrefFor.network(net.cidr)} class="font-semibold text-slate-100 hover:text-sky-300 text-sm">
                      {net.name}
                    </EntityLink>
                  </div>
                  <span
                    class={`px-2 py-0.5 rounded text-[10px] uppercase font-semibold ${
                      net.source === 'device'
                        ? 'bg-indigo-500/20 text-indigo-300'
                        : 'bg-slate-800 text-slate-400'
                    }`}
                  >
                    {net.source === 'device' ? 'Router / Interface' : 'Inferred /24'}
                  </span>
                </div>

                <div class="grid grid-cols-2 sm:grid-cols-3 gap-2 text-xs">
                  <div class="p-2 rounded bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Gateway / IP</div>
                    <div class="font-mono text-slate-200 mt-0.5 truncate flex flex-wrap gap-1">
                      {net.gateways.length > 0
                        ? net.gateways.map((gw) => (
                            <EntityLink key={gw} href={hrefFor.ip(gw)} class="text-sky-300 hover:underline">
                              {gw}
                            </EntityLink>
                          ))
                        : '—'}
                    </div>
                  </div>
                  <div class="p-2 rounded bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Interfaces</div>
                    <div class="font-mono text-slate-200 mt-0.5 truncate">
                      {net.interfaces.length > 0 ? net.interfaces.join(', ') : '—'}
                    </div>
                  </div>
                  <div class="p-2 rounded bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Active Hosts</div>
                    <div class="font-semibold text-sky-300 mt-0.5">{net.activeHostCount} host(s)</div>
                  </div>
                </div>

                {net.activeHosts.length > 0 && (
                  <div class="space-y-1.5">
                    <button
                      class="text-xs text-sky-400 hover:underline"
                      onClick={() => setExpandedCidr(isExpanded ? null : net.cidr)}
                    >
                      {isExpanded ? 'Hide active hosts ▲' : `Show ${net.activeHosts.length} active host(s) ▼`}
                    </button>
                    {isExpanded && (
                      <div class="flex flex-wrap gap-1.5 pt-1">
                        {net.activeHosts.map((ip) => (
                          <EntityLink
                            key={ip}
                            href={hrefFor.ip(ip)}
                            class="px-2 py-0.5 rounded bg-slate-950 border border-slate-800 hover:border-sky-500 font-mono text-[11px] text-sky-300"
                          >
                            {ip}
                          </EntityLink>
                        ))}
                      </div>
                    )}
                  </div>
                )}

                {net.vlanMemberships.length > 0 && (
                  <div class="pt-1 border-t border-slate-800/80 space-y-1.5">
                    <div class="text-[11px] uppercase tracking-wider text-slate-400">
                      VLAN {net.vlanId} Ports ({net.vlanMemberships.length})
                    </div>
                    <div class="flex flex-wrap gap-1.5">
                      {net.vlanMemberships.map((m, idx) => (
                        <EntityLink
                          key={`${m.deviceId}-${m.interfaceName}-${idx}`}
                          href={hrefFor.interface(m.deviceId, m.interfaceName)}
                          class="px-2 py-0.5 rounded bg-slate-950 border border-slate-800 hover:border-sky-500 text-[11px] font-mono text-slate-300 hover:text-sky-300"
                        >
                          {m.deviceName}:{m.interfaceName} ({m.isTagged ? 'T' : 'U'}
                          {m.isPvid ? '/PVID' : ''})
                        </EntityLink>
                      ))}
                    </div>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
