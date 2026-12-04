import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import { DeviceFormModal } from '../components/DeviceFormModal';
import { DeviceIcon } from '../components/DeviceIcon';
import { SubnetScannerPanel } from '../components/SubnetScannerPanel';
import {
  Badge,
  Button,
  ConfirmDialog,
  DataTable,
  EntityLink,
  FilterBar,
  FilterSelect,
  NoticeBanner,
  PageHeader,
  PaginationBar,
  SearchInput,
  TrafficCell,
  useToast,
  type DataTableColumn,
  type SortDirection
} from '../components/ui';
import { useConfirm, usePermissions, useSseReload } from '../hooks';
import { hrefFor, navigateTo } from '../router';
import type {
  AutoCrawlResult,
  CredentialProfileSummary,
  DeviceRuntimeState,
  DeviceSummary,
  LocationSummary,
  PagedResult,
  UserIdentity
} from '../types';
import { extractUniqueSites } from '../utils/format';

type DeviceModalState =
  | { mode: 'create' }
  | { mode: 'edit'; device: DeviceRuntimeState }
  | null;

type SortField = 'name' | 'host' | 'status' | 'cpu' | 'ports' | 'traffic';

const PAGE_SIZE = 50;

const VENDOR_OPTIONS = [
  { value: 'mikrotik-routeros', label: 'MikroTik RouterOS' },
  { value: 'opnsense', label: 'OPNsense' },
  { value: 'proxmox', label: 'Proxmox VE' },
  { value: 'netgear', label: 'Netgear' },
  { value: 'zyxel-ap', label: 'Zyxel AP' },
  { value: 'avm-fritzbox', label: 'AVM FRITZ!Box' },
  { value: 'generic-posix', label: 'Generic POSIX' }
];

const STATUS_OPTIONS = [
  { value: 'online', label: 'Online' },
  { value: 'offline', label: 'Offline' }
];

