import type { ComponentChildren, JSX } from 'preact';

export interface FormFieldProps {
  label: string;
  htmlFor?: string;
  required?: boolean;
  helper?: string;
  error?: string | null;
  class?: string;
  children: ComponentChildren;
}

export function FormField({
  label,
  htmlFor,
  required = false,
  helper,
  error,
  class: className = '',
  children
}: FormFieldProps) {
  return (
    <div class={`space-y-1 ${className}`.trim()}>
      <label
        for={htmlFor}
        class="block text-[11px] font-medium text-slate-300"
      >
        {label}
        {required && <span class="text-rose-400 ml-0.5" aria-hidden="true">*</span>}
      </label>
      {children}
      {error ? (
        <p class="text-[11px] text-rose-400" role="alert">
          {error}
        </p>
      ) : helper ? (
        <p class="text-[11px] text-slate-500">{helper}</p>
      ) : null}
    </div>
  );
}

export interface InputProps extends JSX.InputHTMLAttributes<HTMLInputElement> {
  error?: boolean;
  autoWidth?: boolean;
  class?: string;
}

export function Input({
  error = false,
  autoWidth = false,
  class: className = '',
  ...rest
}: InputProps) {
  return (
    <input
      aria-invalid={error || undefined}
      class={`${autoWidth ? 'input-field-auto' : 'input-field'} ${
        error ? 'border-rose-500/70 focus:border-rose-500 focus:ring-rose-500/40' : ''
      } ${className}`.trim()}
      {...rest}
    />
  );
}

export interface SelectProps extends JSX.SelectHTMLAttributes<HTMLSelectElement> {
  error?: boolean;
  autoWidth?: boolean;
  class?: string;
  children?: ComponentChildren;
}

export function Select({
  error = false,
  autoWidth = false,
  class: className = '',
  children,
  ...rest
}: SelectProps) {
  return (
    <select
      aria-invalid={error || undefined}
      class={`${autoWidth ? 'input-field-auto' : 'input-field'} ${
        error ? 'border-rose-500/70 focus:border-rose-500 focus:ring-rose-500/40' : ''
      } ${className}`.trim()}
      {...rest}
    >
      {children}
    </select>
  );
}

export interface TextareaProps extends JSX.TextareaHTMLAttributes<HTMLTextAreaElement> {
  error?: boolean;
  class?: string;
}

export function Textarea({
  error = false,
  class: className = '',
  ...rest
}: TextareaProps) {
  return (
    <textarea
      aria-invalid={error || undefined}
      class={`input-field ${
        error ? 'border-rose-500/70 focus:border-rose-500 focus:ring-rose-500/40' : ''
      } ${className}`.trim()}
      {...rest}
    />
  );
}
