/**
 * Single source of truth for Netwerk NOC domain colors and utilization semantics.
 * Shared across UI badges, charts, SVGs, faceplates, and Cytoscape topology views.
 */

export interface DomainColorToken {
  hex: string;
  bgHex: string;
  borderHex: string;
  textClass: string;
  badgeClass: string;
  dotClass: string;
}

export const DOMAIN_COLORS = {
  vlan: {
    hex: '#a78bfa', // violet-400
    bgHex: 'rgba(139, 92, 246, 0.16)',
    borderHex: 'rgba(139, 92, 246, 0.35)',
    textClass: 'text-violet-300',
    badgeClass: 'bg-violet-500/15 text-violet-300 border-violet-500/30',
    dotClass: 'bg-violet-400'
  },
  subnet: {
    hex: '#22d3ee', // cyan-400
    bgHex: 'rgba(6, 182, 212, 0.16)',
    borderHex: 'rgba(6, 182, 212, 0.35)',
    textClass: 'text-cyan-300',
    badgeClass: 'bg-cyan-500/15 text-cyan-300 border-cyan-500/30',
    dotClass: 'bg-cyan-400'
  },
  interface: {
    hex: '#38bdf8', // sky-400
    bgHex: 'rgba(14, 165, 233, 0.16)',
    borderHex: 'rgba(14, 165, 233, 0.35)',
    textClass: 'text-sky-300',
    badgeClass: 'bg-sky-500/15 text-sky-300 border-sky-500/30',
    dotClass: 'bg-sky-400'
  },
  proxmox: {
    hex: '#fb923c', // orange-400
    bgHex: 'rgba(249, 115, 22, 0.16)',
    borderHex: 'rgba(249, 115, 22, 0.35)',
    textClass: 'text-orange-300',
    badgeClass: 'bg-orange-500/15 text-orange-300 border-orange-500/30',
    dotClass: 'bg-orange-400'
  },
  virtual: {
    hex: '#818cf8', // indigo-400
    bgHex: 'rgba(99, 102, 241, 0.16)',
    borderHex: 'rgba(99, 102, 241, 0.35)',
    textClass: 'text-indigo-300',
    badgeClass: 'bg-indigo-500/15 text-indigo-300 border-indigo-500/30',
    dotClass: 'bg-indigo-400'
  }
} as const satisfies Record<string, DomainColorToken>;

export const STATUS_COLORS = {
  online: {
    hex: '#10b981', // emerald-500
    bgHex: 'rgba(16, 185, 129, 0.16)',
    borderHex: 'rgba(16, 185, 129, 0.35)',
    textClass: 'text-emerald-300',
    badgeClass: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30',
    dotClass: 'bg-emerald-400'
  },
  warning: {
    hex: '#f59e0b', // amber-500
    bgHex: 'rgba(245, 158, 11, 0.16)',
    borderHex: 'rgba(245, 158, 11, 0.35)',
    textClass: 'text-amber-300',
    badgeClass: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
    dotClass: 'bg-amber-400'
  },
  offline: {
    hex: '#f43f5e', // rose-500
    bgHex: 'rgba(244, 63, 94, 0.16)',
    borderHex: 'rgba(244, 63, 94, 0.35)',
    textClass: 'text-rose-300',
    badgeClass: 'bg-rose-500/15 text-rose-300 border-rose-500/30',
    dotClass: 'bg-rose-400'
  },
  info: {
    hex: '#38bdf8', // sky-400
    bgHex: 'rgba(56, 189, 248, 0.16)',
    borderHex: 'rgba(56, 189, 248, 0.35)',
    textClass: 'text-sky-300',
    badgeClass: 'bg-sky-500/15 text-sky-300 border-sky-500/30',
    dotClass: 'bg-sky-400'
  },
  neutral: {
    hex: '#94a3b8', // slate-400
    bgHex: 'rgba(148, 163, 184, 0.14)',
    borderHex: 'rgba(148, 163, 184, 0.3)',
    textClass: 'text-slate-300',
    badgeClass: 'bg-slate-800 text-slate-300 border-slate-700',
    dotClass: 'bg-slate-400'
  }
} as const satisfies Record<string, DomainColorToken>;

export const SURFACE_COLORS = {
  canvas: '#020617',
  surface: '#0f172a',
  elevated: '#1e293b',
  borderSubtle: '#1e293b',
  borderDefault: '#334155',
  textPrimary: '#f1f5f9',
  textSecondary: '#cbd5e1',
  textMuted: '#94a3b8',
  textDim: '#64748b'
} as const;

export const UTIL_WARN_PCT = 60;
export const UTIL_CRIT_PCT = 85;

export function getUtilBarClass(pct?: number | null): string {
  if (pct == null || !Number.isFinite(pct)) return 'bg-slate-600';
  if (pct >= UTIL_CRIT_PCT) return 'bg-rose-500';
  if (pct >= UTIL_WARN_PCT) return 'bg-amber-400';
  return 'bg-emerald-400';
}

export function getUtilTextClass(pct?: number | null): string {
  if (pct == null || !Number.isFinite(pct)) return 'text-slate-400';
  if (pct >= UTIL_CRIT_PCT) return 'text-rose-400';
  if (pct >= UTIL_WARN_PCT) return 'text-amber-300';
  return 'text-emerald-400';
}

export function getUtilHexColor(pct?: number | null): string {
  if (pct == null || !Number.isFinite(pct)) return SURFACE_COLORS.textDim;
  if (pct >= UTIL_CRIT_PCT) return STATUS_COLORS.offline.hex;
  if (pct >= UTIL_WARN_PCT) return STATUS_COLORS.warning.hex;
  return STATUS_COLORS.online.hex;
}
