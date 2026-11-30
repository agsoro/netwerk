import { useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon, LOCATION_TYPES, LocationIcon } from '../components/DeviceIcon';
import { PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import { sseClient } from '../sse';
import type { DeviceRuntimeState, HierarchyOverview, LocationSummary, UserIdentity } from '../types';

export { LOCATION_TYPES };

function LocationTypeBadge({ type }: { type?: string }) {
  const key = (type || 'site').toLowerCase();
  const meta = LOCATION_TYPES.find((t) => t.value === key);
  const label = meta?.label ?? key;
  const cls = meta?.cls ?? 'bg-slate-800 text-slate-300 border-slate-700';
  return (
    <span class={`px-2 py-0.5 rounded-full text-[10px] uppercase tracking-wide font-semibold border ${cls}`}>
      {label}
    </span>
  );
}

interface LocationFormState {
  id?: string;
  name: string;
  locationType: string;
  parentLocation: string;
  description: string;
}

export function LocationsPage({ site, identity }: { site?: string; identity: UserIdentity }) {
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [devices, setDevices] = useState<DeviceRuntimeState[]>([]);
  const [loading, setLoading] = useState(true);
  const [typeFilter, setTypeFilter] = useState<string>('all');
  const [editing, setEditing] = useState<LocationFormState | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const canManage = Boolean(identity.permissions.canManageInventory);

  const load = () => {
    setLoading(true);
    Promise.all([
      api.get<HierarchyOverview>('/hierarchy'),
      api.get<DeviceRuntimeState[]>('/devices')
    ])
      .then(([h, d]) => {
        setHierarchy(h);
        setDevices(d);
      })
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const openEdit = (loc?: LocationSummary) => {
    setError(null);
    setEditing({
      id: loc?.id,
      name: loc?.name ?? '',
      locationType: loc?.locationType ?? 'rack',
      parentLocation: loc?.parentLocation ?? '',
      description: loc?.description ?? ''
    });
  };

  const saveLocation = async (e: Event) => {
    e.preventDefault();
    if (!editing || !editing.name.trim()) return;
    setSaving(true);
    setError(null);
    try {
      await api.post('/locations', {
        id: editing.id || '',
        name: editing.name.trim(),
        locationType: editing.locationType,
        parentLocation: editing.parentLocation.trim() || null,
        description: editing.description.trim() || null
      });
      setEditing(null);
      load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save location');
    } finally {
      setSaving(false);
    }
  };

  const filteredLocations = useMemo(() => {
    const list = hierarchy?.locations ?? [];
    if (typeFilter === 'all') return list;
    return list.filter((l) => l.locationType.toLowerCase() === typeFilter);
  }, [hierarchy, typeFilter]);

  const renderModal = () => {
    if (!editing) return null;
    return (
      <div
        class="fixed inset-0 z-50 bg-black/70 backdrop-blur-sm flex items-center justify-center p-4"
        onClick={() => setEditing(null)}
      >
        <form
          onSubmit={saveLocation}
          onClick={(e) => e.stopPropagation()}
          class="w-full max-w-lg bg-slate-900 border border-slate-700 rounded-2xl shadow-2xl p-6 space-y-4"
        >
          <div class="flex items-center justify-between">
            <h3 class="text-base font-semibold text-slate-100">
              {editing.id ? `Edit Location: ${editing.name}` : 'Add / Configure Location'}
            </h3>
            <button type="button" onClick={() => setEditing(null)} class="text-slate-400 hover:text-slate-200 text-sm">
              ✕
            </button>
          </div>

          {error && (
            <div class="p-2.5 rounded-lg bg-rose-500/15 border border-rose-500/30 text-xs text-rose-200">{error}</div>
          )}

          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3 text-xs">
            <label class="space-y-1">
              <span class="text-slate-400">Location Name *</span>
              <input
                type="text"
                required
                class="input-field w-full"
                placeholder="e.g. Rack-A1, PVE-Cluster-01"
                value={editing.name}
                onInput={(e) => setEditing({ ...editing, name: (e.target as HTMLInputElement).value })}
              />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">Location Type *</span>
              <select
                class="input-field w-full"
                value={editing.locationType}
                onChange={(e) => setEditing({ ...editing, locationType: (e.target as HTMLSelectElement).value })}
              >
                {LOCATION_TYPES.map((t) => (
                  <option key={t.value} value={t.value}>{t.label}</option>
                ))}
              </select>
            </label>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3 text-xs">
            <label class="space-y-1">
              <span class="text-slate-400">Parent Location (optional)</span>
              <input
                type="text"
                class="input-field w-full"
                placeholder="e.g. HQ-Datacenter"
                value={editing.parentLocation}
                onInput={(e) => setEditing({ ...editing, parentLocation: (e.target as HTMLInputElement).value })}
              />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">Description (optional)</span>
              <input
                type="text"
                class="input-field w-full"
                placeholder="e.g. 42U Core Network Rack"
                value={editing.description}
                onInput={(e) => setEditing({ ...editing, description: (e.target as HTMLInputElement).value })}
              />
            </label>
          </div>

          <div class="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setEditing(null)} class="btn-secondary text-xs">Cancel</button>
            <button type="submit" disabled={saving} class="btn-primary text-xs">
              {saving ? 'Saving...' : 'Save Location'}
            </button>
          </div>
        </form>
      </div>
    );
  };

  if (site) {
    const loc = hierarchy?.locations.find((l) => l.name.toLowerCase() === site.toLowerCase());
    const siteDevices = devices.filter(
      (d) => (d.device.site || 'default').toLowerCase() === site.toLowerCase()
    );
    const siteIfs = (hierarchy?.interfaces ?? []).filter(
      (i) => i.site.toLowerCase() === site.toLowerCase()
    );
    const siteIps = (hierarchy?.ips ?? []).filter(
      (ip) => ip.site.toLowerCase() === site.toLowerCase()
    );

    return (
      <div class="space-y-6">
        {renderModal()}
        <div class="flex flex-wrap items-center justify-between gap-3">
          <div>
            <div class="text-xs text-slate-400 flex items-center gap-1.5 mb-1">
              <EntityLink href={hrefFor.locations()} class="text-sky-300 hover:underline">
                Locations
              </EntityLink>
              {loc?.parentLocation && (
                <>
                  <span>›</span>
                  <EntityLink href={hrefFor.location(loc.parentLocation)} class="text-sky-300 hover:underline">
                    {loc.parentLocation}
                  </EntityLink>
                </>
              )}
              <span>›</span>
              <span class="text-slate-200 font-medium">{site}</span>
            </div>
            <h2 class="text-xl font-semibold text-slate-100 flex items-center gap-2.5">
              <span>{site}</span>
              <LocationTypeBadge type={loc?.locationType} />
            </h2>
            <p class="text-xs text-slate-400 mt-0.5">
              {loc?.description || 'Devices, bridges, interfaces, VLANs, and IP networks at this location.'}
            </p>
          </div>
          <div class="flex flex-wrap gap-2">
            {canManage && (
              <button
                onClick={() => openEdit(loc ?? { name: site, locationType: 'site', deviceCount: siteDevices.length, onlineDevices: 0, bridgeCount: 0, interfaceCount: siteIfs.length, vlanCount: 0, networkCount: 0, ipCount: siteIps.length, vlanIds: [], networkCidrs: [], deviceIds: [] })}
                class="btn-secondary text-xs"
              >
                Edit Type / Details
              </button>
            )}
            <EntityLink href={hrefFor.devices({ site })} class="btn-secondary text-xs">
              Filter Devices
            </EntityLink>
            <EntityLink href={hrefFor.interfaces({ site })} class="btn-secondary text-xs">
              All Interfaces ({siteIfs.length})
            </EntityLink>
            <EntityLink href={hrefFor.topology({ site })} class="btn-secondary text-xs">
              Topology
            </EntityLink>
          </div>
        </div>

        {/* Summary KPIs */}
        <div class="grid grid-cols-2 sm:grid-cols-6 gap-3">
          <EntityLink href={hrefFor.devices({ site })} class="card p-3.5 hover:border-sky-500/50">
            <div class="text-[11px] text-slate-400">Devices</div>
            <div class="text-xl font-bold text-slate-100 mt-0.5">
              {loc?.onlineDevices ?? siteDevices.filter((d) => d.isOnline).length}/{siteDevices.length}
            </div>
          </EntityLink>
          <EntityLink href={hrefFor.interfaces({ site, bridge: 'only' })} class="card p-3.5 hover:border-indigo-500/50">
            <div class="text-[11px] text-slate-400">Bridges</div>
            <div class="text-xl font-bold text-indigo-300 mt-0.5">{loc?.bridgeCount ?? 0}</div>
          </EntityLink>
          <EntityLink href={hrefFor.interfaces({ site })} class="card p-3.5 hover:border-sky-500/50">
            <div class="text-[11px] text-slate-400">Interfaces</div>
            <div class="text-xl font-bold text-slate-100 mt-0.5">{siteIfs.length}</div>
          </EntityLink>
          <EntityLink href={hrefFor.vlans()} class="card p-3.5 hover:border-sky-500/50">
            <div class="text-[11px] text-slate-400">VLANs</div>
            <div class="text-xl font-bold text-sky-300 mt-0.5">{loc?.vlanCount ?? 0}</div>
          </EntityLink>
          <EntityLink href={hrefFor.networks()} class="card p-3.5 hover:border-sky-500/50">
            <div class="text-[11px] text-slate-400">Subnets</div>
            <div class="text-xl font-bold text-emerald-300 mt-0.5">{loc?.networkCount ?? 0}</div>
          </EntityLink>
          <EntityLink href={hrefFor.networks()} class="card p-3.5 hover:border-sky-500/50">
            <div class="text-[11px] text-slate-400">IPs</div>
            <div class="text-xl font-bold text-slate-100 mt-0.5">{siteIps.length}</div>
          </EntityLink>
        </div>

        {/* Devices at this Location */}
        <div class="card overflow-hidden">
          <div class="px-4 py-3 border-b border-slate-800 flex items-center justify-between">
            <h3 class="text-sm font-semibold text-slate-200">Devices at {site} ({siteDevices.length})</h3>
          </div>
          <div class="divide-y divide-slate-800/80">
            {siteDevices.length === 0 ? (
              <div class="p-6 text-xs text-slate-400 text-center">No devices in this location yet.</div>
            ) : (
              siteDevices.map((d) => {
                const devIfs = siteIfs.filter((i) => i.deviceId === d.device.id);
                const devVlans = Array.from(new Set(d.vlans.map((v) => v.vlanId))).sort((a, b) => a - b);
                return (
                  <div key={d.device.id} class="p-4 hover:bg-slate-900/50 flex flex-wrap items-center justify-between gap-4">
                    <div class="flex items-center gap-3 min-w-[220px]">
                      <DeviceIcon
                        hint={{ vendorProfile: d.device.vendorProfile, model: d.model, name: d.device.name }}
                        size={24}
                      />
                      <div>
                        <EntityLink href={hrefFor.device(d.device.id)} class="font-semibold text-slate-100 hover:text-sky-300 flex items-center gap-1.5">
                          <span class={`w-2 h-2 rounded-full ${d.isOnline ? 'bg-emerald-400' : 'bg-rose-500'}`} />
                          {d.device.name}
                        </EntityLink>
                        <div class="text-[11px] text-slate-400 flex items-center gap-2 mt-0.5">
                          <EntityLink href={hrefFor.ip(d.device.host)} class="font-mono text-sky-300 hover:underline">
                            {d.device.host}
                          </EntityLink>
                          <span>·</span>
                          <span>{d.model ?? d.device.vendorProfile}</span>
                        </div>
                      </div>
                    </div>

                    <div class="flex flex-wrap items-center gap-1.5 text-[11px]">
                      <EntityLink href={hrefFor.device(d.device.id, 'interfaces')} class="px-2 py-0.5 rounded bg-slate-800 hover:bg-slate-700 text-slate-200">
                        {devIfs.length} interfaces
                      </EntityLink>
                      {devVlans.slice(0, 6).map((vid) => (
                        <EntityLink key={vid} href={hrefFor.vlan(vid)} class="px-2 py-0.5 rounded bg-sky-500/15 border border-sky-500/30 hover:bg-sky-500/25 text-sky-200 font-mono">
                          VLAN {vid}
                        </EntityLink>
                      ))}
                      {devVlans.length > 6 && (
                        <EntityLink href={hrefFor.device(d.device.id, 'vlans')} class="text-slate-400 hover:text-sky-300">
                          +{devVlans.length - 6} more
                        </EntityLink>
                      )}
                    </div>
                  </div>
                );
              })
            )}
          </div>
        </div>

        {/* VLANs & Subnets at Location */}
        <div class="grid grid-cols-1 md:grid-cols-2 gap-4">
          <div class="card p-4 space-y-2.5">
            <h3 class="text-sm font-semibold text-slate-200">VLANs at {site}</h3>
            <div class="flex flex-wrap gap-1.5">
              {(loc?.vlanIds ?? []).length === 0 ? (
                <span class="text-xs text-slate-500">No VLANs recorded</span>
              ) : (
                loc!.vlanIds.map((vid) => (
                  <EntityLink key={vid} href={hrefFor.vlan(vid)} class="px-2.5 py-1 rounded-lg bg-sky-500/15 border border-sky-500/30 hover:bg-sky-500/25 font-mono text-xs text-sky-200">
                    VLAN {vid}
                  </EntityLink>
                ))
              )}
            </div>
          </div>
          <div class="card p-4 space-y-2.5">
            <h3 class="text-sm font-semibold text-slate-200">Subnets at {site}</h3>
            <div class="flex flex-wrap gap-1.5">
              {(loc?.networkCidrs ?? []).length === 0 ? (
                <span class="text-xs text-slate-500">No subnets recorded</span>
              ) : (
                loc!.networkCidrs.map((cidr) => (
                  <EntityLink key={cidr} href={hrefFor.network(cidr)} class="px-2.5 py-1 rounded-lg bg-emerald-500/15 border border-emerald-500/30 hover:bg-emerald-500/25 font-mono text-xs text-emerald-200">
                    {cidr}
                  </EntityLink>
                ))
              )}
            </div>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div class="space-y-6">
      {renderModal()}
      <PageHeader
        title="Locations"
        subtitle="Typed locations (Rack, Proxmox Cluster, Room, Datacenter, Site) → Device → Bridge → Interface (MAC) → VLAN → IP."
        actions={
          <>
            {canManage && (
              <button onClick={() => openEdit()} class="btn-primary">
                + Add Location
              </button>
            )}
            <button onClick={load} class="btn-secondary">Refresh</button>
          </>
        }
      />

      {/* Type filter pills */}
      <div class="flex flex-wrap gap-1.5">
        <button
          onClick={() => setTypeFilter('all')}
          class={`px-3 py-1.5 rounded-lg text-xs font-medium ${
            typeFilter === 'all'
              ? 'bg-sky-500/20 text-sky-300 border border-sky-500/40'
              : 'bg-slate-900 text-slate-400 border border-slate-800 hover:text-slate-200'
          }`}
        >
          All ({hierarchy?.locations.length ?? 0})
        </button>
        {LOCATION_TYPES.map((t) => {
          const count = (hierarchy?.locations ?? []).filter((l) => l.locationType.toLowerCase() === t.value).length;
          if (count === 0) return null;
          return (
            <button
              key={t.value}
              onClick={() => setTypeFilter(t.value)}
              class={`px-3 py-1.5 rounded-lg text-xs font-medium ${
                typeFilter === t.value
                  ? 'bg-sky-500/20 text-sky-300 border border-sky-500/40'
                  : 'bg-slate-900 text-slate-400 border border-slate-800 hover:text-slate-200'
              }`}
            >
              {t.label} ({count})
            </button>
          );
        })}
      </div>

      {loading && !hierarchy ? (
        <div class="card p-8 text-center text-xs text-slate-400">Loading locations...</div>
      ) : filteredLocations.length === 0 ? (
        <div class="card p-8 text-center text-xs text-slate-400">
          No locations match this filter. Click &ldquo;+ Add Location&rdquo; or run Auto-Crawl to populate your hierarchy.
        </div>
      ) : (
        <div class="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-4">
          {filteredLocations.map((loc) => (
            <div key={loc.name} class="card p-5 space-y-4 hover:border-sky-500/40 transition-colors">
              <div class="flex items-start justify-between gap-3">
                <div class="space-y-1">
                  <div class="flex flex-wrap items-center gap-2">
                    <LocationIcon type={loc.locationType} size={20} />
                    <EntityLink href={hrefFor.location(loc.name)} class="text-lg font-semibold text-slate-100 hover:text-sky-300">
                      {loc.name}
                    </EntityLink>
                    <LocationTypeBadge type={loc.locationType} />
                  </div>
                  <div class="text-xs text-slate-400">
                    {loc.parentLocation && (
                      <span>
                        in <EntityLink href={hrefFor.location(loc.parentLocation)} class="text-sky-400 hover:underline">{loc.parentLocation}</EntityLink> ·{' '}
                      </span>
                    )}
                    {loc.onlineDevices}/{loc.deviceCount} devices online
                  </div>
                  {loc.description && <div class="text-xs text-slate-500">{loc.description}</div>}
                </div>
                <div class="flex items-center gap-1.5">
                  {canManage && (
                    <button onClick={() => openEdit(loc)} class="btn-secondary text-[11px] px-2 py-1" title="Edit location type">
                      ✎
                    </button>
                  )}
                  <EntityLink href={hrefFor.location(loc.name)} class="btn-secondary text-xs">
                    Open →
                  </EntityLink>
                </div>
              </div>

              <div class="grid grid-cols-3 gap-2 text-center text-xs">
                <EntityLink href={hrefFor.devices({ site: loc.name })} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">Devices</div>
                  <div class="font-bold text-slate-100">{loc.deviceCount}</div>
                </EntityLink>
                <EntityLink href={hrefFor.interfaces({ site: loc.name })} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">Interfaces</div>
                  <div class="font-bold text-slate-100">{loc.interfaceCount}</div>
                </EntityLink>
                <EntityLink href={hrefFor.networks()} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">IPs</div>
                  <div class="font-bold text-emerald-300">{loc.ipCount}</div>
                </EntityLink>
              </div>

              {loc.vlanIds.length > 0 && (
                <div class="flex flex-wrap gap-1.5">
                  {loc.vlanIds.slice(0, 8).map((vid) => (
                    <EntityLink key={vid} href={hrefFor.vlan(vid)} class="px-2 py-0.5 rounded bg-sky-500/15 border border-sky-500/30 hover:bg-sky-500/25 font-mono text-[11px] text-sky-200">
                      VLAN {vid}
                    </EntityLink>
                  ))}
                </div>
              )}

              {loc.networkCidrs.length > 0 && (
                <div class="flex flex-wrap gap-1.5">
                  {loc.networkCidrs.slice(0, 4).map((cidr) => (
                    <EntityLink key={cidr} href={hrefFor.network(cidr)} class="px-2 py-0.5 rounded bg-slate-800 hover:bg-slate-700 font-mono text-[11px] text-slate-300">
                      {cidr}
                    </EntityLink>
                  ))}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
