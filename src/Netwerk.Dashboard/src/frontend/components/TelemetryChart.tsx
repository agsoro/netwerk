import { useEffect, useRef, useState } from 'preact/hooks';
import { api } from '../api';
import type { TelemetryPoint } from '../types';

interface ApexChartInstance {
  render: () => Promise<void> | void;
  destroy: () => void;
}

type ApexChartsCtor = new (el: HTMLElement, options: Record<string, unknown>) => ApexChartInstance;

export interface TelemetryChartProps {
  deviceId: string;
  measurement: string;
  field: string;
  secondaryField?: string;
  tag?: string;
  seriesName?: string;
  secondarySeriesName?: string;
  title?: string;
  unit?: string;
  height?: number;
  limit?: number;
  color?: string;
  secondaryColor?: string;
  formatValue?: (v: number) => string;
  type?: 'area' | 'line';
  refreshKey?: number;
}

export function TelemetryChart({
  deviceId,
  measurement,
  field,
  secondaryField,
  tag,
  seriesName,
  secondarySeriesName,
  title,
  unit = '',
  height = 180,
  limit = 100,
  color = '#38bdf8',
  secondaryColor = '#34d399',
  formatValue,
  type = 'area',
  refreshKey = 0
}: TelemetryChartProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const chartRef = useRef<ApexChartInstance | null>(null);
  const [primaryPoints, setPrimaryPoints] = useState<TelemetryPoint[]>([]);
  const [secondaryPoints, setSecondaryPoints] = useState<TelemetryPoint[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);

    const buildUrl = (f: string) =>
      `/telemetry?deviceId=${encodeURIComponent(deviceId)}&measurement=${encodeURIComponent(measurement)}&field=${encodeURIComponent(f)}&limit=${limit}${tag ? `&tag=${encodeURIComponent(tag)}` : ''}`;

    const reqs: Promise<TelemetryPoint[]>[] = [api.get<TelemetryPoint[]>(buildUrl(field))];
    if (secondaryField) {
      reqs.push(api.get<TelemetryPoint[]>(buildUrl(secondaryField)));
    }

    Promise.all(reqs)
      .then(([p1, p2]) => {
        if (cancelled) return;
        const filterAndSort = (arr: TelemetryPoint[]) =>
          [...(arr ?? [])]
            .filter((p) => !tag || !p.tag || p.tag.toLowerCase() === tag.toLowerCase())
            .sort((a, b) => new Date(a.timestamp).getTime() - new Date(b.timestamp).getTime());
        setPrimaryPoints(filterAndSort(p1));
        setSecondaryPoints(p2 ? filterAndSort(p2) : []);
      })
      .catch((err) => {
        if (cancelled) return;
        setError(err instanceof Error ? err.message : 'Failed to load telemetry');
        setPrimaryPoints([]);
        setSecondaryPoints([]);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [deviceId, measurement, field, secondaryField, tag, limit, refreshKey]);

  const hasData = primaryPoints.length > 0 || secondaryPoints.length > 0;
  const ApexCharts = (typeof window !== 'undefined'
    ? (window as unknown as { ApexCharts?: ApexChartsCtor }).ApexCharts
    : undefined);

  useEffect(() => {
    if (chartRef.current) {
      try {
        chartRef.current.destroy();
      } catch {
        // ignore destroy error
      }
      chartRef.current = null;
    }

    if (!containerRef.current || !ApexCharts || !hasData) {
      return;
    }

    const fmt = (v: number) => {
      if (formatValue) return formatValue(v);
      const rounded = Math.abs(v) >= 100 ? v.toFixed(0) : v.toFixed(1);
      return unit ? `${rounded} ${unit}` : rounded;
    };

    const series: { name: string; data: { x: number; y: number }[] }[] = [
      {
        name: seriesName ?? field,
        data: primaryPoints.map((p) => ({ x: new Date(p.timestamp).getTime(), y: p.value }))
      }
    ];

    if (secondaryField && secondaryPoints.length > 0) {
      series.push({
        name: secondarySeriesName ?? secondaryField,
        data: secondaryPoints.map((p) => ({ x: new Date(p.timestamp).getTime(), y: p.value }))
      });
    }

    const options: Record<string, unknown> = {
      chart: {
        type,
        height,
        background: 'transparent',
        toolbar: { show: false },
        zoom: { enabled: false },
        animations: { enabled: false },
        fontFamily: 'inherit'
      },
      theme: { mode: 'dark' },
      colors: secondaryField ? [color, secondaryColor] : [color],
      series,
      stroke: { curve: 'smooth', width: 2 },
      fill:
        type === 'area'
          ? {
              type: 'gradient',
              gradient: {
                shadeIntensity: 1,
                opacityFrom: 0.35,
                opacityTo: 0.04,
                stops: [0, 95, 100]
              }
            }
          : { type: 'solid' },
      dataLabels: { enabled: false },
      grid: {
        borderColor: '#1e293b',
        strokeDashArray: 3
      },
      xaxis: {
        type: 'datetime',
        labels: {
          datetimeUTC: false,
          style: { colors: '#94a3b8', fontSize: '10px' }
        },
        axisBorder: { show: false },
        axisTicks: { show: false }
      },
      yaxis: {
        labels: {
          style: { colors: '#94a3b8', fontSize: '10px' },
          formatter: (val: number) => fmt(val)
        }
      },
      tooltip: {
        theme: 'dark',
        x: { format: 'HH:mm:ss' },
        y: { formatter: (val: number) => fmt(val) }
      },
      legend: {
        show: Boolean(secondaryField),
        position: 'top',
        horizontalAlign: 'right',
        fontSize: '11px',
        labels: { colors: '#cbd5e1' }
      }
    };

    const instance = new ApexCharts(containerRef.current, options);
    chartRef.current = instance;
    instance.render();

    return () => {
      if (chartRef.current) {
        try {
          chartRef.current.destroy();
        } catch {
          // ignore
        }
        chartRef.current = null;
      }
    };
  }, [primaryPoints, secondaryPoints, ApexCharts, hasData, height, type, color, secondaryColor, unit, field, secondaryField, seriesName, secondarySeriesName]);

  const latestPrimary = primaryPoints.length > 0 ? primaryPoints[primaryPoints.length - 1].value : null;
  const latestSecondary = secondaryPoints.length > 0 ? secondaryPoints[secondaryPoints.length - 1].value : null;

  const fmtLabel = (v: number | null) => {
    if (v == null) return '—';
    if (formatValue) return formatValue(v);
    return unit ? `${v.toFixed(1)} ${unit}` : v.toFixed(1);
  };

  return (
    <div class="p-3.5 rounded-xl bg-slate-950 border border-slate-800 space-y-2">
      {title && (
        <div class="flex items-center justify-between gap-2 text-xs">
          <span class="font-semibold text-slate-200">{title}</span>
          <div class="flex items-center gap-3 font-mono text-[11px]">
            {latestPrimary != null && (
              <span style={{ color }}>
                {secondaryField ? `${seriesName ?? field}: ` : ''}
                {fmtLabel(latestPrimary)}
              </span>
            )}
            {secondaryField && latestSecondary != null && (
              <span style={{ color: secondaryColor }}>
                {secondarySeriesName ?? secondaryField}: {fmtLabel(latestSecondary)}
              </span>
            )}
          </div>
        </div>
      )}

      {loading ? (
        <div class="flex items-center justify-center text-xs text-slate-500" style={{ height: `${height}px` }}>
          Loading telemetry…
        </div>
      ) : error ? (
        <div class="flex items-center justify-center text-xs text-rose-400/90" style={{ height: `${height}px` }}>
          {error}
        </div>
      ) : !hasData ? (
        <div class="flex items-center justify-center text-xs text-slate-500 text-center px-4" style={{ height: `${height}px` }}>
          No telemetry samples collected yet. Wait for the next poll cycle.
        </div>
      ) : !ApexCharts ? (
        <div class="flex flex-col items-center justify-center text-xs text-slate-400 gap-1" style={{ height: `${height}px` }}>
          <span>Chart library unavailable (ApexCharts not loaded).</span>
          <span class="font-mono text-slate-300">
            Latest: {fmtLabel(latestPrimary)}
            {secondaryField && latestSecondary != null ? ` / ${fmtLabel(latestSecondary)}` : ''} ({primaryPoints.length} samples)
          </span>
        </div>
      ) : (
        <div ref={containerRef} style={{ minHeight: `${height}px` }} />
      )}
    </div>
  );
}
