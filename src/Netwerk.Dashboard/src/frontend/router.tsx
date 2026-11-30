import type { ComponentChildren } from 'preact';

export type ModalState =
  | { kind: 'device'; deviceId: string; tab?: string }
  | { kind: 'interface'; deviceId: string; interfaceName: string }
  | { kind: 'vlan'; vlanId: number }
  | { kind: 'network'; cidr: string }
  | { kind: 'ip'; ip: string }
  | null;

export interface ParsedRoute {
  page: string;
  site?: string;
  modal: ModalState;
  params: Record<string, string>;
}

const ROUTE_EVENT = 'netwerk:navigate';

export function encodeCidrSlug(cidr: string): string {
  return encodeURIComponent(cidr.replace(/\//g, '-'));
}

export function decodeCidrSlug(slug: string): string {
  const decoded = decodeURIComponent(slug);
  const idx = decoded.lastIndexOf('-');
  if (idx > 0 && /^\d+$/.test(decoded.slice(idx + 1))) {
    return `${decoded.slice(0, idx)}/${decoded.slice(idx + 1)}`;
  }
  return decoded;
}

export function parseRoute(pathname: string, search: string = ''): ParsedRoute {
  let rawPath = pathname;
  let rawSearch = search;
  const qIdx = rawPath.indexOf('?');
  if (qIdx >= 0) {
    if (!rawSearch) {
      rawSearch = rawPath.slice(qIdx);
    }
    rawPath = rawPath.slice(0, qIdx);
  }
  const clean = rawPath.replace(/^\/ntwk\/?/, '').replace(/\/+$/, '');
  const segments = clean ? clean.split('/').map((s) => decodeURIComponent(s)) : [];
  const params: Record<string, string> = {};
  if (rawSearch) {
    const sp = new URLSearchParams(rawSearch);
    sp.forEach((v, k) => {
      params[k] = v;
    });
  }

  const head = (segments[0] ?? '').toLowerCase();

  if (head === 'locations') {
    return {
      page: 'locations',
      site: segments[1],
      modal: null,
      params
    };
  }

  if (head === 'devices') {
    if (segments.length >= 4 && segments[2].toLowerCase() === 'interfaces') {
      return {
        page: 'devices',
        modal: {
          kind: 'interface',
          deviceId: segments[1],
          interfaceName: segments.slice(3).join('/')
        },
        params
      };
    }
    if (segments.length >= 2) {
      return {
        page: 'devices',
        modal: {
          kind: 'device',
          deviceId: segments[1],
          tab: params.tab
        },
        params
      };
    }
    return { page: 'devices', modal: null, params };
  }

  if (head === 'interfaces') {
    return { page: 'interfaces', modal: null, params };
  }

  if (head === 'vlans') {
    const vid = segments[1] ? parseInt(segments[1], 10) : NaN;
    return {
      page: 'vlans',
      modal: Number.isFinite(vid) ? { kind: 'vlan', vlanId: vid } : null,
      params
    };
  }

  if (head === 'networks') {
    return {
      page: 'networks',
      modal: segments[1] ? { kind: 'network', cidr: decodeCidrSlug(segments[1]) } : null,
      params
    };
  }

  if (head === 'ips') {
    return {
      page: 'networks',
      modal: segments[1] ? { kind: 'ip', ip: segments[1] } : null,
      params
    };
  }

  return {
    page: head || '',
    modal: null,
    params
  };
}

export const hrefFor = {
  home: () => '/ntwk/',
  locations: () => '/ntwk/locations',
  location: (site: string) => `/ntwk/locations/${encodeURIComponent(site || 'default')}`,
  devices: (query?: Record<string, string | undefined>) => withQuery('/ntwk/devices', query),
  device: (deviceId: string, tab?: string) =>
    withQuery(`/ntwk/devices/${encodeURIComponent(deviceId)}`, tab ? { tab } : undefined),
  interfaces: (query?: Record<string, string | undefined>) => withQuery('/ntwk/interfaces', query),
  interface: (deviceId: string, ifName: string) =>
    `/ntwk/devices/${encodeURIComponent(deviceId)}/interfaces/${encodeURIComponent(ifName)}`,
  vlans: () => '/ntwk/vlans',
  vlan: (vlanId: number) => `/ntwk/vlans/${vlanId}`,
  networks: (query?: Record<string, string | undefined>) => withQuery('/ntwk/networks', query),
  network: (cidr: string) => `/ntwk/networks/${encodeCidrSlug(cidr)}`,
  ip: (ip: string) => `/ntwk/ips/${encodeURIComponent(ip.split('/')[0])}`,
  topology: (query?: Record<string, string | undefined>) => withQuery('/ntwk/topology', query),
  firmware: (query?: Record<string, string | undefined>) => withQuery('/ntwk/firmware', query),
  page: (slug: string) => (slug ? `/ntwk/${slug}` : '/ntwk/')
};

function withQuery(base: string, query?: Record<string, string | undefined>): string {
  if (!query) return base;
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(query)) {
    if (v !== undefined && v !== '') {
      sp.set(k, v);
    }
  }
  const qs = sp.toString();
  return qs ? `${base}?${qs}` : base;
}

export function navigateTo(path: string, replace = false): void {
  const target = path.startsWith('/ntwk') ? path : `/ntwk/${path.replace(/^\/+/, '')}`;
  if (window.location.pathname + window.location.search !== target) {
    if (replace) {
      window.history.replaceState({}, '', target);
    } else {
      window.history.pushState({}, '', target);
    }
  }
  window.dispatchEvent(new CustomEvent(ROUTE_EVENT));
}

export function subscribeRoute(handler: () => void): () => void {
  window.addEventListener('popstate', handler);
  window.addEventListener(ROUTE_EVENT, handler);
  return () => {
    window.removeEventListener('popstate', handler);
    window.removeEventListener(ROUTE_EVENT, handler);
  };
}

export function EntityLink({
  href,
  class: className = '',
  title,
  onClick,
  children
}: {
  href: string;
  class?: string;
  title?: string;
  onClick?: (e: MouseEvent) => void;
  children: ComponentChildren;
}) {
  const handleClick = (e: MouseEvent) => {
    onClick?.(e);
    if (e.defaultPrevented) return;
    if (e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    navigateTo(href);
  };

  return (
    <a href={href} class={className} title={title} onClick={handleClick}>
      {children}
    </a>
  );
}
