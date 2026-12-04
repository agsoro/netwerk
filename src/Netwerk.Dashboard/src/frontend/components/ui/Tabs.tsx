import type { ComponentChildren } from 'preact';

export interface TabItem<T extends string = string> {
  id: T;
  label: string;
  count?: number;
  icon?: ComponentChildren;
  disabled?: boolean;
}

export interface TabsProps<T extends string = string> {
  items: TabItem<T>[];
  value: T;
  onChange: (id: T) => void;
  class?: string;
}

export function Tabs<T extends string = string>({
  items,
  value,
  onChange,
  class: className = ''
}: TabsProps<T>) {
  return (
    <div
      role="tablist"
      class={`flex items-center gap-1 border-b border-slate-800 overflow-x-auto ${className}`.trim()}
    >
      {items.map((item) => {
        const active = item.id === value;
        return (
          <button
            key={item.id}
            type="button"
            role="tab"
            aria-selected={active}
            disabled={item.disabled}
            onClick={() => onChange(item.id)}
            class={`inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium whitespace-nowrap border-b-2 -mb-px transition-colors disabled:opacity-40 disabled:pointer-events-none ${
              active
                ? 'border-sky-400 text-sky-300'
                : 'border-transparent text-slate-400 hover:text-slate-200 hover:border-slate-700'
            }`}
          >
            {item.icon}
            <span>{item.label}</span>
            {item.count !== undefined && (
              <span
                class={`px-1.5 py-0.2 rounded-full text-[10px] tabular-nums ${
                  active ? 'bg-sky-500/20 text-sky-300' : 'bg-slate-800 text-slate-400'
                }`}
              >
                {item.count}
              </span>
            )}
          </button>
        );
      })}
    </div>
  );
}

export interface SegmentedControlProps<T extends string = string> {
  items: TabItem<T>[];
  value: T;
  onChange: (id: T) => void;
  size?: 'xs' | 'sm';
  class?: string;
}

export function SegmentedControl<T extends string = string>({
  items,
  value,
  onChange,
  size = 'sm',
  class: className = ''
}: SegmentedControlProps<T>) {
  const padClass = size === 'xs' ? 'px-2 py-1 text-[11px]' : 'px-2.5 py-1 text-xs';
  return (
    <div
      role="group"
      class={`inline-flex items-center gap-0.5 p-0.5 rounded-lg bg-slate-900 border border-slate-800 ${className}`.trim()}
    >
      {items.map((item) => {
        const active = item.id === value;
        return (
          <button
            key={item.id}
            type="button"
            aria-pressed={active}
            disabled={item.disabled}
            onClick={() => onChange(item.id)}
            class={`inline-flex items-center gap-1.5 rounded-md font-medium whitespace-nowrap transition-colors disabled:opacity-40 disabled:pointer-events-none ${padClass} ${
              active
                ? 'bg-sky-600/25 text-sky-200 border border-sky-500/40 shadow-sm'
                : 'text-slate-400 hover:text-slate-200 border border-transparent'
            }`}
          >
            {item.icon}
            <span>{item.label}</span>
            {item.count !== undefined && (
              <span class="text-[10px] opacity-80 tabular-nums">({item.count})</span>
            )}
          </button>
        );
      })}
    </div>
  );
}
