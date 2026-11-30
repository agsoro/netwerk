import { useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { VlanFilterBadges } from '../components/VlanFilterBadges';
import { EntityLink, hrefFor, navigateTo } from '../router';
import { sseClient } from '../sse';
import type { NetworksOverview } from '../types';

export function VlansPage() {
  const [overview, setOverview] = useState<NetworksOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');

  const load = () => {
    setLoading(true);
    api
      .get<NetworksOverview>('/networks')
      .then(setOverview)
      .catch(() => {})
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const filtered = useMemo(() => {
    const list = overview?.vlans ?? [];
    const q = search.trim().toLowerCase();
    if (!q) return list;
    return list.filter(
      (v) =>
        String(v.vlanId).includes(q) ||
        v.vlanName.toLowerCase().includes(q) ||
        v.memberships.some(
          (m) => m.deviceName.toLowerCase().includes(q) || m.interfaceName.toLowerCase().includes(q)
        )
    );
  }, [overview, search]);

  return (
    <div class="space-y-6">
      <PageHeader
        title="VLANs"
        subtitle="802.1Q Layer 2 VLAN domains across all locations, devices, interfaces, and linked IP subnets."
        actions={
          <>
            <EntityLink href={hrefFor.networks()} class="btn-secondary">
              Networks &amp; IPs →
            </EntityLink>
            <button onClick={load} class="btn-secondary">Refresh</button>
          </>
        }
      />

      <div class="flex flex-wrap items-center justify-between gap-3">
        <input
          type="text"
          value={search}
          onInput={(e) => setSearch((e.target as HTMLInputElement).value)}
          placeholder="Filter by VLAN ID, name, device, interface..."
          class="input-field max-w-sm"
        />
        <span class="text-xs text-slate-400">
          {filtered.length} of {(overview?.vlans ?? []).length} VLAN(s)
        </span>
      </div>

      {loading && !overview ? (
        <div class="card p-8 text-center text-xs text-slate-400">Loading VLANs...</div>
      ) : filtered.length === 0 ? (
        <div class="card p-8 text-center text-xs text-slate-400">
          No 802.1Q VLANs discovered yet. Poll your switches or routers via SNMP/SSH to populate VLAN memberships.
        </div>
      ) : (
        <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {filtered.map((v) => {
            const linkedNets = (overview?.networks ?? []).filter((n) => n.vlanId === v.vlanId);
            return (
              <div
                key={v.vlanId}
                class="card p-5 space-y-3 hover:border-sky-500/40 cursor-pointer transition-colors"
                onClick={() => navigateTo(hrefFor.vlan(v.vlanId))}
              >
                <div class="flex items-start justify-between gap-3">
                  <div>
                    <EntityLink href={hrefFor.vlan(v.vlanId)} class="text-base font-semibold text-slate-100 hover:text-sky-300 flex items-center gap-2">
                      <span class="px-2 py-0.5 rounded bg-sky-500/20 border border-sky-500/30 font-mono text-sky-300 text-xs">
                        VLAN {v.vlanId}
                      </span>
                      <span>{v.vlanName !== `VLAN ${v.vlanId}` ? v.vlanName : ''}</span>
                    </EntityLink>
                    <div class="text-xs text-slate-400 mt-1">
                      {v.deviceCount} device(s) · {v.portCount} interface(s)
                    </div>
                  </div>
                  <div class="flex items-center gap-1.5" onClick={(e) => e.stopPropagation()}>
                    <EntityLink href={hrefFor.topology({ vlan: String(v.vlanId) })} class="btn-secondary">
                      Topology
                    </EntityLink>
                    <EntityLink href={hrefFor.vlan(v.vlanId)} class="btn-secondary">
                      Details →
                    </EntityLink>
                  </div>
                </div>

                {linkedNets.length > 0 && (
                  <div class="flex flex-wrap gap-1.5" onClick={(e) => e.stopPropagation()}>
                    {linkedNets.map((n) => (
                      <EntityLink key={n.cidr} href={hrefFor.network(n.cidr)} class="px-2 py-0.5 rounded bg-emerald-500/15 border border-emerald-500/30 hover:bg-emerald-500/25 font-mono text-[11px] text-emerald-200">
                        {n.cidr} ({n.activeHostCount} hosts)
                      </EntityLink>
                    ))}
                  </div>
                )}

                <div class="flex flex-wrap gap-1.5 pt-1 border-t border-slate-800/80" onClick={(e) => e.stopPropagation()}>
                  {v.memberships.slice(0, 8).map((m, idx) => (
                    <EntityLink
                      key={`${m.deviceId}-${m.interfaceName}-${idx}`}
                      href={hrefFor.interface(m.deviceId, m.interfaceName)}
                      class="px-2 py-1 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500 text-[11px] inline-flex items-center gap-1.5"
                    >
                      <span class="font-medium text-slate-200">{m.deviceName}</span>
                      <span class="font-mono text-slate-400">{m.interfaceName}</span>
                      <span
                        class={`px-1 py-0.5 rounded text-[10px] font-semibold uppercase ${
                          m.isTagged ? 'bg-indigo-500/20 text-indigo-300' : 'bg-emerald-500/20 text-emerald-300'
                        }`}
                      >
                        {m.isTagged ? 'T' : 'U'}
                      </span>
                      {m.isPvid && (
                        <span class="px-1 py-0.5 rounded text-[10px] font-semibold bg-amber-500/20 text-amber-300">
                          PVID
                        </span>
                      )}
                      <VlanFilterBadges frameTypes={m.frameTypes} ingressFiltering={m.ingressFiltering} />
                    </EntityLink>
                  ))}
                  {v.memberships.length > 8 && (
                    <EntityLink href={hrefFor.vlan(v.vlanId)} class="px-2 py-1 text-[11px] text-sky-400 hover:underline">
                      +{v.memberships.length - 8} more ports
                    </EntityLink>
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
