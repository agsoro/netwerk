import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { sseClient } from '../sse';
import type { DeviceRuntimeState, NetworkTestDefinition, NetworkTestResult, UserIdentity } from '../types';

export function TestsPage({ identity }: { identity: UserIdentity }) {
  const [defs, setDefs] = useState<NetworkTestDefinition[]>([]);
  const [results, setResults] = useState<NetworkTestResult[]>([]);
  const [devices, setDevices] = useState<DeviceRuntimeState[]>([]);
  const [adHoc, setAdHoc] = useState({ testType: 'ping', source: 'host', target: '1.1.1.1', port: 443 });
  const [running, setRunning] = useState(false);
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

  const canRun = !!identity.permissions.canRunTests;

  const load = () => {
    api.get<{ definitions: NetworkTestDefinition[]; results: NetworkTestResult[] }>('/tests?resultLimit=50')
      .then((d) => {
        setDefs(d.definitions);
        setResults(d.results);
      })
      .catch(() => {});
    api.get<DeviceRuntimeState[]>('/devices').then(setDevices).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev === 'test_result') load();
    });
  }, []);

  const runAdHoc = async (e: Event) => {
    e.preventDefault();
    setRunning(true);
    try {
      const res = await api.post<NetworkTestResult>('/tests/run', {
        testType: adHoc.testType,
        source: adHoc.source,
        target: adHoc.target,
        port: adHoc.testType === 'tcp' ? Number(adHoc.port) : null
      });
      setLastOutput(res);
      load();
    } finally {
      setRunning(false);
    }
  };

  const saveScheduled = async (e: Event) => {
    e.preventDefault();
    await api.post('/tests', {
      ...newDef,
      port: newDef.testType === 'tcp' ? Number(newDef.port) : null,
      timeoutMs: 3000,
      enabled: true
    });
    setNewDef({ ...newDef, name: '', target: '' });
    load();
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Network Tests"
        subtitle="Run on-demand diagnostics (ICMP, traceroute, TCP, DNS, SSH ping) and manage scheduled synthetic SLA checks."
        actions={<button onClick={load} class="btn-secondary">Refresh</button>}
      />

      {canRun && (
        <div class="card p-4 space-y-3">
          <h2 class="font-semibold text-slate-200">On-Demand Diagnostic</h2>
          <form onSubmit={runAdHoc} class="grid grid-cols-1 md:grid-cols-5 gap-3">
            <select class="input-field" value={adHoc.testType} onChange={(e) => setAdHoc({ ...adHoc, testType: (e.target as HTMLSelectElement).value })}>
              <option value="ping">ICMP Ping (Host)</option>
              <option value="traceroute">Traceroute (Host)</option>
              <option value="tcp">TCP Port Probe</option>
              <option value="dns">DNS Lookup</option>
              <option value="ssh-ping">MikroTik SSH /ping</option>
            </select>
            <select class="input-field" value={adHoc.source} onChange={(e) => setAdHoc({ ...adHoc, source: (e.target as HTMLSelectElement).value })}>
              <option value="host">Netwerk Host</option>
              {devices.map((d) => <option key={d.device.id} value={d.device.id}>{d.device.name}</option>)}
            </select>
            <input class="input-field" placeholder="Target IP or Hostname" required value={adHoc.target} onInput={(e) => setAdHoc({ ...adHoc, target: (e.target as HTMLInputElement).value })} />
            {adHoc.testType === 'tcp' ? (
              <input class="input-field" type="number" placeholder="Port" value={adHoc.port} onInput={(e) => setAdHoc({ ...adHoc, port: Number((e.target as HTMLInputElement).value) })} />
            ) : (
              <div />
            )}
            <button type="submit" disabled={running} class="btn-primary justify-center">
              {running ? 'Running...' : 'Run Diagnostic'}
            </button>
          </form>

          {lastOutput && (
            <div class="p-3 rounded-lg bg-slate-950 border border-slate-800 text-xs space-y-1">
              <div class={lastOutput.success ? 'text-emerald-400 font-semibold' : 'text-rose-400 font-semibold'}>
                {lastOutput.summary}
              </div>
              {lastOutput.rawOutput && (
                <pre class="text-slate-400 font-mono whitespace-pre-wrap overflow-x-auto max-h-40">{lastOutput.rawOutput}</pre>
              )}
            </div>
          )}
        </div>
      )}

      <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <div class="card p-4 space-y-3">
          <h2 class="font-semibold text-slate-200">Scheduled Synthetic Checks ({defs.length})</h2>
          {canRun && (
            <form onSubmit={saveScheduled} class="grid grid-cols-1 sm:grid-cols-2 gap-2 pb-3 border-b border-slate-800">
              <input class="input-field" placeholder="Check name" required value={newDef.name} onInput={(e) => setNewDef({ ...newDef, name: (e.target as HTMLInputElement).value })} />
              <input class="input-field" placeholder="Target" required value={newDef.target} onInput={(e) => setNewDef({ ...newDef, target: (e.target as HTMLInputElement).value })} />
              <select class="input-field" value={newDef.testType} onChange={(e) => setNewDef({ ...newDef, testType: (e.target as HTMLSelectElement).value })}>
                <option value="ping">ICMP Ping</option>
                <option value="tcp">TCP Port</option>
                <option value="dns">DNS</option>
                <option value="ssh-ping">SSH /ping</option>
              </select>
              <select class="input-field" value={newDef.source} onChange={(e) => setNewDef({ ...newDef, source: (e.target as HTMLSelectElement).value })}>
                <option value="host">Netwerk Host</option>
                {devices.map((d) => <option key={d.device.id} value={d.device.id}>{d.device.name}</option>)}
              </select>
              <input class="input-field" type="number" min="10" placeholder="Interval (s)" value={newDef.intervalSeconds} onInput={(e) => setNewDef({ ...newDef, intervalSeconds: Number((e.target as HTMLInputElement).value) || 60 })} />
              <input class="input-field" type="number" min="1" placeholder="Max Latency SLA (ms)" value={newDef.maxLatencyMs} onInput={(e) => setNewDef({ ...newDef, maxLatencyMs: Number((e.target as HTMLInputElement).value) || 50 })} />
              {newDef.testType === 'tcp' && (
                <input class="input-field sm:col-span-2" type="number" min="1" max="65535" placeholder="TCP Port (e.g. 443)" value={newDef.port} onInput={(e) => setNewDef({ ...newDef, port: Number((e.target as HTMLInputElement).value) || 443 })} />
              )}
              <button type="submit" class="btn-primary sm:col-span-2 justify-center">Add Scheduled Check</button>
            </form>
          )}
          <div class="divide-y divide-slate-800 text-xs">
            {defs.map((d) => (
              <div key={d.id} class="py-2.5 flex items-center justify-between">
                <div>
                  <div class="font-medium text-slate-100">{d.name}</div>
                  <div class="text-slate-400">
                    {d.testType} · {d.source} → {d.target} (every {d.intervalSeconds}s{d.maxLatencyMs ? `, SLA ≤ ${d.maxLatencyMs} ms` : ''})
                  </div>
                </div>
                {canRun && (
                  <div class="flex gap-1.5">
                    <button class="btn-secondary text-xs" onClick={() => api.post(`/tests/${d.id}/run`).then(load)}>Run</button>
                    <button class="btn-danger text-xs" onClick={() => api.del(`/tests/${d.id}`).then(load)}>Del</button>
                  </div>
                )}
              </div>
            ))}
          </div>
        </div>

        <div class="card p-4 space-y-3">
          <h2 class="font-semibold text-slate-200">Recent Test Results</h2>
          <div class="divide-y divide-slate-800 text-xs max-h-96 overflow-y-auto">
            {results.map((r) => (
              <div key={r.id} class="py-2.5 flex items-center justify-between gap-2">
                <div>
                  <div class="font-medium text-slate-200">{r.testName}</div>
                  <div class="text-slate-400">{r.summary}</div>
                </div>
                <span class={`px-2 py-0.5 rounded font-medium ${r.success ? 'bg-emerald-500/15 text-emerald-300' : 'bg-rose-500/15 text-rose-300'}`}>
                  {r.success ? `${r.latencyMs.toFixed(1)} ms` : 'FAIL'}
                </span>
              </div>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
