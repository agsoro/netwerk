import type { ComponentChildren } from 'preact';
import { formatBps } from '../../utils/format';
import { NavIcon, type NavIconName } from './NavIcon';

export type NoticeTone = 'info' | 'success' | 'warning' | 'error';

export interface NoticeBannerProps {
  message: string;
  tone?: NoticeTone;
  onDismiss?: () => void;
  action?: ComponentChildren;
  class?: string;
}

const NOTICE_STYLES: Record<NoticeTone, { box: string; icon: NavIconName }> = {
  info: {
    box: 'bg-sky-500/15 border-sky-500/30 text-sky-200',
    icon: 'info'
  },
  success: {
    box: 'bg-emerald-500/15 border-emerald-500/30 text-emerald-200',
    icon: 'check'
  },
  warning: {
    box: 'bg-amber-500/15 border-amber-500/30 text-amber-200',
    icon: 'alert'
  },
  error: {
    box: 'bg-rose-500/15 border-rose-500/30 text-rose-200',
    icon: 'alert'
  }
};

export function NoticeBanner({
  message,
  tone = 'info',
  onDismiss,
  action,
  class: className = ''
}: NoticeBannerProps) {
  const style = NOTICE_STYLES[tone];

  return (
    <div
      role={tone === 'error' ? 'alert' : 'status'}
      class={`p-3 rounded-lg border text-xs flex items-center justify-between gap-3 ${style.box} ${className}`.trim()}
    >
      <div class="flex items-center gap-2 min-w-0">
        <NavIcon name={style.icon} size={15} class="shrink-0 opacity-90" />
        <span class="break-words">{message}</span>
      </div>
      <div class="flex items-center gap-2 shrink-0">
        {action}
        {onDismiss && (
          <button
            type="button"
            onClick={onDismiss}
            class="opacity-75 hover:opacity-100 p-0.5 rounded transition-opacity"
            aria-label="Dismiss message"
          >
            <NavIcon name="close" size={14} />
          </button>
        )}
      </div>
    </div>
  );
}

export interface EmptyStateProps {
  icon?: ComponentChildren | NavIconName;
  title: string;
  description?: string;
  action?: ComponentChildren;
  compact?: boolean;
  class?: string;
}

export function EmptyState({
  icon,
  title,
  description,
  action,
  compact = false,
  class: className = ''
}: EmptyStateProps) {
  const renderedIcon =
    typeof icon === 'string' ? (
      <NavIcon name={icon as NavIconName} size={compact ? 20 : 28} class="text-slate-500" />
    ) : (
      icon
    );

  return (
    <div
      class={`flex flex-col items-center justify-center text-center ${
        compact ? 'py-6 px-4' : 'py-12 px-6'
      } ${className}`.trim()}
    >
      {renderedIcon && <div class="mb-2.5 text-slate-500">{renderedIcon}</div>}
      <div class="text-sm font-medium text-slate-200">{title}</div>
      {description && <p class="mt-1 text-xs text-slate-400 max-w-md">{description}</p>}
      {action && <div class="mt-3.5">{action}</div>}
    </div>
  );
}

export interface LoadingStateProps {
  label?: string;
  compact?: boolean;
  class?: string;
}

export function LoadingState({
  label = 'Loading…',
  compact = false,
  class: className = ''
}: LoadingStateProps) {
  return (
    <div
      role="status"
      aria-live="polite"
      class={`flex items-center justify-center gap-2.5 text-xs text-slate-400 ${
        compact ? 'py-4' : 'py-10'
      } ${className}`.trim()}
    >
      <span
        class="inline-block w-4 h-4 rounded-full border-2 border-sky-400 border-t-transparent animate-spin shrink-0"
        aria-hidden="true"
      />
      <span>{label}</span>
    </div>
  );
}

export interface TrafficCellProps {
  rxBps?: number | null;
  txBps?: number | null;
  compact?: boolean;
  class?: string;
}

export function TrafficCell({
  rxBps,
  txBps,
  compact = false,
  class: className = ''
}: TrafficCellProps) {
  const hasAny =
    (rxBps != null && Number.isFinite(rxBps)) || (txBps != null && Number.isFinite(txBps));

  if (!hasAny) {
    return <span class={`text-slate-500 tabular-nums ${className}`.trim()}>—</span>;
  }

  if (compact) {
    return (
      <span class={`inline-flex items-center gap-2 text-[11px] tabular-nums whitespace-nowrap ${className}`.trim()}>
        <span class="text-emerald-400" title="RX (Ingress)">
          ↓ {formatBps(rxBps)}
        </span>
        <span class="text-sky-400" title="TX (Egress)">
          ↑ {formatBps(txBps)}
        </span>
      </span>
    );
  }

  return (
    <div class={`flex flex-col text-[11px] leading-tight tabular-nums whitespace-nowrap ${className}`.trim()}>
      <span class="text-emerald-400" title="RX (Ingress)">
        ↓ {formatBps(rxBps)}
      </span>
      <span class="text-sky-400" title="TX (Egress)">
        ↑ {formatBps(txBps)}
      </span>
    </div>
  );
}
