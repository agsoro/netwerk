import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { NoticeBanner, PageHeader } from '../components/ui';
import type { DashboardLayout, HeartbeatDto, UserIdentity } from '../types';

const COL_SPAN_CLASS: Record<number, string> = {
  3: 'md:col-span-3',
  4: 'md:col-span-4',
  5: 'md:col-span-5',
  6: 'md:col-span-6',
  7: 'md:col-span-7',
  8: 'md:col-span-8',
  9: 'md:col-span-9',
  10: 'md:col-span-10',
  11: 'md:col-span-11',
  12: 'md:col-span-12'
};

export function DashboardsPage({ identity }: { identity: UserIdentity }) {
  const [layouts, setLayouts] = useState<DashboardLayout[]>([]);
  const [activeId, setActiveId] = useState<string>('default');
  const [heartbeat, setHeartbeat] = useState<HeartbeatDto | null>(null);
  const [savedMsg, setSavedMsg] = useState<string | null>(null);

  const load = () => {
    api
      .get<DashboardLayout[]>('/dashboards')
      .then((list) => {
        setLayouts(list);
        if (list.length > 0 && !list.some((l) => l.id === activeId)) {
          setActiveId(list[0].id);
        }
      })
      .catch(() => {});
    api.get<HeartbeatDto>('/heartbeat').then(setHeartbeat).catch(() => {});
  };

  useEffect(() => {
    load();
  }, []);

  const canEdit = !!identity.permissions.canEditDashboard;
  const active = layouts.find((l) => l.id === activeId) ?? layouts[0];

  const addWidget = async (type: string, title: string) => {
    if (!active) return;
    const updated: DashboardLayout = {
      ...active,
      widgets: [
        ...active.widgets,
        { id: `w-${Date.now().toString(36)}`, type, title, x: 0, y: active.widgets.length, w: 4, h: 2, settings: {} }
      ]
    };
    await api.post('/dashboards', updated);
    setSavedMsg('Dashboard saved.');
    load();
  };

  const removeWidget = async (widgetId: string) => {
    if (!active) return;
    const updated: DashboardLayout = {
      ...active,
      widgets: active.widgets.filter((w) => w.id !== widgetId)
    };
    await api.post('/dashboards', updated);
    load();
  };

  return (
    <div class="space-y-6">
      <PageHeader
        title="Dashboards"
        subtitle="Customizable operational widget boards."
        actions={
          canEdit ? (
            <>
              <button onClick={() => addWidget('fleet-status', 'Fleet Health')} class="btn-secondary">+ Fleet Widget</button>
              <button onClick={() => addWidget('active-alarms', 'Alarm Counter')} class="btn-secondary">+ Alarm Widget</button>
            </>
          ) : undefined
        }
      />

      {layouts.length > 1 && (
        <div class="flex flex-wrap items-center gap-2">
          {layouts.map((l) => (
            <button
              key={l.id}
              onClick={() => setActiveId(l.id)}
              class={l.id === active?.id ? 'btn-primary' : 'btn-secondary'}
            >
              {l.name}
            </button>
          ))}
        </div>
      )}

      {savedMsg && <NoticeBanner message={savedMsg} tone="success" onDismiss={() => setSavedMsg(null)} />}

      <div class="grid grid-cols-1 md:grid-cols-12 gap-4">
        {active?.widgets.map((w) => {
          const span = COL_SPAN_CLASS[Math.min(12, Math.max(3, w.w))] ?? 'md:col-span-4';
          return (
            <div key={w.id} class={`card p-4 ${span}`}>
              <div class="flex items-center justify-between mb-2">
                <h3 class="text-sm font-semibold text-slate-200">{w.title}</h3>
                {canEdit && (
                  <button onClick={() => removeWidget(w.id)} aria-label="Remove widget" class="text-xs text-slate-500 hover:text-rose-400">
                    ✕
                  </button>
                )}
              </div>
              <div class="text-xs text-slate-400">
                {w.type === 'fleet-status' && (
                  <div class="text-2xl font-bold text-emerald-400">
                    {heartbeat?.onlineDevices ?? 0} / {heartbeat?.managedDevices ?? 0} Online
                  </div>
                )}
                {w.type === 'active-alarms' && (
                  <div class="text-2xl font-bold text-rose-400">{heartbeat?.activeAlarms ?? 0} Active</div>
                )}
                {w.type === 'test-pass-rate' && (
                  <div class="text-2xl font-bold text-sky-400">{heartbeat?.scheduledTests ?? 0} Scheduled</div>
                )}
                {!['fleet-status', 'active-alarms', 'test-pass-rate'].includes(w.type) && (
                  <div class="py-4 text-slate-500">Widget type: {w.type}</div>
                )}
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
