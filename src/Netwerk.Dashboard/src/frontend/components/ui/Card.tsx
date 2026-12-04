import type { ComponentChildren } from 'preact';
import { EntityLink } from '../../router';

export type CardPadding = 'none' | 'sm' | 'md' | 'lg';
export type CardTone = 'default' | 'info' | 'success' | 'warning' | 'danger' | 'accent';

export interface CardProps {
  padding?: CardPadding;
  tone?: CardTone;
  class?: string;
  onClick?: (e: MouseEvent) => void;
  children: ComponentChildren;
}

const PADDING_CLASSES: Record<CardPadding, string> = {
  none: '',
  sm: 'p-3',
  md: 'p-4',
  lg: 'p-5'
};

const TONE_BORDER_CLASSES: Record<CardTone, string> = {
  default: 'border-slate-800',
  info: 'border-sky-500/35',
  accent: 'border-sky-500/40',
  success: 'border-emerald-500/35',
  warning: 'border-amber-500/35',
  danger: 'border-rose-500/40'
};

export function Card({
  padding = 'md',
  tone = 'default',
  class: className = '',
  onClick,
  children
}: CardProps) {
  return (
    <div
      onClick={onClick}
      class={`bg-slate-900/90 border rounded-xl shadow-sm ${TONE_BORDER_CLASSES[tone]} ${PADDING_CLASSES[padding]} ${
        onClick ? 'cursor-pointer hover:border-slate-700 transition-colors' : ''
      } ${className}`.trim()}
    >
      {children}
    </div>
  );
}

export interface StatCardProps {
  label: string;
  value: ComponentChildren;
  subtext?: ComponentChildren;
  tone?: CardTone;
  icon?: ComponentChildren;
  href?: string;
  onClick?: () => void;
  active?: boolean;
  class?: string;
}

const STAT_VALUE_TONE: Record<CardTone, string> = {
  default: 'text-slate-100',
  info: 'text-sky-300',
  accent: 'text-sky-300',
  success: 'text-emerald-400',
  warning: 'text-amber-300',
  danger: 'text-rose-400'
};

export function StatCard({
  label,
  value,
  subtext,
  tone = 'default',
  icon,
  href,
  onClick,
  active = false,
  class: className = ''
}: StatCardProps) {
  const interactive = Boolean(href || onClick);
  const baseClass = `block w-full text-left bg-slate-900/90 border rounded-xl p-3.5 shadow-sm transition-colors ${
    active
      ? 'border-sky-500/60 bg-sky-500/10'
      : `${TONE_BORDER_CLASSES[tone]} ${interactive ? 'hover:border-slate-600 hover:bg-slate-900' : ''}`
  } ${className}`.trim();

  const inner = (
    <>
      <div class="flex items-center justify-between gap-2">
        <span class="text-[11px] font-medium uppercase tracking-wider text-slate-400 truncate">
          {label}
        </span>
        {icon && <span class="text-slate-500 shrink-0">{icon}</span>}
      </div>
      <div class={`mt-1 text-2xl font-semibold tabular-nums leading-tight ${STAT_VALUE_TONE[tone]}`}>
        {value}
      </div>
      {subtext && <div class="mt-1 text-[11px] text-slate-400 truncate">{subtext}</div>}
    </>
  );

  if (href) {
    return (
      <EntityLink href={href} class={baseClass}>
        {inner}
      </EntityLink>
    );
  }

  if (onClick) {
    return (
      <button type="button" onClick={onClick} class={baseClass}>
        {inner}
      </button>
    );
  }

  return <div class={baseClass}>{inner}</div>;
}
