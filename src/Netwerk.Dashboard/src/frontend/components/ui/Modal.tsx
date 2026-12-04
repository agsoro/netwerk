import type { ComponentChildren } from 'preact';
import { useEffect, useId } from 'preact/hooks';
import { NavIcon } from './NavIcon';

export type ModalSize = 'sm' | 'md' | 'lg' | 'xl' | '2xl';
export type ModalLayer = 'base' | 'nested' | 'command';

export interface ModalProps {
  open?: boolean;
  onClose: () => void;
  title?: ComponentChildren;
  subtitle?: ComponentChildren;
  breadcrumb?: ComponentChildren;
  headerActions?: ComponentChildren;
  footer?: ComponentChildren;
  size?: ModalSize;
  layer?: ModalLayer;
  closeOnBackdrop?: boolean;
  closeOnEscape?: boolean;
  bodyClass?: string;
  class?: string;
  children: ComponentChildren;
}

const SIZE_CLASSES: Record<ModalSize, string> = {
  sm: 'max-w-md',
  md: 'max-w-xl',
  lg: 'max-w-3xl',
  xl: 'max-w-5xl',
  '2xl': 'max-w-6xl'
};

const LAYER_CLASSES: Record<ModalLayer, string> = {
  base: 'z-40',
  nested: 'z-50',
  command: 'z-[60]'
};

export function Modal({
  open = true,
  onClose,
  title,
  subtitle,
  breadcrumb,
  headerActions,
  footer,
  size = 'lg',
  layer = 'base',
  closeOnBackdrop = true,
  closeOnEscape = true,
  bodyClass = 'p-5',
  class: className = '',
  children
}: ModalProps) {
  const titleId = useId();

  useEffect(() => {
    if (!open || !closeOnEscape) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.stopPropagation();
        onClose();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, closeOnEscape, onClose]);

  if (!open) return null;

  const hasHeader = Boolean(title || subtitle || breadcrumb || headerActions);

  return (
    <div
      class={`fixed inset-0 ${LAYER_CLASSES[layer]} bg-slate-950/75 backdrop-blur-sm flex items-center justify-center p-3 sm:p-5 overflow-y-auto`}
      onMouseDown={(e) => {
        if (closeOnBackdrop && e.target === e.currentTarget) {
          onClose();
        }
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby={title ? titleId : undefined}
        class={`w-full ${SIZE_CLASSES[size]} max-h-[90vh] flex flex-col bg-slate-900 border border-slate-700/90 rounded-2xl shadow-2xl overflow-hidden ${className}`.trim()}
      >
        {hasHeader && (
          <div class="sticky top-0 z-10 bg-slate-900/95 backdrop-blur border-b border-slate-800 px-5 py-3.5 flex items-start justify-between gap-3 shrink-0">
            <div class="min-w-0 flex-1">
              {breadcrumb && <div class="mb-1 text-[11px] text-slate-400">{breadcrumb}</div>}
              {title && (
                <h3
                  id={titleId}
                  class="text-base font-semibold text-slate-100 flex items-center gap-2 flex-wrap leading-snug"
                >
                  {title}
                </h3>
              )}
              {subtitle && <p class="text-xs text-slate-400 mt-0.5 truncate">{subtitle}</p>}
            </div>
            <div class="flex items-center gap-2 shrink-0">
              {headerActions}
              <button
                type="button"
                onClick={onClose}
                class="p-1.5 rounded-lg text-slate-400 hover:text-slate-100 hover:bg-slate-800 transition-colors"
                aria-label="Close dialog"
              >
                <NavIcon name="close" size={16} />
              </button>
            </div>
          </div>
        )}

        <div class={`flex-1 overflow-y-auto ${bodyClass}`.trim()}>{children}</div>

        {footer && (
          <div class="sticky bottom-0 z-10 bg-slate-900/95 backdrop-blur border-t border-slate-800 px-5 py-3 flex items-center justify-end gap-2 shrink-0">
            {footer}
          </div>
        )}
      </div>
    </div>
  );
}
