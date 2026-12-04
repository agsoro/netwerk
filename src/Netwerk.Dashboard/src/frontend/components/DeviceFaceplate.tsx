import { useMemo, useState } from 'preact/hooks';
import type { TopologyNode, TopologyPath, TopologyPort } from '../types';
import { formatBps } from '../utils/format';

export interface DeviceFaceplateProps {
  deviceId?: string;
  deviceName: string;
  vendorProfile?: string;
  model?: string | null;
  ports: TopologyPort[];
  highlightPorts?: string[];
  selectedPort?: string | null;
  onSelectPort?: (portName: string) => void;
  compact?: boolean;
}

export interface StackedPathCablingViewProps {
  path: TopologyPath;
  pathNodes: TopologyNode[];
  onSelectPort?: (deviceId: string, portName: string) => void;
  onSelectDevice?: (deviceId: string) => void;
}

type VendorLayoutKind = 'mikrotik' | 'proxmox' | 'standard';

interface PositionedPort {
  port: TopologyPort;
  kind: 'rj45' | 'sfp' | 'virtual';
  shortLabel: string;
  x: number;
  y: number;
  w: number;
  h: number;
  cx: number;
  topY: number;
  bottomY: number;
  row: 'top' | 'bottom' | 'single' | 'virtual';
}

interface FaceplateLayout {
  vendorKind: VendorLayoutKind;
  vendorBadge: string;
  width: number;
  chassisHeight: number;
  totalHeight: number;
  hasVirtualTray: boolean;
  virtualTrayY: number;
  virtualTrayH: number;
  ports: PositionedPort[];
  portMap: Map<string, PositionedPort>;
}

function detectVendorKind(
  vendorProfile?: string,
  model?: string | null,
  deviceName?: string,
  ports: TopologyPort[] = []
): VendorLayoutKind {
  const vp = (vendorProfile ?? '').toLowerCase();
  const mdl = (model ?? '').toLowerCase();
  const nm = (deviceName ?? '').toLowerCase();

  if (
    vp.includes('proxmox') ||
    /\b(pve|proxmox)\b/.test(`${nm} ${mdl}`) ||
    ports.some((p) => /^vmbr\d+/i.test(p.name))
  ) {
    return 'proxmox';
  }

  if (
    vp.includes('mikrotik') ||
    /^(crs|css|rb|ccr|hex|hap|cap|wap|l009|chr)/i.test(mdl) ||
    ports.some((p) => /^ether\d+/i.test(p.name))
  ) {
    return 'mikrotik';
  }

  return 'standard';
}

function isSfpPort(port: TopologyPort): boolean {
  const n = port.name.toLowerCase();
  const m = (port.mediaType ?? '').toLowerCase();
  const c = (port.cableType ?? '').toLowerCase();
  return (
    /^(sfp|qsfp|xfp|xg|te|ten|fo|forty|hu|combo|fiber|opt)/i.test(n) ||
    m.includes('sfp') ||
    m.includes('fiber') ||
    m.includes('optical') ||
    c === 'fiber'
  );
}

function isVirtualPort(port: TopologyPort): boolean {
  const n = port.name.toLowerCase();
  const c = (port.cableType ?? '').toLowerCase();
  return (
    c === 'virtual' ||
    /^(vmbr|virbr|br-|bridge|vlan|veth|tap|net\d+|fwbr|fwpr|fwln|wg|tun|lo|loopback|docker|cni|cali|vxlan|gre|ovpn|pppoe|sit|dummy)/i.test(
      n
    )
  );
}

function isProxmoxPhysicalNic(port: TopologyPort): boolean {
  const n = port.name.toLowerCase();
  return /^(eno|enp|ens|enx|eth|nic|ib|bond|sfp|qsfp|em\d|p\d+p\d+)/i.test(n) && !isVirtualPort(port);
}

function extractPortNumber(name: string): number {
  // Prefer trailing number (e.g. ether12 -> 12, gi1/0/24 -> 24, sfp-sfpplus2 -> 2)
  const m = name.match(/(\d+)(?!.*\d)/);
  return m ? parseInt(m[1], 10) : Number.MAX_SAFE_INTEGER;
}

function comparePortNames(a: TopologyPort, b: TopologyPort): number {
  const na = extractPortNumber(a.name);
  const nb = extractPortNumber(b.name);
  if (na !== nb) return na - nb;
  return a.name.localeCompare(b.name, undefined, { numeric: true });
}

function shortenPortLabel(name: string, kind: 'rj45' | 'sfp' | 'virtual'): string {
  const n = name.trim();
  if (/^ether(\d+)$/i.test(n)) return n.replace(/^ether/i, '');
  if (/^sfp-sfpplus(\d+)$/i.test(n)) return `SFP+${n.replace(/^sfp-sfpplus/i, '')}`;
  if (/^qsfpplus(\d+)(-\d+)?$/i.test(n)) return n.replace(/^qsfpplus/i, 'Q');
  if (/^sfp(\d+)$/i.test(n)) return `SFP${n.replace(/^sfp/i, '')}`;
  if (/^(gigabitethernet|gi|ge|fastethernet|fa|ethernet|eth|port)[-/]?(?:\d+\/){0,2}(\d+)$/i.test(n)) {
    const m = n.match(/(\d+)$/);
    if (m) return m[1];
  }
  if (/^(tengigabitethernet|te|xg)[-/]?(?:\d+\/){0,2}(\d+)$/i.test(n)) {
    const m = n.match(/(\d+)$/);
    if (m) return `X${m[1]}`;
  }
  if (kind === 'virtual' && n.length > 9) {
    return `${n.slice(0, 8)}…`;
  }
  return n.length > 8 ? `${n.slice(0, 7)}…` : n;
}

export function formatPortSpeed(speedMbps?: number | null): string {
  if (!speedMbps || speedMbps <= 0) return '';
  if (speedMbps >= 100000) return `${Math.round(speedMbps / 1000)}G`;
  if (speedMbps >= 1000) {
    const g = speedMbps / 1000;
    return Number.isInteger(g) ? `${g}G` : `${g.toFixed(1)}G`;
  }
  return `${speedMbps}M`;
}

