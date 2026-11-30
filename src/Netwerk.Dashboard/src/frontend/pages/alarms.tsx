import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { PageHeader } from '../components/ui';
import { sseClient } from '../sse';
import type { AlarmRecord, UserIdentity } from '../types';

export function AlarmsPage({ identity }: { identity: UserIdentity }) {
  const [alarms, setAlarms] = useState<AlarmRecord[]>([]);
  const [includeCleared, setIncludeCleared] = useState(true);

  const load = () => {
    api.get<AlarmRecord[]>(`/alarms?includeCleared=${includeCleared}&limit=200`).then(setAlarms).catch(() => {});
  };

  useEffect(() => {
    load();
    return sseClient.subscribe((ev) => {
      if (ev.startsWith('alarm')) load();
    });
  }, [includeCleared]);

  const canAck = !!identity.permissions.canAckAlarm;

  return (
    <div class="space-y-6">
      <PageHeader
        title="Alarms"
        subtitle="Active and historical fleet alerts for offline devices, SLA breaches, and hardware thresholds."
        actions={
          <>
            <label class="flex items-center gap-2 text-xs text-slate-300 mr-2 cursor-pointer select-none">
              <input type="checkbox" checked={includeCleared} onChange={(e) => setIncludeCleared((e.target as HTMLInputElement).checked)} />
              Show cleared
            </label>
            <button onClick={load} class="btn-secondary">Refresh</button>
          </>
        }
      />

      <div class="card overflow-hidden">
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
            {alarms.length === 0 ? (
              <tr>
                <td colSpan={7} class="px-4 py-8 text-center text-xs text-emerald-400/90">
                  All systems nominal — no alarms to display.
                </td>
              </tr>
            ) : (
              alarms.map((a) => (
                <tr key={a.id} class="hover:bg-slate-800/40">
                  <td class="px-4 py-2.5 text-xs">
                    <span
                      class={`px-2 py-0.5 rounded font-semibold ${
                        a.state === 'ACTIVE_UNACK'
                          ? 'bg-rose-500/20 text-rose-300'
                          : a.state === 'ACTIVE_ACK'
                          ? 'bg-amber-500/20 text-amber-300'
                          : 'bg-slate-700 text-slate-300'
                      }`}
                    >
                      {a.state}
                    </span>
                    {a.acknowledgedBy && (
                      <div class="text-[10px] text-slate-400 mt-0.5">ack by {a.acknowledgedBy}</div>
                    )}
                  </td>
                  <td class="px-4 py-2.5 text-xs uppercase text-slate-300">{a.severity}</td>
                  <td class="px-4 py-2.5 font-medium text-slate-100">{a.originator}</td>
                  <td class="px-4 py-2.5 font-mono text-xs text-slate-400">{a.type}</td>
                  <td class="px-4 py-2.5 text-xs text-slate-300">{a.message}</td>
                  <td class="px-4 py-2.5 text-xs text-slate-400">{new Date(a.lastSeenAt).toLocaleString()}</td>
                  <td class="px-4 py-2.5 text-right space-x-2">
                    {canAck && a.state === 'ACTIVE_UNACK' && (
                      <button class="btn-secondary text-xs" onClick={() => api.post(`/alarms/${a.id}/ack`).then(load)}>Ack</button>
                    )}
                    {canAck && a.state !== 'CLEARED' && (
                      <button class="btn-secondary text-xs" onClick={() => api.post(`/alarms/${a.id}/clear`).then(load)}>Clear</button>
                    )}
                  </td>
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
