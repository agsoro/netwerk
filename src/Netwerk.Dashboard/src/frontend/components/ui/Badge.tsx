import type { ComponentChildren } from 'preact';
import { DOMAIN_COLORS, STATUS_COLORS } from '../../design/tokens';

export type BadgeVariant =
  | 'neutral'
  | 'info'
  | 'success'
  | 'warning'
  | 'danger'
  | 'vlan'
  | 'hw'
  | 'subnet';

export type BadgeSize = 'xs' | 'sm';

export interface BadgeProps {
  variant?: BadgeVariant;
  size?: BadgeSize;
  dot?: boolean;
  pulse?: boolean;
  title?: string;
  class?: string;
  children: ComponentChildren;
}

const BADGE_VARIANT_CLASS: Record<BadgeVariant, string> = {
  neutral: STATUS_COLORS.neutral.badgeClass,
  info: STATUS_COLORS.info.badgeClass,
  success: STATUS_COLORS.online.badgeClass,
  warning: STATUS_COLORS.warning.badgeClass,
  danger: STATUS_COLORS.offline.badgeClass,
  vlan: DOMAIN_COLORS.vlan.badgeClass,
  hw: DOMAIN_COLORS.proxmox.badgeClass,
  subnet: DOMAIN_COLORS.subnet.badgeClass
};

const BADGE_DOT_CLASS: Record<BadgeVariant, string> = {
  neutral: STATUS_COLORS.neutral.dotClass,
  info: STATUS_COLORS.info.dotClass,
  success: STATUS_COLORS.online.dotClass,
  warning: STATUS_COLORS.warning.dotClass,
  danger: STATUS_COLORS.offline.dotClass,
  vlan: DOMAIN_COLORS.vlan.dotClass,
  hw: DOMAIN_COLORS.proxmox.dotClass,
  subnet: DOMAIN_COLORS.subnet.dotClass
};

const BADGE_SIZE_CLASS: Record<BadgeSize, string> = {
  xs: 'px-1.5 py-0.5 text-[10px] leading-tight',
  sm: 'px-2 py-0.5 text-[11px] leading-snug'
};

export function Badge({
  variant = 'neutral',
  size = 'sm',
  dot = false,
  pulse = false,
  title,
  class: className = '',
  children
}: BadgeProps) {
  return (
    <span
      title={title}
      class={`inline-flex items-center gap-1.5 rounded-md border font-medium whitespace-nowrap ${BADGE_VARIANT_CLASS[variant]} ${BADGE_SIZE_CLASS[size]} ${className}`.trim()}
    >
      {dot && (
        <span
          class={`inline-block w-1.5 h-1.5 rounded-full shrink-0 ${BADGE_DOT_CLASS[variant]} ${pulse ? 'animate-pulse' : ''}`.trim()}
          aria-hidden="true"
        />
      )}
      {children}
    </span>
  );
}

export type StatusDotState =
  | 'online'
  | 'offline'
  | 'warning'
  | 'info'
  | 'unknown'
  | 'up'
  | 'down'
  | 'connected'
  | 'connecting'
  | 'reconnecting';

export interface StatusDotProps {
  status?: StatusDotState;
  online?: boolean;
  label?: string;
  pulse?: boolean;
  size?: 'xs' | 'sm' | 'md';
  class?: string;
}

const DOT_SIZE_CLASS: Record<'xs' | 'sm' | 'md', string> = {
  xs: 'w-1.5 h-1.5',
  sm: 'w-2 h-2',
  md: 'w-2.5 h-2.5'
};

export function StatusDot({
  status,
  online,
  label,
  pulse = false,
  size = 'sm',
  class: className = ''
}: StatusDotProps) {
  const resolved: StatusDotState =
    status ?? (online === true ? 'online' : online === false ? 'offline' : 'unknown');

  const colorClass =
    resolved === 'online' || resolved === 'up' || resolved === 'connected'
      ? 'bg-emerald-400'
      : resolved === 'offline' || resolved === 'down'
        ? 'bg-rose-400'
        : resolved === 'warning' || resolved === 'reconnecting' || resolved === 'connecting'
          ? 'bg-amber-400'
          : resolved === 'info'
            ? 'bg-sky-400'
            : 'bg-slate-500';

  const shouldPulse = pulse || resolved === 'connecting' || resolved === 'reconnecting';

  if (label) {
    return (
      <span class={`inline-flex items-center gap-1.5 ${className}`.trim()}>
        <span
          class={`inline-block rounded-full shrink-0 ${DOT_SIZE_CLASS[size]} ${colorClass} ${shouldPulse ? 'animate-pulse' : ''}`.trim()}
          aria-hidden="true"
        />
        <span>{label}</span>
      </span>
    );
  }

  return (
    <span
      class={`inline-block rounded-full shrink-0 ${DOT_SIZE_CLASS[size]} ${colorClass} ${shouldPulse ? 'animate-pulse' : ''} ${className}`.trim()}
      aria-label={resolved}
      title={resolved}
    />
  );
}
