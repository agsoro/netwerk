export function formatFrameTypeBadge(frameTypes?: string | null): { label: string; title: string; cls: string } | null {
  switch ((frameTypes ?? '').toLowerCase()) {
    case 'admit-only-untagged-and-priority-tagged':
      return {
        label: 'Untagged',
        title: 'Untagged & priority-tagged only (admit-only-untagged-and-priority-tagged)',
        cls: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30'
      };
    case 'admit-only-vlan-tagged':
      return {
        label: 'Tagged',
        title: 'VLAN-tagged frames only (admit-only-vlan-tagged)',
        cls: 'bg-indigo-500/20 text-indigo-300 border-indigo-500/30'
      };
    case 'admit-all':
      return {
        label: 'All',
        title: 'Admit all frames — tagged & untagged (admit-all)',
        cls: 'bg-amber-500/15 text-amber-300 border-amber-500/30'
      };
    default:
      return null;
  }
}

export function VlanFilterBadges({
  frameTypes,
  ingressFiltering
}: {
  frameTypes?: string | null;
  ingressFiltering?: boolean | null;
}) {
  const ft = formatFrameTypeBadge(frameTypes);
  if (!ft && ingressFiltering == null) {
    return <span class="text-slate-600">—</span>;
  }

  return (
    <span class="inline-flex flex-wrap items-center gap-1">
      {ft && (
        <span
          title={ft.title}
          class={`px-1.5 py-0.5 rounded border text-[10px] font-medium ${ft.cls}`}
        >
          {ft.label}
        </span>
      )}
      {ingressFiltering != null && (
        <span
          title={ingressFiltering ? 'Ingress filtering enabled' : 'Ingress filtering disabled'}
          class={`px-1.5 py-0.5 rounded border text-[10px] font-mono ${
            ingressFiltering
              ? 'bg-slate-800/80 text-emerald-300 border-slate-700'
              : 'bg-rose-500/15 text-rose-300 border-rose-500/30'
          }`}
        >
          {ingressFiltering ? 'IF ✓' : 'IF ✕'}
        </span>
      )}
    </span>
  );
}