function getLedColor(port: TopologyPort): { fill: string; glow: string; label: string } {
  const oper = (port.operStatus ?? '').toLowerCase();
  const admin = (port.adminStatus ?? '').toLowerCase();
  const errs = (port.inErrors ?? 0) + (port.outErrors ?? 0);
  const util = port.utilizationPercent ?? 0;

  if (oper === 'up') {
    if (errs > 0) return { fill: '#f43f5e', glow: 'rgba(244,63,94,0.55)', label: `Up (${errs} errors)` };
    if (util >= 75) return { fill: '#fbbf24', glow: 'rgba(251,191,36,0.55)', label: `Up (${util.toFixed(0)}% util)` };
    return { fill: '#34d399', glow: 'rgba(52,211,153,0.55)', label: 'Up' };
  }
  if (admin === 'up' && oper && oper !== 'up') {
    return { fill: '#f43f5e', glow: 'rgba(244,63,94,0.35)', label: 'Link Down' };
  }
  return { fill: '#475569', glow: 'none', label: oper || 'Down' };
}

function getVlanDotColor(port: TopologyPort): { color: string; title: string } | null {
  const mode = (port.mode ?? '').toLowerCase();
  if (mode === 'trunk' || (port.taggedVlans && port.taggedVlans.length > 1)) {
    return { color: '#38bdf8', title: 'Trunk' };
  }
  if (mode === 'hybrid' || (port.pvid && port.taggedVlans && port.taggedVlans.length > 0)) {
    return { color: '#fbbf24', title: 'Hybrid' };
  }
  if (mode === 'access' || port.pvid != null || (port.untaggedVlans && port.untaggedVlans.length > 0)) {
    return { color: '#22d3ee', title: 'Access' };
  }
  if (mode === 'routed') {
    return { color: '#a78bfa', title: 'Routed' };
  }
  return null;
}

export function computeFaceplateLayout(
  ports: TopologyPort[],
  vendorProfile?: string,
  model?: string | null,
  deviceName?: string,
  compact = false
): FaceplateLayout {
  const vendorKind = detectVendorKind(vendorProfile, model, deviceName, ports);
  const vendorBadge =
    vendorKind === 'mikrotik'
      ? 'MIKROTIK'
      : vendorKind === 'proxmox'
        ? 'PROXMOX VE'
        : (vendorProfile || 'SWITCH').toUpperCase().slice(0, 14);

  const portW = compact ? 30 : 36;
  const portH = compact ? 28 : 34;
  const gapX = compact ? 5 : 6;
  const gapY = compact ? 7 : 9;
  const groupGap = compact ? 14 : 18;
  const leftPanelW = compact ? 68 : 96;
  const padRight = compact ? 16 : 22;
  const topPad = compact ? 12 : 16;
  const bottomPad = compact ? 12 : 16;

  // Classify ports
  const copperPorts: TopologyPort[] = [];
  const sfpPorts: TopologyPort[] = [];
  const virtualPorts: TopologyPort[] = [];

  for (const p of ports) {
    if (vendorKind === 'proxmox') {
      if (isVirtualPort(p) || !isProxmoxPhysicalNic(p)) {
        virtualPorts.push(p);
      } else if (isSfpPort(p)) {
        sfpPorts.push(p);
      } else {
        copperPorts.push(p);
      }
    } else {
      if (isVirtualPort(p)) {
        virtualPorts.push(p);
      } else if (isSfpPort(p)) {
        sfpPorts.push(p);
      } else {
        copperPorts.push(p);
      }
    }
  }

  copperPorts.sort(comparePortNames);
  sfpPorts.sort(comparePortNames);
  // Sort virtual ports: bridges (vmbr*/bridge*) first, then net*/tap*/others
  virtualPorts.sort((a, b) => {
    const aBr = /^(vmbr|bridge|br-)/i.test(a.name) ? 0 : 1;
    const bBr = /^(vmbr|bridge|br-)/i.test(b.name) ? 0 : 1;
    if (aBr !== bBr) return aBr - bBr;
    return comparePortNames(a, b);
  });

  // If a device ONLY has virtual ports (e.g. a VM or bridge-only host), keep them visible
  const twoRowCopper = vendorKind !== 'proxmox' && copperPorts.length > 6;
  const twoRowSfp = sfpPorts.length > 4;
  const hasTwoRows = twoRowCopper || twoRowSfp;
  const chassisHeight = hasTwoRows
    ? topPad + portH * 2 + gapY + bottomPad
    : topPad + portH + bottomPad + (compact ? 6 : 10);

  const positioned: PositionedPort[] = [];
  let cursorX = leftPanelW;

  const placeBank = (
    bankPorts: TopologyPort[],
    kind: 'rj45' | 'sfp',
    useTwoRows: boolean,
    oddOnBottom: boolean
  ) => {
    if (bankPorts.length === 0) return;
    if (!useTwoRows) {
      const y = Math.round((chassisHeight - portH) / 2);
      bankPorts.forEach((port, idx) => {
        if (idx > 0 && idx % 8 === 0) cursorX += compact ? 6 : 8;
        const x = cursorX;
        positioned.push({
          port,
          kind,
          shortLabel: shortenPortLabel(port.name, kind),
          x,
          y,
          w: portW,
          h: portH,
          cx: x + portW / 2,
          topY: y,
          bottomY: y + portH,
          row: 'single'
        });
        cursorX += portW + gapX;
      });
      return;
    }

    // Two-row bank:
    // MikroTik: odd ports (1, 3, 5...) on BOTTOM row, even ports (2, 4, 6...) on TOP row
    // Standard: odd ports (1, 3, 5...) on TOP row, even ports (2, 4, 6...) on BOTTOM row
    const topRowY = topPad;
    const bottomRowY = topPad + portH + gapY;
    const cols = Math.ceil(bankPorts.length / 2);

    for (let col = 0; col < cols; col++) {
      if (col > 0 && col % 4 === 0) {
        cursorX += compact ? 7 : 10; // Visual 8-port bank divider (4 columns = 8 ports)
      }
      const first = bankPorts[col * 2]; // 1-based odd (1, 3, 5...)
      const second = bankPorts[col * 2 + 1]; // 1-based even (2, 4, 6...)
      const x = cursorX;

      if (first) {
        const y = oddOnBottom ? bottomRowY : topRowY;
        positioned.push({
          port: first,
          kind,
          shortLabel: shortenPortLabel(first.name, kind),
          x,
          y,
          w: portW,
          h: portH,
          cx: x + portW / 2,
          topY: y,
          bottomY: y + portH,
          row: oddOnBottom ? 'bottom' : 'top'
        });
      }
      if (second) {
        const y = oddOnBottom ? topRowY : bottomRowY;
        positioned.push({
          port: second,
          kind,
          shortLabel: shortenPortLabel(second.name, kind),
          x,
          y,
          w: portW,
          h: portH,
          cx: x + portW / 2,
          topY: y,
          bottomY: y + portH,
          row: oddOnBottom ? 'top' : 'bottom'
        });
      }
      cursorX += portW + gapX;
    }
  };

  const oddOnBottom = vendorKind === 'mikrotik';
  placeBank(copperPorts, 'rj45', twoRowCopper, oddOnBottom);
  if (copperPorts.length > 0 && sfpPorts.length > 0) {
    cursorX += groupGap;
  }
  placeBank(sfpPorts, 'sfp', twoRowSfp, oddOnBottom);

  const mainChassisWidth = Math.max(compact ? 320 : 420, cursorX + padRight);

  // Virtual Backplane / Bridges tray underneath
  const hasVirtualTray = virtualPorts.length > 0;
  const vPortW = compact ? 54 : 64;
  const vPortH = compact ? 24 : 28;
  const vGapX = 6;
  const vGapY = 6;
  const virtualTrayY = chassisHeight + 8;
  let virtualTrayH = 0;
  let maxVirtualWidth = mainChassisWidth;

  if (hasVirtualTray) {
    const vHeaderH = 18;
    const vPadX = 12;
    const maxCols = Math.max(4, Math.floor((Math.max(mainChassisWidth, 520) - vPadX * 2) / (vPortW + vGapX)));
    const rows = Math.ceil(virtualPorts.length / maxCols);
    virtualTrayH = vHeaderH + rows * vPortH + Math.max(0, rows - 1) * vGapY + 12;

    virtualPorts.forEach((port, idx) => {
      const col = idx % maxCols;
      const row = Math.floor(idx / maxCols);
      const x = vPadX + col * (vPortW + vGapX);
      const y = virtualTrayY + vHeaderH + row * (vPortH + vGapY);
      positioned.push({
        port,
        kind: 'virtual',
        shortLabel: shortenPortLabel(port.name, 'virtual'),
        x,
        y,
        w: vPortW,
        h: vPortH,
        cx: x + vPortW / 2,
        topY: y,
        bottomY: y + vPortH,
        row: 'virtual'
      });
      maxVirtualWidth = Math.max(maxVirtualWidth, x + vPortW + vPadX);
    });
  }

  const width = Math.max(mainChassisWidth, maxVirtualWidth);
  const totalHeight = hasVirtualTray ? virtualTrayY + virtualTrayH + 4 : chassisHeight + 4;
  const portMap = new Map<string, PositionedPort>();
  for (const pp of positioned) {
    portMap.set(pp.port.name.toLowerCase(), pp);
  }

  return {
    vendorKind,
    vendorBadge,
    width,
    chassisHeight,
    totalHeight,
    hasVirtualTray,
    virtualTrayY,
    virtualTrayH,
    ports: positioned,
    portMap
  };
}

