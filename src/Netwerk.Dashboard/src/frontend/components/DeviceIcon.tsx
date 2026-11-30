export type DeviceCategory = 'router' | 'switch' | 'ap' | 'firewall' | 'server' | 'host';

export interface DeviceIconHint {
  name?: string | null;
  model?: string | null;
  vendorProfile?: string | null;
  sysDescr?: string | null;
  isManaged?: boolean;
  interfaceCount?: number;
}

export function inferDeviceCategory(hint: DeviceIconHint): DeviceCategory {
  const haystack = `${hint.name ?? ''} ${hint.model ?? ''} ${hint.sysDescr ?? ''}`.toLowerCase();

  if (/\b(fw|firewall|fortigate|pfsense|opnsense|sophos|palo)\b/.test(haystack)) {
    return 'firewall';
  }
  if (/\b(cap|wap|hap|uap|u6|u7|ap-|wifi|wlan|access.?point|zyxel|nwa\d+|wax\d+|wbe\d+|wac\d+|nap\d+|fritz!?repeater)\b/.test(haystack) || hint.vendorProfile === 'zyxel-ap') {
    return 'ap';
  }
  if (/\b(crs|css|switch|sw-|core|dist|access-sw|catalyst|procurve|aruba|netgear|prosafe|gs[1357]\d{2}|ms5\d{2}|m4[123]\d{2}|xs[57]\d{2})\b/.test(haystack) || hint.vendorProfile === 'netgear') {
    return 'switch';
  }
  if (/\b(rb\d|ccr|hex|router|edge|gw|gateway|mikrotik|routeros|udm|edgerouter|fritz!?box|fritz\.box)\b/.test(haystack) || hint.vendorProfile === 'avm-fritzbox') {
    return 'router';
  }
  if (/\b(pve|proxmox|nas|synology|truenas|server|srv|docker|k8s|ubuntu|debian|linux)\b/.test(haystack) || hint.vendorProfile === 'generic-posix') {
    return 'server';
  }
  if ((hint.interfaceCount ?? 0) >= 8) {
    return 'switch';
  }
  if (hint.isManaged === false) {
    return 'host';
  }
  return hint.vendorProfile === 'mikrotik-routeros' ? 'router' : 'host';
}

export const CATEGORY_META: Record<
  DeviceCategory,
  { label: string; color: string; bgClass: string; textClass: string }
> = {
  router: {
    label: 'Router',
    color: '#38bdf8',
    bgClass: 'bg-sky-500/15 border-sky-500/30',
    textClass: 'text-sky-300'
  },
  switch: {
    label: 'Switch',
    color: '#818cf8',
    bgClass: 'bg-indigo-500/15 border-indigo-500/30',
    textClass: 'text-indigo-300'
  },
  ap: {
    label: 'Access Point',
    color: '#22d3ee',
    bgClass: 'bg-cyan-500/15 border-cyan-500/30',
    textClass: 'text-cyan-300'
  },
  firewall: {
    label: 'Firewall',
    color: '#fbbf24',
    bgClass: 'bg-amber-500/15 border-amber-500/30',
    textClass: 'text-amber-300'
  },
  server: {
    label: 'Server',
    color: '#34d399',
    bgClass: 'bg-emerald-500/15 border-emerald-500/30',
    textClass: 'text-emerald-300'
  },
  host: {
    label: 'Host',
    color: '#94a3b8',
    bgClass: 'bg-slate-700/40 border-slate-600/40',
    textClass: 'text-slate-300'
  }
};

