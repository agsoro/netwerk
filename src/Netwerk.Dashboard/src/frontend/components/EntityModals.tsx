import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { EntityLink, hrefFor, navigateTo, type ModalState } from '../router';
import type {
  CredentialProfileSummary,
  DeviceRuntimeState,
  HierarchyOverview,
  NetworksOverview,
  UserIdentity
} from '../types';
import { DeviceFormModal } from './DeviceFormModal';
import { DeviceIcon } from './DeviceIcon';
import { VlanFilterBadges } from './VlanFilterBadges';
import { formatBytes, formatUptime } from '../utils/format';

export function EntityModalHost({
  modal,
  identity
}: {
  modal: ModalState;
  identity: UserIdentity;
}) {
  const [devices, setDevices] = useState<DeviceRuntimeState[] | null>(null);
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [networks, setNetworks] = useState<NetworksOverview | null>(null);
  const [creds, setCreds] = useState<CredentialProfileSummary[]>([]);
  const [editingDevice, setEditingDevice] = useState<DeviceRuntimeState | null>(null);
  const [loading, setLoading] = useState(false);
  const [busyMsg, setBusyMsg] = useState<string | null>(null);
  const [deviceTab, setDeviceTab] = useState<string>('overview');

  const closeModal = () => {
    if (!modal) return;
    setEditingDevice(null);
    switch (modal.kind) {
      case 'device':
        navigateTo(hrefFor.devices());
        break;
      case 'interface':
        navigateTo(hrefFor.device(modal.deviceId, 'interfaces'));
        break;
      case 'vlan':
        navigateTo(hrefFor.vlans());
        break;
      case 'network':
      case 'ip':
        navigateTo(hrefFor.networks());
        break;
    }
  };

  useEffect(() => {
    if (!modal) return;
    if (modal.kind === 'device') {
      setDeviceTab(modal.tab || 'overview');
    }
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !editingDevice) closeModal();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [modal, editingDevice]);

  const loadData = () => {
    if (!modal) return;
    setLoading(true);
    Promise.all([
      api.get<DeviceRuntimeState[]>('/devices'),
      api.get<HierarchyOverview>('/hierarchy'),
      api.get<NetworksOverview>('/networks'),
      api.get<CredentialProfileSummary[]>('/credentials').catch(() => [] as CredentialProfileSummary[])
    ])
      .then(([devs, hier, nets, credList]) => {
        setDevices(devs);
        setHierarchy(hier);
        setNetworks(nets);
        setCreds(credList);
      })
      .catch(() => {})
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    if (modal) {
      loadData();
    }
  }, [modal?.kind, modal && 'deviceId' in modal ? modal.deviceId : '', modal && 'interfaceName' in modal ? modal.interfaceName : '', modal && 'vlanId' in modal ? modal.vlanId : '', modal && 'cidr' in modal ? modal.cidr : '', modal && 'ip' in modal ? modal.ip : '']);

  if (!modal) return null;

  const pollDevice = async (id: string) => {
    setBusyMsg('Polling device...');
    try {
      await api.post(`/devices/${encodeURIComponent(id)}/poll`, {});
      loadData();
    } finally {
      setBusyMsg(null);
    }
  };

  const backupDevice = async (id: string) => {
    setBusyMsg('Capturing config backup...');
    try {
      await api.post(`/devices/${encodeURIComponent(id)}/backups`, {});
      setBusyMsg('Backup captured!');
      setTimeout(() => setBusyMsg(null), 2000);
    } catch {
      setBusyMsg(null);
    }
  };

  const renderContent = () => {
    if (loading && !hierarchy) {
      return <div class="p-10 text-center text-sm text-slate-400">Loading details...</div>;
    }

    // 1. DEVICE MODAL
    if (modal.kind === 'device') {
      const dev = devices?.find((d) => d.device.id === modal.deviceId);
      if (!dev) {
        return <div class="p-8 text-center text-sm text-slate-400">Device &ldquo;{modal.deviceId}&rdquo; not found.</div>;
      }

      const devIfs = (hierarchy?.interfaces ?? []).filter((i) => i.deviceId === dev.device.id);
      const bridges = devIfs.filter((i) => i.isBridge);
      const nonBridges = devIfs.filter((i) => !i.isBridge);
      const devIps = (hierarchy?.ips ?? []).filter((ip) => ip.deviceId === dev.device.id);
      const site = dev.device.site || 'default';
      const ext = dev.extendedProperties ?? {};

      return (
        <div class="flex flex-col h-full">
          {/* Header + Hierarchy Breadcrumb */}
          <div class="px-6 py-4 border-b border-slate-800 bg-slate-900/90 flex flex-wrap items-start justify-between gap-4">
            <div class="space-y-1.5">
              <div class="flex items-center gap-1.5 text-[11px] text-slate-400">
                <EntityLink href={hrefFor.locations()} class="hover:text-sky-400">Locations</EntityLink>
                <span>›</span>
                <EntityLink href={hrefFor.location(site)} class="text-sky-300 hover:underline">{site}</EntityLink>
                <span>›</span>
                <span class="text-slate-200 font-medium">{dev.device.name}</span>
              </div>
              <div class="flex items-center gap-3">
                <DeviceIcon
                  hint={{ vendorProfile: dev.device.vendorProfile, model: dev.model, name: dev.device.name }}
                  size={28}
                />
                <div>
                  <h2 class="text-xl font-bold text-slate-100 flex items-center gap-2">
                    {dev.device.name}
                    <span class={`px-2 py-0.5 rounded-full text-[11px] font-medium ${dev.isOnline ? 'bg-emerald-500/20 text-emerald-300 border border-emerald-500/30' : 'bg-rose-500/20 text-rose-300 border border-rose-500/30'}`}>
                      {dev.isOnline ? `Online · ${dev.latencyMs} ms` : 'Offline'}
                    </span>
                  </h2>
                  <div class="text-xs text-slate-400 flex flex-wrap items-center gap-2 mt-0.5">
                    <EntityLink href={hrefFor.ip(dev.device.host)} class="font-mono text-sky-300 hover:underline">{dev.device.host}</EntityLink>
                    <span>·</span>
                    <span>{dev.model ?? dev.device.vendorProfile}</span>
                    {dev.firmwareVersion && (
                      <>
                        <span>·</span>
                        <EntityLink href={hrefFor.firmware()} class="font-mono text-emerald-300 hover:underline">
                          v{dev.firmwareVersion}
                        </EntityLink>
                      </>
                    )}
                  </div>
                </div>
              </div>
            </div>
            <div class="flex items-center gap-2">
              {identity.permissions.canManageInventory && (
                <button onClick={() => setEditingDevice(dev)} class="btn-secondary text-xs">
                  Edit
                </button>
              )}
              {identity.permissions.canRunTests && (
                <button onClick={() => pollDevice(dev.device.id)} class="btn-secondary text-xs">
                  Poll Now
                </button>
              )}
              {identity.permissions.canBackupConfig && (
                <button onClick={() => backupDevice(dev.device.id)} class="btn-secondary text-xs">
                  Backup
                </button>
              )}
              <EntityLink href={hrefFor.topology({ node: dev.device.id })} class="btn-secondary text-xs">
                Topology
              </EntityLink>
              <button type="button" onClick={closeModal} aria-label="Close modal" class="px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs">
                ✕
              </button>
            </div>
          </div>

          {/* Sub-tabs */}
          <div class="px-6 pt-3 border-b border-slate-800 flex flex-wrap gap-1.5 bg-slate-900/50">
            {[
              ['overview', 'Overview'],
              ['interfaces', `Bridges & Interfaces (${devIfs.length})`],
              ['vlans', `VLANs (${dev.vlanCount})`],
              ['ips', `IPs & ARP (${devIps.length} / ${(dev.arpTable ?? []).length})`]
            ].map(([key, label]) => (
              <button
                key={key}
                onClick={() => {
                  setDeviceTab(key);
                  navigateTo(hrefFor.device(dev.device.id, key), true);
                }}
                class={`px-3 py-2 text-xs font-medium border-b-2 transition-colors ${
                  deviceTab === key
                    ? 'border-sky-400 text-sky-300'
                    : 'border-transparent text-slate-400 hover:text-slate-200'
                }`}
              >
                {label}
              </button>
            ))}
          </div>

          {busyMsg && (
            <div class="px-6 py-2 bg-sky-500/15 border-b border-sky-500/30 text-xs text-sky-200">{busyMsg}</div>
          )}

          {/* Body */}
          <div class="p-6 overflow-y-auto flex-1 space-y-5">
            {dev.lastError && (
              dev.isOnline && ext.authStatus === 'permission_denied' ? (
                <div class="p-3 rounded-lg bg-slate-800/70 border border-slate-700 text-xs text-slate-300">
                  Host reachable via SSH (credentials not configured: {ext.authError ?? dev.lastError})
                </div>
              ) : (
                <div class="p-3 rounded-lg bg-rose-500/15 border border-rose-500/30 text-xs text-rose-200">
                  Last poll error: {dev.lastError}
                </div>
              )
            )}

            {deviceTab === 'overview' && (
              <>
                <div class="grid grid-cols-2 sm:grid-cols-5 gap-3 text-xs">
                  <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Location</div>
                    <EntityLink href={hrefFor.location(site)} class="font-medium text-sky-300 hover:underline mt-0.5 block">
                      {site}
                    </EntityLink>
                  </div>
                  <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Firmware</div>
                    <div class="font-mono text-slate-200 mt-0.5">{dev.firmwareVersion ?? '—'}</div>
                  </div>
                  <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Uptime</div>
                    <div class="font-mono text-slate-200 mt-0.5">{formatUptime(dev.uptimeSeconds)}</div>
                  </div>
                  <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">CPU / Memory</div>
                    <div class="font-mono text-slate-200 mt-0.5">
                      {dev.cpuLoadPercent != null ? `${dev.cpuLoadPercent}%` : '—'} / {dev.memoryUsagePercent != null ? `${dev.memoryUsagePercent}%` : '—'}
                    </div>
                  </div>
                  <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                    <div class="text-slate-500">Temperature</div>
                    <div class="font-mono text-slate-200 mt-0.5">
                      {dev.temperatureCelsius != null ? `${dev.temperatureCelsius}°C` : '—'}
                    </div>
                  </div>
                </div>

                {/* Vendor Insights */}
                {(ext.isVirtualMachine === 'true' || ext.dhcpType || ext.gateways || ext.pfStates || ext.vmsRunning || ext.lxcsRunning || ext.poeTotalWatts || ext.wifiClients || ext.ssids || ext.firmwareUpdateSummary) && (
                  <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-3 text-xs">
                    {ext.dhcpType && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-emerald-500/30">
                        <div class="text-emerald-300 font-semibold">
                          OPNsense {ext.dhcpType}
                        </div>
                        <div class="text-slate-300 mt-1 space-y-0.5">
                          {ext.dhcpHostname && <div class="font-mono text-slate-100">{ext.dhcpHostname}</div>}
                          {ext.dhcpDescription && <div class="text-slate-400">{ext.dhcpDescription}</div>}
                          {ext.dhcpServer && <div class="text-[11px] text-slate-500">Source: {ext.dhcpServer} ({ext.dhcpSource})</div>}
                        </div>
                      </div>
                    )}
                    {ext.isVirtualMachine === 'true' && (
                      <div class="p-3 rounded-lg bg-orange-500/10 border border-orange-500/30">
                        <div class="text-orange-300 font-semibold">
                          Proxmox {ext.vmType === 'lxc' ? 'LXC Container' : 'Virtual Machine'} #{ext.proxmoxVmid}
                        </div>
                        <div class="text-slate-300 mt-1 space-y-0.5">
                          <div>
                            Host:{' '}
                            {ext.proxmoxHostId ? (
                              <EntityLink href={hrefFor.device(ext.proxmoxHostId)} class="text-sky-300 hover:underline font-medium">
                                {ext.proxmoxHostName ?? ext.proxmoxNode}
                              </EntityLink>
                            ) : (
                              <span>{ext.proxmoxHostName ?? ext.proxmoxNode}</span>
                            )}
                            {ext.proxmoxCluster && (
                              <>
                                {' · '}
                                <EntityLink href={hrefFor.location(ext.proxmoxCluster)} class="text-orange-300 hover:underline">
                                  {ext.proxmoxCluster}
                                </EntityLink>
                              </>
                            )}
                          </div>
                          {(ext.proxmoxBridge || ext.proxmoxVlan) && (
                            <div class="font-mono text-[11px] text-slate-400">
                              {ext.proxmoxBridge ? `Bridge: ${ext.proxmoxBridge}` : ''}
                              {ext.proxmoxBridge && ext.proxmoxVlan ? ' · ' : ''}
                              {ext.proxmoxVlan ? `VLAN: ${ext.proxmoxVlan}` : ''}
                            </div>
                          )}
                        </div>
                      </div>
                    )}
                    {ext.gateways && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">OPNsense Gateways</div>
                        <div class="text-slate-200 mt-1">{ext.gateways}</div>
                      </div>
                    )}
                    {ext.pfStates && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">PF States</div>
                        <div class="font-mono text-slate-200 mt-1">{ext.pfStates}</div>
                      </div>
                    )}
                    {ext.vmsRunning && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">Proxmox VMs / LXCs</div>
                        <div class="font-mono text-slate-200 mt-1">VMs: {ext.vmsRunning} · LXCs: {ext.lxcsRunning ?? '0'}</div>
                      </div>
                    )}
                    {ext.poeTotalWatts && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">PoE Draw</div>
                        <div class="font-mono text-amber-300 mt-1">{ext.poeTotalWatts} W</div>
                      </div>
                    )}
                    {ext.wifiClients && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">Wi-Fi Clients</div>
                        <div class="font-mono text-cyan-300 mt-1">{ext.wifiClients}</div>
                      </div>
                    )}
                    {ext.ssids && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                        <div class="text-slate-500">Broadcast SSIDs</div>
                        <div class="text-slate-200 mt-1">{ext.ssids}</div>
                      </div>
                    )}
                    {ext.firmwareUpdateSummary && (
                      <div class="p-3 rounded-lg bg-slate-950 border border-amber-500/30">
                        <div class="text-slate-500">Firmware Updates</div>
                        <EntityLink href={hrefFor.firmware()} class="text-amber-300 hover:underline mt-1 block">
                          {ext.firmwareUpdateSummary}
                        </EntityLink>
                      </div>
                    )}
                  </div>
                )}

                {/* Hosted Proxmox VMs & LXCs (when viewing a Proxmox Hypervisor) */}
                {(dev.proxmoxGuests ?? []).length > 0 && (
                  <div class="p-4 rounded-xl bg-slate-950 border border-orange-500/25 space-y-2.5">
                    <div class="text-xs font-semibold text-orange-300">
                      Hosted Proxmox VMs &amp; LXCs ({(dev.proxmoxGuests ?? []).length})
                    </div>
                    <div class="grid grid-cols-1 sm:grid-cols-2 gap-2 text-xs">
                      {(dev.proxmoxGuests ?? []).map((g) => (
                        <div key={`${g.type}-${g.vmid}`} class="p-2.5 rounded-lg bg-slate-900 border border-slate-800 space-y-1">
                          <div class="flex items-center justify-between gap-2">
                            <span class="font-medium text-slate-100">
                              <span class="font-mono text-orange-300 mr-1.5">{g.type.toUpperCase()} #{g.vmid}</span>
                              {g.name}
                            </span>
                            <span class={`text-[10px] px-1.5 py-0.5 rounded uppercase ${g.status === 'running' ? 'bg-emerald-500/20 text-emerald-300' : 'bg-slate-800 text-slate-400'}`}>
                              {g.status}
                            </span>
                          </div>
                          <div class="flex flex-wrap gap-1.5 text-[11px] font-mono text-slate-400">
                            {g.bridges.map((b) => (
                              <span key={b} class="text-indigo-300">{b}</span>
                            ))}
                            {g.vlanIds.map((vid) => (
                              <EntityLink key={vid} href={hrefFor.vlan(vid)} class="text-sky-300 hover:underline">
                                VLAN {vid}
                              </EntityLink>
                            ))}
                            {g.ipAddresses.map((ip) => (
                              <EntityLink key={ip} href={hrefFor.ip(ip)} class="text-emerald-300 hover:underline">
                                {ip}
                              </EntityLink>
                            ))}
                          </div>
                        </div>
                      ))}
                    </div>
                  </div>
                )}

                {/* Quick Hierarchy Summary: IPs & VLANs */}
                <div class="grid grid-cols-1 md:grid-cols-2 gap-4">
                  <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                    <div class="text-xs font-semibold text-slate-300">Assigned IPs ({devIps.length})</div>
                    <div class="flex flex-wrap gap-1.5">
                      {devIps.length === 0 ? (
                        <span class="text-xs text-slate-500">No IP addresses recorded</span>
                      ) : (
                        devIps.map((ip) => (
                          <EntityLink
                            key={ip.ipAddress}
                            href={hrefFor.ip(ip.ipAddress)}
                            class="px-2 py-1 rounded bg-slate-900 border border-slate-700 hover:border-sky-500 font-mono text-xs text-sky-300"
                          >
                            {ip.ipAddress}{ip.prefixLength ? `/${ip.prefixLength}` : ''}
                            {ip.interfaceName && <span class="text-slate-500 ml-1">({ip.interfaceName})</span>}
                          </EntityLink>
                        ))
                      )}
                    </div>
                  </div>
                  <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                    <div class="text-xs font-semibold text-slate-300">VLANs on Device</div>
                    <div class="flex flex-wrap gap-1.5">
                      {Array.from(new Set(dev.vlans.map((v) => v.vlanId))).sort((a, b) => a - b).length === 0 ? (
                        <span class="text-xs text-slate-500">No VLANs recorded</span>
                      ) : (
                        Array.from(new Set(dev.vlans.map((v) => v.vlanId))).sort((a, b) => a - b).map((vid) => {
                          const vName = dev.vlans.find((v) => v.vlanId === vid)?.vlanName;
                          return (
                            <EntityLink
                              key={vid}
                              href={hrefFor.vlan(vid)}
                              class="px-2 py-1 rounded bg-sky-500/15 border border-sky-500/30 hover:bg-sky-500/25 text-xs text-sky-200 font-mono"
                            >
                              VLAN {vid}{vName && vName !== `VLAN ${vid}` ? ` · ${vName}` : ''}
                            </EntityLink>
                          );
                        })
                      )}
                    </div>
                  </div>
                </div>
              </>
            )}

            {deviceTab === 'interfaces' && (
              <div class="space-y-4">
                {bridges.length > 0 && (
                  <div class="space-y-2">
                    <h4 class="text-xs font-semibold uppercase tracking-wider text-slate-400">Bridges ({bridges.length})</h4>
                    <div class="grid grid-cols-1 md:grid-cols-2 gap-3">
                      {bridges.map((br) => {
                        const members = nonBridges.filter((m) => m.bridgeName?.toLowerCase() === br.name.toLowerCase());
                        return (
                          <div key={br.name} class="p-3.5 rounded-xl bg-slate-950 border border-indigo-500/30 space-y-2">
                            <div class="flex items-center justify-between">
                              <EntityLink href={hrefFor.interface(dev.device.id, br.name)} class="font-mono font-semibold text-indigo-300 hover:underline">
                                ⛁ {br.name}
                              </EntityLink>
                              {br.macAddress && <span class="font-mono text-[11px] text-slate-400">{br.macAddress}</span>}
                            </div>
                            <div class="flex flex-wrap gap-1.5">
                              {members.map((m) => (
                                <EntityLink
                                  key={m.name}
                                  href={hrefFor.interface(dev.device.id, m.name)}
                                  class="px-2 py-0.5 rounded bg-slate-900 border border-slate-700 hover:border-sky-500 text-[11px] font-mono text-slate-200"
                                >
                                  {m.name}
                                </EntityLink>
                              ))}
                              {members.length === 0 && <span class="text-[11px] text-slate-500">No member ports linked</span>}
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  </div>
                )}

                <div class="overflow-x-auto rounded-xl border border-slate-800">
                  <table class="w-full text-left text-xs">
                    <thead class="bg-slate-900 text-slate-400 uppercase text-[11px]">
                      <tr>
                        <th class="px-3 py-2.5">Interface</th>
                        <th class="px-3 py-2.5">Bridge</th>
                        <th class="px-3 py-2.5">MAC</th>
                        <th class="px-3 py-2.5">Status / Speed</th>
                        <th class="px-3 py-2.5">VLANs</th>
                        <th class="px-3 py-2.5">IPs</th>
                        <th class="px-3 py-2.5">Neighbor</th>
                      </tr>
                    </thead>
                    <tbody class="divide-y divide-slate-800">
                      {devIfs.map((iface) => (
                        <tr key={iface.name} class="hover:bg-slate-900/60">
                          <td class="px-3 py-2 font-mono">
                            <EntityLink href={hrefFor.interface(dev.device.id, iface.name)} class="text-sky-300 hover:underline font-medium">
                              {iface.name}
                            </EntityLink>
                          </td>
                          <td class="px-3 py-2 font-mono text-indigo-300">
                            {iface.bridgeName ? (
                              <EntityLink href={hrefFor.interface(dev.device.id, iface.bridgeName)} class="hover:underline">
                                {iface.bridgeName}
                              </EntityLink>
                            ) : '—'}
                          </td>
                          <td class="px-3 py-2 font-mono text-slate-400">{iface.macAddress ?? '—'}</td>
                          <td class="px-3 py-2">
                            <span class={iface.operStatus === 'up' ? 'text-emerald-400' : 'text-slate-500'}>
                              {iface.operStatus}
                            </span>
                            {iface.speedMbps > 0 && <span class="text-slate-400 ml-1.5">{iface.speedMbps} Mbps</span>}
                          </td>
                          <td class="px-3 py-2">
                            <div class="flex flex-wrap gap-1">
                              {iface.pvid && (
                                <EntityLink href={hrefFor.vlan(iface.pvid)} class="px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-mono text-[10px]">
                                  U:{iface.pvid}
                                </EntityLink>
                              )}
                              {iface.taggedVlans.map((v) => (
                                <EntityLink key={v} href={hrefFor.vlan(v)} class="px-1.5 py-0.5 rounded bg-sky-500/15 text-sky-300 font-mono text-[10px]">
                                  T:{v}
                                </EntityLink>
                              ))}
                            </div>
                          </td>
                          <td class="px-3 py-2 font-mono">
                            <div class="flex flex-wrap gap-1">
                              {iface.ipAddresses.map((ip) => (
                                <EntityLink key={ip} href={hrefFor.ip(ip)} class="text-sky-300 hover:underline">
                                  {ip}
                                </EntityLink>
                              ))}
                            </div>
                          </td>
                          <td class="px-3 py-2">
                            {iface.connectedToLabel ? (
                              iface.connectedToDeviceId ? (
                                <EntityLink href={hrefFor.device(iface.connectedToDeviceId)} class="text-amber-300 hover:underline">
                                  {iface.connectedToLabel}
                                  {iface.connectedToInterface && ` (${iface.connectedToInterface})`}
                                </EntityLink>
                              ) : (
                                <span class="text-slate-300">{iface.connectedToLabel}</span>
                              )
                            ) : '—'}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </div>
            )}

            {deviceTab === 'vlans' && (
              <div class="overflow-x-auto rounded-xl border border-slate-800">
                <table class="w-full text-left text-xs">
                  <thead class="bg-slate-900 text-slate-400 uppercase text-[11px]">
                    <tr>
                      <th class="px-3 py-2.5">VLAN</th>
                      <th class="px-3 py-2.5">Interface</th>
                      <th class="px-3 py-2.5">Mode</th>
                      <th class="px-3 py-2.5">Tagging</th>
                      <th class="px-3 py-2.5">Filter Rules</th>
                    </tr>
                  </thead>
                  <tbody class="divide-y divide-slate-800">
                    {dev.vlans.map((v, i) => (
                      <tr key={i} class="hover:bg-slate-900/60">
                        <td class="px-3 py-2">
                          <EntityLink href={hrefFor.vlan(v.vlanId)} class="font-mono text-sky-300 hover:underline font-medium">
                            VLAN {v.vlanId} {v.vlanName && v.vlanName !== `VLAN ${v.vlanId}` ? `— ${v.vlanName}` : ''}
                          </EntityLink>
                        </td>
                        <td class="px-3 py-2 font-mono">
                          <EntityLink href={hrefFor.interface(dev.device.id, v.interfaceName)} class="text-slate-200 hover:text-sky-300 hover:underline">
                            {v.interfaceName}
                          </EntityLink>
                        </td>
                        <td class="px-3 py-2 uppercase text-[11px] text-slate-300">{v.mode}</td>
                        <td class="px-3 py-2">{v.isTagged ? 'Tagged' : v.isPvid ? 'Untagged (PVID)' : 'Untagged'}</td>
                        <td class="px-3 py-2">
                          <VlanFilterBadges frameTypes={v.frameTypes} ingressFiltering={v.ingressFiltering} />
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}

            {deviceTab === 'ips' && (
              <div class="space-y-4">
                <div class="overflow-x-auto rounded-xl border border-slate-800">
                  <table class="w-full text-left text-xs">
                    <thead class="bg-slate-900 text-slate-400 uppercase text-[11px]">
                      <tr>
                        <th class="px-3 py-2.5">IP Address</th>
                        <th class="px-3 py-2.5">Subnet</th>
                        <th class="px-3 py-2.5">Interface</th>
                        <th class="px-3 py-2.5">VLAN</th>
                        <th class="px-3 py-2.5">MAC(s)</th>
                      </tr>
                    </thead>
                    <tbody class="divide-y divide-slate-800">
                      {devIps.map((ip) => (
                        <tr key={ip.ipAddress} class="hover:bg-slate-900/60">
                          <td class="px-3 py-2 font-mono">
                            <EntityLink href={hrefFor.ip(ip.ipAddress)} class="text-sky-300 hover:underline">
                              {ip.ipAddress}{ip.prefixLength ? `/${ip.prefixLength}` : ''}
                            </EntityLink>
                          </td>
                          <td class="px-3 py-2 font-mono">
                            {ip.networkCidr ? (
                              <EntityLink href={hrefFor.network(ip.networkCidr)} class="text-slate-300 hover:text-sky-300 hover:underline">
                                {ip.networkCidr}
                              </EntityLink>
                            ) : '—'}
                          </td>
                          <td class="px-3 py-2 font-mono">
                            {ip.interfaceName ? (
                              <EntityLink href={hrefFor.interface(dev.device.id, ip.interfaceName)} class="text-slate-200 hover:text-sky-300 hover:underline">
                                {ip.interfaceName}
                              </EntityLink>
                            ) : '—'}
                          </td>
                          <td class="px-3 py-2">
                            {ip.vlanId ? (
                              <EntityLink href={hrefFor.vlan(ip.vlanId)} class="text-sky-300 hover:underline font-mono">
                                VLAN {ip.vlanId}
                              </EntityLink>
                            ) : '—'}
                          </td>
                          <td class="px-3 py-2 font-mono text-slate-400">{ip.macAddresses.join(', ') || '—'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>

                {(dev.arpTable ?? []).length > 0 && (
                  <div class="space-y-2">
                    <h4 class="text-xs font-semibold uppercase tracking-wider text-slate-400">ARP Table ({(dev.arpTable ?? []).length})</h4>
                    <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-2">
                      {(dev.arpTable ?? []).slice(0, 60).map((a, idx) => (
                        <EntityLink
                          key={idx}
                          href={hrefFor.ip(a.ipAddress)}
                          class="p-2.5 rounded-lg bg-slate-950 border border-slate-800 hover:border-sky-500 flex items-center justify-between text-xs"
                        >
                          <span class="font-mono text-sky-300">{a.ipAddress}</span>
                          <span class="font-mono text-[11px] text-slate-400">{a.macAddress}</span>
                        </EntityLink>
                      ))}
                    </div>
                  </div>
                )}
              </div>
            )}
          </div>
        </div>
      );
    }

    // 2. INTERFACE MODAL
    if (modal.kind === 'interface') {
      const iface = (hierarchy?.interfaces ?? []).find(
        (i) => i.deviceId === modal.deviceId && i.name.toLowerCase() === modal.interfaceName.toLowerCase()
      );
      if (!iface) {
        return <div class="p-8 text-center text-sm text-slate-400">Interface &ldquo;{modal.interfaceName}&rdquo; not found.</div>;
      }

      return (
        <div class="flex flex-col h-full">
          <div class="px-6 py-4 border-b border-slate-800 bg-slate-900/90 flex items-start justify-between gap-4">
            <div class="space-y-1.5">
              <div class="flex flex-wrap items-center gap-1.5 text-[11px] text-slate-400">
                <EntityLink href={hrefFor.location(iface.site)} class="text-sky-300 hover:underline">{iface.site}</EntityLink>
                <span>›</span>
                <EntityLink href={hrefFor.device(iface.deviceId)} class="text-sky-300 hover:underline">{iface.deviceName}</EntityLink>
                {iface.bridgeName && (
                  <>
                    <span>›</span>
                    <EntityLink href={hrefFor.interface(iface.deviceId, iface.bridgeName)} class="text-indigo-300 hover:underline">
                      {iface.bridgeName}
                    </EntityLink>
                  </>
                )}
                <span>›</span>
                <span class="text-slate-100 font-mono font-medium">{iface.name}</span>
              </div>
              <h2 class="text-xl font-bold font-mono text-slate-100 flex items-center gap-2">
                {iface.isBridge ? '⛁ ' : ''}{iface.name}
                <span class={`px-2 py-0.5 rounded-full text-[11px] font-sans font-medium ${iface.operStatus === 'up' ? 'bg-emerald-500/20 text-emerald-300' : 'bg-slate-800 text-slate-400'}`}>
                  {iface.operStatus}
                </span>
                <span class="px-2 py-0.5 rounded-full text-[11px] font-sans bg-slate-800 text-slate-300 uppercase">
                  {iface.mode}
                </span>
              </h2>
              {iface.description && <div class="text-xs text-slate-400">{iface.description}</div>}
            </div>
            <button type="button" onClick={closeModal} aria-label="Close modal" class="px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs">✕</button>
          </div>

          <div class="p-6 overflow-y-auto flex-1 space-y-5 text-xs">
            <div class="grid grid-cols-2 sm:grid-cols-4 gap-3">
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">MAC Address</div>
                <div class="font-mono text-slate-100 mt-1">{iface.macAddress ?? '—'}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Link Speed</div>
                <div class="font-mono text-slate-100 mt-1">{iface.speedMbps > 0 ? `${iface.speedMbps} Mbps` : '—'}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Traffic (In / Out)</div>
                <div class="font-mono text-slate-100 mt-1">{formatBytes(iface.inOctets)} / {formatBytes(iface.outOctets)}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Errors (In / Out)</div>
                <div class="font-mono text-slate-100 mt-1">{iface.inErrors} / {iface.outErrors}</div>
              </div>
            </div>

            {/* VLANs & Filter Rules */}
            <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-3">
              <div class="font-semibold text-slate-200">VLANs & Port Filter Rules</div>
              <div class="flex flex-wrap gap-2">
                {iface.pvid && (
                  <EntityLink href={hrefFor.vlan(iface.pvid)} class="px-2.5 py-1 rounded bg-emerald-500/20 border border-emerald-500/30 text-emerald-200 font-mono">
                    PVID / Untagged: VLAN {iface.pvid}
                  </EntityLink>
                )}
                {iface.taggedVlans.map((v) => (
                  <EntityLink key={v} href={hrefFor.vlan(v)} class="px-2.5 py-1 rounded bg-sky-500/15 border border-sky-500/30 text-sky-200 font-mono">
                    Tagged: VLAN {v}
                  </EntityLink>
                ))}
                {!iface.pvid && iface.taggedVlans.length === 0 && (
                  <span class="text-slate-500">No VLAN memberships assigned</span>
                )}
              </div>
              {(iface.frameTypes || iface.ingressFiltering != null) && (
                <div class="flex items-center gap-2 text-[11px] text-slate-400">
                  <span>Port Filter:</span>
                  <VlanFilterBadges frameTypes={iface.frameTypes} ingressFiltering={iface.ingressFiltering} />
                </div>
              )}
            </div>

            {/* IPs & Neighbor */}
            <div class="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                <div class="font-semibold text-slate-200">Bound IP Addresses</div>
                <div class="flex flex-wrap gap-1.5">
                  {iface.ipAddresses.length === 0 ? (
                    <span class="text-slate-500">None</span>
                  ) : (
                    iface.ipAddresses.map((ip) => (
                      <EntityLink key={ip} href={hrefFor.ip(ip)} class="px-2.5 py-1 rounded bg-slate-900 border border-slate-700 hover:border-sky-500 font-mono text-sky-300">
                        {ip}
                      </EntityLink>
                    ))
                  )}
                </div>
              </div>
              <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                <div class="font-semibold text-slate-200">Connected Neighbor</div>
                {iface.connectedToLabel ? (
                  <div>
                    {iface.connectedToDeviceId ? (
                      <EntityLink href={hrefFor.device(iface.connectedToDeviceId)} class="text-amber-300 hover:underline font-medium">
                        {iface.connectedToLabel}
                      </EntityLink>
                    ) : (
                      <span class="text-slate-200">{iface.connectedToLabel}</span>
                    )}
                    {iface.connectedToInterface && <span class="text-slate-400 font-mono ml-2">→ {iface.connectedToInterface}</span>}
                    {iface.linkProtocol && <span class="ml-2 px-1.5 py-0.5 rounded bg-slate-800 text-[10px] uppercase">{iface.linkProtocol}</span>}
                  </div>
                ) : (
                  <span class="text-slate-500">No LLDP/MNDP neighbor detected</span>
                )}
              </div>
            </div>

            {iface.fdbMacs.length > 0 && (
              <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                <div class="font-semibold text-slate-200">Learned FDB MACs on Port ({iface.fdbMacs.length})</div>
                <div class="flex flex-wrap gap-1.5">
                  {iface.fdbMacs.map((mac) => (
                    <span key={mac} class="px-2 py-0.5 rounded bg-slate-900 border border-slate-800 font-mono text-[11px] text-slate-300">
                      {mac}
                    </span>
                  ))}
                </div>
              </div>
            )}
          </div>
        </div>
      );
    }

    // 3. VLAN MODAL
    if (modal.kind === 'vlan') {
      const vlan = networks?.vlans.find((v) => v.vlanId === modal.vlanId);
      const linkedNets = (networks?.networks ?? []).filter((n) => n.vlanId === modal.vlanId);
      const linkedIps = (hierarchy?.ips ?? []).filter((ip) => ip.vlanId === modal.vlanId);

      return (
        <div class="flex flex-col h-full">
          <div class="px-6 py-4 border-b border-slate-800 bg-slate-900/90 flex items-start justify-between gap-4">
            <div>
              <div class="text-[11px] text-slate-400 flex items-center gap-1.5">
                <EntityLink href={hrefFor.vlans()} class="hover:text-sky-400">VLANs</EntityLink>
                <span>›</span>
                <span class="text-slate-200 font-mono">VLAN {modal.vlanId}</span>
              </div>
              <h2 class="text-xl font-bold text-slate-100 mt-1">
                VLAN {modal.vlanId} {vlan?.vlanName && vlan.vlanName !== `VLAN ${modal.vlanId}` ? `— ${vlan.vlanName}` : ''}
              </h2>
            </div>
            <div class="flex items-center gap-2">
              <EntityLink href={hrefFor.topology({ vlan: String(modal.vlanId) })} class="btn-secondary text-xs">
                View in Topology
              </EntityLink>
              <button type="button" onClick={closeModal} aria-label="Close modal" class="px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs">✕</button>
            </div>
          </div>

          <div class="p-6 overflow-y-auto flex-1 space-y-5 text-xs">
            <div class="grid grid-cols-2 sm:grid-cols-4 gap-3">
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Devices</div>
                <div class="text-lg font-bold text-slate-100">{vlan?.deviceCount ?? 0}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Ports / Interfaces</div>
                <div class="text-lg font-bold text-slate-100">{vlan?.portCount ?? 0}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">Subnets</div>
                <div class="text-lg font-bold text-sky-300">{linkedNets.length}</div>
              </div>
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">IPs in VLAN</div>
                <div class="text-lg font-bold text-emerald-300">{linkedIps.length}</div>
              </div>
            </div>

            {linkedNets.length > 0 && (
              <div class="space-y-2">
                <h4 class="font-semibold text-slate-300">Linked Subnets</h4>
                <div class="flex flex-wrap gap-2">
                  {linkedNets.map((n) => (
                    <EntityLink key={n.cidr} href={hrefFor.network(n.cidr)} class="px-3 py-1.5 rounded-lg bg-slate-950 border border-sky-500/30 hover:border-sky-400 font-mono text-sky-300">
                      {n.cidr} <span class="text-slate-400 font-sans ml-1">({n.activeHostCount} hosts)</span>
                    </EntityLink>
                  ))}
                </div>
              </div>
            )}

            <div class="overflow-x-auto rounded-xl border border-slate-800">
              <table class="w-full text-left text-xs">
                <thead class="bg-slate-900 text-slate-400 uppercase text-[11px]">
                  <tr>
                    <th class="px-3 py-2.5">Device</th>
                    <th class="px-3 py-2.5">Interface</th>
                    <th class="px-3 py-2.5">Mode</th>
                    <th class="px-3 py-2.5">Tagging</th>
                    <th class="px-3 py-2.5">Filter Rules</th>
                  </tr>
                </thead>
                <tbody class="divide-y divide-slate-800">
                  {(vlan?.memberships ?? []).map((m, idx) => (
                    <tr key={idx} class="hover:bg-slate-900/60">
                      <td class="px-3 py-2">
                        <EntityLink href={hrefFor.device(m.deviceId)} class="text-sky-300 hover:underline font-medium">
                          {m.deviceName}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2 font-mono">
                        <EntityLink href={hrefFor.interface(m.deviceId, m.interfaceName)} class="text-slate-200 hover:text-sky-300 hover:underline">
                          {m.interfaceName}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2 uppercase text-[11px]">{m.mode}</td>
                      <td class="px-3 py-2">{m.isTagged ? 'Tagged' : m.isPvid ? 'Untagged (PVID)' : 'Untagged'}</td>
                      <td class="px-3 py-2">
                        <VlanFilterBadges frameTypes={m.frameTypes} ingressFiltering={m.ingressFiltering} />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      );
    }

    // 4. NETWORK / SUBNET MODAL
    if (modal.kind === 'network') {
      const net = networks?.networks.find((n) => n.cidr.toLowerCase() === modal.cidr.toLowerCase());
      const subnetIps = (hierarchy?.ips ?? []).filter((ip) => ip.networkCidr?.toLowerCase() === modal.cidr.toLowerCase());

      return (
        <div class="flex flex-col h-full">
          <div class="px-6 py-4 border-b border-slate-800 bg-slate-900/90 flex items-start justify-between gap-4">
            <div>
              <div class="text-[11px] text-slate-400 flex items-center gap-1.5">
                <EntityLink href={hrefFor.networks()} class="hover:text-sky-400">Networks & IPs</EntityLink>
                <span>›</span>
                <span class="text-slate-200 font-mono">{modal.cidr}</span>
              </div>
              <h2 class="text-xl font-bold font-mono text-slate-100 mt-1 flex items-center gap-2">
                {modal.cidr}
                {net?.name && net.name !== modal.cidr && <span class="text-base font-sans font-normal text-slate-400">— {net.name}</span>}
              </h2>
            </div>
            <button type="button" onClick={closeModal} aria-label="Close modal" class="px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs">✕</button>
          </div>

          <div class="p-6 overflow-y-auto flex-1 space-y-5 text-xs">
            <div class="grid grid-cols-2 sm:grid-cols-4 gap-3">
              <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                <div class="text-slate-500">VLAN</div>
                <div class="mt-1 font-mono">
                  {net?.vlanId ? (
                    <EntityLink href={hrefFor.vlan(net.vlanId)} class="text-sky-300 hover:underline">VLAN {net.vlanId}</EntityLink>
                  ) : '—'}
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
                <div class="mt-1 text-lg font-bold text-emerald-300">{subnetIps.length}</div>
              </div>
            </div>

            <div class="overflow-x-auto rounded-xl border border-slate-800">
              <table class="w-full text-left text-xs">
                <thead class="bg-slate-900 text-slate-400 uppercase text-[11px]">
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
                        <EntityLink href={hrefFor.ip(ip.ipAddress)} class="text-sky-300 hover:underline">{ip.ipAddress}</EntityLink>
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
                        <EntityLink href={hrefFor.location(ip.site)} class="text-slate-400 hover:text-sky-300">{ip.site}</EntityLink>
                      </td>
                      <td class="px-3 py-2 font-mono">
                        {ip.deviceId && ip.interfaceName ? (
                          <EntityLink href={hrefFor.interface(ip.deviceId, ip.interfaceName)} class="text-slate-300 hover:text-sky-300 hover:underline">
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
        </div>
      );
    }

    // 5. IP ADDRESS MODAL
    if (modal.kind === 'ip') {
      const ipRec = (hierarchy?.ips ?? []).find((i) => i.ipAddress.toLowerCase() === modal.ip.toLowerCase());
      return (
        <div class="flex flex-col h-full">
          <div class="px-6 py-4 border-b border-slate-800 bg-slate-900/90 flex items-start justify-between gap-4">
            <div class="space-y-1">
              <div class="flex flex-wrap items-center gap-1.5 text-[11px] text-slate-400">
                {ipRec?.site && (
                  <>
                    <EntityLink href={hrefFor.location(ipRec.site)} class="text-sky-300 hover:underline">{ipRec.site}</EntityLink>
                    <span>›</span>
                  </>
                )}
                {ipRec?.deviceId && (
                  <>
                    <EntityLink href={hrefFor.device(ipRec.deviceId)} class="text-sky-300 hover:underline">{ipRec.deviceName}</EntityLink>
                    <span>›</span>
                  </>
                )}
                {ipRec?.deviceId && ipRec.interfaceName && (
                  <>
                    <EntityLink href={hrefFor.interface(ipRec.deviceId, ipRec.interfaceName)} class="text-sky-300 hover:underline font-mono">
                      {ipRec.interfaceName}
                    </EntityLink>
                    <span>›</span>
                  </>
                )}
                <span class="text-slate-100 font-mono">{modal.ip}</span>
              </div>
              <h2 class="text-xl font-bold font-mono text-slate-100">{modal.ip}</h2>
            </div>
            <button type="button" onClick={closeModal} aria-label="Close modal" class="px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs">✕</button>
          </div>

          <div class="p-6 overflow-y-auto flex-1 space-y-4 text-xs">
            {!ipRec ? (
              <div class="text-slate-400">No inventory or ARP record found for {modal.ip}.</div>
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
                      <EntityLink href={hrefFor.network(ipRec.networkCidr)} class="text-sky-300 hover:underline">
                        {ipRec.networkCidr}
                      </EntityLink>
                    ) : '—'}
                  </div>
                </div>
                <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
                  <div class="text-slate-500">VLAN</div>
                  <div class="mt-1 font-mono">
                    {ipRec.vlanId ? (
                      <EntityLink href={hrefFor.vlan(ipRec.vlanId)} class="text-sky-300 hover:underline">
                        VLAN {ipRec.vlanId}{ipRec.vlanName ? ` — ${ipRec.vlanName}` : ''}
                      </EntityLink>
                    ) : '—'}
                  </div>
                </div>
                <div class="p-3.5 rounded-lg bg-slate-950 border border-slate-800">
                  <div class="text-slate-500">Interface / Bridge</div>
                  <div class="mt-1 font-mono">
                    {ipRec.deviceId && ipRec.interfaceName ? (
                      <EntityLink href={hrefFor.interface(ipRec.deviceId, ipRec.interfaceName)} class="text-sky-300 hover:underline">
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
        </div>
      );
    }

    return null;
  };

  return (
    <>
      <div
        class="fixed inset-0 z-50 bg-black/70 backdrop-blur-sm flex items-center justify-center p-4 sm:p-6"
        onClick={closeModal}
      >
        <div
          class="w-full max-w-5xl max-h-[88vh] bg-slate-900 border border-slate-700/80 rounded-2xl shadow-2xl overflow-hidden flex flex-col"
          onClick={(e) => e.stopPropagation()}
        >
          {renderContent()}
        </div>
      </div>
      {editingDevice && (
        <DeviceFormModal
          device={editingDevice}
          creds={creds}
          locations={hierarchy?.locations ?? []}
          onSaved={(msg) => {
            setEditingDevice(null);
            setBusyMsg(msg);
            setTimeout(() => setBusyMsg(null), 2500);
            loadData();
          }}
          onClose={() => setEditingDevice(null)}
        />
      )}
    </>
  );
}