function PortSocketSvg({
  item,
  isHighlighted,
  isSelected,
  compact,
  onSelect,
  onHover
}: {
  item: PositionedPort;
  isHighlighted: boolean;
  isSelected: boolean;
  compact: boolean;
  onSelect?: (portName: string) => void;
  onHover: (item: PositionedPort | null) => void;
}) {
  const { port, kind, shortLabel, x, y, w, h } = item;
  const led = getLedColor(port);
  const vlanDot = getVlanDotColor(port);
  const speedStr = formatPortSpeed(port.speedMbps);
  const isUp = (port.operStatus ?? '').toLowerCase() === 'up';

  const strokeColor = isSelected
    ? '#fbbf24'
    : isHighlighted
      ? '#38bdf8'
      : kind === 'virtual'
        ? '#7c3aed'
        : kind === 'sfp'
          ? '#64748b'
          : '#475569';

  return (
    <g
      class="cursor-pointer"
      onClick={(e) => {
        e.stopPropagation();
        onSelect?.(port.name);
      }}
      onMouseEnter={() => onHover(item)}
      onMouseLeave={() => onHover(null)}
    >
      {/* Active highlight / selection glow ring */}
      {(isHighlighted || isSelected) && (
        <rect
          x={x - 3}
          y={y - 3}
          width={w + 6}
          height={h + 6}
          rx={kind === 'virtual' ? 6 : 5}
          fill="none"
          stroke={isSelected ? '#fbbf24' : '#38bdf8'}
          stroke-width={isSelected ? 2.2 : 2}
          stroke-opacity="0.95"
        />
      )}

      {kind === 'rj45' && (
        <>
          {/* Outer metallic RJ45 bezel */}
          <rect
            x={x}
            y={y}
            width={w}
            height={h}
            rx="3.5"
            fill={isUp ? '#0f172a' : '#090d16'}
            stroke={strokeColor}
            stroke-width={isHighlighted || isSelected ? 1.5 : 1}
          />
          {/* Inner recessed RJ45 jack opening with tab notch */}
          <path
            d={`M ${x + 5} ${y + 9} H ${x + w - 5} V ${y + h - 9} H ${x + w - 9} V ${y + h - 6} H ${x + 9} V ${y + h - 9} H ${x + 5} Z`}
            fill="#020617"
            stroke="#1e293b"
            stroke-width="0.9"
          />
          {/* Gold contact pins */}
          {[0, 1, 2, 3, 4, 5].map((pin) => {
            const px = x + 8 + pin * ((w - 16) / 5);
            return (
              <line
                key={pin}
                x1={px}
                y1={y + 9.5}
                x2={px}
                y2={y + 13}
                stroke={isUp ? '#eab308' : '#713f12'}
                stroke-width="1"
              />
            );
          })}
        </>
      )}

      {kind === 'sfp' && (
        <>
          {/* SFP / SFP+ metallic cage */}
          <rect
            x={x}
            y={y}
            width={w}
            height={h}
            rx="3"
            fill={isUp ? '#111827' : '#090d16'}
            stroke={strokeColor}
            stroke-width={isHighlighted || isSelected ? 1.6 : 1.1}
          />
          {/* Twin LC optical module apertures */}
          <rect x={x + 5} y={y + 10} width={(w - 13) / 2} height={h - 17} rx="1.2" fill="#020617" stroke="#334155" stroke-width="0.8" />
          <rect x={x + 8 + (w - 13) / 2} y={y + 10} width={(w - 13) / 2} height={h - 17} rx="1.2" fill="#020617" stroke="#334155" stroke-width="0.8" />
          {/* Fiber bail latch bar */}
          <line x1={x + 4} y1={y + h - 4.5} x2={x + w - 4} y2={y + h - 4.5} stroke="#22d3ee" stroke-opacity={isUp ? '0.8' : '0.25'} stroke-width="1.2" />
        </>
      )}

      {kind === 'virtual' && (
        <>
          {/* Virtual bridge / VM NIC port */}
          <rect
            x={x}
            y={y}
            width={w}
            height={h}
            rx="4"
            fill={isUp ? '#1e1b4b' : '#0f172a'}
            stroke={strokeColor}
            stroke-dasharray={isHighlighted || isSelected ? undefined : '3 2'}
            stroke-width={isHighlighted || isSelected ? 1.5 : 1}
          />
        </>
      )}

      {/* Status LED (top-left) */}
      <circle
        cx={x + 5.5}
        cy={y + 5}
        r={compact ? 2.1 : 2.4}
        fill={led.fill}
      />

      {/* VLAN mode indicator dot (top-right) */}
      {vlanDot && (
        <circle
          cx={x + w - 5.5}
          cy={y + 5}
          r={compact ? 2 : 2.2}
          fill={vlanDot.color}
        />
      )}

      {/* Port short label */}
      <text
        x={x + w / 2}
        y={kind === 'virtual' ? y + h / 2 + 1 : y + h - 10.5}
        text-anchor="middle"
        fill={isHighlighted || isSelected ? '#f8fafc' : '#cbd5e1'}
        font-size={compact ? 7.5 : 8.5}
        font-family="monospace"
        font-weight={isHighlighted || isSelected ? '700' : '600'}
      >
        {shortLabel}
      </text>

      {/* Speed micro-label */}
      {speedStr && (
        <text
          x={x + w / 2}
          y={kind === 'virtual' ? y + h - 3.5 : y + h - 2.2}
          text-anchor="middle"
          fill={isUp ? '#94a3b8' : '#475569'}
          font-size={compact ? 6.2 : 6.8}
          font-family="monospace"
        >
          {speedStr}
        </text>
      )}
    </g>
  );
}

