import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceIcon, LOCATION_TYPES, LocationIcon } from '../components/DeviceIcon';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  EntityLink,
  FormField,
  Input,
  LoadingState,
  Modal,
  NoticeBanner,
  PageHeader,
  SegmentedControl,
  Select,
  StatCard,
  StatusDot,
  useToast,
  type TabItem
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { hrefFor } from '../router';
import type { DeviceSummary, HierarchyOverview, LocationSummary, UserIdentity } from '../types';

function LocationTypeBadge({ type }: { type?: string }) {
  const key = (type || 'site').toLowerCase();
  const meta = LOCATION_TYPES.find((t) => t.value === key);
  const label = meta?.label ?? key;
  const cls = meta?.cls ?? 'bg-slate-800 text-slate-300 border-slate-700';
  return (
    <Badge size="xs" class={`uppercase tracking-wide font-semibold ${cls}`}>
      {label}
    </Badge>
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
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [typeFilter, setTypeFilter] = useState<string>('all');
  const [editing, setEditing] = useState<LocationFormState | null>(null);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);

  const perms = usePermissions(identity);
  const toast = useToast();

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const [h, d] = await Promise.all([
        api.get<HierarchyOverview>('/hierarchy'),
        api.get<DeviceSummary[]>('/devices?summary=true')
      ]);
      setHierarchy(h);
      setDevices(Array.isArray(d) ? d : []);
      setLoadError(null);
    } catch (err) {
      setLoadError(err instanceof Error ? err.message : 'Failed to load locations.');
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

  const openEdit = (loc?: LocationSummary) => {
    setFormError(null);
    setEditing({
      id: loc?.id,
      name: loc?.name ?? '',
      locationType: loc?.locationType ?? 'rack',
      parentLocation: loc?.parentLocation ?? '',
      description: loc?.description ?? ''
    });
  };

  const saveLocation = async (e?: Event) => {
    e?.preventDefault();
    if (!editing || !editing.name.trim()) {
      setFormError('Location name is required.');
      return;
    }
    setSaving(true);
    setFormError(null);
    try {
      await api.post('/locations', {
        id: editing.id || '',
        name: editing.name.trim(),
        locationType: editing.locationType,
        parentLocation: editing.parentLocation.trim() || null,
        description: editing.description.trim() || null
      });
      const savedName = editing.name.trim();
      setEditing(null);
      toast.success(`Location "${savedName}" saved.`);
      void load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save location.';
      setFormError(msg);
      toast.error(msg);
    } finally {
      setSaving(false);
    }
  };

  const filteredLocations = useMemo(() => {
    const list = hierarchy?.locations ?? [];
    if (typeFilter === 'all') return list;
    return list.filter((l) => l.locationType.toLowerCase() === typeFilter);
  }, [hierarchy, typeFilter]);

  const typeTabs = useMemo<TabItem<string>[]>(() => {
    const locations = hierarchy?.locations ?? [];
    const items: TabItem<string>[] = [{ id: 'all', label: 'All', count: locations.length }];
    for (const t of LOCATION_TYPES) {
      const count = locations.filter((l) => l.locationType.toLowerCase() === t.value).length;
      if (count > 0) {
        items.push({ id: t.value, label: t.label, count });
      }
    }
    return items;
  }, [hierarchy]);

  const renderModal = () => (
    <Modal
      open={editing !== null}
      onClose={() => !saving && setEditing(null)}
      size="md"
      title={editing?.id ? `Edit Location: ${editing.name}` : 'Add / Configure Location'}
      footer={
        <>
          <Button variant="secondary" onClick={() => setEditing(null)} disabled={saving}>
            Cancel
          </Button>
          <Button variant="primary" loading={saving} onClick={() => void saveLocation()}>
            {saving ? 'Saving...' : 'Save Location'}
          </Button>
        </>
      }
    >
      {editing && (
        <form onSubmit={(e) => void saveLocation(e)} class="space-y-4">
          {formError && (
            <NoticeBanner tone="error" message={formError} onDismiss={() => setFormError(null)} />
          )}

          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Location Name" htmlFor="loc-name" required>
              <Input
                id="loc-name"
                type="text"
                required
                placeholder="e.g. Rack-A1, PVE-Cluster-01"
                value={editing.name}
                onInput={(e) => setEditing({ ...editing, name: (e.target as HTMLInputElement).value })}
              />
            </FormField>

            <FormField label="Location Type" htmlFor="loc-type" required>
              <Select
                id="loc-type"
                value={editing.locationType}
                onChange={(e) => setEditing({ ...editing, locationType: (e.target as HTMLSelectElement).value })}
              >
                {LOCATION_TYPES.map((t) => (
                  <option key={t.value} value={t.value}>
                    {t.label}
                  </option>
                ))}
              </Select>
            </FormField>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Parent Location" htmlFor="loc-parent" helper="Optional hierarchy parent">
              <Input
                id="loc-parent"
                type="text"
                placeholder="e.g. HQ-Datacenter"
                value={editing.parentLocation}
                onInput={(e) => setEditing({ ...editing, parentLocation: (e.target as HTMLInputElement).value })}
              />
            </FormField>

            <FormField label="Description" htmlFor="loc-desc" helper="Optional notes">
              <Input
                id="loc-desc"
                type="text"
                placeholder="e.g. 42U Core Network Rack"
                value={editing.description}
                onInput={(e) => setEditing({ ...editing, description: (e.target as HTMLInputElement).value })}
              />
            </FormField>
          </div>
        </form>
      )}
    </Modal>
  );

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

        <PageHeader
          breadcrumb={
            <div class="text-xs text-slate-400 flex items-center gap-1.5">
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
          }
          title={
            <>
              <span>{site}</span>
              <LocationTypeBadge type={loc?.locationType} />
            </>
          }
          subtitle={loc?.description || 'Devices, bridges, interfaces, VLANs, and IP networks at this location.'}
          actions={
            <>
              {perms.canManage && (
                <Button
                  variant="secondary"
                  onClick={() =>
                    openEdit(
                      loc ?? {
                        name: site,
                        locationType: 'site',
                        deviceCount: siteDevices.length,
                        onlineDevices: 0,
                        bridgeCount: 0,
                        interfaceCount: siteIfs.length,
                        vlanCount: 0,
                        networkCount: 0,
                        ipCount: siteIps.length,
                        vlanIds: [],
                        networkCidrs: [],
                        deviceIds: []
                      }
                    )
                  }
                >
                  Edit Type / Details
                </Button>
              )}
              <EntityLink href={hrefFor.devices({ site })} class="btn-secondary">
                Filter Devices
              </EntityLink>
              <EntityLink href={hrefFor.interfaces({ site })} class="btn-secondary">
                All Interfaces ({siteIfs.length})
              </EntityLink>
              <EntityLink href={hrefFor.topology({ site })} class="btn-secondary">
                Topology
              </EntityLink>
            </>
          }
        />

        {loadError && (
          <NoticeBanner
            tone="error"
            message={loadError}
            onDismiss={() => setLoadError(null)}
            action={
              <Button size="sm" variant="secondary" onClick={() => void load()}>
                Retry
              </Button>
            }
          />
        )}

        {/* Summary KPIs */}
        <div class="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-3">
          <StatCard
            label="Devices"
            value={`${loc?.onlineDevices ?? siteDevices.filter((d) => d.isOnline).length}/${siteDevices.length}`}
            href={hrefFor.devices({ site })}
          />
          <StatCard
            label="Bridges"
            value={loc?.bridgeCount ?? 0}
            tone="info"
            href={hrefFor.interfaces({ site, bridge: 'only' })}
          />
          <StatCard
            label="Interfaces"
            value={siteIfs.length}
            href={hrefFor.interfaces({ site })}
          />
          <StatCard
            label="VLANs"
            value={loc?.vlanCount ?? 0}
            tone="info"
            href={hrefFor.vlans()}
          />
          <StatCard
            label="Subnets"
            value={loc?.networkCount ?? 0}
            tone="success"
            href={hrefFor.networks()}
          />
          <StatCard
            label="IPs"
            value={siteIps.length}
            href={hrefFor.networks()}
          />
        </div>

        {/* Devices at this Location */}
        <Card padding="none" class="overflow-hidden">
          <div class="px-4 py-3 border-b border-slate-800 flex items-center justify-between">
            <h3 class="text-sm font-semibold text-slate-200">Devices at {site} ({siteDevices.length})</h3>
          </div>
          {loading && siteDevices.length === 0 ? (
            <LoadingState label="Loading devices…" compact />
          ) : siteDevices.length === 0 ? (
            <EmptyState
              compact
              icon="devices"
              title="No devices in this location yet"
              description="Assign devices to this location or run subnet discovery to populate it."
            />
          ) : (
            <div class="divide-y divide-slate-800/80">
              {siteDevices.map((d) => {
                const devIfs = siteIfs.filter((i) => i.deviceId === d.device.id);
                const vlanSet = new Set<number>();
                for (const iface of devIfs) {
                  if (iface.pvid != null) vlanSet.add(iface.pvid);
                  for (const vid of iface.taggedVlans) vlanSet.add(vid);
                  for (const vid of iface.untaggedVlans) vlanSet.add(vid);
                }
                const devVlans = Array.from(vlanSet).sort((a, b) => a - b);

                return (
                  <div key={d.device.id} class="p-4 hover:bg-slate-900/50 flex flex-wrap items-center justify-between gap-4">
                    <div class="flex items-center gap-3 min-w-[220px]">
                      <DeviceIcon
                        hint={{ vendorProfile: d.device.vendorProfile, model: d.model, name: d.device.name }}
                        size={24}
                      />
                      <div>
                        <EntityLink href={hrefFor.device(d.device.id)} class="font-semibold text-slate-100 hover:text-sky-300 flex items-center gap-1.5">
                          <StatusDot online={d.isOnline} size="sm" />
                          <span>{d.device.name}</span>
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
                      <EntityLink href={hrefFor.device(d.device.id, 'interfaces')}>
                        <Badge variant="neutral" size="xs" class="hover:border-slate-500">
                          {devIfs.length} interfaces
                        </Badge>
                      </EntityLink>
                      {devVlans.slice(0, 6).map((vid) => (
                        <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                          <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                            VLAN {vid}
                          </Badge>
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
              })}
            </div>
          )}
        </Card>

        {/* VLANs & Subnets at Location */}
        <div class="grid grid-cols-1 md:grid-cols-2 gap-4">
          <Card class="space-y-2.5">
            <h3 class="text-sm font-semibold text-slate-200">VLANs at {site}</h3>
            <div class="flex flex-wrap gap-1.5">
              {(loc?.vlanIds ?? []).length === 0 ? (
                <span class="text-xs text-slate-500">No VLANs recorded</span>
              ) : (
                loc!.vlanIds.map((vid) => (
                  <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                    <Badge variant="vlan" class="font-mono hover:brightness-110">
                      VLAN {vid}
                    </Badge>
                  </EntityLink>
                ))
              )}
            </div>
          </Card>
          <Card class="space-y-2.5">
            <h3 class="text-sm font-semibold text-slate-200">Subnets at {site}</h3>
            <div class="flex flex-wrap gap-1.5">
              {(loc?.networkCidrs ?? []).length === 0 ? (
                <span class="text-xs text-slate-500">No subnets recorded</span>
              ) : (
                loc!.networkCidrs.map((cidr) => (
                  <EntityLink key={cidr} href={hrefFor.network(cidr)}>
                    <Badge variant="subnet" class="font-mono hover:brightness-110">
                      {cidr}
                    </Badge>
                  </EntityLink>
                ))
              )}
            </div>
          </Card>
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
            {perms.canManage && (
              <Button variant="primary" onClick={() => openEdit()}>
                + Add Location
              </Button>
            )}
            <Button variant="secondary" loading={loading} onClick={() => void load()}>
              Refresh
            </Button>
          </>
        }
      />

      {loadError && (
        <NoticeBanner
          tone="error"
          message={loadError}
          onDismiss={() => setLoadError(null)}
          action={
            <Button size="sm" variant="secondary" onClick={() => void load()}>
              Retry
            </Button>
          }
        />
      )}

      {typeTabs.length > 1 && (
        <SegmentedControl
          items={typeTabs}
          value={typeFilter}
          onChange={setTypeFilter}
          class="flex-wrap"
        />
      )}

      {loading && !hierarchy ? (
        <Card>
          <LoadingState label="Loading locations…" />
        </Card>
      ) : filteredLocations.length === 0 ? (
        <Card>
          <EmptyState
            icon="locations"
            title="No locations match this filter"
            description='Click "+ Add Location" or run Auto-Crawl to populate your hierarchy.'
            action={
              perms.canManage ? (
                <Button variant="primary" onClick={() => openEdit()}>
                  Add Location
                </Button>
              ) : undefined
            }
          />
        </Card>
      ) : (
        <div class="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-4">
          {filteredLocations.map((loc) => (
            <Card key={loc.name} padding="lg" class="space-y-4 hover:border-sky-500/40 transition-colors">
              <div class="flex items-start justify-between gap-3">
                <div class="space-y-1 min-w-0">
                  <div class="flex flex-wrap items-center gap-2">
                    <LocationIcon type={loc.locationType} size={20} />
                    <EntityLink href={hrefFor.location(loc.name)} class="text-lg font-semibold text-slate-100 hover:text-sky-300 truncate">
                      {loc.name}
                    </EntityLink>
                    <LocationTypeBadge type={loc.locationType} />
                  </div>
                  <div class="text-xs text-slate-400">
                    {loc.parentLocation && (
                      <span>
                        in{' '}
                        <EntityLink href={hrefFor.location(loc.parentLocation)} class="text-sky-400 hover:underline">
                          {loc.parentLocation}
                        </EntityLink>{' '}
                        ·{' '}
                      </span>
                    )}
                    {loc.onlineDevices}/{loc.deviceCount} devices online
                  </div>
                  {loc.description && <div class="text-xs text-slate-500">{loc.description}</div>}
                </div>
                <div class="flex items-center gap-1.5 shrink-0">
                  {perms.canManage && (
                    <Button
                      size="sm"
                      variant="secondary"
                      onClick={() => openEdit(loc)}
                      title="Edit location type"
                      aria-label={`Edit ${loc.name}`}
                    >
                      ✎
                    </Button>
                  )}
                  <EntityLink href={hrefFor.location(loc.name)} class="btn-secondary text-xs">
                    Open →
                  </EntityLink>
                </div>
              </div>

              <div class="grid grid-cols-3 gap-2 text-center text-xs">
                <EntityLink href={hrefFor.devices({ site: loc.name })} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">Devices</div>
                  <div class="font-bold text-slate-100 tabular-nums">{loc.deviceCount}</div>
                </EntityLink>
                <EntityLink href={hrefFor.interfaces({ site: loc.name })} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">Interfaces</div>
                  <div class="font-bold text-slate-100 tabular-nums">{loc.interfaceCount}</div>
                </EntityLink>
                <EntityLink href={hrefFor.networks()} class="p-2 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500/50">
                  <div class="text-slate-500 text-[10px]">IPs</div>
                  <div class="font-bold text-emerald-300 tabular-nums">{loc.ipCount}</div>
                </EntityLink>
              </div>

              {loc.vlanIds.length > 0 && (
                <div class="flex flex-wrap gap-1.5">
                  {loc.vlanIds.slice(0, 8).map((vid) => (
                    <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                      <Badge variant="vlan" size="xs" class="font-mono hover:brightness-110">
                        VLAN {vid}
                      </Badge>
                    </EntityLink>
                  ))}
                </div>
              )}

              {loc.networkCidrs.length > 0 && (
                <div class="flex flex-wrap gap-1.5">
                  {loc.networkCidrs.slice(0, 4).map((cidr) => (
                    <EntityLink key={cidr} href={hrefFor.network(cidr)}>
                      <Badge variant="subnet" size="xs" class="font-mono hover:brightness-110">
                        {cidr}
                      </Badge>
                    </EntityLink>
                  ))}
                </div>
              )}
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}
