export function formatUptime(seconds?: number | null): string {
  if (seconds == null || seconds < 0) return '—';
  const d = Math.floor(seconds / 86400);
  const h = Math.floor((seconds % 86400) / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  if (d > 0) return `${d}d ${h}h ${m}m`;
  if (h > 0) return `${h}h ${m}m`;
  return `${m}m ${Math.floor(seconds % 60)}s`;
}

export function formatBytes(bytes: number): string {
  if (!bytes) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let v = bytes;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024;
    i++;
  }
  return `${v.toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
}

export function formatBps(bps?: number | null): string {
  if (bps == null || !Number.isFinite(bps) || bps < 0) return '—';
  if (bps === 0) return '0 bps';
  const units = ['bps', 'Kbps', 'Mbps', 'Gbps', 'Tbps'];
  let v = bps;
  let i = 0;
  while (v >= 1000 && i < units.length - 1) {
    v /= 1000;
    i++;
  }
  return `${v.toFixed(i === 0 ? 0 : v >= 100 ? 0 : 1)} ${units[i]}`;
}

export function formatDurationMs(ms?: number | null): string {
  if (ms == null || !Number.isFinite(ms) || ms < 0) return '—';
  if (ms >= 1000) return `${(ms / 1000).toFixed(2)} s`;
  return `${Math.round(ms)} ms`;
}

export function extractDeviceIdFromText(text?: string | null): string | null {
  if (!text) return null;
  const match = text.match(/\(([^()]+)\)\s*$/);
  const id = match ? match[1].trim() : '';
  return id || null;
}

export function extractUniqueSites(
  items: ReadonlyArray<string | null | undefined | { site?: string | null }>
): string[] {
  const seen = new Set<string>();
  for (const item of items) {
    const raw = typeof item === 'string' ? item : item && typeof item === 'object' ? item.site : undefined;
    const trimmed = raw?.trim();
    if (trimmed) {
      seen.add(trimmed);
    }
  }
  return Array.from(seen).sort((a, b) => a.localeCompare(b));
}

const SYNTHETIC_NODE_PREFIXES = ['host-', 'cluster:', 'site:', 'ext:', 'mac:', 'ip:'];

export function isManagedNodeId(id?: string | null): boolean {
  if (!id) return false;
  const trimmed = id.trim();
  if (!trimmed) return false;
  return !SYNTHETIC_NODE_PREFIXES.some((prefix) => trimmed.startsWith(prefix));
}