export function DeviceFaceplate({
  deviceName,
  vendorProfile,
  model,
  ports,
  highlightPorts = [],
  selectedPort = null,
  onSelectPort,
  compact = false
}: DeviceFaceplateProps) {
  const [hovered, setHovered] = useState<PositionedPort | null>(null);

  const highlightSet = useMemo(
    () => new Set(highlightPorts.map((p) => p.toLowerCase())),
    [highlightPorts]
  );

  const layout = useMemo(
    () => computeFaceplateLayout(ports, vendorProfile, model, deviceName, compact),
    [ports, vendorProfile, model, deviceName, compact]
  );

  const upCount = useMemo(
    () => ports.filter((p) => (p.operStatus ?? '').toLowerCase() === 'up').length,
    [ports]
  );

  return (
    <div class="relative select-none">
      {/* Chassis header meta */}
      <div class="flex flex-wrap items-center justify-between gap-2 mb-1.5 text-[11px]">
        <div class="flex items-center gap-2 min-w-0">
          <span class="px-1.5 py-0.5 rounded bg-slate-800 border border-slate-700 font-mono text-[10px] text-sky-300 font-semibold">
            {layout.vendorBadge}
          </span>
          <span class="font-semibold text-slate-100 truncate">{deviceName}</span>
          {model && <span class="text-slate-400 font-mono text-[10px] truncate">{model}</span>}
        </div>
        <div class="flex items-center gap-2 text-[10px] text-slate-400 font-mono">
          <span>
            <span class="text-emerald-400">{upCount}</span>/{ports.length} up
          </span>
          {layout.vendorKind === 'mikrotik' && (
            <span class="text-slate-500" title="MikroTik physical port order: odd ports on bottom row, even ports on top row">
              Odd↓ / Even↑
            </span>
          )}
        </div>
      </div>

      {/* Scrollable rack faceplate SVG */}
      <div class="overflow-x-auto rounded-lg border border-slate-700/80 bg-slate-950/90 p-1.5">
        {ports.length === 0 ? (
          <div class="py-4 text-center text-xs text-slate-500">No interface port data available for this device.</div>
        ) : (
          <svg
            width={layout.width}
            height={layout.totalHeight}
            viewBox={`0 0 ${layout.width} ${layout.totalHeight}`}
            class="block mx-auto max-w-full h-auto"
          >
            {/* Rack ears & brushed metal chassis */}
            <rect
              x="2"
              y="2"
              width={layout.width - 4}
              height={layout.chassisHeight - 4}
              rx="6"
              fill="#111827"
              stroke="#334155"
              stroke-width="1.3"
            />
            {/* Rack mount screw holes */}
            <circle cx="9" cy="12" r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
            <circle cx="9" cy={layout.chassisHeight - 12} r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
            <circle cx={layout.width - 9} cy="12" r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
            <circle cx={layout.width - 9} cy={layout.chassisHeight - 12} r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />

            {/* Left vendor branding & status LEDs */}
            <text
              x="18"
              y={Math.min(26, layout.chassisHeight / 2 - 4)}
              fill="#e2e8f0"
              font-size={compact ? 8.5 : 9.5}
              font-weight="700"
              font-family="monospace"
            >
              {layout.vendorBadge.slice(0, compact ? 7 : 10)}
            </text>
            <circle cx="21" cy={Math.min(40, layout.chassisHeight / 2 + 9)} r="2.3" fill="#34d399" />
            <text x="27" y={Math.min(43, layout.chassisHeight / 2 + 12)} fill="#64748b" font-size="7" font-family="monospace">
              PWR
            </text>

            {/* Virtual Backplane / Bridges tray */}
            {layout.hasVirtualTray && (
              <g>
                <rect
                  x="2"
                  y={layout.virtualTrayY}
                  width={layout.width - 4}
                  height={layout.virtualTrayH}
                  rx="6"
                  fill="#0f1024"
                  stroke="#4c1d95"
                  stroke-dasharray="4 3"
                  stroke-width="1"
                />
                <text
                  x="12"
                  y={layout.virtualTrayY + 12.5}
                  fill="#a78bfa"
                  font-size="8"
                  font-family="monospace"
                  font-weight="600"
                >
                  {layout.vendorKind === 'proxmox'
                    ? 'VIRTUAL BACKPLANE · BRIDGES & VM/LXC NICS'
                    : 'LOGICAL / VIRTUAL INTERFACES'}
                </text>
              </g>
            )}

            {/* Render all port sockets */}
            {layout.ports.map((item) => {
              const lc = item.port.name.toLowerCase();
              const isHighlighted = highlightSet.has(lc);
              const isSelected = selectedPort != null && selectedPort.toLowerCase() === lc;
              return (
                <PortSocketSvg
                  key={item.port.name}
                  item={item}
                  isHighlighted={isHighlighted}
                  isSelected={isSelected}
                  compact={compact}
                  onSelect={onSelectPort}
                  onHover={setHovered}
                />
              );
            })}
          </svg>
        )}
      </div>

      {/* Legend strip */}
      {!compact && ports.length > 0 && (
        <div class="mt-1.5 flex flex-wrap items-center gap-3 text-[10px] text-slate-400">
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-emerald-400" /> Up</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-amber-400" /> High Util</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-rose-500" /> Errors / Down</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-slate-600" /> Admin Down</span>
          <span class="text-slate-600">|</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-sky-400" /> Trunk</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-cyan-400" /> Access</span>
          <span class="inline-flex items-center gap-1"><span class="w-2 h-2 rounded-full bg-amber-300" /> Hybrid</span>
        </div>
      )}

      {/* Rich Hover Tooltip */}
      {hovered && (
        <div
          class="pointer-events-none absolute left-1/2 -translate-x-1/2 bottom-full mb-2 z-50 w-72 rounded-lg border border-sky-500/50 bg-slate-900/95 p-2.5 text-[11px] text-slate-200 shadow-2xl backdrop-blur-sm"
        >
          <div class="flex items-center justify-between gap-2 border-b border-slate-800 pb-1 mb-1.5">
            <span class="font-mono font-semibold text-sky-300 truncate">{hovered.port.name}</span>
            <span
              class={`px-1.5 py-0.5 rounded text-[10px] font-mono ${
                (hovered.port.operStatus ?? '').toLowerCase() === 'up'
                  ? 'bg-emerald-500/20 text-emerald-300'
                  : 'bg-slate-800 text-slate-400'
              }`}
            >
              {hovered.port.operStatus || 'unknown'}
              {hovered.port.speedMbps > 0 ? ` · ${formatPortSpeed(hovered.port.speedMbps)}` : ''}
            </span>
          </div>
          <div class="grid grid-cols-2 gap-x-2 gap-y-1 text-[10px]">
            <div class="text-slate-400">Mode:</div>
            <div class="font-mono text-slate-200 capitalize">{hovered.port.mode || '—'}</div>
            {(hovered.port.rxBps != null || hovered.port.txBps != null) && (
              <>
                <div class="text-slate-400">Live Traffic:</div>
                <div class="font-mono text-emerald-300">
                  ↓ {formatBps(hovered.port.rxBps)} · ↑ {formatBps(hovered.port.txBps)}
                </div>
              </>
            )}
            {hovered.port.utilizationPercent != null && (
              <>
                <div class="text-slate-400">Utilization:</div>
                <div class="font-mono text-slate-200">{hovered.port.utilizationPercent.toFixed(1)}%</div>
              </>
            )}
            {hovered.port.pvid != null && (
              <>
                <div class="text-slate-400">PVID (Untagged):</div>
                <div class="font-mono text-cyan-300">VLAN {hovered.port.pvid}</div>
              </>
            )}
            {hovered.port.taggedVlans && hovered.port.taggedVlans.length > 0 && (
              <>
                <div class="text-slate-400">Tagged VLANs:</div>
                <div class="font-mono text-sky-300 truncate">
                  {hovered.port.taggedVlans.slice(0, 8).join(', ')}
                  {hovered.port.taggedVlans.length > 8 ? ` +${hovered.port.taggedVlans.length - 8}` : ''}
                </div>
              </>
            )}
            {hovered.port.connectedToLabel && (
              <>
                <div class="text-slate-400">Connected Peer:</div>
                <div class="font-mono text-amber-300 truncate">
                  → {hovered.port.connectedToLabel}
                  {hovered.port.connectedToInterface ? `:${hovered.port.connectedToInterface}` : ''}
                </div>
              </>
            )}
            {((hovered.port.inErrors ?? 0) > 0 || (hovered.port.outErrors ?? 0) > 0) && (
              <>
                <div class="text-slate-400">Errors (In/Out):</div>
                <div class="font-mono text-rose-400">
                  {hovered.port.inErrors ?? 0} / {hovered.port.outErrors ?? 0}
                </div>
              </>
            )}
          </div>
        </div>
      )}
    </div>
  );
}