export function DevicesPage({ identity, initialSite }: { identity: UserIdentity; initialSite?: string }) {
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [creds, setCreds] = useState<CredentialProfileSummary[]>([]);
  const [locations, setLocations] = useState<LocationSummary[]>([]);
  const [siteFilter, setSiteFilter] = useState(initialSite ?? '');
  const [statusFilter, setStatusFilter] = useState('');
  const [vendorFilter, setVendorFilter] = useState('');
  const [searchInput, setSearchInput] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [sortField, setSortField] = useState<SortField>('name');
  const [sortDir, setSortDir] = useState<SortDirection>('asc');
  const [deviceModal, setDeviceModal] = useState<DeviceModalState>(null);
  const [showScan, setShowScan] = useState(false);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [crawling, setCrawling] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const perms = usePermissions(identity);
  const toast = useToast();
  const { confirmState, requestConfirm } = useConfirm();

  useEffect(() => {
    setSiteFilter(initialSite ?? '');
    setPage(1);
  }, [initialSite]);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setSearchQuery(searchInput.trim());
      setPage(1);
    }, 250);
    return () => clearTimeout(timer);
  }, [searchInput]);

  const loadDevices = useCallback(async () => {
    const sp = new URLSearchParams();
    sp.set('summary', 'true');
    sp.set('page', String(page));
    sp.set('pageSize', String(PAGE_SIZE));
    if (siteFilter) sp.set('site', siteFilter);
    if (statusFilter) sp.set('status', statusFilter);
    if (vendorFilter) sp.set('vendor', vendorFilter);
    if (searchQuery) sp.set('q', searchQuery);

    setLoading(true);
    try {
      const res = await api.get<PagedResult<DeviceSummary> | DeviceSummary[]>(`/devices?${sp.toString()}`);
      if (Array.isArray(res)) {
        setDevices(res);
        setTotalCount(res.length);
      } else {
        setDevices(res.items ?? []);
        setTotalCount(res.totalCount ?? 0);
      }
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load devices.');
    } finally {
      setLoading(false);
    }
  }, [page, siteFilter, statusFilter, vendorFilter, searchQuery]);

  const loadMeta = useCallback(async () => {
    const reqs: Promise<void>[] = [
      api
        .get<LocationSummary[]>('/locations')
        .then((list) => setLocations(Array.isArray(list) ? list : []))
        .catch(() => {})
    ];
    if (perms.canManage) {
      reqs.push(
        api
          .get<CredentialProfileSummary[]>('/credentials')
          .then((list) => setCreds(Array.isArray(list) ? list : []))
          .catch(() => {})
      );
    }
    await Promise.all(reqs);
  }, [perms.canManage]);

  useEffect(() => {
    void loadMeta();
  }, [loadMeta]);

  useEffect(() => {
    void loadDevices();
  }, [loadDevices]);

  useSseReload(
    ['device_summary', 'device', 'poll_cycle_complete'],
    () => {
      void loadDevices();
    },
    {
      debounceMs: 2500,
      onPatch: (ev, payload) => {
        if (ev === 'device_summary' && payload) {
          const updated = payload as DeviceSummary;
          if (updated?.device?.id) {
            setDevices((prev) => {
              const idx = prev.findIndex((d) => d.device.id === updated.device.id);
              if (idx === -1) return prev;
              const next = prev.slice();
              next[idx] = updated;
              return next;
            });
          }
          return true;
        }
        return false;
      }
    }
  );

  const sorted = useMemo(() => {
    const list = devices.slice();
    const dir = sortDir === 'asc' ? 1 : -1;
    list.sort((a, b) => {
      switch (sortField) {
        case 'host':
          return a.device.host.localeCompare(b.device.host, undefined, { numeric: true }) * dir;
        case 'status':
          return ((a.isOnline ? 1 : 0) - (b.isOnline ? 1 : 0) || a.latencyMs - b.latencyMs) * dir;
        case 'cpu':
          return ((a.cpuLoadPercent ?? -1) - (b.cpuLoadPercent ?? -1)) * dir;
        case 'ports':
          return (a.interfacesUp - b.interfacesUp) * dir;
        case 'traffic':
          return (
            ((a.totalRxBps ?? 0) + (a.totalTxBps ?? 0) - ((b.totalRxBps ?? 0) + (b.totalTxBps ?? 0))) * dir
          );
        default:
          return a.device.name.localeCompare(b.device.name, undefined, { sensitivity: 'base' }) * dir;
      }
    });
    return list;
  }, [devices, sortField, sortDir]);

  const totalPages = Math.max(1, Math.ceil(totalCount / PAGE_SIZE));

  const openCreate = () => {
    setDeviceModal({ mode: 'create' });
    setShowScan(false);
  };

  const openEdit = async (d: DeviceSummary) => {
    setShowScan(false);
    setBusyId(d.device.id);
    try {
      const full = await api.get<DeviceRuntimeState>(`/devices/${encodeURIComponent(d.device.id)}`);
      setDeviceModal({ mode: 'edit', device: full });
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to load device details.';
      toast.error(msg);
      setError(msg);
    } finally {
      setBusyId(null);
    }
  };

  const handlePoll = async (d: DeviceSummary) => {
    setBusyId(d.device.id);
    try {
      await api.post(`/devices/${encodeURIComponent(d.device.id)}/poll`);
      toast.success(`Polled ${d.device.name}.`);
      void loadDevices();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Poll failed.';
      toast.error(msg);
      setError(msg);
    } finally {
      setBusyId(null);
    }
  };

  const handleBackup = async (d: DeviceSummary) => {
    setBusyId(d.device.id);
    try {
      const res = await api.post<{ changed: boolean }>(`/devices/${encodeURIComponent(d.device.id)}/backups`);
      const msg = res.changed
        ? `New config snapshot captured for ${d.device.name}.`
        : `${d.device.name}: config unchanged since last backup.`;
      toast.success(msg);
      setNotice(msg);
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Backup failed.';
      toast.error(msg);
      setError(msg);
    } finally {
      setBusyId(null);
    }
  };

  const handleAutoCrawl = async () => {
    setCrawling(true);
    setNotice('Crawling known private networks (RFC 1918)...');
    try {
      const res = await api.post<AutoCrawlResult>('/discover/autocrawl', { autoAddDevices: true });
      const summary =
        `Auto-crawl finished across ${res.subnetsScanned.length} subnet(s) [${res.subnetsScanned.join(', ') || 'none'}]: ` +
        `${res.hostsDiscovered} host(s) found, ${res.devicesAdded} added, ${res.devicesPolled} polled.`;
      setNotice(summary);
      toast.success(`Auto-crawl found ${res.hostsDiscovered} host(s), added ${res.devicesAdded}.`);
      void loadDevices();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Auto-crawl failed.';
      setError(msg);
      toast.error(msg);
    } finally {
      setCrawling(false);
    }
  };

  const handleDelete = (d: DeviceSummary) => {
    requestConfirm({
      title: `Delete ${d.device.name}?`,
      message: (
        <>
          This will permanently remove <strong class="text-slate-100">{d.device.name}</strong> ({d.device.host}) from
          managed inventory.
        </>
      ),
      confirmLabel: 'Delete Device',
      tone: 'danger',
      onConfirm: async () => {
        try {
          await api.del(`/devices/${encodeURIComponent(d.device.id)}`);
          toast.success(`Removed ${d.device.name}.`);
          void loadDevices();
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to delete device.';
          toast.error(msg);
          setError(msg);
        }
      }
    });
  };

  const siteNames = useMemo(
    () => extractUniqueSites([...locations.map((l) => l.name), ...devices.map((d) => d.device.site), siteFilter]),
    [locations, devices, siteFilter]
  );

  const siteOptions = useMemo(() => siteNames.map((s) => ({ value: s, label: s })), [siteNames]);

  const columns: DataTableColumn<DeviceSummary>[] = [
    {
      key: 'name',
      header: 'Device',
      sortable: true,
      render: (d) => (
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
            <EntityLink href={hrefFor.device(d.device.id)} class="text-sm font-medium text-slate-100 hover:text-sky-300 hover:underline">
              {d.device.name}
            </EntityLink>
            <div class="text-[11px] text-slate-400 flex items-center gap-1.5">
              <EntityLink href={hrefFor.location(d.device.site || 'default')} class="text-sky-400/80 hover:underline">
                {d.device.site || 'default'}
              </EntityLink>
              {d.model && <span>· {d.model}</span>}
            </div>
          </div>
        </div>
      )
    },
    {
      key: 'host',
      header: 'Host',
      sortable: true,
      class: 'font-mono text-slate-300 whitespace-nowrap',
      render: (d) => (
        <EntityLink href={hrefFor.ip(d.device.host)} class="text-sky-300 hover:underline">
          {d.device.host}
        </EntityLink>
      )
    },
    {
      key: 'driver',
      header: 'Driver',
      class: 'text-slate-300 whitespace-nowrap',
      render: (d) => d.device.driverType
    },
    {
      key: 'status',
      header: 'Status',
      sortable: true,
      class: 'whitespace-nowrap',
      render: (d) => (
        <Badge variant={d.isOnline ? 'success' : 'danger'} dot>
          {d.isOnline ? `${d.latencyMs.toFixed(1)} ms` : 'Offline'}
        </Badge>
      )
    },
    {
      key: 'cpu',
      header: 'CPU / Temp',
      sortable: true,
      class: 'font-mono text-slate-300 whitespace-nowrap',
      render: (d) =>
        `${d.cpuLoadPercent != null ? `${d.cpuLoadPercent}%` : '—'} / ${d.temperatureCelsius != null ? `${d.temperatureCelsius}°C` : '—'}`
    },
    {
      key: 'traffic',
      header: 'Traffic',
      sortable: true,
      class: 'font-mono',
      render: (d) => <TrafficCell rxBps={d.totalRxBps} txBps={d.totalTxBps} compact />
    },
    {
      key: 'ports',
      header: 'Ports / VLANs',
      sortable: true,
      class: 'text-slate-300 whitespace-nowrap',
      render: (d) => (
        <>
          <EntityLink href={hrefFor.device(d.device.id, 'interfaces')} class="hover:text-sky-300 hover:underline">
            {d.interfacesUp}/{d.interfaceCount} up
          </EntityLink>
          {' · '}
          <EntityLink href={hrefFor.device(d.device.id, 'vlans')} class="hover:text-sky-300 hover:underline">
            {d.vlanCount} VLANs
          </EntityLink>
        </>
      )
    },
    {
      key: 'actions',
      header: 'Actions',
      align: 'right',
      class: 'whitespace-nowrap',
      render: (d) => (
        <div class="inline-flex items-center justify-end gap-1.5" onClick={(e) => e.stopPropagation()}>
          {perms.canRunTests && (
            <Button size="sm" variant="secondary" disabled={busyId === d.device.id} onClick={() => void handlePoll(d)}>
              Poll
            </Button>
          )}
          {perms.canBackupConfig && (
            <Button size="sm" variant="secondary" disabled={busyId === d.device.id} onClick={() => void handleBackup(d)}>
              Backup
            </Button>
          )}
          {perms.canManage && (
            <Button size="sm" variant="secondary" disabled={busyId === d.device.id} onClick={() => void openEdit(d)}>
              Edit
            </Button>
          )}
          {perms.canManage && (
            <Button size="sm" variant="danger" disabled={busyId === d.device.id} onClick={() => handleDelete(d)}>
              Delete
            </Button>
          )}
        </div>
      )
    }
  ];

  return (
    <div class="space-y-6">
      <PageHeader
        title="Devices"
        subtitle="Managed routers, switches, firewalls, access points, and hypervisors. Server-paginated for >500-device scale."
        actions={
          <>
            <Button variant="secondary" loading={loading} onClick={() => void loadDevices()}>
              Refresh
            </Button>
            {perms.canManage && perms.isModuleEnabled('discovery') && (
              <>
                <Button
                  variant="secondary"
                  loading={crawling}
                  onClick={() => void handleAutoCrawl()}
                  title="Automatically scan known private RFC 1918 networks and onboard discovered hosts"
                >
                  {crawling ? 'Crawling...' : '⟳ Auto-Crawl'}
                </Button>
                <Button
                  variant="secondary"
                  onClick={() => {
                    setShowScan(!showScan);
                    if (!showScan) setDeviceModal(null);
                  }}
                >
                  ⌕ Scan Network
                </Button>
              </>
            )}
            {perms.canManage && (
              <Button variant="primary" onClick={openCreate}>
                + Add Device
              </Button>
            )}
          </>
        }
      />

      <FilterBar count={totalCount} countLabel="device(s)">
        <SearchInput
          value={searchInput}
          onChange={setSearchInput}
          placeholder="Search name, host, model, site, tag..."
          aria-label="Search devices"
        />
        <FilterSelect
          value={siteFilter}
          onChange={(v) => {
            setSiteFilter(v);
            setPage(1);
            navigateTo(hrefFor.devices({ site: v || undefined }), true);
          }}
          options={siteOptions}
          allLabel="All Sites"
          aria-label="Filter by site"
        />
        <FilterSelect
          value={statusFilter}
          onChange={(v) => {
            setStatusFilter(v);
            setPage(1);
          }}
          options={STATUS_OPTIONS}
          allLabel="All Status"
          aria-label="Filter by status"
        />
        <FilterSelect
          value={vendorFilter}
          onChange={(v) => {
            setVendorFilter(v);
            setPage(1);
          }}
          options={VENDOR_OPTIONS}
          allLabel="All Vendors"
          aria-label="Filter by vendor"
        />
      </FilterBar>

      {error && (
        <NoticeBanner
          tone="error"
          message={error}
          onDismiss={() => setError(null)}
          action={
            <Button size="sm" variant="secondary" onClick={() => void loadDevices()}>
              Retry
            </Button>
          }
        />
      )}

      {notice && <NoticeBanner tone="info" message={notice} onDismiss={() => setNotice(null)} />}

      {showScan && perms.canManage && (
        <SubnetScannerPanel
          creds={creds}
          onOnboarded={() => void loadDevices()}
          onNotice={setNotice}
          onClose={() => setShowScan(false)}
        />
      )}

      {deviceModal && perms.canManage && (
        <DeviceFormModal
          device={deviceModal.mode === 'edit' ? deviceModal.device : null}
          creds={creds}
          locations={locations}
          onSaved={(msg) => {
            setDeviceModal(null);
            setNotice(msg);
            toast.success(msg);
            void loadDevices();
          }}
          onClose={() => setDeviceModal(null)}
        />
      )}

      <div class="space-y-3">
        <DataTable
          columns={columns}
          rows={sorted}
          rowKey={(d) => d.device.id}
          loading={loading}
          loadingLabel="Loading devices…"
          emptyTitle="No devices match your filter"
          emptyDescription="Add a device manually or run a CIDR subnet scan to discover your network."
          emptyIcon="devices"
          emptyAction={
            perms.canManage ? (
              <Button variant="primary" onClick={openCreate}>
                Add First Device
              </Button>
            ) : undefined
          }
          onRowClick={(d) => navigateTo(hrefFor.device(d.device.id))}
          sortKey={sortField}
          sortDir={sortDir}
          onSortChange={(key, dir) => {
            setSortField(key as SortField);
            setSortDir(dir);
          }}
        />

        <PaginationBar
          page={page}
          totalPages={totalPages}
          total={totalCount}
          pageSize={PAGE_SIZE}
          onPageChange={setPage}
          itemLabel="device(s)"
        />
      </div>

      <ConfirmDialog {...confirmState} />
    </div>
  );
}
