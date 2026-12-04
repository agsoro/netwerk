import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { api } from '../api';
import { DOMAIN_COLORS, STATUS_COLORS } from '../design/tokens';
import { hrefFor, navigateTo } from '../router';
import type { GlobalSearchItem, GlobalSearchResult } from '../types';
import {
  Badge,
  Button,
  NavIcon,
  NoticeBanner,
  StatusDot,
  type BadgeVariant,
  type NavIconName
} from './ui';

interface KindMeta {
  label: string;
  variant: BadgeVariant;
  icon: NavIconName;
  badgeClass?: string;
}

const KIND_META: Record<string, KindMeta> = {
  device: { label: 'Device', variant: 'info', icon: 'devices', badgeClass: STATUS_COLORS.info.badgeClass },
  ip: { label: 'IP', variant: 'success', icon: 'networks', badgeClass: STATUS_COLORS.online.badgeClass },
  mac: { label: 'MAC', variant: 'vlan', icon: 'interfaces', badgeClass: DOMAIN_COLORS.virtual.badgeClass },
  vlan: { label: 'VLAN', variant: 'vlan', icon: 'vlans', badgeClass: DOMAIN_COLORS.vlan.badgeClass },
  network: { label: 'Subnet', variant: 'subnet', icon: 'networks', badgeClass: DOMAIN_COLORS.subnet.badgeClass },
  interface: { label: 'Port', variant: 'info', icon: 'interfaces', badgeClass: DOMAIN_COLORS.interface.badgeClass },
  alarm: { label: 'Alarm', variant: 'danger', icon: 'alarms', badgeClass: STATUS_COLORS.offline.badgeClass },
  location: { label: 'Location', variant: 'warning', icon: 'locations', badgeClass: STATUS_COLORS.warning.badgeClass }
};

function getKindMeta(kind: string): KindMeta {
  return (
    KIND_META[kind.toLowerCase()] ?? {
      label: kind,
      variant: 'neutral',
      icon: 'info'
    }
  );
}

