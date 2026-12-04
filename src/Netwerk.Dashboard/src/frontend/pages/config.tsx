import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  ConfirmDialog,
  EmptyState,
  FormField,
  Input,
  LoadingState,
  Modal,
  NoticeBanner,
  PageHeader,
  Select,
  Textarea,
  useToast
} from '../components/ui';
import { useConfirm, usePermissions } from '../hooks';
import { EntityLink, hrefFor } from '../router';
import type { AuditLogEntry, CredentialProfileSummary, NetwerkConfigDto, UserIdentity } from '../types';
import { TOPOLOGY_POSITIONS_KEY } from './topology/topologyUtils';

const EMPTY_CRED_FORM = {
  id: '',
  name: '',
  protocol: 'snmp+ssh',
  snmpCommunity: '',
  snmpUsername: '',
  snmpAuthProtocol: 'SHA1',
  snmpAuthPassword: '',
  snmpPrivProtocol: 'AES128',
  snmpPrivPassword: '',
  sshUsername: 'admin',
  sshPassword: '',
  sshPrivateKeyPem: ''
};

export function ConfigPage({ identity }: { identity: UserIdentity }) {
  const [creds, setCreds] = useState<CredentialProfileSummary[]>([]);
  const [credForm, setCredForm] = useState(EMPTY_CRED_FORM);
  const [credModalOpen, setCredModalOpen] = useState(false);
  const [cfg, setCfg] = useState<NetwerkConfigDto | null>(null);
  const [audit, setAudit] = useState<AuditLogEntry[]>([]);
  const [loading, setLoading] = useState(true);
  const [savingCred, setSavingCred] = useState(false);
  const [savingCfg, setSavingCfg] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const { canEditConfig, isModuleEnabled } = usePermissions(identity);
  const { confirmState, requestConfirm } = useConfirm();
  const toast = useToast();

  const load = useCallback(() => {
    setLoading(true);
    Promise.all([
      api.get<CredentialProfileSummary[]>('/credentials'),
      api.get<NetwerkConfigDto>('/config'),
      api.get<AuditLogEntry[]>('/audit?limit=40')
    ])
      .then(([credList, configDto, auditList]) => {
        setCreds(credList);
        setCfg(configDto);
        setAudit(auditList);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load configuration.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, []);

  useEffect(() => {
    if (canEditConfig) {
      load();
    } else {
      setLoading(false);
    }
  }, [canEditConfig, load]);

  if (!canEditConfig) {
    return (
      <Card tone="danger" class="p-6 text-rose-400 text-sm">
        Administrator permissions are required to view configuration.
      </Card>
    );
  }

  const saveCred = async (e: Event) => {
    e.preventDefault();
    setSavingCred(true);
    setError(null);
    setNotice(null);
    try {
      await api.post('/credentials', {
        id: credForm.id || undefined,
        name: credForm.name.trim(),
        protocol: credForm.protocol,
        snmpCommunity: credForm.snmpCommunity || null,
        snmpUsername: credForm.snmpUsername || null,
        snmpAuthProtocol: credForm.protocol.startsWith('snmpv3') ? credForm.snmpAuthProtocol : null,
        snmpAuthPassword: credForm.snmpAuthPassword || null,
        snmpPrivProtocol: credForm.protocol.startsWith('snmpv3') ? credForm.snmpPrivProtocol : null,
        snmpPrivPassword: credForm.snmpPrivPassword || null,
        sshUsername: credForm.sshUsername || null,
        sshPassword: credForm.sshPassword || null,
        sshPrivateKeyPem: credForm.sshPrivateKeyPem || null
      });
      setCredForm(EMPTY_CRED_FORM);
      setCredModalOpen(false);
      const msg = 'Credential profile encrypted and saved to SQLite.';
      setNotice(msg);
      toast.success(msg);
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save credential profile.';
      setError(msg);
      toast.error(msg);
    } finally {
      setSavingCred(false);
    }
  };

  const openCreateCred = () => {
    setCredForm(EMPTY_CRED_FORM);
    setCredModalOpen(true);
  };

  const editCred = (c: CredentialProfileSummary) => {
    setCredForm({
      ...EMPTY_CRED_FORM,
      id: c.id,
      name: c.name,
      protocol: c.protocol,
      snmpUsername: c.snmpUsername ?? '',
      snmpAuthProtocol: c.snmpAuthProtocol ?? 'SHA1',
      snmpPrivProtocol: c.snmpPrivProtocol ?? 'AES128',
      sshUsername: c.sshUsername ?? ''
    });
    setCredModalOpen(true);
  };

  const confirmDeleteCred = (c: CredentialProfileSummary) => {
    requestConfirm({
      title: 'Delete Credential Profile',
      message: (
        <span>
          Delete credential profile <strong class="text-slate-100">{c.name}</strong> ({c.protocol})? Devices
          referencing this profile will fail to poll until reassigned.
        </span>
      ),
      confirmLabel: 'Delete Profile',
      tone: 'danger',
      onConfirm: async () => {
        setError(null);
        setNotice(null);
        try {
          await api.del(`/credentials/${encodeURIComponent(c.id)}`);
          const msg = `Deleted credential profile "${c.name}".`;
          setNotice(msg);
          toast.success(msg);
          if (credForm.id === c.id) {
            setCredForm(EMPTY_CRED_FORM);
          }
          load();
        } catch (err) {
          const msg = err instanceof Error ? err.message : `Failed to delete "${c.name}".`;
          setError(msg);
          toast.error(msg);
          throw err;
        }
      }
    });
  };

  const saveConfig = async (e: Event) => {
    e.preventDefault();
    if (!cfg) return;
    setSavingCfg(true);
    setError(null);
    setNotice(null);
    try {
      const updated = await api.put<NetwerkConfigDto>('/config', cfg);
      setCfg(updated);
      const msg = 'Bootstrap configuration saved.';
      setNotice(msg);
      toast.success(msg);
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save configuration.';
      setError(msg);
      toast.error(msg);
    } finally {
      setSavingCfg(false);
    }
  };

  const confirmClearAllDevices = () => {
    requestConfirm({
      title: 'Clear All Devices & Connections',
      message:
        'Remove all managed devices, discovered snapshots/neighbors, and manual topology connections? Credential profiles and settings will be preserved.',
      confirmLabel: 'Yes, Clear All',
      tone: 'danger',
      onConfirm: async () => {
        setError(null);
        setNotice(null);
        try {
          const res = await api.del<{ ok: boolean; devicesRemoved: number; linksRemoved: number }>('/devices');
          try {
            window.localStorage.removeItem(TOPOLOGY_POSITIONS_KEY);
          } catch {
            // Ignore storage errors
          }
          const msg = `Cleared ${res.devicesRemoved} device(s) and ${res.linksRemoved} manual connection(s).`;
          setNotice(msg);
          toast.success(msg);
          load();
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to clear inventory.';
          setError(msg);
          toast.error(msg);
          throw err;
        }
      }
    });
  };

  const showSnmpV3 = credForm.protocol === 'snmpv3' || credForm.protocol === 'snmpv3+ssh';
  const showSnmpV2 = credForm.protocol === 'snmpv2c' || credForm.protocol === 'snmp+ssh';
  const showSsh = credForm.protocol === 'ssh' || credForm.protocol === 'snmp+ssh' || credForm.protocol === 'snmpv3+ssh';
  const showOpnsenseApi = credForm.protocol === 'opnsense-api';
  const showProxmoxApi = credForm.protocol === 'proxmox-api';

  return (
    <div class="space-y-6">
      <PageHeader
        title="Configuration"
        subtitle="Encrypted credential profiles, polling and alarm thresholds, inventory maintenance, and audit trail."
        actions={
          isModuleEnabled('discovery') ? (
            <EntityLink href={hrefFor.devices()} class="btn-secondary">
              Subnet Discovery on Devices →
            </EntityLink>
          ) : undefined
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}
      {notice && <NoticeBanner message={notice} tone="success" onDismiss={() => setNotice(null)} />}

      <Card class="space-y-4">
        <div class="flex items-center justify-between gap-2">
          <h2 class="font-semibold text-slate-200">Encrypted Credential Profiles (SQLite + DataProtection)</h2>
          <Button variant="primary" size="sm" onClick={openCreateCred}>
            + Add Credential Profile
          </Button>
        </div>

        {loading && creds.length === 0 ? (
          <LoadingState label="Loading credential profiles…" compact />
        ) : creds.length === 0 ? (
          <EmptyState
            icon="config"
            title="No credential profiles yet"
            description="Create an encrypted SNMP, SSH, OPNsense, or Proxmox API credential profile."
            action={
              <Button variant="primary" size="sm" onClick={openCreateCred}>
                + Add Credential Profile
              </Button>
            }
            compact
          />
        ) : (
          <div class="divide-y divide-slate-800 text-xs">
            {creds.map((c) => (
              <div key={c.id} class="py-2.5 flex items-center justify-between gap-2">
                <div class="flex flex-wrap items-center gap-2">
                  <span class="font-semibold text-slate-100">{c.name}</span>
                  <Badge variant="neutral" size="xs">
                    {c.protocol}
                  </Badge>
                  {c.snmpUsername && (
                    <span class="text-slate-400">
                      SNMPv3: {c.snmpUsername}
                      {c.snmpAuthProtocol
                        ? ` (${c.snmpAuthProtocol}${c.snmpPrivProtocol && c.snmpPrivProtocol !== 'None' ? `/${c.snmpPrivProtocol}` : ''})`
                        : ''}
                    </span>
                  )}
                  {c.sshUsername && <span class="text-slate-400">SSH: {c.sshUsername}</span>}
                  {c.hasSnmpCommunity && (
                    <Badge variant="success" size="xs">
                      SNMP secret
                    </Badge>
                  )}
                  {c.hasSnmpAuthPassword && (
                    <Badge variant="success" size="xs">
                      Auth pwd
                    </Badge>
                  )}
                  {c.hasSnmpPrivPassword && (
                    <Badge variant="success" size="xs">
                      Priv pwd
                    </Badge>
                  )}
                  {c.hasSshPassword && (
                    <Badge variant="info" size="xs">
                      SSH pwd
                    </Badge>
                  )}
                  {c.hasSshPrivateKey && (
                    <Badge variant="warning" size="xs">
                      PEM key
                    </Badge>
                  )}
                </div>
                <div class="flex gap-1.5 shrink-0">
                  <Button variant="secondary" size="sm" onClick={() => editCred(c)}>
                    Edit
                  </Button>
                  <Button variant="danger" size="sm" onClick={() => confirmDeleteCred(c)}>
                    Delete
                  </Button>
                </div>
              </div>
            ))}
          </div>
        )}
      </Card>

      {loading && !cfg ? (
        <Card>
          <LoadingState label="Loading polling settings…" compact />
        </Card>
      ) : cfg ? (
        <Card>
          <form onSubmit={saveConfig} class="space-y-4">
            <h2 class="font-semibold text-slate-200">Polling &amp; Alarm Thresholds</h2>
            <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-6 gap-3">
              <FormField label="Poll Interval (s)">
                <Input
                  type="number"
                  min={5}
                  value={cfg.polling.defaultPollIntervalSeconds}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: { ...cfg.polling, defaultPollIntervalSeconds: Number((e.target as HTMLInputElement).value) }
                    })
                  }
                />
              </FormField>
              <FormField label="ICMP Poll (min)">
                <Input
                  type="number"
                  min={1}
                  value={cfg.polling.icmpPollIntervalMinutes ?? 30}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: {
                        ...cfg.polling,
                        icmpPollIntervalMinutes: Number((e.target as HTMLInputElement).value) || 30
                      }
                    })
                  }
                />
              </FormField>
              <FormField label="Backup Interval (min)">
                <Input
                  type="number"
                  min={5}
                  value={cfg.polling.backupIntervalMinutes}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: { ...cfg.polling, backupIntervalMinutes: Number((e.target as HTMLInputElement).value) }
                    })
                  }
                />
              </FormField>
              <FormField label="Test Scheduler Tick (s)">
                <Input
                  type="number"
                  min={5}
                  value={cfg.polling.testSchedulerTickSeconds}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: { ...cfg.polling, testSchedulerTickSeconds: Number((e.target as HTMLInputElement).value) }
                    })
                  }
                />
              </FormField>
              <FormField label="High CPU Alarm (%)">
                <Input
                  type="number"
                  min={10}
                  max={100}
                  value={cfg.polling.highCpuThresholdPercent}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: { ...cfg.polling, highCpuThresholdPercent: Number((e.target as HTMLInputElement).value) }
                    })
                  }
                />
              </FormField>
              <FormField label="High Temp Alarm (°C)">
                <Input
                  type="number"
                  min={20}
                  max={120}
                  value={cfg.polling.highTempThresholdCelsius}
                  onInput={(e) =>
                    setCfg({
                      ...cfg,
                      polling: { ...cfg.polling, highTempThresholdCelsius: Number((e.target as HTMLInputElement).value) }
                    })
                  }
                />
              </FormField>
            </div>
            <div class="flex flex-wrap items-center justify-between gap-3 pt-2 border-t border-slate-800 text-xs">
              <div class="flex flex-wrap items-center gap-4">
                <label class="flex items-center gap-2 text-slate-300 cursor-pointer select-none">
                  <input
                    type="checkbox"
                    checked={!!cfg.polling.autoCrawlEnabled}
                    onChange={(e) =>
                      setCfg({
                        ...cfg,
                        polling: { ...cfg.polling, autoCrawlEnabled: (e.target as HTMLInputElement).checked }
                      })
                    }
                  />
                  Enable Scheduled Auto-Crawl of Private Networks (RFC 1918)
                </label>
                <label class="flex items-center gap-2 text-slate-400">
                  <span>Interval (min):</span>
                  <Input
                    autoWidth
                    class="w-20"
                    type="number"
                    min={5}
                    value={cfg.polling.autoCrawlIntervalMinutes ?? 60}
                    onInput={(e) =>
                      setCfg({
                        ...cfg,
                        polling: {
                          ...cfg.polling,
                          autoCrawlIntervalMinutes: Number((e.target as HTMLInputElement).value) || 60
                        }
                      })
                    }
                  />
                </label>
              </div>
              <Button type="submit" variant="primary" size="sm" loading={savingCfg}>
                Save Settings
              </Button>
            </div>
          </form>
        </Card>
      ) : null}

      <Card tone="danger" class="space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 class="font-semibold text-rose-300">Inventory Reset</h2>
            <p class="text-xs text-slate-400 mt-0.5">
              Remove all managed devices, discovered snapshots/neighbors, and manual topology connections. Credential
              profiles and settings are kept.
            </p>
          </div>
          <Button variant="danger" size="sm" class="shrink-0" onClick={confirmClearAllDevices}>
            Clear All Devices &amp; Connections
          </Button>
        </div>
      </Card>

      <Card class="space-y-3">
        <div class="flex items-center justify-between">
          <h2 class="font-semibold text-slate-200">Recent Audit Trail</h2>
          <Button variant="secondary" size="sm" onClick={load} loading={loading && audit.length > 0}>
            Refresh
          </Button>
        </div>
        {loading && audit.length === 0 ? (
          <LoadingState label="Loading audit trail…" compact />
        ) : audit.length === 0 ? (
          <EmptyState icon="logs" title="No audit entries recorded yet" compact />
        ) : (
          <div class="overflow-x-auto max-h-72 rounded-lg border border-slate-800/80">
            <table class="w-full text-xs text-left">
              <thead class="table-head">
                <tr>
                  <th class="px-3 py-2">Time</th>
                  <th class="px-3 py-2">Actor</th>
                  <th class="px-3 py-2">Action</th>
                  <th class="px-3 py-2">Target</th>
                  <th class="px-3 py-2">Details</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800/70">
                {audit.map((a) => (
                  <tr key={a.id} class="hover:bg-slate-800/40 transition-colors">
                    <td class="px-3 py-1.5 text-slate-500 whitespace-nowrap">
                      {new Date(a.timestamp).toLocaleString()}
                    </td>
                    <td class="px-3 py-1.5 text-slate-200 font-medium">{a.actor}</td>
                    <td class="px-3 py-1.5 font-mono text-sky-300">{a.action}</td>
                    <td class="px-3 py-1.5 text-slate-300">{a.target}</td>
                    <td class={`px-3 py-1.5 ${a.success ? 'text-slate-400' : 'text-rose-400'}`}>{a.details}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      {credModalOpen && (
        <Modal
          size="lg"
          title={credForm.id ? 'Edit Credential Profile' : 'Add Credential Profile'}
          subtitle="Secrets are encrypted at rest using ASP.NET Core DataProtection."
          onClose={() => {
            setCredModalOpen(false);
            setCredForm(EMPTY_CRED_FORM);
          }}
          footer={
            <div class="flex items-center justify-end gap-2">
              <Button
                variant="secondary"
                onClick={() => {
                  setCredModalOpen(false);
                  setCredForm(EMPTY_CRED_FORM);
                }}
              >
                Cancel
              </Button>
              <Button type="submit" form="cred-profile-form" variant="primary" loading={savingCred}>
                {credForm.id ? 'Update Credential Profile' : 'Save Credential Profile'}
              </Button>
            </div>
          }
        >
          <form id="cred-profile-form" onSubmit={saveCred} class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Profile Name" required>
              <Input
                placeholder="Profile Name"
                required
                value={credForm.name}
                onInput={(e) => setCredForm({ ...credForm, name: (e.target as HTMLInputElement).value })}
              />
            </FormField>
            <FormField label="Protocol">
              <Select
                value={credForm.protocol}
                onChange={(e) => setCredForm({ ...credForm, protocol: (e.target as HTMLSelectElement).value })}
              >
                <option value="snmp+ssh">SNMP v2c + SSH</option>
                <option value="snmpv3+ssh">SNMP v3 + SSH</option>
                <option value="opnsense-api">OPNsense REST API (Key + Secret)</option>
                <option value="proxmox-api">Proxmox VE API (Token ID + Secret)</option>
                <option value="snmpv2c">SNMP v2c</option>
                <option value="snmpv3">SNMP v3 (AuthPriv / AuthNoPriv)</option>
                <option value="ssh">SSH Only</option>
              </Select>
            </FormField>

            {showOpnsenseApi && (
              <>
                <FormField label="OPNsense API Key">
                  <Input
                    placeholder="OPNsense API Key"
                    value={credForm.sshUsername}
                    onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
                <FormField label="OPNsense API Secret">
                  <Input
                    type="password"
                    placeholder={credForm.id ? 'Leave blank to keep' : 'OPNsense API Secret'}
                    value={credForm.sshPassword}
                    onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
              </>
            )}

            {showProxmoxApi && (
              <>
                <FormField label="Proxmox Token ID">
                  <Input
                    placeholder="e.g. root@pam!netwerk"
                    value={credForm.sshUsername}
                    onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
                <FormField label="Proxmox Token Secret">
                  <Input
                    type="password"
                    placeholder={credForm.id ? 'Leave blank to keep' : 'Proxmox API Token Secret'}
                    value={credForm.sshPassword}
                    onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
              </>
            )}

            {showSnmpV2 && (
              <FormField label="SNMP Community" class="sm:col-span-2">
                <Input
                  type="password"
                  placeholder={credForm.id ? 'Leave blank to keep' : 'SNMP Community'}
                  value={credForm.snmpCommunity}
                  onInput={(e) => setCredForm({ ...credForm, snmpCommunity: (e.target as HTMLInputElement).value })}
                />
              </FormField>
            )}

            {showSnmpV3 && (
              <>
                <FormField label="SNMPv3 Username" required>
                  <Input
                    placeholder="SNMPv3 Username"
                    required
                    value={credForm.snmpUsername}
                    onInput={(e) => setCredForm({ ...credForm, snmpUsername: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
                <FormField label="SNMPv3 Auth Protocol">
                  <Select
                    value={credForm.snmpAuthProtocol}
                    onChange={(e) =>
                      setCredForm({ ...credForm, snmpAuthProtocol: (e.target as HTMLSelectElement).value })
                    }
                  >
                    <option value="SHA1">Auth: SHA-1</option>
                    <option value="SHA256">Auth: SHA-256</option>
                    <option value="SHA384">Auth: SHA-384</option>
                    <option value="SHA512">Auth: SHA-512</option>
                    <option value="MD5">Auth: MD5</option>
                    <option value="None">Auth: None (noAuthNoPriv)</option>
                  </Select>
                </FormField>
                {credForm.snmpAuthProtocol !== 'None' && (
                  <FormField label="SNMPv3 Auth Password">
                    <Input
                      type="password"
                      placeholder={credForm.id ? 'Leave blank to keep' : 'SNMPv3 Auth Password'}
                      value={credForm.snmpAuthPassword}
                      onInput={(e) =>
                        setCredForm({ ...credForm, snmpAuthPassword: (e.target as HTMLInputElement).value })
                      }
                    />
                  </FormField>
                )}
                {credForm.snmpAuthProtocol !== 'None' && (
                  <FormField label="SNMPv3 Privacy Protocol">
                    <Select
                      value={credForm.snmpPrivProtocol}
                      onChange={(e) =>
                        setCredForm({ ...credForm, snmpPrivProtocol: (e.target as HTMLSelectElement).value })
                      }
                    >
                      <option value="AES128">Privacy: AES-128</option>
                      <option value="AES192">Privacy: AES-192</option>
                      <option value="AES256">Privacy: AES-256</option>
                      <option value="DES">Privacy: DES</option>
                      <option value="None">Privacy: None (authNoPriv)</option>
                    </Select>
                  </FormField>
                )}
                {credForm.snmpAuthProtocol !== 'None' && credForm.snmpPrivProtocol !== 'None' && (
                  <FormField label="SNMPv3 Privacy Password" class="sm:col-span-2">
                    <Input
                      type="password"
                      placeholder={credForm.id ? 'Leave blank to keep' : 'SNMPv3 Priv Password'}
                      value={credForm.snmpPrivPassword}
                      onInput={(e) =>
                        setCredForm({ ...credForm, snmpPrivPassword: (e.target as HTMLInputElement).value })
                      }
                    />
                  </FormField>
                )}
              </>
            )}

            {showSsh && (
              <>
                <FormField label="SSH Username">
                  <Input
                    placeholder="SSH Username"
                    value={credForm.sshUsername}
                    onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
                <FormField label="SSH Password">
                  <Input
                    type="password"
                    placeholder={credForm.id ? 'Leave blank to keep' : 'SSH Password'}
                    value={credForm.sshPassword}
                    onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })}
                  />
                </FormField>
                <FormField label="SSH Private Key PEM (optional)" class="sm:col-span-2">
                  <Textarea
                    class="font-mono text-xs"
                    rows={3}
                    placeholder={
                      credForm.id
                        ? 'Leave blank to keep existing'
                        : 'Optional SSH Private Key PEM (-----BEGIN OPENSSH PRIVATE KEY-----)'
                    }
                    value={credForm.sshPrivateKeyPem}
                    onInput={(e) =>
                      setCredForm({ ...credForm, sshPrivateKeyPem: (e.target as HTMLTextAreaElement).value })
                    }
                  />
                </FormField>
              </>
            )}
          </form>
        </Modal>
      )}

      <ConfirmDialog {...confirmState} />
    </div>
  );
}