function renderGlyphPaths(category: DeviceCategory, stroke: string) {
  switch (category) {
    case 'router':
      return (
        <>
          <circle cx="12" cy="12" r="8.5" fill="none" stroke={stroke} stroke-width="1.7" />
          <path
            d="M8.5 8.5L11 11M15.5 8.5L13 11M8.5 15.5L11 13M15.5 15.5L13 13"
            stroke={stroke}
            stroke-width="1.6"
            stroke-linecap="round"
          />
          <circle cx="12" cy="12" r="1.5" fill={stroke} />
        </>
      );
    case 'switch':
      return (
        <>
          <rect x="3" y="6.5" width="18" height="11" rx="2.2" fill="none" stroke={stroke} stroke-width="1.7" />
          <path d="M6.5 10.5H13.5M11.5 8.8L13.5 10.5L11.5 12.2" fill="none" stroke={stroke} stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
          <path d="M17.5 14H10.5M12.5 12.3L10.5 14L12.5 15.7" fill="none" stroke={stroke} stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" />
        </>
      );
    case 'ap':
      return (
        <>
          <circle cx="12" cy="15.5" r="2" fill={stroke} />
          <path d="M8.5 12.5a5 5 0 0 1 7 0" fill="none" stroke={stroke} stroke-width="1.7" stroke-linecap="round" />
          <path d="M5.5 9.5a9.2 9.2 0 0 1 13 0" fill="none" stroke={stroke} stroke-width="1.7" stroke-linecap="round" />
          <path d="M12 17.5V20" stroke={stroke} stroke-width="1.7" stroke-linecap="round" />
        </>
      );
    case 'firewall':
      return (
        <>
          <path
            d="M12 3.5L19 6.5V12C19 16.2 16 19.3 12 20.8C8 19.3 5 16.2 5 12V6.5L12 3.5Z"
            fill="none"
            stroke={stroke}
            stroke-width="1.7"
            stroke-linejoin="round"
          />
          <path d="M9 11.5H15M9 14.5H15M12 8.5V17" stroke={stroke} stroke-width="1.4" stroke-linecap="round" />
        </>
      );
    case 'server':
      return (
        <>
          <rect x="4" y="4.5" width="16" height="6" rx="1.5" fill="none" stroke={stroke} stroke-width="1.7" />
          <rect x="4" y="13.5" width="16" height="6" rx="1.5" fill="none" stroke={stroke} stroke-width="1.7" />
          <circle cx="7.5" cy="7.5" r="1" fill={stroke} />
          <circle cx="7.5" cy="16.5" r="1" fill={stroke} />
          <path d="M11 7.5H16.5M11 16.5H16.5" stroke={stroke} stroke-width="1.4" stroke-linecap="round" />
        </>
      );
    case 'host':
    default:
      return (
        <>
          <rect x="3.5" y="5" width="17" height="11" rx="2" fill="none" stroke={stroke} stroke-width="1.7" />
          <path d="M8.5 19.5H15.5M12 16V19.5" stroke={stroke} stroke-width="1.7" stroke-linecap="round" />
        </>
      );
  }
}

export function DeviceIcon({
  hint,
  category,
  size = 18,
  showBadge = true
}: {
  hint?: DeviceIconHint;
  category?: DeviceCategory;
  size?: number;
  showBadge?: boolean;
}) {
  const cat = category ?? inferDeviceCategory(hint ?? {});
  const meta = CATEGORY_META[cat];

  const svg = (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0">
      {renderGlyphPaths(cat, meta.color)}
    </svg>
  );

  if (!showBadge) return svg;

  return (
    <span
      title={meta.label}
      class={`inline-flex items-center justify-center w-8 h-8 rounded-lg border shrink-0 ${meta.bgClass}`}
    >
      {svg}
    </span>
  );
}

export function SvgDeviceIcon({
  category,
  x = 0,
  y = 0,
  size = 24
}: {
  category: DeviceCategory;
  x?: number;
  y?: number;
  size?: number;
}) {
  const meta = CATEGORY_META[category];
  const scale = size / 24;
  return (
    <g transform={`translate(${x}, ${y})`}>
      <rect
        x="-2"
        y="-2"
        width={size + 4}
        height={size + 4}
        rx="7"
        fill="#1e293b"
        stroke={meta.color}
        stroke-opacity="0.45"
        stroke-width="1"
      />
      <g transform={`scale(${scale})`}>{renderGlyphPaths(category, meta.color)}</g>
    </g>
  );
}

export type LocationTypeKey =
  | 'site'
  | 'rack'
  | 'proxmox-cluster'
  | 'room'
  | 'datacenter'
  | 'building'
  | 'branch'
  | 'cloud';

export const LOCATION_TYPE_META: Record<
  LocationTypeKey,
  { label: string; color: string; bgFill: string; borderStroke: string; badgeClass: string }
