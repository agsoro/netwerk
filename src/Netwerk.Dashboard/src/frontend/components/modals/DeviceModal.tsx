import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../../api';
import { usePermissions } from '../../hooks';
import { EntityLink, hrefFor, navigateTo } from '../../router';
import type {
  CredentialProfileSummary,
  DeviceRuntimeState,
  LocationSummary,
  TopologyPort,
  UserIdentity
} from '../../types';
import { formatUptime } from '../../utils/format';
import { DeviceFaceplate } from '../DeviceFaceplate';
import { DeviceFormModal } from '../DeviceFormModal';
import { DeviceIcon } from '../DeviceIcon';
import { TelemetryChart } from '../TelemetryChart';
import { VlanFilterBadges } from '../VlanFilterBadges';
import {
  Badge,
  Button,
  EmptyState,
  LoadingState,
  Modal,
  NavIcon,
  NoticeBanner,
  Tabs,
  TrafficCell,
  useToast
} from '../ui';

function isBridgeName(name: string, allBridgeNames: Set<string>): boolean {
  const lower = name.toLowerCase();
  return (
    allBridgeNames.has(lower) ||
    lower === 'bridge' ||
    lower.startsWith('bridge') ||
    lower.startsWith('vmbr') ||
    /^br\d/.test(lower)
  );
}

type DeviceTab = 'overview' | 'interfaces' | 'vlans' | 'ips';

function normalizeTab(tab?: string): DeviceTab {
  if (tab === 'interfaces' || tab === 'vlans' || tab === 'ips') return tab;
  return 'overview';
}

export interface DeviceModalProps {
  deviceId: string;
  initialTab?: string;
  identity: UserIdentity;
  onClose: () => void;
}

