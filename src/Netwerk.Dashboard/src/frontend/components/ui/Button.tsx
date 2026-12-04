import type { ComponentChildren, JSX } from 'preact';

export type ButtonVariant = 'primary' | 'secondary' | 'danger' | 'ghost';
export type ButtonSize = 'sm' | 'md' | 'icon';

export interface ButtonProps extends Omit<JSX.ButtonHTMLAttributes<HTMLButtonElement>, 'size'> {
  variant?: ButtonVariant;
  size?: ButtonSize;
  loading?: boolean;
  disabled?: boolean;
  type?: 'button' | 'submit' | 'reset';
  class?: string;
  children?: ComponentChildren;
}

const VARIANT_CLASSES: Record<ButtonVariant, string> = {
  primary:
    'bg-sky-600 hover:bg-sky-500 active:bg-sky-700 border border-sky-500/40 text-white focus-visible:ring-sky-400/80',
  secondary:
    'bg-slate-800 hover:bg-slate-700 active:bg-slate-800 border border-slate-700 text-slate-200 focus-visible:ring-sky-500/70',
  danger:
    'bg-rose-600/90 hover:bg-rose-500 active:bg-rose-700 border border-rose-500/40 text-white focus-visible:ring-rose-400/80',
  ghost:
    'bg-transparent hover:bg-slate-800/80 border border-transparent text-slate-300 hover:text-slate-100 focus-visible:ring-sky-500/70'
};

const SIZE_CLASSES: Record<ButtonSize, string> = {
  sm: 'px-2.5 py-1 text-[11px] rounded-md gap-1',
  md: 'px-3 py-1.5 text-xs rounded-lg gap-1.5',
  icon: 'p-1.5 text-xs rounded-lg'
};

export function Button({
  variant = 'secondary',
  size = 'md',
  loading = false,
  disabled = false,
  type = 'button',
  class: className = '',
  children,
  ...rest
}: ButtonProps) {
  const isDisabled = disabled || loading;

  return (
    <button
      type={type}
      disabled={isDisabled}
      aria-busy={loading || undefined}
      class={`inline-flex items-center justify-center font-medium whitespace-nowrap transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-offset-1 focus-visible:ring-offset-slate-950 disabled:opacity-50 disabled:pointer-events-none ${VARIANT_CLASSES[variant]} ${SIZE_CLASSES[size]} ${className}`.trim()}
      {...rest}
    >
      {loading && (
        <span
          class="inline-block w-3 h-3 rounded-full border-2 border-current border-t-transparent animate-spin shrink-0"
          aria-hidden="true"
        />
      )}
      {children}
    </button>
  );
}
