import { useState } from 'preact/hooks';
import { api } from '../api';
import type { CredentialProfileSummary, DiscoveredHost } from '../types';
import { Badge, Button, Input, NoticeBanner, Select } from './ui';

interface SubnetScannerPanelProps {
  creds: CredentialProfileSummary[];
  onOnboarded: () => void;
  onNotice?: (message: string) => void;
  onClose?: () => void;
}

export function SubnetScannerPanel({ creds, onOnboarded, onNotice, onClose }: SubnetScannerPanelProps) {
  const [scanCidr, setScanCidr] = useState('192.168.88.0/24');
  const [scanCommunity, setScanCommunity] = useState('public');
  const [scanSite, setScanSite] = useState('default');
  const [scanCredId, setScanCredId] = useState('');
  const [scanning, setScanning] = useState(false);
  const [discovered, setDiscovered] = useState<DiscoveredHost[]>([]);
  const [selectedIps, setSelectedIps] = useState<Record<string, boolean>>({});
  const [onboarding, setOnboarding] = useState(false);
  const [localError, setLocalError] = useState<string | null>(null);

  const notify = (message: string) => {
    setLocalError(null);
    onNotice?.(message);
  };

  const handleScan = async (e: Event) => {
    e.preventDefault();
    setScanning(true);
    setLocalError(null);
    setDiscovered([]);
    setSelectedIps({});
    try {
      const hosts = await api.post<DiscoveredHost[]>('/discover', {
        cidr: scanCidr.trim(),
        snmpCommunity: scanCommunity.trim() || null
      });
      setDiscovered(hosts);
      const preselected: Record<string, boolean> = {};
      hosts
        .filter((h) => !h.alreadyManaged)
        .forEach((h) => {
          preselected[h.ipAddress] = true;
        });
      setSelectedIps(preselected);
      notify(`Scan of ${scanCidr} completed: ${hosts.length} responsive host(s) found.`);
    } catch (err) {
      const msg = (err as Error).message;
      setLocalError(msg);
      onNotice?.(msg);
    } finally {
      setScanning(false);
    }
  };

  const onboardHosts = async (hostsToAdd: DiscoveredHost[]) => {
    if (hostsToAdd.length === 0) return;
    setOnboarding(true);
    setLocalError(null);
    try {
      for (const h of hostsToAdd) {
        const cleanName =
          h.hostname ||
          (h.proxmoxDetected
            ? `proxmox-${h.ipAddress}`
            : h.opnsenseDetected
              ? `opnsense-${h.ipAddress}`
              : h.winBoxOpen
                ? `mikrotik-${h.ipAddress}`
                : `host-${h.ipAddress}`);
        const tags = ['discovered'];
        if (h.suggestedVendor === 'mikrotik-routeros') tags.push('mikrotik');
        if (h.suggestedVendor === 'opnsense' || h.opnsenseDetected) tags.push('opnsense');
        if (h.suggestedVendor === 'proxmox' || h.proxmoxDetected) tags.push('proxmox');
        await api.post('/devices', {
          name: cleanName,
          host: h.ipAddress,
          driverType: h.suggestedDriver || 'ping',
          vendorProfile: h.suggestedVendor || 'mikrotik-routeros',
          sshPort: h.proxmoxDetected ? (h.httpsPort ?? 8006) : (h.opnsenseDetected ? (h.httpsPort ?? 443) : 22),
          credentialProfileId: scanCredId || null,
          site: scanSite.trim() || 'default',
          tags,
          enabled: true
        });
      }
      const addedSet = new Set(hostsToAdd.map((h) => h.ipAddress));
      setDiscovered((prev) => prev.map((h) => (addedSet.has(h.ipAddress) ? { ...h, alreadyManaged: true } : h)));
      setSelectedIps((prev) => {
        const next = { ...prev };
        addedSet.forEach((ip) => delete next[ip]);
        return next;
      });
      notify(`Added ${hostsToAdd.length} device(s) to inventory.`);
      onOnboarded();
    } catch (err) {
      const msg = (err as Error).message;
      setLocalError(msg);
      onNotice?.(msg);
    } finally {
      setOnboarding(false);
    }
  };

  const selectedUnmanaged = discovered.filter((h) => !h.alreadyManaged && selectedIps[h.ipAddress]);

  return (
    <div class="card p-4 space-y-4 border-sky-500/30">
      <div class="flex items-center justify-between gap-3">
        <div>
          <h2 class="font-semibold text-slate-100 text-sm">CIDR Subnet Discovery &amp; Onboarding</h2>
          <p class="text-xs text-slate-400">
            Probes ICMP, SSH (:22), SNMP v2c (:161), MikroTik WinBox (:8291), OPNsense (:443/:8443), and Proxmox VE (:8006) in parallel.
          </p>
        </div>
        {onClose && (
          <Button variant="secondary" size="sm" onClick={onClose}>
            Close
          </Button>
        )}
      </div>

      {localError && (
        <NoticeBanner tone="error" message={localError} onDismiss={() => setLocalError(null)} />
      )}

      <form onSubmit={handleScan} class="grid grid-cols-1 md:grid-cols-5 gap-3">
        <Input
          placeholder="CIDR (e.g. 192.168.88.0/24)"
          required
          value={scanCidr}
          onInput={(e) => setScanCidr((e.target as HTMLInputElement).value)}
        />
        <Input
          placeholder="SNMP Community (public)"
          value={scanCommunity}
          onInput={(e) => setScanCommunity((e.target as HTMLInputElement).value)}
        />
        <Input
          placeholder="Target Site"
          value={scanSite}
          onInput={(e) => setScanSite((e.target as HTMLInputElement).value)}
        />
        <Select
          value={scanCredId}
          onChange={(e) => setScanCredId((e.target as HTMLSelectElement).value)}
        >
          <option value="">Assign Credential Profile...</option>
          {creds.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name} ({c.protocol})
            </option>
          ))}
        </Select>
        <Button type="submit" variant="primary" loading={scanning}>
          {scanning ? 'Scanning...' : 'Start Scan'}
        </Button>
      </form>

      {discovered.length > 0 && (
        <div class="space-y-3">
          <div class="flex items-center justify-between text-xs text-slate-400">
            <span>Found {discovered.length} host(s)</span>
            {selectedUnmanaged.length > 0 && (
              <Button
                variant="primary"
                size="sm"
                loading={onboarding}
                onClick={() => onboardHosts(selectedUnmanaged)}
              >
                {onboarding ? 'Adding...' : `Add Selected (${selectedUnmanaged.length})`}
              </Button>
            )}
          </div>

          <div class="overflow-x-auto rounded-lg border border-slate-800">
            <table class="w-full text-xs text-left">
              <thead class="table-head">
                <tr>
                  <th class="px-3 py-2 w-8" />
                  <th class="px-3 py-2">IP Address</th>
                  <th class="px-3 py-2">Hostname / sysDescr</th>
                  <th class="px-3 py-2">Latency</th>
                  <th class="px-3 py-2">Detected Services</th>
                  <th class="px-3 py-2">Suggested Profile</th>
                  <th class="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800">
                {discovered.map((h) => (
                  <tr key={h.ipAddress} class="hover:bg-slate-800/30">
                    <td class="px-3 py-2">
                      {!h.alreadyManaged && (
                        <input
                          type="checkbox"
                          checked={!!selectedIps[h.ipAddress]}
                          onChange={(e) =>
                            setSelectedIps({ ...selectedIps, [h.ipAddress]: (e.target as HTMLInputElement).checked })
                          }
                        />
                      )}
                    </td>
                    <td class="px-3 py-2 font-mono text-slate-100">{h.ipAddress}</td>
                    <td class="px-3 py-2 text-slate-300">
                      <div>{h.hostname ?? '—'}</div>
                      {h.sysDescr && <div class="text-[11px] text-slate-500 truncate max-w-xs">{h.sysDescr}</div>}
                    </td>
                    <td class="px-3 py-2 text-emerald-400 tabular">
                      {h.pingReachable ? `${h.latencyMs} ms` : 'TCP/UDP'}
                    </td>
                    <td class="px-3 py-2">
                      <div class="flex flex-wrap items-center gap-1">
                        {h.proxmoxDetected && (
                          <Badge variant="hw" size="xs" class="font-semibold">
                            Proxmox :{h.httpsPort ?? 8006}
                          </Badge>
                        )}
                        {h.opnsenseDetected && (
                          <Badge variant="warning" size="xs" class="font-semibold">
                            OPNsense :{h.httpsPort ?? 443}
                          </Badge>
                        )}
                        {h.snmpOpen && (
                          <Badge variant="success" size="xs">
                            SNMP
                          </Badge>
                        )}
                        {h.sshOpen && (
                          <Badge variant="info" size="xs">
                            SSH
                          </Badge>
                        )}
                        {h.winBoxOpen && (
                          <Badge variant="warning" size="xs">
                            MikroTik WinBox
                          </Badge>
                        )}
                        {!h.proxmoxDetected && !h.opnsenseDetected && !h.snmpOpen && !h.sshOpen && !h.winBoxOpen && (
                          <Badge variant="neutral" size="xs">
                            ICMP
                          </Badge>
                        )}
                      </div>
                    </td>
                    <td class="px-3 py-2 font-mono text-slate-400">
                      {h.suggestedDriver} · {h.suggestedVendor}
                    </td>
                    <td class="px-3 py-2 text-right">
                      {h.alreadyManaged ? (
                        <Badge variant="neutral" size="xs">
                          Managed
                        </Badge>
                      ) : (
                        <Button
                          variant="secondary"
                          size="sm"
                          disabled={onboarding}
                          onClick={() => onboardHosts([h])}
                        >
                          + Add
                        </Button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
