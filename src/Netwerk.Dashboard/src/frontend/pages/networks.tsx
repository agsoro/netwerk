import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  EntityLink,
  FilterBar,
  LoadingState,
  NoticeBanner,
  PageHeader,
  SearchInput
} from '../components/ui';
import { useSseReload } from '../hooks';
import { hrefFor } from '../router';
import type { DetectedNetwork, NetworksOverview } from '../types';

export function NetworksPage() {
  const [networks, setNetworks] = useState<DetectedNetwork[]>([]);
  const [vlanCount, setVlanCount] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [filter, setFilter] = useState('');
  const [expandedCidr, setExpandedCidr] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get<NetworksOverview>('/networks');
      setNetworks(res.networks ?? []);
      setVlanCount((res.vlans ?? []).length);
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load networks.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  useSseReload(
    ['device', 'poll_cycle_complete'],
    () => {
      void load();
    },
    { debounceMs: 2500 }
  );

  const filteredNetworks = useMemo(() => {
    const q = filter.trim().toLowerCase();
    if (!q) return networks;
    return networks.filter(
      (n) =>
        n.cidr.toLowerCase().includes(q) ||
        n.name.toLowerCase().includes(q) ||
        (n.vlanId != null && (String(n.vlanId).includes(q) || `vlan ${n.vlanId}`.includes(q))) ||
        n.gateways.some((g) => g.toLowerCase().includes(q)) ||
        n.deviceNames.some((d) => d.toLowerCase().includes(q)) ||
        n.activeHosts.some((h) => h.toLowerCase().includes(q)) ||
        n.vlanMemberships.some(
          (m) => m.deviceName.toLowerCase().includes(q) || m.interfaceName.toLowerCase().includes(q)
        )
    );
  }, [networks, filter]);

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
            <Button variant="secondary" loading={loading} onClick={() => void load()}>
              Refresh
            </Button>
          </>
        }
      />

      {error && (
        <NoticeBanner
          tone="error"
          message={error}
          onDismiss={() => setError(null)}
          action={
            <Button size="sm" variant="secondary" onClick={() => void load()}>
              Retry
            </Button>
          }
        />
      )}

      <FilterBar count={filteredNetworks.length} countLabel={`of ${networks.length} subnet(s)`}>
        <SearchInput
          value={filter}
          onChange={setFilter}
          placeholder="Filter by CIDR, VLAN ID, network name, gateway, host, device, or port..."
          aria-label="Filter networks"
          class="max-w-md"
        />
      </FilterBar>

      {loading && networks.length === 0 ? (
        <Card>
          <LoadingState label="Loading networks…" />
        </Card>
      ) : filteredNetworks.length === 0 ? (
        <Card>
          <EmptyState
            icon="networks"
            title="No IP networks detected yet"
            description="Add and poll a router or switch on the Devices page to discover subnets automatically."
            action={
              <EntityLink href={hrefFor.devices()} class="btn-secondary">
                Go to Devices →
              </EntityLink>
            }
          />
        </Card>
      ) : (
        <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {filteredNetworks.map((net) => {
            const isExpanded = expandedCidr === net.cidr;
            return (
              <Card key={net.cidr} class="space-y-3 hover:border-sky-500/30 transition-colors">
                <div class="flex flex-wrap items-start justify-between gap-2">
                  <div class="flex flex-wrap items-center gap-2">
                    <EntityLink href={hrefFor.network(net.cidr)}>
                      <Badge variant="subnet" class="font-mono text-sm font-bold px-2.5 py-1 hover:brightness-110">
                        {net.cidr}
                      </Badge>
                    </EntityLink>
                    {net.vlanId != null && (
                      <EntityLink href={hrefFor.vlan(net.vlanId)}>
                        <Badge variant="vlan" class="font-mono font-semibold hover:brightness-110">
                          VLAN {net.vlanId}
                        </Badge>
                      </EntityLink>
                    )}
                    <EntityLink href={hrefFor.network(net.cidr)} class="font-semibold text-slate-100 hover:text-sky-300 text-sm">
                      {net.name}
                    </EntityLink>
                  </div>
                  <Badge variant={net.source === 'device' ? 'info' : 'neutral'} size="xs" class="uppercase">
                    {net.source === 'device' ? 'Router / Interface' : 'Inferred /24'}
                  </Badge>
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
                    <div class="font-semibold text-sky-300 mt-0.5 tabular-nums">{net.activeHostCount} host(s)</div>
                  </div>
                </div>

                {net.activeHosts.length > 0 && (
                  <div class="space-y-1.5">
                    <Button
                      variant="ghost"
                      size="sm"
                      class="!px-1 !py-0.5 text-sky-400"
                      onClick={() => setExpandedCidr(isExpanded ? null : net.cidr)}
                    >
                      {isExpanded ? 'Hide active hosts ▲' : `Show ${net.activeHosts.length} active host(s) ▼`}
                    </Button>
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
              </Card>
            );
          })}
        </div>
      )}
    </div>
  );
}