export function DeviceModal({ deviceId, initialTab, identity, onClose }: DeviceModalProps) {
  const perms = usePermissions(identity);
  const toast = useToast();

  const [deviceDetail, setDeviceDetail] = useState<DeviceRuntimeState | null>(null);
  const [creds, setCreds] = useState<CredentialProfileSummary[]>([]);
  const [locations, setLocations] = useState<LocationSummary[]>([]);
  const [editingDevice, setEditingDevice] = useState<DeviceRuntimeState | null>(null);
  const [loading, setLoading] = useState(true);
  const [polling, setPolling] = useState(false);
  const [backingUp, setBackingUp] = useState(false);
  const [deviceTab, setDeviceTab] = useState<DeviceTab>(() => normalizeTab(initialTab));

  useEffect(() => {
    setDeviceTab(normalizeTab(initialTab));
  }, [initialTab, deviceId]);

  const loadData = useCallback(() => {
    setLoading(true);
    const deviceReq = api.get<DeviceRuntimeState>(`/devices/${encodeURIComponent(deviceId)}`).catch(() => null);
    const credsReq = perms.canManage
      ? api.get<CredentialProfileSummary[]>('/credentials').catch(() => [] as CredentialProfileSummary[])
      : Promise.resolve([] as CredentialProfileSummary[]);

    Promise.all([deviceReq, credsReq])
      .then(([dev, credList]) => {
        setDeviceDetail(dev);
        setCreds(credList);
      })
      .finally(() => setLoading(false));
  }, [deviceId, perms.canManage]);

  useEffect(() => {
    setDeviceDetail(null);
    loadData();
  }, [loadData]);

  const openEditDevice = (dev: DeviceRuntimeState) => {
    setEditingDevice(dev);
    if (locations.length === 0) {
      api
        .get<LocationSummary[]>('/locations')
        .then(setLocations)
        .catch(() => {});
    }
  };

  const pollDevice = async (id: string) => {
    setPolling(true);
    try {
      await api.post(`/devices/${encodeURIComponent(id)}/poll`, {});
      toast.success('Device polled successfully.');
      loadData();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to poll device.');
    } finally {
      setPolling(false);
    }
  };

  const backupDevice = async (id: string) => {
    setBackingUp(true);
    try {
      await api.post(`/devices/${encodeURIComponent(id)}/backups`, {});
      toast.success('Config backup captured.');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to capture config backup.');
    } finally {
      setBackingUp(false);
    }
  };

  if (loading && !deviceDetail) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title="Device Details">
        <LoadingState label="Loading device details..." />
      </Modal>
    );
  }

  const dev = deviceDetail;
  if (!dev) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title="Device Not Found">
        <EmptyState icon="devices" title={`Device "${deviceId}" not found.`} />
      </Modal>
    );
  }

  const site = dev.device.site || 'default';
  const ext = dev.extendedProperties ?? {};
  const poeWatts = ext.poeTotalWatts ?? ext.poeWatts;
  const devIps = dev.ipAddresses ?? [];

  const referencedBridges = new Set(
    dev.interfaces.map((i) => i.bridgeName?.toLowerCase()).filter((b): b is string => Boolean(b))
  );

  const bridges = dev.interfaces.filter((i) => isBridgeName(i.name, referencedBridges));
  const nonBridges = dev.interfaces.filter((i) => !isBridgeName(i.name, referencedBridges));

  const ipsByIf = new Map<string, string[]>();
  for (const ip of devIps) {
    const key = (ip.interfaceName ?? '').toLowerCase();
    if (!key) continue;
    const list = ipsByIf.get(key) ?? [];
    list.push(ip.prefixLength ? `${ip.ipAddress}/${ip.prefixLength}` : ip.ipAddress);
    ipsByIf.set(key, list);
  }

  const faceplatePorts: TopologyPort[] = dev.interfaces
    .filter((i) => {
      const n = i.name.toLowerCase();
      return n !== 'lo' && n !== 'lo0' && !isBridgeName(i.name, referencedBridges);
    })
    .map((i) => ({
      name: i.name,
      adminStatus: i.adminStatus,
      operStatus: i.operStatus,
      speedMbps: i.speedMbps,
      mode: i.taggedVlans.length > 0 ? (i.pvid ? 'hybrid' : 'trunk') : i.pvid ? 'access' : 'routed',
      pvid: i.pvid ?? null,
      taggedVlans: i.taggedVlans ?? [],
      untaggedVlans: i.untaggedVlans ?? [],
      mediaType: i.mediaType ?? null,
      duplex: i.duplex ?? null,
      rxBps: i.rxBps ?? null,
      txBps: i.txBps ?? null,
      utilizationPercent: i.utilizationPercent ?? null,
      inErrors: i.inErrors,
      outErrors: i.outErrors
    }));

  const uniqueVlans = Array.from(new Set(dev.vlans.map((v) => v.vlanId))).sort((a, b) => a - b);

  return (
    <>
      <Modal
        open
        onClose={onClose}
        size="xl"
        layer="base"
        closeOnEscape={!editingDevice}
        bodyClass="p-0"
        breadcrumb={
          <div class="flex items-center gap-1.5">
            <EntityLink href={hrefFor.locations()} class="hover:text-sky-400">Locations</EntityLink>
            <span>›</span>
            <EntityLink href={hrefFor.location(site)} class="text-sky-300 hover:underline">{site}</EntityLink>
            <span>›</span>
            <span class="text-slate-200 font-medium">{dev.device.name}</span>
          </div>
        }
        title={
          <span class="flex items-center gap-2.5 flex-wrap">
            <DeviceIcon
              hint={{ vendorProfile: dev.device.vendorProfile, model: dev.model, name: dev.device.name }}
              size={24}
            />
            <span class="text-lg font-bold text-slate-100">{dev.device.name}</span>
            <Badge variant={dev.isOnline ? 'success' : 'danger'} dot>
              {dev.isOnline ? `Online · ${dev.latencyMs.toFixed(1)} ms` : 'Offline'}
            </Badge>
          </span>
        }
        subtitle={
          <span class="flex flex-wrap items-center gap-2">
            <EntityLink href={hrefFor.ip(dev.device.host)} class="font-mono text-sky-300 hover:underline">
              {dev.device.host}
            </EntityLink>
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
          </span>
        }
        headerActions={
          <div class="flex flex-wrap items-center gap-1.5">
            {perms.canManage && (
              <Button variant="secondary" size="sm" onClick={() => openEditDevice(dev)}>
                Edit
              </Button>
            )}
            {perms.canRunTests && (
              <Button variant="secondary" size="sm" loading={polling} onClick={() => pollDevice(dev.device.id)}>
                Poll Now
              </Button>
            )}
            {perms.canBackupConfig && (
              <Button variant="secondary" size="sm" loading={backingUp} onClick={() => backupDevice(dev.device.id)}>
                Backup
              </Button>
            )}
            <EntityLink href={hrefFor.topology({ traceFrom: dev.device.id })} class="btn-primary text-[11px] px-2.5 py-1">
              Trace Path from here
            </EntityLink>
            <EntityLink href={hrefFor.topology({ node: dev.device.id })} class="btn-secondary text-[11px] px-2.5 py-1">
              Topology
            </EntityLink>
          </div>
        }
      >
        {/* Sub-tabs + Quick Links */}
        <div class="px-5 pt-2 border-b border-slate-800 flex flex-wrap items-center justify-between gap-2 bg-slate-900/50">
          <Tabs<DeviceTab>
            class="border-b-0"
            value={deviceTab}
            onChange={(tab) => {
              setDeviceTab(tab);
              navigateTo(hrefFor.device(dev.device.id, tab), true);
            }}
            items={[
              { id: 'overview', label: 'Overview' },
              { id: 'interfaces', label: 'Bridges & Interfaces', count: dev.interfaces.length },
              { id: 'vlans', label: 'VLANs', count: dev.vlanCount },
              { id: 'ips', label: `IPs & ARP (${devIps.length} / ${(dev.arpTable ?? []).length})` }
            ]}
          />
          <div class="flex items-center gap-2.5 pb-2 text-[11px]">
            <EntityLink href={hrefFor.page('backups')} class="inline-flex items-center gap-1 text-slate-400 hover:text-sky-300">
              <NavIcon name="backups" size={12} />
              <span>Backups</span>
            </EntityLink>
            <span class="text-slate-700">·</span>
            <EntityLink href={hrefFor.page('alarms')} class="inline-flex items-center gap-1 text-slate-400 hover:text-rose-300">
              <NavIcon name="alarms" size={12} />
              <span>Alarms</span>
            </EntityLink>
            <span class="text-slate-700">·</span>
            <EntityLink href={hrefFor.page('tests')} class="inline-flex items-center gap-1 text-slate-400 hover:text-emerald-300">
              <NavIcon name="tests" size={12} />
              <span>Diagnostics</span>
            </EntityLink>
          </div>
        </div>

        {/* Body */}
        <div class="p-5 space-y-5">
          {dev.lastError &&
            (dev.isOnline && ext.authStatus === 'permission_denied' ? (
              <NoticeBanner
                tone="info"
                message={`Host reachable via SSH (credentials not configured: ${ext.authError ?? dev.lastError})`}
              />
            ) : (
              <NoticeBanner tone="error" message={`Last poll error: ${dev.lastError}`} />
            ))}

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
                  <div class="font-mono text-slate-200 mt-0.5 tabular">{formatUptime(dev.uptimeSeconds)}</div>
                </div>
                <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                  <div class="text-slate-500">CPU / Memory</div>
                  <div class="font-mono text-slate-200 mt-0.5 tabular">
                    {dev.cpuLoadPercent != null ? `${dev.cpuLoadPercent}%` : '—'} /{' '}
                    {dev.memoryUsagePercent != null ? `${dev.memoryUsagePercent}%` : '—'}
                  </div>
                </div>
                <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                  <div class="text-slate-500">Temperature</div>
                  <div class="font-mono text-slate-200 mt-0.5 tabular">
                    {dev.temperatureCelsius != null ? `${dev.temperatureCelsius}°C` : '—'}
                  </div>
                </div>
              </div>

              {/* Hardware Port Faceplate */}
              {faceplatePorts.length > 0 && (
                <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="flex items-center justify-between text-xs">
                    <span class="font-semibold text-slate-200">Port Faceplate</span>
                    <span class="text-[11px] text-slate-500">Click any port to inspect live throughput &amp; VLANs</span>
                  </div>
                  <DeviceFaceplate
                    deviceId={dev.device.id}
                    deviceName={dev.device.name}
                    vendorProfile={dev.device.vendorProfile}
                    model={dev.model}
                    ports={faceplatePorts}
                    onSelectPort={(portName) => navigateTo(hrefFor.interface(dev.device.id, portName))}
                    compact
                  />
                </div>
              )}

              {/* Live Telemetry Charts */}
              <div class="grid grid-cols-1 md:grid-cols-2 gap-4">
                <TelemetryChart
                  deviceId={dev.device.id}
                  measurement="device_health"
                  field="cpu_load"
                  seriesName="CPU"
                  title="CPU Utilization (%)"
                  unit="%"
                  color="#38bdf8"
                  height={165}
                />
                <TelemetryChart
                  deviceId={dev.device.id}
                  measurement="device_health"
                  field="latency_ms"
                  seriesName="Latency"
                  title="Poll Latency (ms)"
                  unit="ms"
                  color="#34d399"
                  height={165}
                />
              </div>

              {/* Vendor Insights */}
              {(ext.isVirtualMachine === 'true' ||
                ext.dhcpType ||
                ext.gateways ||
                ext.pfStates ||
                ext.vmsRunning ||
                ext.lxcsRunning ||
                poeWatts ||
                ext.wifiClients ||
                ext.ssids ||
                ext.firmwareUpdateSummary) && (
                <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-3 text-xs">
                  {ext.dhcpType && (
                    <div class="p-3 rounded-lg bg-slate-950 border border-emerald-500/30">
                      <div class="text-emerald-300 font-semibold">OPNsense {ext.dhcpType}</div>
                      <div class="text-slate-300 mt-1 space-y-0.5">
                        {ext.dhcpHostname && <div class="font-mono text-slate-100">{ext.dhcpHostname}</div>}
                        {ext.dhcpDescription && <div class="text-slate-400">{ext.dhcpDescription}</div>}
                        {ext.dhcpServer && (
                          <div class="text-[11px] text-slate-500">
                            Source: {ext.dhcpServer} ({ext.dhcpSource})
                          </div>
                        )}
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
                            <EntityLink
                              href={hrefFor.device(ext.proxmoxHostId)}
                              class="text-sky-300 hover:underline font-medium"
                            >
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
                      <div class="font-mono text-slate-200 mt-1">
                        VMs: {ext.vmsRunning} · LXCs: {ext.lxcsRunning ?? '0'}
                      </div>
                    </div>
                  )}
                  {poeWatts && (
                    <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
                      <div class="text-slate-500">PoE Draw</div>
                      <div class="font-mono text-amber-300 mt-1">{poeWatts} W</div>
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

              {/* Hosted Proxmox VMs & LXCs */}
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
                            <span class="font-mono text-orange-300 mr-1.5">
                              {g.type.toUpperCase()} #{g.vmid}
                            </span>
                            {g.name}
                          </span>
                          <Badge variant={g.status === 'running' ? 'success' : 'neutral'} size="xs" class="uppercase">
                            {g.status}
                          </Badge>
                        </div>
                        <div class="flex flex-wrap gap-1.5 text-[11px] font-mono text-slate-400">
                          {g.bridges.map((b) => (
                            <span key={b} class="text-indigo-300">{b}</span>
                          ))}
                          {g.vlanIds.map((vid) => (
                            <EntityLink key={vid} href={hrefFor.vlan(vid)} class="text-violet-300 hover:underline">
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
                          key={`${ip.ipAddress}-${ip.interfaceName}`}
                          href={hrefFor.ip(ip.ipAddress)}
                          class="px-2 py-1 rounded bg-slate-900 border border-slate-700 hover:border-sky-500 font-mono text-xs text-sky-300"
                        >
                          {ip.ipAddress}
                          {ip.prefixLength ? `/${ip.prefixLength}` : ''}
                          {ip.interfaceName && <span class="text-slate-500 ml-1">({ip.interfaceName})</span>}
                        </EntityLink>
                      ))
                    )}
                  </div>
                </div>
                <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="text-xs font-semibold text-slate-300">VLANs on Device</div>
                  <div class="flex flex-wrap gap-1.5">
                    {uniqueVlans.length === 0 ? (
                      <span class="text-xs text-slate-500">No VLANs recorded</span>
                    ) : (
                      uniqueVlans.map((vid) => {
                        const vName = dev.vlans.find((v) => v.vlanId === vid)?.vlanName;
                        return (
                          <EntityLink key={vid} href={hrefFor.vlan(vid)}>
                            <Badge variant="vlan" size="sm" class="font-mono hover:brightness-110 transition">
                              VLAN {vid}
                              {vName && vName !== `VLAN ${vid}` ? ` · ${vName}` : ''}
                            </Badge>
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
              {faceplatePorts.length > 0 && (
                <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
                  <div class="text-xs font-semibold text-slate-300">Switch / Router Port Panel</div>
                  <DeviceFaceplate
                    deviceId={dev.device.id}
                    deviceName={dev.device.name}
                    vendorProfile={dev.device.vendorProfile}
                    model={dev.model}
                    ports={faceplatePorts}
                    onSelectPort={(portName) => navigateTo(hrefFor.interface(dev.device.id, portName))}
                  />
                </div>
              )}

              {bridges.length > 0 && (
                <div class="space-y-2">
                  <h4 class="text-xs font-semibold uppercase tracking-wider text-slate-400">
                    Bridges ({bridges.length})
                  </h4>
                  <div class="grid grid-cols-1 md:grid-cols-2 gap-3">
                    {bridges.map((br) => {
                      const members = nonBridges.filter((m) => m.bridgeName?.toLowerCase() === br.name.toLowerCase());
                      return (
                        <div key={br.name} class="p-3.5 rounded-xl bg-slate-950 border border-indigo-500/30 space-y-2">
                          <div class="flex items-center justify-between">
                            <EntityLink
                              href={hrefFor.interface(dev.device.id, br.name)}
                              class="font-mono font-semibold text-indigo-300 hover:underline inline-flex items-center gap-1.5"
                            >
                              <NavIcon name="interfaces" size={14} />
                              <span>{br.name}</span>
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
                            {members.length === 0 && (
                              <span class="text-[11px] text-slate-500">No member ports linked</span>
                            )}
                          </div>
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}

              <div class="overflow-x-auto rounded-xl border border-slate-800">
                <table class="w-full text-left text-xs">
                  <thead class="table-head">
                    <tr>
                      <th class="px-3 py-2.5">Interface</th>
                      <th class="px-3 py-2.5">Bridge</th>
                      <th class="px-3 py-2.5">Status / Speed</th>
                      <th class="px-3 py-2.5">Rx / Tx</th>
                      <th class="px-3 py-2.5">VLANs</th>
                      <th class="px-3 py-2.5">IPs</th>
                    </tr>
                  </thead>
                  <tbody class="divide-y divide-slate-800">
                    {dev.interfaces.map((iface) => {
                      const boundIps = ipsByIf.get(iface.name.toLowerCase()) ?? [];
                      return (
                        <tr key={iface.name} class="hover:bg-slate-900/60">
                          <td class="px-3 py-2 font-mono">
                            <EntityLink
                              href={hrefFor.interface(dev.device.id, iface.name)}
                              class="text-sky-300 hover:underline font-medium"
                            >
                              {iface.name}
                            </EntityLink>
                            {iface.macAddress && <div class="text-[10px] text-slate-500">{iface.macAddress}</div>}
                          </td>
                          <td class="px-3 py-2 font-mono text-indigo-300">
                            {iface.bridgeName ? (
                              <EntityLink href={hrefFor.interface(dev.device.id, iface.bridgeName)} class="hover:underline">
                                {iface.bridgeName}
                              </EntityLink>
                            ) : (
                              '—'
                            )}
                          </td>
                          <td class="px-3 py-2">
                            <Badge variant={iface.operStatus === 'up' ? 'success' : 'neutral'} size="xs">
                              {iface.operStatus}
                            </Badge>
                            {iface.speedMbps > 0 && (
                              <span class="text-slate-400 ml-1.5 tabular">{iface.speedMbps} Mbps</span>
                            )}
                          </td>
                          <td class="px-3 py-2 font-mono">
                            <TrafficCell rxBps={iface.rxBps} txBps={iface.txBps} />
                          </td>
                          <td class="px-3 py-2">
                            <div class="flex flex-wrap gap-1">
                              {iface.pvid && (
                                <EntityLink href={hrefFor.vlan(iface.pvid)}>
                                  <Badge variant="success" size="xs" class="font-mono">
                                    U:{iface.pvid}
                                  </Badge>
                                </EntityLink>
                              )}
                              {iface.taggedVlans.map((v) => (
                                <EntityLink key={v} href={hrefFor.vlan(v)}>
                                  <Badge variant="vlan" size="xs" class="font-mono">
                                    T:{v}
                                  </Badge>
                                </EntityLink>
                              ))}
                            </div>
                          </td>
                          <td class="px-3 py-2 font-mono">
                            <div class="flex flex-wrap gap-1">
                              {boundIps.map((ip) => (
                                <EntityLink key={ip} href={hrefFor.ip(ip)} class="text-sky-300 hover:underline">
                                  {ip}
                                </EntityLink>
                              ))}
                            </div>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {deviceTab === 'vlans' && (
            <div class="overflow-x-auto rounded-xl border border-slate-800">
              <table class="w-full text-left text-xs">
                <thead class="table-head">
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
                        <EntityLink href={hrefFor.vlan(v.vlanId)} class="font-mono text-violet-300 hover:underline font-medium">
                          VLAN {v.vlanId} {v.vlanName && v.vlanName !== `VLAN ${v.vlanId}` ? `— ${v.vlanName}` : ''}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2 font-mono">
                        <EntityLink
                          href={hrefFor.interface(dev.device.id, v.interfaceName)}
                          class="text-slate-200 hover:text-sky-300 hover:underline"
                        >
                          {v.interfaceName}
                        </EntityLink>
                      </td>
                      <td class="px-3 py-2 uppercase text-[11px] text-slate-300">{v.mode}</td>
                      <td class="px-3 py-2">
                        <Badge variant={v.isTagged ? 'vlan' : 'success'} size="xs">
                          {v.isTagged ? 'Tagged' : v.isPvid ? 'Untagged (PVID)' : 'Untagged'}
                        </Badge>
                      </td>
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
                  <thead class="table-head">
                    <tr>
                      <th class="px-3 py-2.5">IP Address</th>
                      <th class="px-3 py-2.5">Subnet</th>
                      <th class="px-3 py-2.5">Interface</th>
                      <th class="px-3 py-2.5">VLAN</th>
                      <th class="px-3 py-2.5">Comment</th>
                    </tr>
                  </thead>
                  <tbody class="divide-y divide-slate-800">
                    {devIps.map((ip) => (
                      <tr key={`${ip.ipAddress}-${ip.interfaceName}`} class="hover:bg-slate-900/60">
                        <td class="px-3 py-2 font-mono">
                          <EntityLink href={hrefFor.ip(ip.ipAddress)} class="text-sky-300 hover:underline">
                            {ip.ipAddress}
                            {ip.prefixLength ? `/${ip.prefixLength}` : ''}
                          </EntityLink>
                        </td>
                        <td class="px-3 py-2 font-mono">
                          {ip.networkCidr ? (
                            <EntityLink
                              href={hrefFor.network(ip.networkCidr)}
                              class="text-cyan-300 hover:underline"
                            >
                              {ip.networkCidr}
                            </EntityLink>
                          ) : (
                            '—'
                          )}
                        </td>
                        <td class="px-3 py-2 font-mono">
                          {ip.interfaceName ? (
                            <EntityLink
                              href={hrefFor.interface(dev.device.id, ip.interfaceName)}
                              class="text-slate-200 hover:text-sky-300 hover:underline"
                            >
                              {ip.interfaceName}
                            </EntityLink>
                          ) : (
                            '—'
                          )}
                        </td>
                        <td class="px-3 py-2">
                          {ip.vlanId ? (
                            <EntityLink href={hrefFor.vlan(ip.vlanId)} class="text-violet-300 hover:underline font-mono">
                              VLAN {ip.vlanId}
                            </EntityLink>
                          ) : (
                            '—'
                          )}
                        </td>
                        <td class="px-3 py-2 text-slate-400">{ip.comment ?? '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              {(dev.arpTable ?? []).length > 0 && (
                <div class="space-y-2">
                  <h4 class="text-xs font-semibold uppercase tracking-wider text-slate-400">
                    ARP Table ({(dev.arpTable ?? []).length})
                  </h4>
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
      </Modal>

      {editingDevice && (
        <DeviceFormModal
          device={editingDevice}
          creds={creds}
          locations={locations}
          onSaved={() => {
            setEditingDevice(null);
            loadData();
          }}
          onClose={() => setEditingDevice(null)}
        />
      )}
    </>
  );
}
