import { useEffect, useState } from 'preact/hooks';
import { api } from '../../api';
import { getUtilBarClass } from '../../design/tokens';
import { EntityLink, hrefFor } from '../../router';
import type { DeviceRuntimeState, HierarchyInterface, HierarchyOverview } from '../../types';
import { formatBps, formatBytes } from '../../utils/format';
import { TelemetryChart } from '../TelemetryChart';
import { VlanFilterBadges } from '../VlanFilterBadges';
import { Badge, EmptyState, LoadingState, Modal, NavIcon, TrafficCell } from '../ui';

export interface InterfaceModalProps {
  deviceId: string;
  interfaceName: string;
  onClose: () => void;
}

export function InterfaceModal({ deviceId, interfaceName, onClose }: InterfaceModalProps) {
  const [deviceDetail, setDeviceDetail] = useState<DeviceRuntimeState | null>(null);
  const [hierarchy, setHierarchy] = useState<HierarchyOverview | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    setDeviceDetail(null);
    setHierarchy(null);

    Promise.all([
      api.get<DeviceRuntimeState>(`/devices/${encodeURIComponent(deviceId)}`).catch(() => null),
      api.get<HierarchyOverview>(`/hierarchy?q=${encodeURIComponent(interfaceName)}&pageSize=200`).catch(() => null)
    ])
      .then(([dev, hier]) => {
        setDeviceDetail(dev);
        setHierarchy(hier);
      })
      .finally(() => setLoading(false));
  }, [deviceId, interfaceName]);

  if (loading && !hierarchy && !deviceDetail) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title={interfaceName}>
        <LoadingState label="Loading interface details..." />
      </Modal>
    );
  }

  const hierIface = (hierarchy?.interfaces ?? []).find(
    (i) => i.deviceId === deviceId && i.name.toLowerCase() === interfaceName.toLowerCase()
  );
  const rawIface = deviceDetail?.interfaces.find(
    (i) => i.name.toLowerCase() === interfaceName.toLowerCase()
  );

  const iface: HierarchyInterface | null =
    hierIface ??
    (rawIface && deviceDetail
      ? {
          deviceId: deviceDetail.device.id,
          deviceName: deviceDetail.device.name,
          site: deviceDetail.device.site || 'default',
          vendorProfile: deviceDetail.device.vendorProfile,
          model: deviceDetail.model,
          deviceOnline: deviceDetail.isOnline,
          name: rawIface.name,
          description: rawIface.description,
          bridgeName: rawIface.bridgeName ?? undefined,
          isBridge: false,
          macAddress: rawIface.macAddress,
          adminStatus: rawIface.adminStatus,
          operStatus: rawIface.operStatus,
          speedMbps: rawIface.speedMbps,
          inOctets: rawIface.inOctets,
          outOctets: rawIface.outOctets,
          inErrors: rawIface.inErrors,
          outErrors: rawIface.outErrors,
          inDiscards: rawIface.inDiscards,
          outDiscards: rawIface.outDiscards,
          rxBps: rawIface.rxBps,
          txBps: rawIface.txBps,
          utilizationPercent: rawIface.utilizationPercent,
          duplex: rawIface.duplex,
          mediaType: rawIface.mediaType,
          mode:
            rawIface.taggedVlans.length > 0
              ? rawIface.pvid
                ? 'hybrid'
                : 'trunk'
              : rawIface.pvid
                ? 'access'
                : 'routed',
          pvid: rawIface.pvid,
          taggedVlans: rawIface.taggedVlans,
          untaggedVlans: rawIface.untaggedVlans,
          ipAddresses: (deviceDetail.ipAddresses ?? [])
            .filter((ip) => ip.interfaceName?.toLowerCase() === rawIface.name.toLowerCase())
            .map((ip) => ip.ipAddress),
          fdbMacs: []
        }
      : null);

  if (!iface) {
    return (
      <Modal open onClose={onClose} size="xl" layer="base" title="Interface Not Found">
        <EmptyState icon="interfaces" title={`Interface "${interfaceName}" not found.`} />
      </Modal>
    );
  }

  const rxBps = iface.rxBps ?? rawIface?.rxBps;
  const txBps = iface.txBps ?? rawIface?.txBps;
  const utilPct = iface.utilizationPercent ?? rawIface?.utilizationPercent ?? null;

  return (
    <Modal
      open
      onClose={onClose}
      size="xl"
      layer="base"
      breadcrumb={
        <div class="flex flex-wrap items-center gap-1.5">
          <EntityLink href={hrefFor.location(iface.site)} class="text-sky-300 hover:underline">
            {iface.site}
          </EntityLink>
          <span>›</span>
          <EntityLink href={hrefFor.device(iface.deviceId)} class="text-sky-300 hover:underline">
            {iface.deviceName}
          </EntityLink>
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
      }
      title={
        <span class="flex items-center gap-2 flex-wrap font-mono">
          {iface.isBridge && <NavIcon name="interfaces" size={18} class="text-indigo-300" />}
          <span class="text-lg font-bold text-slate-100">{iface.name}</span>
          <Badge variant={iface.operStatus === 'up' ? 'success' : 'neutral'} dot class="font-sans">
            {iface.operStatus}
          </Badge>
          <Badge variant="neutral" class="font-sans uppercase">
            {iface.mode}
          </Badge>
        </span>
      }
      subtitle={iface.description || undefined}
    >
      <div class="space-y-5 text-xs">
        <div class="grid grid-cols-2 sm:grid-cols-5 gap-3">
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">MAC Address</div>
            <div class="font-mono text-slate-100 mt-1">{iface.macAddress ?? '—'}</div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Link Speed</div>
            <div class="font-mono text-slate-100 mt-1 tabular">
              {iface.speedMbps > 0 ? `${iface.speedMbps} Mbps` : '—'}
              {iface.duplex ? ` · ${iface.duplex}` : ''}
            </div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Live Rate (Rx / Tx)</div>
            <div class="font-mono mt-1">
              <TrafficCell rxBps={rxBps} txBps={txBps} compact />
            </div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Total (In / Out)</div>
            <div class="font-mono text-slate-100 mt-1 tabular">
              {formatBytes(iface.inOctets)} / {formatBytes(iface.outOctets)}
            </div>
          </div>
          <div class="p-3 rounded-lg bg-slate-950 border border-slate-800">
            <div class="text-slate-500">Errors / Discards</div>
            <div class={`font-mono mt-1 tabular ${iface.inErrors + iface.outErrors > 0 ? 'text-rose-300' : 'text-slate-100'}`}>
              {iface.inErrors}/{iface.outErrors}
              {(iface.inDiscards != null || iface.outDiscards != null) && (
                <span class="text-slate-400">
                  {' '}
                  · {iface.inDiscards ?? 0}/{iface.outDiscards ?? 0}
                </span>
              )}
            </div>
          </div>
        </div>

        {utilPct != null && (
          <div class="p-3.5 rounded-xl bg-slate-950 border border-slate-800 space-y-1.5">
            <div class="flex items-center justify-between text-xs">
              <span class="text-slate-400">Link Utilization</span>
              <span class="font-mono text-slate-200 tabular">{utilPct.toFixed(1)}%</span>
            </div>
            <div class="w-full h-2 rounded-full bg-slate-800 overflow-hidden">
              <div
                class={`h-full rounded-full transition-all ${getUtilBarClass(utilPct)}`}
                style={{ width: `${Math.min(100, Math.max(0, utilPct))}%` }}
              />
            </div>
          </div>
        )}

        {/* Live Throughput Chart */}
        <TelemetryChart
          deviceId={iface.deviceId}
          measurement="interface_traffic"
          field="rx_bps"
          secondaryField="tx_bps"
          tag={iface.name}
          seriesName="Rx"
          secondarySeriesName="Tx"
          title={`Live Throughput — ${iface.name}`}
          formatValue={formatBps}
          color="#38bdf8"
          secondaryColor="#34d399"
          height={190}
        />

        {/* VLANs & Filter Rules */}
        <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-3">
          <div class="font-semibold text-slate-200">VLANs &amp; Port Filter Rules</div>
          <div class="flex flex-wrap gap-2">
            {iface.pvid && (
              <EntityLink href={hrefFor.vlan(iface.pvid)}>
                <Badge variant="success" size="sm" class="font-mono hover:brightness-110 transition">
                  PVID / Untagged: VLAN {iface.pvid}
                </Badge>
              </EntityLink>
            )}
            {iface.taggedVlans.map((v) => (
              <EntityLink key={v} href={hrefFor.vlan(v)}>
                <Badge variant="vlan" size="sm" class="font-mono hover:brightness-110 transition">
                  Tagged: VLAN {v}
                </Badge>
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
                  <EntityLink
                    key={ip}
                    href={hrefFor.ip(ip)}
                    class="px-2.5 py-1 rounded bg-slate-900 border border-slate-700 hover:border-sky-500 font-mono text-sky-300"
                  >
                    {ip}
                  </EntityLink>
                ))
              )}
            </div>
          </div>
          <div class="p-4 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
            <div class="font-semibold text-slate-200">Connected Neighbor</div>
            {iface.connectedToLabel ? (
              <div class="flex flex-wrap items-center gap-1.5">
                {iface.connectedToDeviceId ? (
                  <EntityLink href={hrefFor.device(iface.connectedToDeviceId)} class="text-amber-300 hover:underline font-medium">
                    {iface.connectedToLabel}
                  </EntityLink>
                ) : (
                  <span class="text-slate-200">{iface.connectedToLabel}</span>
                )}
                {iface.connectedToInterface &&
                  (iface.connectedToDeviceId ? (
                    <EntityLink
                      href={hrefFor.interface(iface.connectedToDeviceId, iface.connectedToInterface)}
                      class="text-sky-300 hover:underline font-mono"
                    >
                      → {iface.connectedToInterface}
                    </EntityLink>
                  ) : (
                    <span class="text-slate-400 font-mono">→ {iface.connectedToInterface}</span>
                  ))}
                {iface.linkProtocol && (
                  <Badge variant="neutral" size="xs" class="uppercase">
                    {iface.linkProtocol}
                  </Badge>
                )}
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
    </Modal>
  );
}
