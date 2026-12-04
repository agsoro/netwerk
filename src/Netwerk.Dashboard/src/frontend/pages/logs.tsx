import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  EmptyState,
  FilterBar,
  FilterSelect,
  LoadingState,
  NoticeBanner,
  PageHeader
} from '../components/ui';
import { useSseReload } from '../hooks';
import type { LogEntry } from '../types';

const SEVERITY_RANK: Record<string, number> = {
  Debug: 0,
  Info: 1,
  Warning: 2,
  Error: 3
};

function severityVariant(severity: string): 'danger' | 'warning' | 'neutral' | 'info' {
  if (severity === 'Error') return 'danger';
  if (severity === 'Warning') return 'warning';
  if (severity === 'Debug') return 'neutral';
  return 'info';
}

export function LogsPage() {
  const [entries, setEntries] = useState<LogEntry[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [severity, setSeverity] = useState('');
  const [includeDebug, setIncludeDebug] = useState(false);

  const load = useCallback(() => {
    setLoading(true);
    const qs = new URLSearchParams({ includeDebug: String(includeDebug), limit: '250' });
    if (severity) qs.set('severity', severity);
    api
      .get<LogEntry[]>(`/logs?${qs.toString()}`)
      .then((list) => {
        setEntries(list);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load logs.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, [severity, includeDebug]);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(['log'], load, {
    debounceMs: 1500,
    onPatch: (ev, payload) => {
      if (ev === 'log' && payload) {
        const entry = payload as LogEntry;
        if (!includeDebug && entry.severity === 'Debug') return true;
        if (severity && (SEVERITY_RANK[entry.severity] ?? 1) < (SEVERITY_RANK[severity] ?? 0)) return true;
        setEntries((prev) => [...prev.slice(-249), entry]);
        return true;
      }
      return false;
    }
  });

  return (
    <div class="space-y-6">
      <PageHeader
        title="Logs"
        subtitle="Live streaming operational and polling logs."
        actions={
          <Button variant="secondary" onClick={load} loading={loading && entries.length > 0}>
            Refresh
          </Button>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

      <FilterBar count={entries.length} countLabel="entry(s)">
        <FilterSelect
          value={severity}
          onChange={setSeverity}
          allLabel="All Severities"
          aria-label="Filter by log severity"
          options={[
            { value: 'Info', label: 'Info+' },
            { value: 'Warning', label: 'Warning+' },
            { value: 'Error', label: 'Error' }
          ]}
        />
        <label class="flex items-center gap-2 text-xs text-slate-300 cursor-pointer select-none px-1">
          <input
            type="checkbox"
            checked={includeDebug}
            onChange={(e) => setIncludeDebug((e.target as HTMLInputElement).checked)}
          />
          Include Debug
        </label>
      </FilterBar>

      <div
        data-testid="log-container"
        class="card p-3 bg-slate-950 font-mono text-xs space-y-1 max-h-[65vh] overflow-y-auto"
      >
        {loading && entries.length === 0 ? (
          <LoadingState label="Loading logs…" compact />
        ) : entries.length === 0 ? (
          <EmptyState icon="logs" title="No log entries yet" description="Live log events will stream here automatically." compact />
        ) : (
          entries.map((e) => (
            <div key={e.sequence} class="flex items-start gap-2.5 py-0.5 border-b border-slate-900">
              <span class="text-slate-500 shrink-0 tabular-nums">{new Date(e.timestamp).toLocaleTimeString()}</span>
              <Badge variant={severityVariant(e.severity)} size="xs" class="w-16 justify-center shrink-0 font-sans">
                {e.severity}
              </Badge>
              <span class="text-slate-400 shrink-0">[{e.source}]</span>
              <span class="text-slate-200 break-all">{e.message}</span>
            </div>
          ))
        )}
      </div>
    </div>
  );
}
