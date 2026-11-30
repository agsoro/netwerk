import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { sseClient } from '../sse';
import type { LogEntry } from '../types';

export function LogsPage() {
  const [entries, setEntries] = useState<LogEntry[]>([]);
  const [severity, setSeverity] = useState('');
  const [includeDebug, setIncludeDebug] = useState(false);

  const load = () => {
    const qs = new URLSearchParams({ includeDebug: String(includeDebug), limit: '250' });
    if (severity) qs.set('severity', severity);
    api.get<LogEntry[]>(`/logs?${qs.toString()}`).then(setEntries).catch(() => {});
  };

  useEffect(() => {
    load();
    const severityRank: Record<string, number> = { Debug: 0, Info: 1, Warning: 2, Error: 3 };
    return sseClient.subscribe((ev, payload) => {
      if (ev === 'log' && payload) {
        const entry = payload as LogEntry;
        if (!includeDebug && entry.severity === 'Debug') return;
        if (severity && (severityRank[entry.severity] ?? 1) < (severityRank[severity] ?? 0)) return;
        setEntries((prev) => [...prev.slice(-249), entry]);
      }
    });
  }, [severity, includeDebug]);

  return (
    <div class="space-y-6">
      <PageHeader
        title="Logs"
        subtitle="Live streaming operational and polling logs."
        actions={
          <>
            <select class="input-field !w-auto" value={severity} onChange={(e) => setSeverity((e.target as HTMLSelectElement).value)}>
              <option value="">All Severities</option>
              <option value="Info">Info+</option>
              <option value="Warning">Warning+</option>
              <option value="Error">Error</option>
            </select>
            <label class="flex items-center gap-2 text-xs text-slate-300 cursor-pointer select-none px-1">
              <input type="checkbox" checked={includeDebug} onChange={(e) => setIncludeDebug((e.target as HTMLInputElement).checked)} />
              Include Debug
            </label>
            <button onClick={load} class="btn-secondary">Refresh</button>
          </>
        }
      />

      <div
        data-testid="log-container"
        class="card p-3 bg-slate-950 font-mono text-xs space-y-1 max-h-[65vh] overflow-y-auto"
      >
        {entries.length === 0 ? (
          <div class="text-slate-500 p-4 text-center">No log entries yet.</div>
        ) : (
          entries.map((e) => (
            <div key={e.sequence} class="flex gap-3 py-0.5 border-b border-slate-900">
              <span class="text-slate-500 shrink-0">{new Date(e.timestamp).toLocaleTimeString()}</span>
              <span
                class={`w-16 shrink-0 font-semibold ${
                  e.severity === 'Error'
                    ? 'text-rose-400'
                    : e.severity === 'Warning'
                    ? 'text-amber-400'
                    : e.severity === 'Debug'
                    ? 'text-slate-500'
                    : 'text-sky-400'
                }`}
              >
                {e.severity}
              </span>
              <span class="text-slate-400 shrink-0">[{e.source}]</span>
              <span class="text-slate-200 break-all">{e.message}</span>
            </div>
          ))
        )}
      </div>
    </div>
  );
}
