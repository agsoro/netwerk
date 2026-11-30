import { useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon } from '../components/DeviceIcon';
import { PageHeader } from '../components/ui';
import { EntityLink, hrefFor, navigateTo } from '../router';
import { sseClient } from '../sse';
import type { HierarchyOverview } from '../types';

export function InterfacesPage({ params }: { params: Record<string, string> }) {
  const [data, setData] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState(params.q ?? '');
  const [siteFilter, setSiteFilter] = useState(params.site ?? '');
  const [bridgeFilter, setBridgeFilter] = useState(params.bridge ?? 'all'); // all | only | members

  useEffect(() => {
    setSiteFilter(params.site ?? '');
    setBridgeFilter(params.bridge ?? 'all');
    setSearch(params.q ?? '');
  }, [params.site, params.bridge, params.q]);

  const load = () => {
    setLoading(true);
    api
      .get<HierarchyOverview>('/hierarchy')
      .then(setData)
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const filtered = useMemo(() => {
    const list = data?.interfaces ?? [];
    const q = search.trim().toLowerCase();
    return list.filter((i) => {
      if (siteFilter && i.site.toLowerCase() !== siteFilter.toLowerCase()) return false;
      if (bridgeFilter === 'only' && !i.isBridge) return false;
      if (bridgeFilter === 'members' && !i.bridgeName) return false;
      if (!q) return true;
      return (
        i.name.toLowerCase().includes(q) ||
        i.deviceName.toLowerCase().includes(q) ||
        i.site.toLowerCase().includes(q) ||
        (i.macAddress ?? '').toLowerCase().includes(q) ||
        (i.bridgeName ?? '').toLowerCase().includes(q) ||
        i.ipAddresses.some((ip) => ip.toLowerCase().includes(q)) ||
        (i.connectedToLabel ?? '').toLowerCase().includes(q)
      );
    });
  }, [data, search, siteFilter, bridgeFilter]);

  const sites = useMemo(() => data?.locations.map((l) => l.name) ?? [], [data]);

  return (
    <div class="space-y-6">
      <PageHeader
        title="Bridges & Interfaces"
        subtitle="Fleet-wide physical ports, bridges, MAC addresses, VLAN memberships, filter rules, and bound IPs."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="flex flex-wrap items-center gap-2">
          <select
            value={siteFilter}
            onChange={(e) => {
              const v = (e.target as HTMLSelectElement).value;
              setSiteFilter(v);
              navigateTo(hrefFor.interfaces({ site: v || undefined, bridge: bridgeFilter !== 'all' ? bridgeFilter : undefined, q: search || undefined }), true);
            }}
            class="input-field !w-auto"
          >
            <option value="">All Locations</option>
            {sites.map((s) => (
              <option key={s} value={s}>{s}</option>
            ))}
          </select>

          {(['all', 'only', 'members'] as const).map((b) => (
            <button
              key={b}
              onClick={() => {
                setBridgeFilter(b);
                navigateTo(hrefFor.interfaces({ site: siteFilter || undefined, bridge: b !== 'all' ? b : undefined, q: search || undefined }), true);
              }}
              class={`px-3 py-1.5 rounded-lg text-xs font-medium ${
                bridgeFilter === b
                  ? 'bg-sky-500/20 text-sky-300 border border-sky-500/40'
                  : 'bg-slate-900 text-slate-400 border border-slate-800 hover:text-slate-200'
              }`}
            >
              {b === 'all' ? 'All Interfaces' : b === 'only' ? 'Bridges Only' : 'Bridge Ports'}
            </button>
          ))}
        </div>

        <input
          type="text"
          value={search}
          onInput={(e) => setSearch((e.target as HTMLInputElement).value)}
          placeholder="Search interface, MAC, IP, device..."
          class="input-field max-w-xs"
        />
      </div>

      <div class="card overflow-hidden">
        <div class="overflow-x-auto">
          <table class="w-full text-left text-xs">
            <thead class="table-head">
              <tr>
                <th class="px-4 py-3">Location / Device</th>
                <th class="px-4 py-3">Bridge</th>
                <th class="px-4 py-3">Interface</th>
                <th class="px-4 py-3">MAC Address</th>
                <th class="px-4 py-3">State / Speed</th>
                <th class="px-4 py-3">VLANs</th>
                <th class="px-4 py-3">IPs</th>
                <th class="px-4 py-3">Neighbor</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-slate-800/80">
              {loading && !data ? (
                <tr><td colSpan={8} class="px-4 py-8 text-center text-slate-400">Loading interfaces...</td></tr>
              ) : filtered.length === 0 ? (
                <tr><td colSpan={8} class="px-4 py-8 text-center text-slate-400">No interfaces match your filter.</td></tr>
              ) : (
                filtered.map((iface) => (
                  <tr
                    key={`${iface.deviceId}:${iface.name}`}
                    class="hover:bg-slate-900/60 cursor-pointer transition-colors"
                    onClick={() => navigateTo(hrefFor.interface(iface.deviceId, iface.name))}
                  >
                    <td class="px-4 py-2.5">
                      <div class="flex items-center gap-2">
                        <DeviceIcon hint={{ vendorProfile: iface.vendorProfile, model: iface.model, name: iface.deviceName }} size={18} />
                        <div>
                          <EntityLink href={hrefFor.device(iface.deviceId)} class="font-medium text-slate-100 hover:text-sky-300 hover:underline">
                            {iface.deviceName}
                          </EntityLink>
                          <div class="text-[11px]">
                            <EntityLink href={hrefFor.location(iface.site)} class="text-slate-500 hover:text-sky-300">
                              {iface.site}
                            </EntityLink>
                          </div>
                        </div>
                      </div>
                    </td>
                    <td class="px-4 py-2.5 font-mono">
                      {iface.bridgeName ? (
                        <EntityLink href={hrefFor.interface(iface.deviceId, iface.bridgeName)} class="text-indigo-300 hover:underline">
                          {iface.bridgeName}
                        </EntityLink>
                      ) : iface.isBridge ? (
                        <span class="px-1.5 py-0.5 rounded bg-indigo-500/20 text-indigo-300 text-[10px]">BRIDGE</span>
                      ) : (
                        <span class="text-slate-600">—</span>
                      )}
                    </td>
                    <td class="px-4 py-2.5 font-mono">
                      <EntityLink href={hrefFor.interface(iface.deviceId, iface.name)} class="text-sky-300 hover:underline font-medium">
                        {iface.name}
                      </EntityLink>
                    </td>
                    <td class="px-4 py-2.5 font-mono text-slate-400">{iface.macAddress ?? '—'}</td>
                    <td class="px-4 py-2.5">
                      <span class={iface.operStatus === 'up' ? 'text-emerald-400' : 'text-slate-500'}>
                        {iface.operStatus}
                      </span>
                      {iface.speedMbps > 0 && <span class="text-slate-400 ml-1.5">{iface.speedMbps} Mbps</span>}
                    </td>
                    <td class="px-4 py-2.5">
                      <div class="flex flex-wrap gap-1">
                        {iface.pvid && (
                          <EntityLink href={hrefFor.vlan(iface.pvid)} class="px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-mono text-[10px]">
                            U:{iface.pvid}
                          </EntityLink>
                        )}
                        {iface.taggedVlans.slice(0, 4).map((v) => (
                          <EntityLink key={v} href={hrefFor.vlan(v)} class="px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-300 font-mono text-[10px]">
                            T:{v}
                          </EntityLink>
                        ))}
                        {iface.taggedVlans.length > 4 && (
                          <span class="text-[10px] text-slate-500">+{iface.taggedVlans.length - 4}</span>
                        )}
                      </div>
                    </td>
                    <td class="px-4 py-2.5 font-mono">
                      <div class="flex flex-wrap gap-1">
                        {iface.ipAddresses.map((ip) => (
                          <EntityLink key={ip} href={hrefFor.ip(ip)} class="text-sky-300 hover:underline">
                            {ip}
                          </EntityLink>
                        ))}
                      </div>
                    </td>
                    <td class="px-4 py-2.5">
                      {iface.connectedToLabel ? (
                        iface.connectedToDeviceId ? (
                          <EntityLink href={hrefFor.device(iface.connectedToDeviceId)} class="text-amber-300 hover:underline">
                            {iface.connectedToLabel}
                          </EntityLink>
                        ) : (
                          <span class="text-slate-300">{iface.connectedToLabel}</span>
                        )
                      ) : '—'}
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