function cableVisualStyle(cableType?: string | null, operStatus?: string | null, vlanMismatch?: boolean) {
  const down = operStatus && operStatus.toLowerCase() !== 'up';
  if (down) {
    return { stroke: '#f43f5e', width: 3, dash: '6 4', isDouble: false, label: 'DOWN', badgeClass: 'border-rose-500/60 text-rose-300 bg-rose-950/90' };
  }
  const ct = (cableType ?? 'copper').toLowerCase();
  if (ct === 'fiber' || ct === 'optical') {
    return {
      stroke: vlanMismatch ? '#fbbf24' : '#22d3ee',
      width: 4.5,
      dash: undefined,
      isDouble: false,
      label: 'FIBER',
      badgeClass: vlanMismatch ? 'border-amber-500/60 text-amber-200 bg-amber-950/90' : 'border-cyan-500/60 text-cyan-200 bg-slate-900/95'
    };
  }
  if (ct === 'lag' || ct === 'bond' || ct === 'port-channel') {
    return {
      stroke: vlanMismatch ? '#fbbf24' : '#818cf8',
      width: 3,
      dash: undefined,
      isDouble: true,
      label: 'LAG',
      badgeClass: 'border-indigo-500/60 text-indigo-200 bg-slate-900/95'
    };
  }
  if (ct === 'virtual' || ct === 'proxmox-bridge') {
    return {
      stroke: '#a78bfa',
      width: 2.8,
      dash: '7 5',
      isDouble: false,
      label: 'VIRTUAL',
      badgeClass: 'border-purple-500/60 text-purple-200 bg-purple-950/90'
    };
  }
  if (ct === 'wireless' || ct === 'wifi') {
    return {
      stroke: '#34d399',
      width: 2.8,
      dash: '2 5',
      isDouble: false,
      label: 'WIRELESS',
      badgeClass: 'border-emerald-500/60 text-emerald-200 bg-slate-900/95'
    };
  }
  return {
    stroke: vlanMismatch ? '#f43f5e' : '#38bdf8',
    width: 3,
    dash: undefined,
    isDouble: false,
    label: 'COPPER',
    badgeClass: vlanMismatch ? 'border-rose-500/60 text-rose-200 bg-rose-950/90' : 'border-sky-500/60 text-sky-200 bg-slate-900/95'
  };
}

