import type { ComponentChildren } from 'preact';

export function PageHeader({
  title,
  subtitle,
  actions,
  breadcrumb
}: {
  title: ComponentChildren;
  subtitle?: string;
  actions?: ComponentChildren;
  breadcrumb?: ComponentChildren;
}) {
  return (
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div class="min-w-0">
        {breadcrumb && <div class="mb-1">{breadcrumb}</div>}
        <h2 class="text-xl font-semibold text-slate-100 flex items-center gap-2.5 flex-wrap">{title}</h2>
        {subtitle && <p class="text-xs text-slate-400 mt-0.5">{subtitle}</p>}
      </div>
      {actions && <div class="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}

export function NoticeBanner({
  message,
  tone = 'info',
  onDismiss
}: {
  message: string;
  tone?: 'info' | 'error' | 'success';
  onDismiss?: () => void;
}) {
  const toneClass =
    tone === 'error'
      ? 'bg-rose-500/15 border-rose-500/30 text-rose-200'
      : tone === 'success'
        ? 'bg-emerald-500/15 border-emerald-500/30 text-emerald-200'
        : 'bg-sky-500/15 border-sky-500/30 text-sky-200';

  return (
    <div class={`p-3 rounded-lg border text-xs flex items-center justify-between gap-3 ${toneClass}`}>
      <span>{message}</span>
      {onDismiss && (
        <button
          type="button"
          onClick={onDismiss}
          class="opacity-75 hover:opacity-100 px-1"
          aria-label="Dismiss message"
        >
          ✕
        </button>
      )}
    </div>
  );
}
