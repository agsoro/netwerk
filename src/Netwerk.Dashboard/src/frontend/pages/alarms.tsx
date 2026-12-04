import { useCallback, useEffect, useMemo, useState } from 'preact/hooks';
import { api } from '../api';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  FilterBar,
  FilterSelect,
  LoadingState,
  NoticeBanner,
  PageHeader,
  SearchInput,
  useToast
} from '../components/ui';
import { usePermissions, useSseReload } from '../hooks';
import { EntityLink, hrefFor } from '../router';
import type { AlarmRecord, UserIdentity } from '../types';
import { extractDeviceIdFromText } from '../utils/format';

function alarmStateBadge(state: string) {
  if (state === 'ACTIVE_UNACK') {
    return (
      <Badge variant="danger" size="xs" dot>
        Active (Unack)
      </Badge>
    );
  }
  if (state === 'ACTIVE_ACK') {
    return (
      <Badge variant="warning" size="xs" dot>
        Active (Ack)
      </Badge>
    );
  }
  return (
    <Badge variant="neutral" size="xs">
      Cleared
    </Badge>
  );
}

function severityBadge(severity: string) {
  const s = severity.toLowerCase();
  const variant =
    s === 'critical'
      ? 'danger'
      : s === 'major' || s === 'warning'
        ? 'warning'
        : s === 'info'
          ? 'info'
          : 'neutral';
  return (
    <Badge variant={variant} size="xs" class="uppercase">
      {severity}
    </Badge>
  );
}