> = {
  site: { label: 'Site', color: '#38bdf8', bgFill: '#0c1929', borderStroke: '#0284c7', badgeClass: 'bg-sky-500/20 text-sky-300 border-sky-500/30' },
  rack: { label: 'Rack', color: '#818cf8', bgFill: '#111631', borderStroke: '#4f46e5', badgeClass: 'bg-indigo-500/20 text-indigo-300 border-indigo-500/30' },
  'proxmox-cluster': { label: 'Proxmox Cluster', color: '#fb923c', bgFill: '#1f150e', borderStroke: '#ea580c', badgeClass: 'bg-orange-500/20 text-orange-300 border-orange-500/30' },
  room: { label: 'Room / Floor', color: '#2dd4bf', bgFill: '#0c1f1f', borderStroke: '#0d9488', badgeClass: 'bg-teal-500/20 text-teal-300 border-teal-500/30' },
  datacenter: { label: 'Datacenter', color: '#a78bfa', bgFill: '#17122b', borderStroke: '#7c3aed', badgeClass: 'bg-violet-500/20 text-violet-300 border-violet-500/30' },
  building: { label: 'Building', color: '#22d3ee', bgFill: '#0c1e26', borderStroke: '#0891b2', badgeClass: 'bg-cyan-500/20 text-cyan-300 border-cyan-500/30' },
  branch: { label: 'Branch Office', color: '#34d399', bgFill: '#0c201a', borderStroke: '#059669', badgeClass: 'bg-emerald-500/20 text-emerald-300 border-emerald-500/30' },
  cloud: { label: 'Cloud / VPC', color: '#fbbf24', bgFill: '#1f1a0e', borderStroke: '#d97706', badgeClass: 'bg-amber-500/20 text-amber-300 border-amber-500/30' }
};

export const LOCATION_TYPES: { value: LocationTypeKey; label: string; cls: string }[] = (
  Object.keys(LOCATION_TYPE_META) as LocationTypeKey[]
).map((key) => ({
  value: key,
  label: LOCATION_TYPE_META[key].label,
  cls: LOCATION_TYPE_META[key].badgeClass
}));

export function getLocationMeta(type?: string | null) {
  const key = (type || 'site').toLowerCase() as LocationTypeKey;
  return LOCATION_TYPE_META[key] ?? LOCATION_TYPE_META.site;
}

