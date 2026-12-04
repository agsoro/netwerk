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
  useToast
} from '../components/ui';
import { useConfirm, usePermissions, useSseReload } from '../hooks';
import type { DeviceSummary, NetworkTestDefinition, NetworkTestResult, UserIdentity } from '../types';

export function TestsPage({ identity }: { identity: UserIdentity }) {
  const [defs, setDefs] = useState<NetworkTestDefinition[]>([]);
  const [results, setResults] = useState<NetworkTestResult[]>([]);
  const [devices, setDevices] = useState<DeviceSummary[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [adHoc, setAdHoc] = useState({ testType: 'ping', source: 'host', target: '1.1.1.1', port: 443 });
  const [running, setRunning] = useState(false);
  const [savingDef, setSavingDef] = useState(false);
  const [showNewDefModal, setShowNewDefModal] = useState(false);
  const [runningDefId, setRunningDefId] = useState<string | null>(null);
  const [lastOutput, setLastOutput] = useState<NetworkTestResult | null>(null);

  const [newDef, setNewDef] = useState({
    name: '',
    testType: 'ping',
    source: 'host',
    target: '',
    port: 443,
    intervalSeconds: 60,
    maxLatencyMs: 50
  });

  const { canRunTests: canRun } = usePermissions(identity);
  const { confirmState, requestConfirm } = useConfirm();
  const toast = useToast();

  const loadTests = useCallback(() => {
    setLoading(true);
    api
      .get<{ definitions: NetworkTestDefinition[]; results: NetworkTestResult[] }>('/tests?resultLimit=50')
      .then((d) => {
        setDefs(d.definitions ?? []);
        setResults(d.results ?? []);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load network tests.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, []);

  const loadDevices = useCallback(() => {
    api
      .get<DeviceSummary[]>('/devices?summary=true')
      .then((list) => setDevices(Array.isArray(list) ? list : []))
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load device list.');
      });
  }, []);

  const load = useCallback(() => {
    loadTests();
    loadDevices();
  }, [loadTests, loadDevices]);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(['test_result'], loadTests, { debounceMs: 1500 });

  const runAdHoc = async (e: Event) => {
    e.preventDefault();
    setRunning(true);
    setError(null);
    try {
      const res = await api.post<NetworkTestResult>('/tests/run', {
        testType: adHoc.testType,
        source: adHoc.source,
        target: adHoc.target,
        port: adHoc.testType === 'tcp' ? Number(adHoc.port) : null
      });
      setLastOutput(res);
      if (res.success) {
        toast.success(`Diagnostic passed: ${res.summary}`);
      } else {
        toast.warning(`Diagnostic failed: ${res.summary}`);
      }
      loadTests();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to run diagnostic.';
      setError(msg);
      toast.error(msg);
    } finally {
      setRunning(false);
    }
  };

  const saveScheduled = async (e: Event) => {
    e.preventDefault();
    setSavingDef(true);
    setError(null);
    try {
      await api.post('/tests', {
        ...newDef,
        port: newDef.testType === 'tcp' ? Number(newDef.port) : null,
        timeoutMs: 3000,
        enabled: true
      });
      toast.success(`Scheduled check "${newDef.name}" added.`);
      setNewDef({ ...newDef, name: '', target: '' });
      setShowNewDefModal(false);
      loadTests();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save scheduled check.';
      setError(msg);
      toast.error(msg);
    } finally {
      setSavingDef(false);
    }
  };

  const runScheduled = async (def: NetworkTestDefinition) => {
    setRunningDefId(def.id);
    setError(null);
    try {
      await api.post(`/tests/${encodeURIComponent(def.id)}/run`);
      toast.success(`Executed "${def.name}".`);
      loadTests();
    } catch (err) {
      const msg = err instanceof Error ? err.message : `Failed to run "${def.name}".`;
      setError(msg);
      toast.error(msg);
    } finally {
      setRunningDefId(null);
    }
  };

  const confirmDeleteScheduled = (def: NetworkTestDefinition) => {
    requestConfirm({
      title: 'Delete Scheduled Check',
      message: (
        <span>
          Delete scheduled check <strong class="text-slate-100">{def.name}</strong> ({def.testType} → {def.target})?
          Future runs will stop immediately.
        </span>
      ),
      confirmLabel: 'Delete Check',
      tone: 'danger',
      onConfirm: async () => {
        try {
          await api.del(`/tests/${encodeURIComponent(def.id)}`);
          toast.success(`Deleted scheduled check "${def.name}".`);
          loadTests();
        } catch (err) {
          const msg = err instanceof Error ? err.message : `Failed to delete "${def.name}".`;
          setError(msg);
          toast.error(msg);
          throw err;
        }
      }
    });
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Network Tests"
        subtitle="Run on-demand diagnostics (ICMP, traceroute, TCP, DNS, SSH ping) and manage scheduled synthetic SLA checks."
        actions={
          <Button variant="secondary" onClick={load} loading={loading && (defs.length > 0 || results.length > 0)}>
            Refresh
          </Button>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

      {canRun && (
        <Card class="space-y-3">
          <h3 class="text-sm font-semibold text-slate-200">On-Demand Diagnostic</h3>
          <form onSubmit={runAdHoc} class="grid grid-cols-1 md:grid-cols-5 gap-3 items-end">
            <FormField label="Test Type">
              <Select
                value={adHoc.testType}
                onChange={(e) => setAdHoc({ ...adHoc, testType: (e.target as HTMLSelectElement).value })}
              >
                <option value="ping">ICMP Ping (Host)</option>
                <option value="traceroute">Traceroute (Host)</option>
                <option value="tcp">TCP Port Probe</option>
                <option value="dns">DNS Lookup</option>
                <option value="ssh-ping">MikroTik SSH /ping</option>
              </Select>
            </FormField>
            <FormField label="Source">
              <Select
                value={adHoc.source}
                onChange={(e) => setAdHoc({ ...adHoc, source: (e.target as HTMLSelectElement).value })}
              >
                <option value="host">Netwerk Host</option>
                {devices.map((d) => (
                  <option key={d.device.id} value={d.device.id}>
                    {d.device.name}
                  </option>
                ))}
              </Select>
            </FormField>
            <FormField label="Target" required>
              <Input
                placeholder="Target IP or Hostname"
                required
                value={adHoc.target}
                onInput={(e) => setAdHoc({ ...adHoc, target: (e.target as HTMLInputElement).value })}
              />
            </FormField>
            {adHoc.testType === 'tcp' ? (
              <FormField label="TCP Port">
                <Input
                  type="number"
                  min={1}
                  max={65535}
                  placeholder="Port"
                  value={adHoc.port}
                  onInput={(e) => setAdHoc({ ...adHoc, port: Number((e.target as HTMLInputElement).value) })}
                />
              </FormField>
            ) : (
              <div class="hidden md:block" />
            )}
            <Button type="submit" variant="primary" loading={running} class="w-full">
              {running ? 'Running...' : 'Run Diagnostic'}
            </Button>
          </form>

          {lastOutput && (
            <div class="p-3 rounded-lg bg-slate-950 border border-slate-800 text-xs space-y-1.5">
              <div class="flex items-center gap-2">
                <Badge variant={lastOutput.success ? 'success' : 'danger'} size="xs">
                  {lastOutput.success ? 'PASS' : 'FAIL'}
                </Badge>
                <span class={lastOutput.success ? 'text-emerald-300 font-medium' : 'text-rose-300 font-medium'}>
                  {lastOutput.summary}
                </span>
              </div>
              {lastOutput.rawOutput && (
                <pre class="text-slate-400 font-mono whitespace-pre-wrap overflow-x-auto max-h-40">
                  {lastOutput.rawOutput}
                </pre>
              )}
            </div>
          )}
        </Card>
      )}

      <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <Card class="space-y-4">
          <div class="flex items-center justify-between gap-2">
            <div class="flex items-center gap-2">
              <h3 class="text-sm font-semibold text-slate-200">Scheduled Synthetic Checks</h3>
              <Badge variant="neutral" size="xs">
                {defs.length}
              </Badge>
            </div>
            {canRun && (
              <Button variant="primary" size="sm" onClick={() => setShowNewDefModal(true)}>
                + Add Check
              </Button>
            )}
          </div>

          {loading && defs.length === 0 ? (
            <LoadingState label="Loading scheduled checks…" compact />
          ) : defs.length === 0 ? (
            <EmptyState
              icon="tests"
              title="No scheduled checks"
              description="Add a synthetic SLA check to continuously monitor latency and reachability."
              action={
                canRun ? (
                  <Button variant="primary" size="sm" onClick={() => setShowNewDefModal(true)}>
                    + Add Check
                  </Button>
                ) : undefined
              }
              compact
            />
          ) : (
            <div class="divide-y divide-slate-800 text-xs">
              {defs.map((d) => (
                <div key={d.id} class="py-2.5 flex items-center justify-between gap-2">
                  <div class="min-w-0">
                    <div class="font-medium text-slate-100 truncate">{d.name}</div>
                    <div class="text-slate-400">
                      {d.testType} · {d.source} → {d.target} (every {d.intervalSeconds}s
                      {d.maxLatencyMs ? `, SLA ≤ ${d.maxLatencyMs} ms` : ''})
                    </div>
                  </div>
                  {canRun && (
                    <div class="flex items-center gap-1.5 shrink-0">
                      <Button
                        variant="secondary"
                        size="sm"
                        loading={runningDefId === d.id}
                        onClick={() => runScheduled(d)}
                      >
                        Run
                      </Button>
                      <Button variant="danger" size="sm" onClick={() => confirmDeleteScheduled(d)}>
                        Delete
                      </Button>
                    </div>
                  )}
                </div>
              ))}
            </div>
          )}
        </Card>

        <Card class="space-y-3">
          <div class="flex items-center justify-between">
            <h3 class="text-sm font-semibold text-slate-200">Recent Test Results</h3>
            <Badge variant="neutral" size="xs">
              {results.length}
            </Badge>
          </div>
          {loading && results.length === 0 ? (
            <LoadingState label="Loading test results…" compact />
          ) : results.length === 0 ? (
            <EmptyState
              icon="tests"
              title="No test results yet"
              description="Run an on-demand diagnostic or wait for scheduled checks to complete."
              compact
            />
          ) : (
            <div class="divide-y divide-slate-800 text-xs max-h-96 overflow-y-auto">
              {results.map((r) => (
                <div key={r.id} class="py-2.5 flex items-center justify-between gap-2">
                  <div class="min-w-0">
                    <div class="font-medium text-slate-200 truncate">{r.testName}</div>
                    <div class="text-slate-400 truncate">{r.summary}</div>
                  </div>
                  <Badge variant={r.success ? 'success' : 'danger'} size="xs" class="tabular-nums">
                    {r.success ? `${r.latencyMs.toFixed(1)} ms` : 'FAIL'}
                  </Badge>
                </div>
              ))}
            </div>
          )}
        </Card>
      </div>

      {showNewDefModal && canRun && (
        <Modal
          size="md"
          title="Add Scheduled Synthetic Check"
          subtitle="Continuously monitor reachability and latency SLA thresholds."
          onClose={() => setShowNewDefModal(false)}
          footer={
            <div class="flex items-center justify-end gap-2">
              <Button variant="secondary" onClick={() => setShowNewDefModal(false)}>
                Cancel
              </Button>
              <Button type="submit" form="scheduled-check-form" variant="primary" loading={savingDef}>
                Add Scheduled Check
              </Button>
            </div>
          }
        >
          <form id="scheduled-check-form" onSubmit={saveScheduled} class="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <FormField label="Check Name" required>
              <Input
                placeholder="e.g. Core DNS SLA"
                required
                value={newDef.name}
                onInput={(e) => setNewDef({ ...newDef, name: (e.target as HTMLInputElement).value })}
              />
            </FormField>
            <FormField label="Target" required>
              <Input
                placeholder="IP or Hostname"
                required
                value={newDef.target}
                onInput={(e) => setNewDef({ ...newDef, target: (e.target as HTMLInputElement).value })}
              />
            </FormField>
            <FormField label="Test Type">
              <Select
                value={newDef.testType}
                onChange={(e) => setNewDef({ ...newDef, testType: (e.target as HTMLSelectElement).value })}
              >
                <option value="ping">ICMP Ping</option>
                <option value="tcp">TCP Port</option>
                <option value="dns">DNS</option>
                <option value="ssh-ping">SSH /ping</option>
              </Select>
            </FormField>
            <FormField label="Source">
              <Select
                value={newDef.source}
                onChange={(e) => setNewDef({ ...newDef, source: (e.target as HTMLSelectElement).value })}
              >
                <option value="host">Netwerk Host</option>
                {devices.map((d) => (
                  <option key={d.device.id} value={d.device.id}>
                    {d.device.name}
                  </option>
                ))}
              </Select>
            </FormField>
            <FormField label="Interval (s)">
              <Input
                type="number"
                min={10}
                value={newDef.intervalSeconds}
                onInput={(e) =>
                  setNewDef({ ...newDef, intervalSeconds: Number((e.target as HTMLInputElement).value) || 60 })
                }
              />
            </FormField>
            <FormField label="Max Latency SLA (ms)">
              <Input
                type="number"
                min={1}
                value={newDef.maxLatencyMs}
                onInput={(e) =>
                  setNewDef({ ...newDef, maxLatencyMs: Number((e.target as HTMLInputElement).value) || 50 })
                }
              />
            </FormField>
            {newDef.testType === 'tcp' && (
              <FormField label="TCP Port" class="sm:col-span-2">
                <Input
                  type="number"
                  min={1}
                  max={65535}
                  placeholder="e.g. 443"
                  value={newDef.port}
                  onInput={(e) =>
                    setNewDef({ ...newDef, port: Number((e.target as HTMLInputElement).value) || 443 })
                  }
                />
              </FormField>
            )}
          </form>
        </Modal>
      )}

      <ConfirmDialog {...confirmState} />
    </div>
  );
}
