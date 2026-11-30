import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { NoticeBanner, PageHeader } from '../components/ui';
import { EntityLink, hrefFor } from '../router';
import type { AuditLogEntry, CredentialProfileSummary, NetwerkConfigDto, UserIdentity } from '../types';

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
  const [cfg, setCfg] = useState<NetwerkConfigDto | null>(null);
  const [audit, setAudit] = useState<AuditLogEntry[]>([]);
  const [msg, setMsg] = useState<string | null>(null);
  const [confirmClearDevices, setConfirmClearDevices] = useState(false);
  const [clearingDevices, setClearingDevices] = useState(false);

  const load = () => {
    api.get<CredentialProfileSummary[]>('/credentials').then(setCreds).catch(() => {});
    api.get<NetwerkConfigDto>('/config').then(setCfg).catch(() => {});
    api.get<AuditLogEntry[]>('/audit?limit=40').then(setAudit).catch(() => {});
  };

  useEffect(() => {
    if (identity.permissions.canEditConfig) {
      load();
    }
  }, [identity]);

  if (!identity.permissions.canEditConfig) {
    return <div class="card p-6 text-rose-400 text-sm">Administrator permissions are required to view configuration.</div>;
  }

  const saveCred = async (e: Event) => {
    e.preventDefault();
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
      setMsg('Credential profile encrypted and saved to SQLite.');
      load();
    } catch (err) {
      setMsg((err as Error).message);
    }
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
  };

  const saveConfig = async (e: Event) => {
    e.preventDefault();
    if (!cfg) return;
    try {
      const updated = await api.put<NetwerkConfigDto>('/config', cfg);
      setCfg(updated);
      setMsg('Bootstrap configuration saved.');
      load();
    } catch (err) {
      setMsg((err as Error).message);
    }
  };

  const clearAllDevices = async () => {
    setClearingDevices(true);
    try {
      const res = await api.del<{ ok: boolean; devicesRemoved: number; linksRemoved: number }>('/devices');
      try {
        window.localStorage.removeItem('netwerk.topology.positions.v1');
      } catch {
        // Ignore storage errors
      }
      setConfirmClearDevices(false);
      setMsg(`Cleared ${res.devicesRemoved} device(s) and ${res.linksRemoved} manual connection(s).`);
      load();
    } catch (err) {
      setMsg((err as Error).message);
    } finally {
      setClearingDevices(false);
    }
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
          identity.modules.discovery ? (
            <EntityLink href={hrefFor.devices()} class="btn-secondary">
              Subnet Discovery on Devices →
            </EntityLink>
          ) : undefined
        }
      />

      {msg && <NoticeBanner message={msg} onDismiss={() => setMsg(null)} />}

      <div class="card p-4 space-y-4">
        <div class="flex items-center justify-between">
          <h2 class="font-semibold text-slate-200">Encrypted Credential Profiles (SQLite + DataProtection)</h2>
          {credForm.id && (
            <button onClick={() => setCredForm(EMPTY_CRED_FORM)} class="btn-secondary text-xs">
              Cancel Edit
            </button>
          )}
        </div>

        <form onSubmit={saveCred} class="grid grid-cols-1 md:grid-cols-4 gap-3">
          <input class="input-field" placeholder="Profile Name" required value={credForm.name} onInput={(e) => setCredForm({ ...credForm, name: (e.target as HTMLInputElement).value })} />
          <select class="input-field" value={credForm.protocol} onChange={(e) => setCredForm({ ...credForm, protocol: (e.target as HTMLSelectElement).value })}>
            <option value="snmp+ssh">SNMP v2c + SSH</option>
            <option value="snmpv3+ssh">SNMP v3 + SSH</option>
            <option value="opnsense-api">OPNsense REST API (Key + Secret)</option>
            <option value="proxmox-api">Proxmox VE API (Token ID + Secret)</option>
            <option value="snmpv2c">SNMP v2c</option>
            <option value="snmpv3">SNMP v3 (AuthPriv / AuthNoPriv)</option>
            <option value="ssh">SSH Only</option>
          </select>

          {showOpnsenseApi && (
            <>
              <input class="input-field" placeholder="OPNsense API Key" value={credForm.sshUsername} onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })} />
              <input class="input-field" type="password" placeholder={credForm.id ? 'OPNsense API Secret (leave blank to keep)' : 'OPNsense API Secret'} value={credForm.sshPassword} onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })} />
            </>
          )}

          {showProxmoxApi && (
            <>
              <input class="input-field" placeholder="Token ID (e.g. root@pam!netwerk)" value={credForm.sshUsername} onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })} />
              <input class="input-field" type="password" placeholder={credForm.id ? 'Token Secret (leave blank to keep)' : 'Proxmox API Token Secret'} value={credForm.sshPassword} onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })} />
            </>
          )}

          {showSnmpV2 && (
            <input class="input-field" type="password" placeholder={credForm.id ? 'SNMP Community (leave blank to keep)' : 'SNMP Community'} value={credForm.snmpCommunity} onInput={(e) => setCredForm({ ...credForm, snmpCommunity: (e.target as HTMLInputElement).value })} />
          )}

          {showSnmpV3 && (
            <>
              <input class="input-field" placeholder="SNMPv3 Username" required value={credForm.snmpUsername} onInput={(e) => setCredForm({ ...credForm, snmpUsername: (e.target as HTMLInputElement).value })} />
              <select class="input-field" value={credForm.snmpAuthProtocol} onChange={(e) => setCredForm({ ...credForm, snmpAuthProtocol: (e.target as HTMLSelectElement).value })}>
                <option value="SHA1">Auth: SHA-1</option>
                <option value="SHA256">Auth: SHA-256</option>
                <option value="SHA384">Auth: SHA-384</option>
                <option value="SHA512">Auth: SHA-512</option>
                <option value="MD5">Auth: MD5</option>
                <option value="None">Auth: None (noAuthNoPriv)</option>
              </select>
              {credForm.snmpAuthProtocol !== 'None' && (
                <input class="input-field" type="password" placeholder={credForm.id ? 'Auth Password (leave blank to keep)' : 'SNMPv3 Auth Password'} value={credForm.snmpAuthPassword} onInput={(e) => setCredForm({ ...credForm, snmpAuthPassword: (e.target as HTMLInputElement).value })} />
              )}
              {credForm.snmpAuthProtocol !== 'None' && (
                <select class="input-field" value={credForm.snmpPrivProtocol} onChange={(e) => setCredForm({ ...credForm, snmpPrivProtocol: (e.target as HTMLSelectElement).value })}>
                  <option value="AES128">Privacy: AES-128</option>
                  <option value="AES192">Privacy: AES-192</option>
                  <option value="AES256">Privacy: AES-256</option>
                  <option value="DES">Privacy: DES</option>
                  <option value="None">Privacy: None (authNoPriv)</option>
                </select>
              )}
              {credForm.snmpAuthProtocol !== 'None' && credForm.snmpPrivProtocol !== 'None' && (
                <input class="input-field" type="password" placeholder={credForm.id ? 'Priv Password (leave blank to keep)' : 'SNMPv3 Priv Password'} value={credForm.snmpPrivPassword} onInput={(e) => setCredForm({ ...credForm, snmpPrivPassword: (e.target as HTMLInputElement).value })} />
              )}
            </>
          )}

          {showSsh && (
            <>
              <input class="input-field" placeholder="SSH Username" value={credForm.sshUsername} onInput={(e) => setCredForm({ ...credForm, sshUsername: (e.target as HTMLInputElement).value })} />
              <input class="input-field" type="password" placeholder={credForm.id ? 'SSH Password (leave blank to keep)' : 'SSH Password'} value={credForm.sshPassword} onInput={(e) => setCredForm({ ...credForm, sshPassword: (e.target as HTMLInputElement).value })} />
              <textarea
                class="input-field md:col-span-4 font-mono text-xs"
                rows={2}
                placeholder={credForm.id ? 'Optional SSH Private Key PEM (leave blank to keep existing)' : 'Optional SSH Private Key PEM (-----BEGIN OPENSSH PRIVATE KEY-----)'}
                value={credForm.sshPrivateKeyPem}
                onInput={(e) => setCredForm({ ...credForm, sshPrivateKeyPem: (e.target as HTMLTextAreaElement).value })}
              />
            </>
          )}

          <div class="md:col-span-4 flex justify-end">
            <button type="submit" class="btn-primary">
              {credForm.id ? 'Update Credential Profile' : 'Save Credential Profile'}
            </button>
          </div>
        </form>

        <div class="divide-y divide-slate-800 text-xs">
          {creds.map((c) => (
            <div key={c.id} class="py-2 flex items-center justify-between gap-2">
              <div class="flex flex-wrap items-center gap-2">
                <span class="font-semibold text-slate-100">{c.name}</span>
                <span class="px-1.5 py-0.5 rounded bg-slate-800 text-slate-300">{c.protocol}</span>
                {c.snmpUsername && (
                  <span class="text-slate-400">
                    SNMPv3: {c.snmpUsername}
                    {c.snmpAuthProtocol ? ` (${c.snmpAuthProtocol}${c.snmpPrivProtocol && c.snmpPrivProtocol !== 'None' ? `/${c.snmpPrivProtocol}` : ''})` : ''}
                  </span>
                )}
                {c.sshUsername && <span class="text-slate-400">SSH: {c.sshUsername}</span>}
                {c.hasSnmpCommunity && <span class="text-emerald-400">SNMP secret</span>}
                {c.hasSnmpAuthPassword && <span class="text-emerald-400">Auth pwd</span>}
                {c.hasSnmpPrivPassword && <span class="text-emerald-400">Priv pwd</span>}
                {c.hasSshPassword && <span class="text-sky-400">SSH pwd</span>}
                {c.hasSshPrivateKey && <span class="text-amber-400">PEM key</span>}
              </div>
              <div class="flex gap-1.5">
                <button class="btn-secondary text-xs" onClick={() => editCred(c)}>Edit</button>
                <button class="btn-danger text-xs" onClick={() => api.del(`/credentials/${c.id}`).then(load)}>Delete</button>
              </div>
            </div>
          ))}
        </div>
      </div>

      {cfg && (
        <form onSubmit={saveConfig} class="card p-4 space-y-4">
          <h2 class="font-semibold text-slate-200">Polling &amp; Alarm Thresholds</h2>
          <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-6 gap-3 text-xs">
            <label class="space-y-1">
              <span class="text-slate-400">Poll Interval (s)</span>
              <input class="input-field" type="number" min="5" value={cfg.polling.defaultPollIntervalSeconds} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, defaultPollIntervalSeconds: Number((e.target as HTMLInputElement).value) } })} />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">ICMP Poll (min)</span>
              <input class="input-field" type="number" min="1" value={cfg.polling.icmpPollIntervalMinutes ?? 30} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, icmpPollIntervalMinutes: Number((e.target as HTMLInputElement).value) || 30 } })} />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">Backup Interval (min)</span>
              <input class="input-field" type="number" min="5" value={cfg.polling.backupIntervalMinutes} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, backupIntervalMinutes: Number((e.target as HTMLInputElement).value) } })} />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">Test Scheduler Tick (s)</span>
              <input class="input-field" type="number" min="5" value={cfg.polling.testSchedulerTickSeconds} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, testSchedulerTickSeconds: Number((e.target as HTMLInputElement).value) } })} />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">High CPU Alarm (%)</span>
              <input class="input-field" type="number" min="10" max="100" value={cfg.polling.highCpuThresholdPercent} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, highCpuThresholdPercent: Number((e.target as HTMLInputElement).value) } })} />
            </label>
            <label class="space-y-1">
              <span class="text-slate-400">High Temp Alarm (°C)</span>
              <input class="input-field" type="number" min="20" max="120" value={cfg.polling.highTempThresholdCelsius} onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, highTempThresholdCelsius: Number((e.target as HTMLInputElement).value) } })} />
            </label>
          </div>
          <div class="flex flex-wrap items-center justify-between gap-3 pt-2 border-t border-slate-800 text-xs">
            <div class="flex flex-wrap items-center gap-4">
              <label class="flex items-center gap-2 text-slate-300">
                <input
                  type="checkbox"
                  checked={!!cfg.polling.autoCrawlEnabled}
                  onChange={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, autoCrawlEnabled: (e.target as HTMLInputElement).checked } })}
                />
                Enable Scheduled Auto-Crawl of Private Networks (RFC 1918)
              </label>
              <label class="flex items-center gap-2 text-slate-400">
                <span>Interval (min):</span>
                <input
                  class="input-field w-20"
                  type="number"
                  min="5"
                  value={cfg.polling.autoCrawlIntervalMinutes ?? 60}
                  onInput={(e) => setCfg({ ...cfg, polling: { ...cfg.polling, autoCrawlIntervalMinutes: Number((e.target as HTMLInputElement).value) || 60 } })}
                />
              </label>
            </div>
            <button type="submit" class="btn-primary text-xs">Save Settings</button>
          </div>
        </form>
      )}

      <div class="card p-4 border-rose-500/30 space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 class="font-semibold text-rose-300">Inventory Reset</h2>
            <p class="text-xs text-slate-400 mt-0.5">
              Remove all managed devices, discovered snapshots/neighbors, and manual topology connections. Credential profiles and settings are kept.
            </p>
          </div>
          {!confirmClearDevices ? (
            <button
              type="button"
              class="btn-danger text-xs shrink-0"
              onClick={() => setConfirmClearDevices(true)}
            >
              Clear All Devices &amp; Connections
            </button>
          ) : (
            <div class="flex items-center gap-2 shrink-0">
              <span class="text-xs text-rose-300 font-medium">Are you sure?</span>
              <button
                type="button"
                disabled={clearingDevices}
                class="btn-danger text-xs"
                onClick={clearAllDevices}
              >
                {clearingDevices ? 'Clearing…' : 'Yes, Clear All'}
              </button>
              <button
                type="button"
                disabled={clearingDevices}
                class="btn-secondary text-xs"
                onClick={() => setConfirmClearDevices(false)}
              >
                Cancel
              </button>
            </div>
          )}
        </div>
      </div>

      <div class="card p-4 space-y-3">
        <div class="flex items-center justify-between">
          <h2 class="font-semibold text-slate-200">Recent Audit Trail</h2>
          <button onClick={load} class="btn-secondary text-xs">Refresh</button>
        </div>
        <div class="overflow-x-auto max-h-72">
          <table class="w-full text-xs text-left">
            <thead class="text-slate-400 uppercase border-b border-slate-800">
              <tr>
                <th class="py-2 pr-3">Time</th>
                <th class="py-2 pr-3">Actor</th>
                <th class="py-2 pr-3">Action</th>
                <th class="py-2 pr-3">Target</th>
                <th class="py-2">Details</th>
              </tr>
            </thead>
            <tbody class="divide-y divide-slate-800/70">
              {audit.length === 0 ? (
                <tr><td colSpan={5} class="py-4 text-center text-slate-500">No audit entries recorded yet.</td></tr>
              ) : (
                audit.map((a) => (
                  <tr key={a.id}>
                    <td class="py-1.5 pr-3 text-slate-500 whitespace-nowrap">{new Date(a.timestamp).toLocaleString()}</td>
                    <td class="py-1.5 pr-3 text-slate-200 font-medium">{a.actor}</td>
                    <td class="py-1.5 pr-3 font-mono text-sky-300">{a.action}</td>
                    <td class="py-1.5 pr-3 text-slate-300">{a.target}</td>
                    <td class={`py-1.5 ${a.success ? 'text-slate-400' : 'text-rose-400'}`}>{a.details}</td>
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
