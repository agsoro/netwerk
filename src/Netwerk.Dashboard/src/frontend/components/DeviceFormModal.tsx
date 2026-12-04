import { useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import type { CredentialProfileSummary, DeviceRuntimeState, LocationSummary } from '../types';
import { DeviceIcon, LOCATION_TYPES } from './DeviceIcon';
import { Button, FormField, Input, Modal, NoticeBanner, Select, useToast } from './ui';

const CUSTOM_LOCATION_SENTINEL = '__custom__';
const FORM_ID = 'netwerk-device-form';

interface DeviceFormState {
  id: string;
  name: string;
  host: string;
  driverType: string;
  vendorProfile: string;
  snmpPort: number;
  sshPort: number;
  credentialProfileId: string;
  site: string;
  pollIntervalSeconds: string;
  notes: string;
  enabled: boolean;
  tags: string[];
}

function buildInitialState(device?: DeviceRuntimeState | null): DeviceFormState {
  if (!device) {
    return {
      id: '',
      name: '',
      host: '',
      driverType: 'snmp+ssh',
      vendorProfile: 'mikrotik-routeros',
      snmpPort: 161,
      sshPort: 22,
      credentialProfileId: '',
      site: 'default',
      pollIntervalSeconds: '',
      notes: '',
      enabled: true,
      tags: []
    };
  }

  return {
    id: device.device.id,
    name: device.device.name,
    host: device.device.host,
    driverType: device.device.driverType,
    vendorProfile: device.device.vendorProfile,
    snmpPort: device.device.snmpPort ?? 161,
    sshPort: device.device.sshPort ?? 22,
    credentialProfileId: device.device.credentialProfileId ?? '',
    site: device.device.site || 'default',
    pollIntervalSeconds: device.device.pollIntervalSeconds ? String(device.device.pollIntervalSeconds) : '',
    notes: device.device.notes ?? '',
    enabled: device.device.enabled ?? true,
    tags: device.device.tags ?? []
  };
}

function defaultTagFor(vendorProfile: string, driverType: string): string {
  if (vendorProfile === 'mikrotik-routeros') return 'mikrotik';
  if (vendorProfile === 'opnsense' || driverType === 'opnsense-api') return 'opnsense';
  if (vendorProfile === 'proxmox' || driverType === 'proxmox-api') return 'proxmox';
  if (vendorProfile === 'netgear') return 'netgear';
  if (vendorProfile === 'zyxel-ap') return 'zyxel';
  if (vendorProfile === 'avm-fritzbox') return 'fritzbox';
  return 'network';
}

export function DeviceFormModal({
  device,
  creds,
  locations,
  onSaved,
  onClose
}: {
  device?: DeviceRuntimeState | null;
  creds: CredentialProfileSummary[];
  locations: LocationSummary[];
  onSaved: (message: string) => void;
  onClose: () => void;
}) {
  const isEdit = Boolean(device?.device.id);
  const toast = useToast();
  const [form, setForm] = useState<DeviceFormState>(() => buildInitialState(device));
  const [customLocationMode, setCustomLocationMode] = useState(false);
  const [newLocationName, setNewLocationName] = useState('');
  const [newLocationType, setNewLocationType] = useState('site');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Merge available locations with the device's current site (if not already present)
  const locationOptions = useMemo(() => {
    const map = new Map<string, { name: string; locationType?: string }>();
    for (const loc of locations) {
      if (loc.name) {
        map.set(loc.name.toLowerCase(), { name: loc.name, locationType: loc.locationType });
      }
    }
    const currentSite = form.site.trim();
    if (currentSite && !map.has(currentSite.toLowerCase())) {
      map.set(currentSite.toLowerCase(), { name: currentSite });
    }
    if (!map.has('default')) {
      map.set('default', { name: 'default', locationType: 'site' });
    }
    return Array.from(map.values()).sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
  }, [locations, form.site]);

  const handleSubmit = async (e: Event) => {
    e.preventDefault();
    setError(null);

    const trimmedName = form.name.trim();
    const trimmedHost = form.host.trim();
    if (!trimmedName || !trimmedHost) {
      setError('Device name and host are required.');
      return;
    }

    const resolvedSite = customLocationMode
      ? newLocationName.trim() || 'default'
      : form.site.trim() || 'default';

    setSaving(true);
    try {
      // If user explicitly entered a new location name, register its metadata if it doesn't already exist
      if (
        customLocationMode &&
        newLocationName.trim() &&
        !locations.some((l) => l.name.toLowerCase() === newLocationName.trim().toLowerCase())
      ) {
        await api.post('/locations', {
          id: '',
          name: newLocationName.trim(),
          locationType: newLocationType,
          parentLocation: null,
          description: null
        });
      }

      const pollInt = form.pollIntervalSeconds.trim() ? Number(form.pollIntervalSeconds) : null;
      const tags =
        isEdit && form.tags.length > 0
          ? form.tags
          : [defaultTagFor(form.vendorProfile, form.driverType)];

      await api.post('/devices', {
        id: form.id || undefined,
        name: trimmedName,
        host: trimmedHost,
        driverType: form.driverType,
        vendorProfile: form.vendorProfile,
        snmpPort: Number(form.snmpPort) || 161,
        sshPort: Number(form.sshPort) || 22,
        credentialProfileId: form.credentialProfileId || null,
        site: resolvedSite,
        pollIntervalSeconds: pollInt && pollInt > 0 ? pollInt : null,
        notes: form.notes.trim() || null,
        tags,
        enabled: form.enabled
      });

      const msg = isEdit ? `Device "${trimmedName}" updated.` : `Device "${trimmedName}" saved.`;
      toast.success(msg);
      onSaved(msg);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save device.');
    } finally {
      setSaving(false);
    }
  };

  const secondaryPortLabel =
    form.driverType === 'proxmox-api'
      ? 'Proxmox API Port'
      : form.driverType === 'opnsense-api'
        ? 'HTTPS API Port'
        : 'SSH Port';

  const secondaryPortPlaceholder =
    form.driverType === 'proxmox-api'
      ? '8006'
      : form.driverType === 'opnsense-api'
        ? '443'
        : '22';

  const locationTypeLabel = (type?: string) => {
    if (!type) return '';
    const found = LOCATION_TYPES.find((t) => t.value === type.toLowerCase());
    return found ? ` (${found.label})` : ` (${type})`;
  };

  return (
    <Modal
      open
      onClose={onClose}
      layer="nested"
      size="lg"
      title={
        <span class="flex items-center gap-3 min-w-0">
          <DeviceIcon
            hint={{
              name: form.name || 'Device',
              model: device?.model,
              vendorProfile: form.vendorProfile,
              sysDescr: device?.sysDescr,
              interfaceCount: device?.interfaceCount,
              isManaged: true
            }}
            size={26}
          />
          <span class="truncate">
            {isEdit ? `Edit Device: ${device?.device.name}` : 'Add Managed Device'}
          </span>
        </span>
      }
      subtitle={
        isEdit
          ? `${device?.device.host}${device?.model ? ` · ${device.model}` : ''}`
          : 'Configure connection, credentials, and location for a managed host.'
      }
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" form={FORM_ID} loading={saving}>
            {saving ? 'Saving...' : isEdit ? 'Update Device' : 'Save Device'}
          </Button>
        </>
      }
    >
      <form id={FORM_ID} onSubmit={handleSubmit} class="space-y-5 text-xs">
        {error && <NoticeBanner tone="error" message={error} onDismiss={() => setError(null)} />}

        {/* Identity & Location */}
        <div class="space-y-3">
          <div class="text-[11px] font-semibold uppercase tracking-wider text-slate-400">
            Identity &amp; Location
          </div>
          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Device Name" required>
              <Input
                type="text"
                required
                placeholder="e.g. CRS326-Core"
                value={form.name}
                onInput={(e) => setForm({ ...form, name: (e.target as HTMLInputElement).value })}
              />
            </FormField>

            <FormField label="Host / IP Address" required>
              <Input
                type="text"
                required
                class="font-mono"
                placeholder="e.g. 192.168.88.1"
                value={form.host}
                onInput={(e) => setForm({ ...form, host: (e.target as HTMLInputElement).value })}
              />
            </FormField>
          </div>

          <div class="space-y-2">
            <FormField label="Location">
              <Select
                value={customLocationMode ? CUSTOM_LOCATION_SENTINEL : form.site}
                onChange={(e) => {
                  const val = (e.target as HTMLSelectElement).value;
                  if (val === CUSTOM_LOCATION_SENTINEL) {
                    setCustomLocationMode(true);
                    setNewLocationName('');
                  } else {
                    setCustomLocationMode(false);
                    setForm({ ...form, site: val });
                  }
                }}
              >
                {locationOptions.map((loc) => (
                  <option key={loc.name} value={loc.name}>
                    {loc.name}{locationTypeLabel(loc.locationType)}
                  </option>
                ))}
                <option value={CUSTOM_LOCATION_SENTINEL}>+ New location...</option>
              </Select>
            </FormField>

            {customLocationMode && (
              <div class="grid grid-cols-1 sm:grid-cols-2 gap-3 p-3 rounded-xl bg-slate-950 border border-slate-800">
                <FormField label="New Location Name" required>
                  <Input
                    type="text"
                    required
                    placeholder="e.g. Rack-A1, Office, Basement"
                    value={newLocationName}
                    onInput={(e) => setNewLocationName((e.target as HTMLInputElement).value)}
                  />
                </FormField>
                <FormField label="Location Type">
                  <Select
                    value={newLocationType}
                    onChange={(e) => setNewLocationType((e.target as HTMLSelectElement).value)}
                  >
                    {LOCATION_TYPES.map((t) => (
                      <option key={t.value} value={t.value}>{t.label}</option>
                    ))}
                  </Select>
                </FormField>
              </div>
            )}
          </div>
        </div>

        {/* Connection & Driver */}
        <div class="space-y-3 pt-2 border-t border-slate-800/80">
          <div class="text-[11px] font-semibold uppercase tracking-wider text-slate-400">
            Driver &amp; Credentials
          </div>
          <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Driver Type">
              <Select
                value={form.driverType}
                onChange={(e) => {
                  const drv = (e.target as HTMLSelectElement).value;
                  setForm({
                    ...form,
                    driverType: drv,
                    vendorProfile:
                      drv === 'opnsense-api' ? 'opnsense' : drv === 'proxmox-api' ? 'proxmox' : form.vendorProfile,
                    sshPort:
                      drv === 'proxmox-api'
                        ? 8006
                        : drv === 'opnsense-api' && form.sshPort === 22
                          ? 443
                          : form.sshPort
                  });
                }}
              >
                <option value="snmp+ssh">SNMP + SSH</option>
                <option value="opnsense-api">OPNsense REST API (HTTPS)</option>
                <option value="proxmox-api">Proxmox VE API (HTTPS :8006)</option>
                <option value="snmp">SNMP only</option>
                <option value="ssh">SSH CLI only</option>
                <option value="ping">ICMP Ping only</option>
              </Select>
            </FormField>

            <FormField label="Vendor Profile">
              <Select
                value={form.vendorProfile}
                onChange={(e) => setForm({ ...form, vendorProfile: (e.target as HTMLSelectElement).value })}
              >
                <option value="mikrotik-routeros">MikroTik RouterOS</option>
                <option value="netgear">Netgear Managed / Smart Switch</option>
                <option value="zyxel-ap">Zyxel Access Point (NWA / WAX)</option>
                <option value="avm-fritzbox">AVM FRITZ!Box / Repeater</option>
                <option value="opnsense">OPNsense Firewall</option>
                <option value="proxmox">Proxmox VE Hypervisor</option>
                <option value="generic-posix">Generic POSIX / Linux</option>
              </Select>
            </FormField>

            <FormField label="Credential Profile" class="sm:col-span-2">
              <Select
                value={form.credentialProfileId}
                onChange={(e) => setForm({ ...form, credentialProfileId: (e.target as HTMLSelectElement).value })}
              >
                <option value="">No credential profile</option>
                {creds.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name} ({c.protocol})
                  </option>
                ))}
              </Select>
            </FormField>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-3 gap-3">
            <FormField label="SNMP Port">
              <Input
                class="font-mono"
                type="number"
                min={1}
                max={65535}
                placeholder="161"
                value={form.snmpPort}
                onInput={(e) => setForm({ ...form, snmpPort: Number((e.target as HTMLInputElement).value) })}
              />
            </FormField>

            <FormField label={secondaryPortLabel}>
              <Input
                class="font-mono"
                type="number"
                min={1}
                max={65535}
                placeholder={secondaryPortPlaceholder}
                value={form.sshPort}
                onInput={(e) => setForm({ ...form, sshPort: Number((e.target as HTMLInputElement).value) })}
              />
            </FormField>

            <FormField label="Poll Interval (s)">
              <Input
                class="font-mono"
                type="number"
                min={5}
                placeholder="Default"
                value={form.pollIntervalSeconds}
                onInput={(e) => setForm({ ...form, pollIntervalSeconds: (e.target as HTMLInputElement).value })}
              />
            </FormField>
          </div>
        </div>

        {/* Notes & Monitoring */}
        <div class="space-y-3 pt-2 border-t border-slate-800/80">
          <FormField label="Notes (optional)">
            <Input
              type="text"
              placeholder="e.g. Main uplink router, rack unit U4"
              value={form.notes}
              onInput={(e) => setForm({ ...form, notes: (e.target as HTMLInputElement).value })}
            />
          </FormField>

          <label class="inline-flex items-center gap-2.5 cursor-pointer select-none">
            <input
              type="checkbox"
              class="rounded border-slate-700 bg-slate-950 text-sky-500 focus:ring-sky-500"
              checked={form.enabled}
              onChange={(e) => setForm({ ...form, enabled: (e.target as HTMLInputElement).checked })}
            />
            <span class="text-slate-300">Enable automatic polling for this device</span>
          </label>
        </div>
      </form>
    </Modal>
  );
}