function renderLocationPaths(type: string, stroke: string) {
  switch (type.toLowerCase()) {
    case 'rack':
      return (
        <>
          <rect x="5" y="3" width="14" height="18" rx="1.8" fill="none" stroke={stroke} stroke-width="1.7" />
          <path d="M5 9H19M5 15H19" stroke={stroke} stroke-width="1.4" />
          <circle cx="8.5" cy="6" r="0.9" fill={stroke} />
          <circle cx="8.5" cy="12" r="0.9" fill={stroke} />
          <circle cx="8.5" cy="18" r="0.9" fill={stroke} />
          <path d="M12 6H16M12 12H16M12 18H16" stroke={stroke} stroke-width="1.3" stroke-linecap="round" />
        </>
      );
    case 'proxmox-cluster':
      return (
        <>
          <rect x="8.5" y="3.5" width="7" height="5" rx="1.2" fill="none" stroke={stroke} stroke-width="1.6" />
          <rect x="3" y="15" width="7" height="5" rx="1.2" fill="none" stroke={stroke} stroke-width="1.6" />
          <rect x="14" y="15" width="7" height="5" rx="1.2" fill="none" stroke={stroke} stroke-width="1.6" />
          <path d="M12 8.5V12M12 12L6.5 15M12 12L17.5 15" fill="none" stroke={stroke} stroke-width="1.5" stroke-linecap="round" />
        </>
      );
    case 'datacenter':
      return (
        <>
          <rect x="3.5" y="4" width="7.5" height="16" rx="1.4" fill="none" stroke={stroke} stroke-width="1.6" />
          <rect x="13" y="4" width="7.5" height="16" rx="1.4" fill="none" stroke={stroke} stroke-width="1.6" />
          <path d="M6 8H8.5M6 12H8.5M6 16H8.5M15.5 8H18M15.5 12H18M15.5 16H18" stroke={stroke} stroke-width="1.4" stroke-linecap="round" />
        </>
      );
    case 'room':
      return (
        <>
          <path d="M4 5.5A1.5 1.5 0 0 1 5.5 4H18.5A1.5 1.5 0 0 1 20 5.5V18.5A1.5 1.5 0 0 1 18.5 20H14V16.5H10V20H5.5A1.5 1.5 0 0 1 4 18.5Z" fill="none" stroke={stroke} stroke-width="1.6" />
          <path d="M9 10H15" stroke={stroke} stroke-width="1.4" stroke-linecap="round" />
        </>
      );
    case 'building':
    case 'branch':
      return (
        <>
          <rect x="5" y="3.5" width="14" height="17" rx="1.5" fill="none" stroke={stroke} stroke-width="1.6" />
          <path d="M9 7.5H10.5M13.5 7.5H15M9 11.5H10.5M13.5 11.5H15M10.5 20.5V16H13.5V20.5" stroke={stroke} stroke-width="1.5" stroke-linecap="round" />
        </>
      );
    case 'cloud':
      return (
        <path
          d="M7.5 18H17A4 4 0 0 0 17.6 10.1A5.2 5.2 0 0 0 7.5 8.8A4.2 4.2 0 0 0 7.5 18Z"
          fill="none"
          stroke={stroke}
          stroke-width="1.7"
          stroke-linejoin="round"
        />
      );
    case 'site':
    default:
      return (
        <>
          <path d="M12 20.5S6 14.8 6 10A6 6 0 1 1 18 10C18 14.8 12 20.5 12 20.5Z" fill="none" stroke={stroke} stroke-width="1.7" />
          <circle cx="12" cy="10" r="2.2" fill="none" stroke={stroke} stroke-width="1.6" />
        </>
      );
  }
}

export function LocationIcon({ type, size = 18 }: { type?: string | null; size?: number }) {
  const meta = getLocationMeta(type);
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0">
      {renderLocationPaths(type ?? 'site', meta.color)}
    </svg>
  );
}

export function SvgLocationIcon({
  type,
  x = 0,
  y = 0,
  size = 20
}: {
  type?: string | null;
  x?: number;
  y?: number;
  size?: number;
}) {
  const meta = getLocationMeta(type);
  const scale = size / 24;
  return (
    <g transform={`translate(${x}, ${y}) scale(${scale})`}>
      {renderLocationPaths(type ?? 'site', meta.color)}
    </g>
  );
}

export type HierarchyEntityIconKind = 'bridge' | 'interface' | 'vlan' | 'ip';

export function HierarchyIcon({ kind, size = 15 }: { kind: HierarchyEntityIconKind; size?: number }) {
  switch (kind) {
    case 'bridge':
      return (
        <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0 text-indigo-400">
          <path d="M3 16H21M5 16V10C5 7.5 8 6 12 6C16 6 19 7.5 19 10V16M9 16V10.5M15 16V10.5" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" />
        </svg>
      );
    case 'interface':
      return (
        <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0 text-sky-400">
          <rect x="4" y="5" width="16" height="14" rx="2" fill="none" stroke="currentColor" stroke-width="1.8" />
          <path d="M8 9V12M11 9V12M14 9V12M16 15H8" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
        </svg>
      );
    case 'vlan':
      return (
        <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0 text-cyan-400">
          <path d="M4 12V6A2 2 0 0 1 6 4H12L20 12L12 20L4 12Z" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" />
          <circle cx="9" cy="9" r="1.4" fill="currentColor" />
        </svg>
      );
    case 'ip':
      return (
        <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" class="shrink-0 text-emerald-400">
          <circle cx="12" cy="12" r="8.5" fill="none" stroke="currentColor" stroke-width="1.7" />
          <path d="M3.8 12H20.2M12 3.5C14.5 6.2 14.5 17.8 12 20.5M12 3.5C9.5 6.2 9.5 17.8 12 20.5" fill="none" stroke="currentColor" stroke-width="1.4" />
        </svg>
      );
  }
}
