import type { ComponentChildren } from 'preact';
import { NavIcon } from './NavIcon';

export interface FilterBarProps {
  children: ComponentChildren;
  count?: number;
  countLabel?: string;
  actions?: ComponentChildren;
  class?: string;
}

export function FilterBar({
  children,
  count,
  countLabel,
  actions,
  class: className = ''
}: FilterBarProps) {
  return (
    <div class={`flex flex-wrap items-center justify-between gap-2.5 ${className}`}>
      <div class="flex flex-wrap items-center gap-2 flex-1 min-w-0">{children}</div>
      {(count !== undefined || actions) && (
        <div class="flex flex-wrap items-center gap-2.5 shrink-0">
          {count !== undefined && (
            <span class="text-xs text-slate-400 tabular-nums whitespace-nowrap">
              <strong class="text-slate-200 font-medium">{count}</strong>
              {countLabel ? ` ${countLabel}` : ''}
            </span>
          )}
          {actions}
        </div>
      )}
    </div>
  );
}

export interface SearchInputProps {
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  'aria-label'?: string;
  class?: string;
}

export function SearchInput({
  value,
  onChange,
  placeholder = 'Search…',
  'aria-label': ariaLabel = 'Search',
  class: className = ''
}: SearchInputProps) {
  return (
    <div class={`relative flex-1 min-w-[180px] max-w-xs ${className}`}>
      <NavIcon
        name="search"
        size={14}
        class="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-slate-500"
      />
      <input
        type="search"
        value={value}
        aria-label={ariaLabel}
        placeholder={placeholder}
        onInput={(e) => onChange((e.target as HTMLInputElement).value)}
        class="input-field pl-8 pr-7"
      />
      {value && (
        <button
          type="button"
          onClick={() => onChange('')}
          aria-label="Clear search"
          class="absolute right-2 top-1/2 -translate-y-1/2 text-slate-400 hover:text-slate-200 p-0.5 rounded transition-colors"
        >
          <NavIcon name="close" size={12} />
        </button>
      )}
    </div>
  );
}

export interface FilterSelectOption {
  value: string;
  label: string;
}

export interface FilterSelectProps {
  value: string;
  onChange: (value: string) => void;
  options?: FilterSelectOption[];
  allLabel?: string;
  'aria-label'?: string;
  class?: string;
  children?: ComponentChildren;
}

export function FilterSelect({
  value,
  onChange,
  options,
  allLabel,
  'aria-label': ariaLabel,
  class: className = '',
  children
}: FilterSelectProps) {
  return (
    <select
      value={value}
      aria-label={ariaLabel}
      onChange={(e) => onChange((e.target as HTMLSelectElement).value)}
      class={`input-field-auto min-w-[130px] ${className}`}
    >
      {allLabel !== undefined && <option value="">{allLabel}</option>}
      {options
        ? options.map((opt) => (
            <option key={opt.value} value={opt.value}>
              {opt.label}
            </option>
          ))
        : children}
    </select>
  );
}
