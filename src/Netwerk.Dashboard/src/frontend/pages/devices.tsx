import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceFormModal } from '../components/DeviceFormModal';
import { DeviceIcon } from '../components/DeviceIcon';
import { SubnetScannerPanel } from '../components/SubnetScannerPanel';
import { NoticeBanner, PageHeader } from '../components/ui';
import { EntityLink, hrefFor, navigateTo } from '../router';
import { sseClient } from '../sse';
import type {
  AutoCrawlResult,
  CredentialProfileSummary,
  DeviceRuntimeState,
  HierarchyOverview,
  LocationSummary,
  UserIdentity
} from '../types';

type DeviceModalState =
  | { mode: 'create' }
  | { mode: 'edit'; device: DeviceRuntimeState }
  | null;

export function DevicesPage({ identity, initialSite }: { identity: UserIdentity; initialSite?: string }) {
  const [devices, setDevices] = useState<DeviceRuntimeState[]>([]);
  const [creds, setCreds] = useState<CredentialProfileSummary[]>([]);
  const [locations, setLocations] = useState<LocationSummary[]>([]);
  const [search, setSearch] = useState(initialSite ?? '');
  const [deviceModal, setDeviceModal] = useState<DeviceModalState>(null);
  const [showScan, setShowScan] = useState(false);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [crawling, setCrawling] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);

  const load = () => {
    api.get<DeviceRuntimeState[]>('/devices').then(setDevices).catch(() => {});
    api.get<CredentialProfileSummary[]>('/credentials').then(setCreds).catch(() => {});
    api.get<HierarchyOverview>('/hierarchy').then((h) => setLocations(h.locations ?? [])).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'device') load();
    });
  }, []);

  const canManage = !!identity.permissions.canManageInventory;
  const canRun = !!identity.permissions.canRunTests;
  const canBackup = !!identity.permissions.canBackupConfig;

  const filtered = devices.filter((d) => {
    const q = search.toLowerCase();
    return (
      d.device.name.toLowerCase().includes(q) ||
      d.device.host.toLowerCase().includes(q) ||
      d.device.site.toLowerCase().includes(q) ||
      (d.model?.toLowerCase().includes(q) ?? false) ||
      (d.ipAddresses?.some((ip) => ip.ipAddress.toLowerCase().includes(q) || ip.networkCidr.toLowerCase().includes(q)) ?? false)
    );
  });

  const openCreate = () => {
    setDeviceModal({ mode: 'create' });
    setShowScan(false);
  };

  const openEdit = (d: DeviceRuntimeState) => {
    setDeviceModal({ mode: 'edit', device: d });
    setShowScan(false);
  };

  const handlePoll = async (id: string) => {
    setBusyId(id);
    try {
      await api.post(`/devices/${id}/poll`);
      load();
    } catch (err) {
      setNotice((err as Error).message);
    } finally {
      setBusyId(null);
    }
  };

  const handleBackup = async (id: string) => {
    setBusyId(id);
    try {
      const res = await api.post<{ changed: boolean }>(`/devices/${id}/backups`);
      setNotice(res.changed ? 'New config snapshot captured.' : 'Config unchanged since last backup.');
    } catch (err) {
      setNotice((err as Error).message);
    } finally {
      setBusyId(null);
    }
  };

  const handleAutoCrawl = async () => {
    setCrawling(true);
    setNotice('Crawling known private networks (RFC 1918)...');
    try {
      const res = await api.post<AutoCrawlResult>('/discover/autocrawl', { autoAddDevices: true });
      setNotice(
        `Auto-crawl finished across ${res.subnetsScanned.length} subnet(s) [${res.subnetsScanned.join(', ') || 'none'}]: ` +
          `${res.hostsDiscovered} host(s) found, ${res.devicesAdded} added, ${res.devicesPolled} polled.`
      );
      load();
    } catch (err) {
      setNotice((err as Error).message);
    } finally {
      setCrawling(false);
    }
  };

  const handleDelete = async (id: string) => {
    try {
      await api.del(`/devices/${id}`);
      setNotice('Device removed.');
      load();
    } catch (err) {
      setNotice((err as Error).message);
    }
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Devices"
        subtitle="Managed routers, switches, firewalls, access points, and hypervisors. Click any device for full details."
        actions={
          <>
            <button onClick={load} class="btn-secondary">Refresh</button>
            {canManage && identity.modules.discovery && (
              <>
                <button
                  onClick={handleAutoCrawl}
                  disabled={crawling}
                  class="btn-secondary"
                  title="Automatically scan known private RFC 1918 networks and onboard discovered hosts"
                >
                  {crawling ? 'Crawling...' : '⟳ Auto-Crawl'}
                </button>
                <button
                  onClick={() => {
                    setShowScan(!showScan);
                    if (!showScan) setDeviceModal(null);
                  }}
                  class="btn-secondary"
                >
                  ⌕ Scan Network
                </button>
              </>
            )}
            {canManage && (
              <button onClick={openCreate} class="btn-primary">
                + Add Device
              </button>
            )}
          </>
        }
      />

      <div class="flex flex-wrap items-center justify-between gap-3">
        <input
          type="text"
          class="input-field max-w-sm"
          placeholder="Search devices by name, host, site, model, IP..."
          value={search}
          onInput={(e) => setSearch((e.target as HTMLInputElement).value)}
        />
        <span class="text-xs text-slate-400">
          Showing {filtered.length} of {devices.length} device(s)
        </span>
      </div>

      {notice && <NoticeBanner message={notice} onDismiss={() => setNotice(null)} />}

      {showScan && canManage && (
        <SubnetScannerPanel
          creds={creds}
          onOnboarded={load}
          onNotice={setNotice}
          onClose={() => setShowScan(false)}
        />
      )}

      {deviceModal && canManage && (
        <DeviceFormModal
          device={deviceModal.mode === 'edit' ? deviceModal.device : null}
          creds={creds}
          locations={locations}
          onSaved={(msg) => {
            setDeviceModal(null);
            setNotice(msg);
            load();
          }}
          onClose={() => setDeviceModal(null)}
        />
      )}

      <div class="card overflow-hidden">
        <div class="overflow-x-auto">
          <table class="w-full text-xs text-left">
            <thead class="table-head">
              <tr>
                <th class="px-4 py-3">Device</th>
                <th class="px-4 py-3">Host</th>
                <th class="px-4 py-3">Driver</th>
                <th class="px-4 py-3">Status</th>
                <th class="px-4 py-3">CPU / Temp</th>
                <th class="px-4 py-3">Ports / VLANs</th>
                <th class="px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-slate-800/80">
              {filtered.length === 0 ? (
                <tr>
                  <td colSpan={7} class="px-4 py-8 text-center text-xs text-slate-500">
                    No devices match your filter. Add a device manually or run a CIDR subnet scan.
                  </td>
                </tr>
              ) : (
                filtered.map((d) => (
                  <tr
                    key={d.device.id}
                    class="hover:bg-slate-800/40 cursor-pointer transition-colors"
                    onClick={() => navigateTo(hrefFor.device(d.device.id))}
                  >
                    <td class="px-4 py-3 font-medium text-slate-100">
                      <div class="flex items-center gap-2.5">
                        <DeviceIcon
                          hint={{
                            name: d.device.name,
                            model: d.model,
                            vendorProfile: d.device.vendorProfile,
                            sysDescr: d.sysDescr,
                            interfaceCount: d.interfaceCount,
                            isManaged: true
                          }}
                        />
                        <div>
                          <div class="flex items-center gap-1.5">
                            <EntityLink href={hrefFor.device(d.device.id)} class="text-sm hover:text-sky-300 hover:underline">
                              {d.device.name}
                            </EntityLink>
                            {d.extendedProperties?.isVirtualMachine === 'true' && (
                              <span
                                title={`Proxmox ${(d.extendedProperties.vmType ?? 'vm').toUpperCase()} #${d.extendedProperties.proxmoxVmid ?? ''} on ${d.extendedProperties.proxmoxHostName ?? ''}`}
                                class="px-1.5 py-0.5 rounded bg-orange-500/20 border border-orange-500/30 text-orange-300 font-mono text-[10px] uppercase"
                              >
                                {d.extendedProperties.vmType === 'lxc' ? 'LXC' : 'VM'} #{d.extendedProperties.proxmoxVmid}
                              </span>
                            )}
                          </div>
                          <div class="text-[11px] text-slate-400 flex items-center gap-1.5">
                            <EntityLink href={hrefFor.location(d.device.site || 'default')} class="text-sky-400/80 hover:underline">
                              {d.device.site || 'default'}
                            </EntityLink>
                            {d.model && <span>· {d.model}</span>}
                          </div>
                        </div>
                      </div>
                    </td>
                    <td class="px-4 py-3 font-mono text-slate-300">
                      <EntityLink href={hrefFor.ip(d.device.host)} class="text-sky-300 hover:underline">
                        {d.device.host}
                      </EntityLink>
                      {(() => {
                        const extra = (d.ipAddresses ?? []).filter((ip) => ip.ipAddress !== d.device.host);
                        if (extra.length === 0) return null;
                        return (
                          <div class="text-[11px] text-slate-500 mt-0.5 flex flex-wrap gap-1">
                            {extra.slice(0, 2).map((e) => (
                              <EntityLink key={e.ipAddress} href={hrefFor.ip(e.ipAddress)} class="hover:text-sky-300 hover:underline">
                                {e.ipAddress}
                              </EntityLink>
                            ))}
                            {extra.length > 2 && <span>+{extra.length - 2} more</span>}
                          </div>
                        );
                      })()}
                    </td>
                    <td class="px-4 py-3 text-slate-300">{d.device.driverType}</td>
                    <td class="px-4 py-3">
                      <span class={`inline-flex items-center gap-1.5 px-2 py-0.5 rounded-full text-xs font-medium ${d.isOnline ? 'bg-emerald-500/15 text-emerald-300' : 'bg-rose-500/15 text-rose-300'}`}>
                        <span class={`w-1.5 h-1.5 rounded-full ${d.isOnline ? 'bg-emerald-400' : 'bg-rose-400'}`} />
                        {d.isOnline ? `${d.latencyMs.toFixed(1)} ms` : 'Offline'}
                      </span>
                    </td>
                    <td class="px-4 py-3 font-mono text-slate-300">
                      {d.cpuLoadPercent != null ? `${d.cpuLoadPercent}%` : '—'} / {d.temperatureCelsius != null ? `${d.temperatureCelsius}°C` : '—'}
                    </td>
                    <td class="px-4 py-3 text-slate-300">
                      <EntityLink href={hrefFor.device(d.device.id, 'interfaces')} class="hover:text-sky-300 hover:underline">
                        {d.interfacesUp}/{d.interfaceCount} up
                      </EntityLink>
                      {' · '}
                      <EntityLink href={hrefFor.device(d.device.id, 'vlans')} class="hover:text-sky-300 hover:underline">
                        {d.vlanCount} VLANs
                      </EntityLink>
                    </td>
                    <td class="px-4 py-3 text-right space-x-1.5 whitespace-nowrap" onClick={(e) => e.stopPropagation()}>
                      {canRun && (
                        <button class="btn-secondary" disabled={busyId === d.device.id} onClick={() => handlePoll(d.device.id)}>Poll</button>
                      )}
                      {canBackup && (
                        <button class="btn-secondary" disabled={busyId === d.device.id} onClick={() => handleBackup(d.device.id)}>Backup</button>
                      )}
                      {canManage && (
                        <button class="btn-secondary" onClick={() => openEdit(d)}>Edit</button>
                      )}
                      {canManage && (
                        <button class="btn-danger" onClick={() => handleDelete(d.device.id)}>Delete</button>
                      )}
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