export function GlobalSearchModal({
  open,
  onClose
}: {
  open: boolean;
  onClose: () => void;
}) {
  const [query, setQuery] = useState('');
  const [items, setItems] = useState<GlobalSearchItem[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [activeIdx, setActiveIdx] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (open) {
      setQuery('');
      setItems([]);
      setError(null);
      setActiveIdx(0);
      setTimeout(() => inputRef.current?.focus(), 20);
    }
  }, [open]);

  useEffect(() => {
    if (!open) return;
    const trimmed = query.trim();
    if (!trimmed) {
      setItems([]);
      setLoading(false);
      setError(null);
      setActiveIdx(0);
      return;
    }

    let cancelled = false;
    setLoading(true);
    setError(null);

    const timer = window.setTimeout(() => {
      api
        .get<GlobalSearchResult>(`/search?q=${encodeURIComponent(trimmed)}&limit=25`)
        .then((res) => {
          if (cancelled) return;
          setItems(res.items ?? []);
          setActiveIdx(0);
        })
        .catch((err) => {
          if (cancelled) return;
          setError(err instanceof Error ? err.message : 'Search failed');
          setItems([]);
        })
        .finally(() => {
          if (!cancelled) setLoading(false);
        });
    }, 200);

    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [query, open]);

  const grouped = useMemo(() => {
    const order: string[] = [];
    const map = new Map<string, { item: GlobalSearchItem; flatIndex: number }[]>();
    items.forEach((item, flatIndex) => {
      const k = item.kind.toLowerCase();
      if (!map.has(k)) {
        map.set(k, []);
        order.push(k);
      }
      map.get(k)!.push({ item, flatIndex });
    });
    return order.map((k) => ({ kind: k, entries: map.get(k)! }));
  }, [items]);

  const openItem = (item: GlobalSearchItem) => {
    onClose();
    navigateTo(item.href);
  };

  const traceFromItem = (item: GlobalSearchItem) => {
    const target = item.deviceId || (item.kind === 'device' ? item.id : item.title);
    onClose();
    navigateTo(hrefFor.topology({ traceFrom: target }));
  };

  useEffect(() => {
    if (!open) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        onClose();
      } else if (e.key === 'ArrowDown') {
        e.preventDefault();
        setActiveIdx((prev) => (items.length === 0 ? 0 : (prev + 1) % items.length));
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        setActiveIdx((prev) => (items.length === 0 ? 0 : (prev - 1 + items.length) % items.length));
      } else if (e.key === 'Enter' && items[activeIdx]) {
        e.preventDefault();
        openItem(items[activeIdx]);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, items, activeIdx, onClose]);

  useEffect(() => {
    const el = listRef.current?.querySelector<HTMLElement>(`[data-search-idx="${activeIdx}"]`);
    el?.scrollIntoView({ block: 'nearest' });
  }, [activeIdx]);

  if (!open) return null;

  return (
    <div
      class="fixed inset-0 z-[70] bg-black/70 backdrop-blur-sm flex items-start justify-center pt-[10vh] px-4"
      onClick={onClose}
    >
      <div
        class="w-full max-w-2xl bg-slate-900 border border-slate-700/80 rounded-2xl shadow-2xl overflow-hidden flex flex-col max-h-[75vh]"
        onClick={(e) => e.stopPropagation()}
        role="dialog"
        aria-modal="true"
        aria-label="Global Fleet Search"
      >
        <div class="flex items-center gap-3 px-4 py-3 border-b border-slate-800 bg-slate-900/95">
          <NavIcon name="search" size={16} class="text-slate-400" />
          <input
            ref={inputRef}
            type="text"
            value={query}
            onInput={(e) => setQuery((e.target as HTMLInputElement).value)}
            placeholder="Search devices, IPs, MACs, VLANs, subnets, ports, alarms, locations..."
            class="flex-1 bg-transparent text-sm text-slate-100 placeholder-slate-500 focus:outline-none"
          />
          {loading && <span class="text-[11px] text-sky-400 animate-pulse">Searching…</span>}
          <kbd class="hidden sm:inline-block px-1.5 py-0.5 text-[10px] font-mono rounded bg-slate-800 border border-slate-700 text-slate-400">
            ESC
          </kbd>
        </div>

        <div ref={listRef} class="overflow-y-auto flex-1 p-2 space-y-3">
          {error && <NoticeBanner tone="error" message={error} />}

          {!query.trim() ? (
            <div class="p-6 text-center space-y-3">
              <div class="text-xs text-slate-400">
                Type to search across your entire network inventory in real time.
              </div>
              <div class="flex flex-wrap justify-center gap-2 text-[11px]">
                {['device', 'ip', 'mac', 'vlan', 'network', 'interface', 'alarm', 'location'].map((k) => {
                  const meta = getKindMeta(k);
                  return (
                    <Badge key={k} variant={meta.variant} size="sm" class={meta.badgeClass}>
                      <NavIcon name={meta.icon} size={12} />
                      <span>{meta.label}</span>
                    </Badge>
                  );
                })}
              </div>
              <div class="text-[11px] text-slate-500">
                Use <kbd class="px-1 py-0.5 rounded bg-slate-800 text-slate-300 font-mono">↑</kbd>{' '}
                <kbd class="px-1 py-0.5 rounded bg-slate-800 text-slate-300 font-mono">↓</kbd> to navigate,{' '}
                <kbd class="px-1 py-0.5 rounded bg-slate-800 text-slate-300 font-mono">Enter</kbd> to open.
              </div>
            </div>
          ) : !loading && items.length === 0 && !error ? (
            <div class="p-8 text-center text-xs text-slate-400">
              No matches found for &ldquo;{query.trim()}&rdquo;.
            </div>
          ) : (
            grouped.map(({ kind, entries }) => {
              const meta = getKindMeta(kind);
              return (
                <div key={kind} class="space-y-1">
                  <div class="px-2.5 pt-1 text-[10px] font-semibold uppercase tracking-wider text-slate-500 flex items-center gap-1.5">
                    <NavIcon name={meta.icon} size={12} />
                    <span>{meta.label}s ({entries.length})</span>
                  </div>
                  {entries.map(({ item, flatIndex }) => {
                    const isActive = flatIndex === activeIdx;
                    const canTrace = kind === 'device' || kind === 'ip' || Boolean(item.deviceId);
                    return (
                      <div
                        key={`${item.kind}:${item.id}:${flatIndex}`}
                        data-search-idx={flatIndex}
                        onMouseEnter={() => setActiveIdx(flatIndex)}
                        onClick={() => openItem(item)}
                        class={`px-3 py-2 rounded-xl flex items-center justify-between gap-3 cursor-pointer transition-colors ${
                          isActive
                            ? 'bg-sky-500/15 border border-sky-500/40'
                            : 'border border-transparent hover:bg-slate-800/70'
                        }`}
                      >
                        <div class="min-w-0 flex items-center gap-2.5">
                          <Badge
                            variant={meta.variant}
                            size="xs"
                            class={`font-semibold shrink-0 ${meta.badgeClass ?? ''}`.trim()}
                          >
                            {meta.label}
                          </Badge>
                          <div class="min-w-0">
                            <div class="text-xs font-medium text-slate-100 truncate flex items-center gap-1.5">
                              {item.isOnline != null && <StatusDot online={item.isOnline} size="xs" />}
                              <span class="truncate">{item.title}</span>
                            </div>
                            {item.subtitle && (
                              <div class="text-[11px] text-slate-400 truncate font-mono">{item.subtitle}</div>
                            )}
                          </div>
                        </div>

                        <div class="flex items-center gap-1.5 shrink-0" onClick={(e) => e.stopPropagation()}>
                          <Button variant="secondary" size="sm" onClick={() => openItem(item)}>
                            Open
                          </Button>
                          {canTrace && (
                            <Button
                              variant="primary"
                              size="sm"
                              onClick={() => traceFromItem(item)}
                              title="Trace hop-by-hop path from this endpoint in Topology"
                            >
                              Trace Path
                            </Button>
                          )}
                        </div>
                      </div>
                    );
                  })}
                </div>
              );
            })
          )}
        </div>

        <div class="px-4 py-2 border-t border-slate-800 bg-slate-950/70 flex items-center justify-between text-[11px] text-slate-500">
          <span>{items.length > 0 ? `${items.length} result(s)` : 'Global Fleet Search'}</span>
          <span>Ctrl+K / Cmd+K</span>
        </div>
      </div>
    </div>
  );
}