export function StackedPathCablingView({
  path,
  pathNodes,
  onSelectPort,
  onSelectDevice
}: StackedPathCablingViewProps) {
  const [hoveredPortKey, setHoveredPortKey] = useState<string | null>(null);

  const nodeMap = useMemo(() => {
    const m = new Map<string, TopologyNode>();
    pathNodes.forEach((n) => m.set(n.id, n));
    return m;
  }, [pathNodes]);

  // Build ordered node entries along the path with guaranteed port entries for egress/ingress
  const chainEntries = useMemo(() => {
    const ids = path.nodeIds.length > 0
      ? path.nodeIds
      : path.hops.length > 0
        ? [path.hops[0].fromNodeId, ...path.hops.map((h) => h.toNodeId)]
        : [];

    return ids.map((id, idx) => {
      const existing = nodeMap.get(id);
      const prevHop = idx > 0 ? path.hops[idx - 1] : null;
      const nextHop = idx < path.hops.length ? path.hops[idx] : null;

      const label = existing?.label ?? nextHop?.fromLabel ?? prevHop?.toLabel ?? id;
      const site = existing?.site ?? nextHop?.fromSite ?? prevHop?.toSite ?? 'default';
      const vendorProfile = existing?.vendorProfile ?? nextHop?.fromVendorProfile ?? prevHop?.toVendorProfile ?? '';
      const model = existing?.model ?? nextHop?.fromModel ?? prevHop?.toModel ?? null;
      const isManaged = existing?.isManaged ?? !id.startsWith('host-');

      // Ensure egress/ingress ports exist on the faceplate even if unmanaged host had empty ports[]
      const ports: TopologyPort[] = existing?.ports ? [...existing.ports] : [];
      const ensurePort = (portName?: string | null, speed?: number | null, cableType?: string | null) => {
        if (!portName) return;
        if (!ports.some((p) => p.name.toLowerCase() === portName.toLowerCase())) {
          ports.push({
            name: portName,
            adminStatus: 'up',
            operStatus: 'up',
            speedMbps: speed ?? 1000,
            mode: 'access',
            taggedVlans: [],
            untaggedVlans: [],
            cableType: cableType ?? undefined
          });
        }
      };
      if (prevHop) ensurePort(prevHop.ingressPort, prevHop.speedMbps, prevHop.cableType);
      if (nextHop) ensurePort(nextHop.egressPort, nextHop.speedMbps, nextHop.cableType);

      const highlightPorts: string[] = [];
      if (prevHop?.ingressPort) highlightPorts.push(prevHop.ingressPort);
      if (nextHop?.egressPort) highlightPorts.push(nextHop.egressPort);

      const layout = computeFaceplateLayout(ports, vendorProfile, model, label, false);

      return {
        id,
        label,
        site,
        vendorProfile,
        model,
        isManaged,
        ports,
        highlightPorts,
        layout,
        prevHop,
        nextHop
      };
    });
  }, [path, nodeMap]);

  if (chainEntries.length === 0) {
    return (
      <div class="card p-8 text-center text-sm text-slate-400">
        Trace a path between two devices or IPs to inspect stacked device faceplates and physical/virtual cabling.
      </div>
    );
  }

  // Compute unified canvas width so every stacked chassis shares a common X coordinate space
  const unifiedWidth = Math.max(760, ...chainEntries.map((e) => e.layout.width + 48));
  const cableGapH = 84;

  // Compute vertical Y offsets for each stacked chassis
  const deviceBlocks = useMemo(() => {
    const blocks: {
      entry: (typeof chainEntries)[number];
      offsetX: number;
      offsetY: number;
      headerH: number;
    }[] = [];
    let curY = 14;
    const headerH = 26;
    for (const entry of chainEntries) {
      const offsetX = Math.round((unifiedWidth - entry.layout.width) / 2);
      blocks.push({ entry, offsetX, offsetY: curY, headerH });
      curY += headerH + entry.layout.totalHeight + cableGapH;
    }
    return { blocks, totalHeight: Math.max(240, curY - cableGapH + 20) };
  }, [chainEntries, unifiedWidth]);

  return (
    <div class="space-y-3">
      {/* Path Health Summary Strip */}
      <div class="card p-3 flex flex-wrap items-center justify-between gap-3 text-xs">
        <div class="flex flex-wrap items-center gap-3">
          <span class="font-semibold text-slate-100">
            Path #{path.pathIndex + 1} · {path.hops.length} hop{path.hops.length === 1 ? '' : 's'}
          </span>
          {path.minSpeedMbps != null && path.minSpeedMbps > 0 && (
            <span class="px-2 py-0.5 rounded bg-slate-800 border border-slate-700 font-mono text-sky-300">
              Min Speed: {formatPortSpeed(path.minSpeedMbps)}
            </span>
          )}
          {path.endToEndVlans.length > 0 ? (
            <span class="inline-flex items-center gap-1 flex-wrap">
              <span class="text-slate-400">End-to-End VLANs:</span>
              {path.endToEndVlans.slice(0, 8).map((v) => (
                <span key={v} class="px-1.5 py-0.5 rounded bg-emerald-500/15 border border-emerald-500/30 font-mono text-[10px] text-emerald-300">
                  V{v}
                </span>
              ))}
              {path.endToEndVlans.length > 8 && (
                <span class="text-[10px] text-slate-400">+{path.endToEndVlans.length - 8}</span>
              )}
            </span>
          ) : (
            <span class="text-slate-500">No common L2 VLAN end-to-end (L3 routed or untagged)</span>
          )}
        </div>
        <div class="flex flex-wrap items-center gap-2 text-[10px] font-mono">
          <span class="inline-flex items-center gap-1.5 text-sky-300"><span class="w-4 h-0.5 bg-sky-400 inline-block" /> Copper</span>
          <span class="inline-flex items-center gap-1.5 text-cyan-300"><span class="w-4 h-1 bg-cyan-400 inline-block rounded" /> Fiber</span>
          <span class="inline-flex items-center gap-1.5 text-indigo-300"><span class="w-4 h-1 border-y border-indigo-400 inline-block" /> LAG</span>
          <span class="inline-flex items-center gap-1.5 text-purple-300"><span class="w-4 border-t-2 border-dashed border-purple-400 inline-block" /> Virtual</span>
          <span class="inline-flex items-center gap-1.5 text-emerald-300"><span class="w-4 border-t-2 border-dotted border-emerald-400 inline-block" /> Wireless</span>
        </div>
      </div>

      {/* Dropped VLANs Warning Banner */}
      {path.droppedVlans.length > 0 && (
        <div class="rounded-lg border border-amber-500/40 bg-amber-500/10 p-2.5 text-xs text-amber-200 flex flex-wrap items-center gap-2">
          <span class="font-semibold">⚠ Dropped VLANs along path:</span>
          {path.droppedVlans.map((dv) => (
            <span
              key={`${dv.vlanId}-${dv.droppedAtHopIndex}`}
              class="px-2 py-0.5 rounded bg-amber-950/70 border border-amber-500/30 font-mono text-[11px]"
              title={dv.reason}
            >
              VLAN {dv.vlanId} ({dv.vlanName || `V${dv.vlanId}`}) dropped at Hop {dv.droppedAtHopIndex + 1}: {dv.reason}
            </span>
          ))}
        </div>
      )}

      {/* Unified Stacked Faceplate + Cable Patch Bay SVG */}
      <div class="card p-3 overflow-x-auto bg-slate-950/90">
        <svg
          width={unifiedWidth}
          height={deviceBlocks.totalHeight}
          viewBox={`0 0 ${unifiedWidth} ${deviceBlocks.totalHeight}`}
          class="block mx-auto"
        >
          {/* 1. Render Stacked Device Chassis */}
          {deviceBlocks.blocks.map((block, bIdx) => {
            const { entry, offsetX, offsetY, headerH } = block;
            const hlSet = new Set(entry.highlightPorts.map((p) => p.toLowerCase()));
            const isEndpoint = bIdx === 0 || bIdx === deviceBlocks.blocks.length - 1;
            const chassisY = offsetY + headerH;

            return (
              <g key={`${entry.id}-${bIdx}`}>
                {/* Device Header Bar */}
                <g
                  class={entry.isManaged ? 'cursor-pointer' : ''}
                  onClick={() => entry.isManaged && onSelectDevice?.(entry.id)}
                >
                  <rect
                    x={offsetX}
                    y={offsetY}
                    width={entry.layout.width}
                    height={headerH - 2}
                    rx="5"
                    fill={isEndpoint ? '#0c2438' : '#0f172a'}
                    stroke={isEndpoint ? '#38bdf8' : '#334155'}
                    stroke-width="1"
                  />
                  <text
                    x={offsetX + 10}
                    y={offsetY + 15.5}
                    fill={isEndpoint ? '#38bdf8' : '#94a3b8'}
                    font-size="10"
                    font-family="monospace"
                    font-weight="700"
                  >
                    {bIdx === 0 ? 'SRC' : bIdx === deviceBlocks.blocks.length - 1 ? 'DST' : `HOP ${bIdx}`}
                  </text>
                  <text
                    x={offsetX + 54}
                    y={offsetY + 15.5}
                    fill="#f8fafc"
                    font-size="11.5"
                    font-weight="600"
                  >
                    {entry.label}
                  </text>
                  <text
                    x={offsetX + entry.layout.width - 10}
                    y={offsetY + 15.5}
                    text-anchor="end"
                    fill="#94a3b8"
                    font-size="9.5"
                    font-family="monospace"
                  >
                    {entry.site} {entry.model ? `· ${entry.model}` : ''} · {entry.layout.vendorBadge}
                  </text>
                </g>

                {/* Chassis Body */}
                <g transform={`translate(${offsetX}, ${chassisY})`}>
                  <rect
                    x="2"
                    y="2"
                    width={entry.layout.width - 4}
                    height={entry.layout.chassisHeight - 4}
                    rx="6"
                    fill="#111827"
                    stroke="#334155"
                    stroke-width="1.3"
                  />
                  <circle cx="9" cy="12" r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
                  <circle cx="9" cy={entry.layout.chassisHeight - 12} r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
                  <circle cx={entry.layout.width - 9} cy="12" r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />
                  <circle cx={entry.layout.width - 9} cy={entry.layout.chassisHeight - 12} r="2.2" fill="#020617" stroke="#475569" stroke-width="0.9" />

                  <text x="18" y={Math.min(26, entry.layout.chassisHeight / 2 - 4)} fill="#e2e8f0" font-size="9" font-weight="700" font-family="monospace">
                    {entry.layout.vendorBadge.slice(0, 10)}
                  </text>
                  <circle cx="21" cy={Math.min(40, entry.layout.chassisHeight / 2 + 9)} r="2.2" fill="#34d399" />
                  <text x="27" y={Math.min(43, entry.layout.chassisHeight / 2 + 12)} fill="#64748b" font-size="7" font-family="monospace">
                    PWR
                  </text>

                  {entry.layout.hasVirtualTray && (
                    <g>
                      <rect
                        x="2"
                        y={entry.layout.virtualTrayY}
                        width={entry.layout.width - 4}
                        height={entry.layout.virtualTrayH}
                        rx="6"
                        fill="#0f1024"
                        stroke="#4c1d95"
                        stroke-dasharray="4 3"
                        stroke-width="1"
                      />
                      <text x="12" y={entry.layout.virtualTrayY + 12.5} fill="#a78bfa" font-size="8" font-family="monospace" font-weight="600">
                        {entry.layout.vendorKind === 'proxmox'
                          ? 'VIRTUAL BACKPLANE · BRIDGES & VM/LXC NICS'
                          : 'LOGICAL / VIRTUAL INTERFACES'}
                      </text>
                    </g>
                  )}

                  {entry.layout.ports.map((item) => {
                    const isHl = hlSet.has(item.port.name.toLowerCase());
                    const key = `${entry.id}:${item.port.name}`;
                    return (
                      <PortSocketSvg
                        key={item.port.name}
                        item={item}
                        isHighlighted={isHl}
                        isSelected={hoveredPortKey === key}
                        compact={false}
                        onSelect={(portName) => onSelectPort?.(entry.id, portName)}
                        onHover={(it) => setHoveredPortKey(it ? key : null)}
                      />
                    );
                  })}
                </g>
              </g>
            );
          })}

          {/* 2. Render Exact Socket-to-Socket Patch Cables Between Hops */}
          {path.hops.map((hop, idx) => {
            const fromBlock = deviceBlocks.blocks[idx];
            const toBlock = deviceBlocks.blocks[idx + 1];
            if (!fromBlock || !toBlock) return null;

            const egressItem = fromBlock.entry.layout.portMap.get(hop.egressPort.toLowerCase());
            const ingressItem = toBlock.entry.layout.portMap.get(hop.ingressPort.toLowerCase());

            const x1 = egressItem
              ? fromBlock.offsetX + egressItem.cx
              : unifiedWidth / 2;
            const y1 = egressItem
              ? fromBlock.offsetY + fromBlock.headerH + egressItem.bottomY
              : fromBlock.offsetY + fromBlock.headerH + fromBlock.entry.layout.totalHeight;

            const x2 = ingressItem
              ? toBlock.offsetX + ingressItem.cx
              : unifiedWidth / 2;
            const y2 = ingressItem
              ? toBlock.offsetY + toBlock.headerH + ingressItem.topY
              : toBlock.offsetY + toBlock.headerH;

            const midY = (y1 + y2) / 2;
            const midX = (x1 + x2) / 2;
            const style = cableVisualStyle(hop.cableType, hop.operStatus, hop.vlanMismatch);
            const pathD = `M ${x1.toFixed(1)} ${y1.toFixed(1)} C ${x1.toFixed(1)} ${midY.toFixed(1)}, ${x2.toFixed(1)} ${midY.toFixed(1)}, ${x2.toFixed(1)} ${y2.toFixed(1)}`;
            const isBottleneck = path.bottleneckHopIndex === hop.hopIndex;

            const speedStr = formatPortSpeed(hop.speedMbps);
            const trafficStr =
              hop.rxBps != null || hop.txBps != null
                ? `↓${formatBps(hop.rxBps)} ↑${formatBps(hop.txBps)}`
                : '';
            const vlanStr =
              hop.sharedVlans.length > 0
                ? `V${hop.sharedVlans.slice(0, 4).join(',')}${hop.sharedVlans.length > 4 ? `+${hop.sharedVlans.length - 4}` : ''}`
                : hop.isL3Transition
                  ? `L3 ${hop.gatewayIp ?? ''}`.trim()
                  : '';

            const labelLine1 = `${hop.egressPort} ↔ ${hop.ingressPort} · ${style.label}${speedStr ? ` ${speedStr}` : ''}`;
            const labelLine2 = [
              vlanStr,
              trafficStr,
              hop.vlanMismatch ? '⚠ VLAN MISMATCH' : '',
              isBottleneck ? '⚡ BOTTLENECK' : ''
            ]
              .filter(Boolean)
              .join(' · ');

            const pillW = Math.max(200, Math.max(labelLine1.length, labelLine2.length) * 6.3 + 22);
            const pillH = labelLine2 ? 32 : 20;
            const pillX = Math.max(12, Math.min(unifiedWidth - pillW - 12, midX - pillW / 2));
            const pillY = midY - pillH / 2;

            return (
              <g key={hop.edgeId || `hop-${idx}`}>
                {/* Cable shadow/halo */}
                <path
                  d={pathD}
                  fill="none"
                  stroke="#020617"
                  stroke-width={style.width + 4}
                  stroke-opacity="0.7"
                />

                {/* Double cable for LAG, single for copper/fiber/virtual/wireless */}
                {style.isDouble ? (
                  <>
                    <path
                      d={`M ${(x1 - 3).toFixed(1)} ${y1.toFixed(1)} C ${(x1 - 3).toFixed(1)} ${midY.toFixed(1)}, ${(x2 - 3).toFixed(1)} ${midY.toFixed(1)}, ${(x2 - 3).toFixed(1)} ${y2.toFixed(1)}`}
                      fill="none"
                      stroke={style.stroke}
                      stroke-width="2.4"
                    />
                    <path
                      d={`M ${(x1 + 3).toFixed(1)} ${y1.toFixed(1)} C ${(x1 + 3).toFixed(1)} ${midY.toFixed(1)}, ${(x2 + 3).toFixed(1)} ${midY.toFixed(1)}, ${(x2 + 3).toFixed(1)} ${y2.toFixed(1)}`}
                      fill="none"
                      stroke={style.stroke}
                      stroke-width="2.4"
                    />
                  </>
                ) : (
                  <path
                    d={pathD}
                    fill="none"
                    stroke={style.stroke}
                    stroke-width={style.width}
                    stroke-dasharray={style.dash}
                    stroke-linecap="round"
                  />
                )}

                {/* Connector boots plugged into egress & ingress sockets */}
                <rect x={x1 - 5} y={y1 - 3} width="10" height="7" rx="1.5" fill={style.stroke} stroke="#020617" stroke-width="1" />
                <rect x={x2 - 5} y={y2 - 4} width="10" height="7" rx="1.5" fill={style.stroke} stroke="#020617" stroke-width="1" />

                {/* Mid-cable interactive info badge */}
                <g>
                  <rect
                    x={pillX}
                    y={pillY}
                    width={pillW}
                    height={pillH}
                    rx="6"
                    fill="#0f172a"
                    stroke={hop.vlanMismatch ? '#f43f5e' : isBottleneck ? '#fbbf24' : style.stroke}
                    stroke-width="1.2"
                  />
                  <text
                    x={pillX + pillW / 2}
                    y={pillY + 13}
                    text-anchor="middle"
                    fill="#f8fafc"
                    font-size="9.5"
                    font-family="monospace"
                    font-weight="600"
                  >
                    {labelLine1}
                  </text>
                  {labelLine2 && (
                    <text
                      x={pillX + pillW / 2}
                      y={pillY + 25.5}
                      text-anchor="middle"
                      fill={hop.vlanMismatch ? '#fda4af' : isBottleneck ? '#fde68a' : '#94a3b8'}
                      font-size="8.5"
                      font-family="monospace"
                    >
                      {labelLine2}
                    </text>
                  )}
                </g>
              </g>
            );
          })}
        </svg>
      </div>
    </div>
  );
}