export function AlarmsPage({ identity }: { identity: UserIdentity }) {
  const [alarms, setAlarms] = useState<AlarmRecord[]>([]);
  const [loading, setLoading] = useState(true);
  const [includeCleared, setIncludeCleared] = useState(true);
  const [severityFilter, setSeverityFilter] = useState('');
  const [stateFilter, setStateFilter] = useState('');
  const [search, setSearch] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const { canAckAlarm: canAck } = usePermissions(identity);
  const toast = useToast();

  const load = useCallback(() => {
    setLoading(true);
    api
      .get<AlarmRecord[]>(`/alarms?includeCleared=${includeCleared}&limit=500`)
      .then((list) => {
        setAlarms(list);
        setError(null);
      })
      .catch((err) => {
        setError(err instanceof Error ? err.message : 'Failed to load alarms.');
      })
      .finally(() => {
        setLoading(false);
      });
  }, [includeCleared]);

  useEffect(() => {
    load();
  }, [load]);

  useSseReload(['alarm', 'alarm_acked', 'alarm_cleared'], load, { debounceMs: 1500 });

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return alarms.filter((a) => {
      if (severityFilter && a.severity.toLowerCase() !== severityFilter.toLowerCase()) return false;
      if (stateFilter && a.state !== stateFilter) return false;
      if (!q) return true;
      return (
        a.originator.toLowerCase().includes(q) ||
        a.type.toLowerCase().includes(q) ||
        a.message.toLowerCase().includes(q) ||
        a.severity.toLowerCase().includes(q)
      );
    });
  }, [alarms, severityFilter, stateFilter, search]);

  const visibleUnack = useMemo(() => filtered.filter((a) => a.state === 'ACTIVE_UNACK'), [filtered]);
  const visibleActive = useMemo(() => filtered.filter((a) => a.state !== 'CLEARED'), [filtered]);

  const ackOne = async (id: number) => {
    setError(null);
    try {
      await api.post(`/alarms/${id}/ack`);
      toast.success('Alarm acknowledged.');
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to acknowledge alarm.';
      setError(msg);
      toast.error(msg);
    }
  };

  const clearOne = async (id: number) => {
    setError(null);
    try {
      await api.post(`/alarms/${id}/clear`);
      toast.success('Alarm cleared.');
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to clear alarm.';
      setError(msg);
      toast.error(msg);
    }
  };

  const ackAllVisible = async () => {
    if (visibleUnack.length === 0) return;
    setBusy(true);
    setError(null);
    try {
      await Promise.all(visibleUnack.map((a) => api.post(`/alarms/${a.id}/ack`)));
      const msg = `Acknowledged ${visibleUnack.length} alarm(s).`;
      setNotice(msg);
      toast.success(msg);
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Bulk acknowledge failed.';
      setError(msg);
      toast.error(msg);
    } finally {
      setBusy(false);
    }
  };

  const clearAllVisible = async () => {
    if (visibleActive.length === 0) return;
    setBusy(true);
    setError(null);
    try {
      await Promise.all(visibleActive.map((a) => api.post(`/alarms/${a.id}/clear`)));
      const msg = `Cleared ${visibleActive.length} alarm(s).`;
      setNotice(msg);
      toast.success(msg);
      load();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Bulk clear failed.';
      setError(msg);
      toast.error(msg);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Alarms"
        subtitle="Active and historical fleet alerts for offline devices, SLA breaches, and hardware thresholds."
        actions={
          <>
            <label class="flex items-center gap-2 text-xs text-slate-300 mr-1 cursor-pointer select-none">
              <input
                type="checkbox"
                checked={includeCleared}
                onChange={(e) => setIncludeCleared((e.target as HTMLInputElement).checked)}
              />
              Show cleared
            </label>
            {canAck && visibleUnack.length > 0 && (
              <Button variant="secondary" disabled={busy} onClick={ackAllVisible}>
                Ack All Visible ({visibleUnack.length})
              </Button>
            )}
            {canAck && visibleActive.length > 0 && (
              <Button variant="secondary" disabled={busy} onClick={clearAllVisible}>
                Clear All Visible ({visibleActive.length})
              </Button>
            )}
            <Button variant="secondary" onClick={load} loading={loading && alarms.length > 0}>
              Refresh
            </Button>
          </>
        }
      />

      {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}
      {notice && <NoticeBanner message={notice} tone="success" onDismiss={() => setNotice(null)} />}

      <FilterBar count={filtered.length} countLabel={`of ${alarms.length} alarm(s)`}>
        <SearchInput
          value={search}
          onChange={setSearch}
          placeholder="Search originator, type, message..."
          aria-label="Search alarms"
        />
        <FilterSelect
          value={severityFilter}
          onChange={setSeverityFilter}
          allLabel="All Severities"
          aria-label="Filter by severity"
          options={[
            { value: 'critical', label: 'Critical' },
            { value: 'major', label: 'Major' },
            { value: 'warning', label: 'Warning' },
            { value: 'info', label: 'Info' }
          ]}
        />
        <FilterSelect
          value={stateFilter}
          onChange={setStateFilter}
          allLabel="All States"
          aria-label="Filter by state"
          options={[
            { value: 'ACTIVE_UNACK', label: 'Active (Unack)' },
            { value: 'ACTIVE_ACK', label: 'Active (Ack)' },
            { value: 'CLEARED', label: 'Cleared' }
          ]}
        />
      </FilterBar>

      <Card padding="none" class="overflow-hidden">
        {loading && alarms.length === 0 ? (
          <LoadingState label="Loading alarms…" />
        ) : filtered.length === 0 ? (
          <EmptyState
            icon="check"
            title="All systems nominal"
            description="No alarms match your current filter."
          />
        ) : (
          <div class="overflow-x-auto">
            <table class="w-full text-xs text-left">
              <thead class="table-head">
                <tr>
                  <th class="px-4 py-3">State</th>
                  <th class="px-4 py-3">Severity</th>
                  <th class="px-4 py-3">Originator</th>
                  <th class="px-4 py-3">Type</th>
                  <th class="px-4 py-3">Message</th>
                  <th class="px-4 py-3">Last Seen</th>
                  <th class="px-4 py-3 text-right">Actions</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800">
                {filtered.map((a) => {
                  const devId = extractDeviceIdFromText(a.originator);
                  return (
                    <tr key={a.id} class="hover:bg-slate-800/40 transition-colors">
                      <td class="px-4 py-2.5 text-xs">
                        {alarmStateBadge(a.state)}
                        {a.acknowledgedBy && (
                          <div class="text-[10px] text-slate-400 mt-0.5">ack by {a.acknowledgedBy}</div>
                        )}
                      </td>
                      <td class="px-4 py-2.5 text-xs">{severityBadge(a.severity)}</td>
                      <td class="px-4 py-2.5 font-medium text-slate-100">
                        {devId ? (
                          <EntityLink href={hrefFor.device(devId)} class="text-sky-300 hover:underline">
                            {a.originator}
                          </EntityLink>
                        ) : (
                          <span>{a.originator}</span>
                        )}
                      </td>
                      <td class="px-4 py-2.5 font-mono text-xs text-slate-400">{a.type}</td>
                      <td class="px-4 py-2.5 text-xs text-slate-300">{a.message}</td>
                      <td class="px-4 py-2.5 text-xs text-slate-400 whitespace-nowrap">
                        {new Date(a.lastSeenAt).toLocaleString()}
                      </td>
                      <td class="px-4 py-2.5 text-right whitespace-nowrap">
                        <div class="inline-flex items-center gap-1.5">
                          {canAck && a.state === 'ACTIVE_UNACK' && (
                            <Button variant="secondary" size="sm" onClick={() => ackOne(a.id)}>
                              Ack
                            </Button>
                          )}
                          {canAck && a.state !== 'CLEARED' && (
                            <Button variant="secondary" size="sm" onClick={() => clearOne(a.id)}>
                              Clear
                            </Button>
                          )}
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}
