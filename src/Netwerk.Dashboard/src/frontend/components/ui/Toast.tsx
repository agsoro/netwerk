import { createContext, type ComponentChildren } from 'preact';
import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { NavIcon, type NavIconName } from './NavIcon';

export type ToastTone = 'info' | 'success' | 'warning' | 'error';

export interface ToastOptions {
  message: string;
  tone?: ToastTone;
  durationMs?: number;
}

export interface ToastItem {
  id: number;
  message: string;
  tone: ToastTone;
}

export interface ToastApi {
  pushToast: (opts: ToastOptions) => number;
  dismissToast: (id: number) => void;
  info: (message: string, durationMs?: number) => number;
  success: (message: string, durationMs?: number) => number;
  warning: (message: string, durationMs?: number) => number;
  error: (message: string, durationMs?: number) => number;
}

const NOOP_TOAST: ToastApi = {
  pushToast: () => 0,
  dismissToast: () => {},
  info: () => 0,
  success: () => 0,
  warning: () => 0,
  error: () => 0
};

const ToastContext = createContext<ToastApi>(NOOP_TOAST);

const TONE_STYLES: Record<ToastTone, { box: string; icon: NavIconName }> = {
  info: {
    box: 'bg-slate-900/95 border-sky-500/40 text-sky-100',
    icon: 'info'
  },
  success: {
    box: 'bg-slate-900/95 border-emerald-500/40 text-emerald-100',
    icon: 'check'
  },
  warning: {
    box: 'bg-slate-900/95 border-amber-500/40 text-amber-100',
    icon: 'alert'
  },
  error: {
    box: 'bg-slate-900/95 border-rose-500/45 text-rose-100',
    icon: 'alert'
  }
};

const ICON_COLOR: Record<ToastTone, string> = {
  info: 'text-sky-400',
  success: 'text-emerald-400',
  warning: 'text-amber-400',
  error: 'text-rose-400'
};

export function ToastProvider({ children }: { children: ComponentChildren }) {
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const nextIdRef = useRef(1);
  const timersRef = useRef(new Map<number, ReturnType<typeof setTimeout>>());

  const dismissToast = useCallback((id: number) => {
    const timer = timersRef.current.get(id);
    if (timer) {
      clearTimeout(timer);
      timersRef.current.delete(id);
    }
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const pushToast = useCallback(
    ({ message, tone = 'info', durationMs = 4000 }: ToastOptions): number => {
      const id = nextIdRef.current++;
      setToasts((prev) => [...prev.slice(-4), { id, message, tone }]);
      if (durationMs > 0) {
        const timer = setTimeout(() => {
          timersRef.current.delete(id);
          setToasts((prev) => prev.filter((t) => t.id !== id));
        }, durationMs);
        timersRef.current.set(id, timer);
      }
      return id;
    },
    []
  );

  useEffect(() => {
    const timers = timersRef.current;
    return () => {
      timers.forEach((timer) => clearTimeout(timer));
      timers.clear();
    };
  }, []);

  const api = useMemo<ToastApi>(
    () => ({
      pushToast,
      dismissToast,
      info: (message, durationMs) => pushToast({ message, tone: 'info', durationMs }),
      success: (message, durationMs) => pushToast({ message, tone: 'success', durationMs }),
      warning: (message, durationMs) => pushToast({ message, tone: 'warning', durationMs }),
      error: (message, durationMs) => pushToast({ message, tone: 'error', durationMs })
    }),
    [pushToast, dismissToast]
  );

  return (
    <ToastContext.Provider value={api}>
      {children}
      {toasts.length > 0 && (
        <div
          aria-live="polite"
          aria-atomic="false"
          class="fixed bottom-4 right-4 z-[80] flex flex-col gap-2 w-full max-w-sm pointer-events-none px-3 sm:px-0"
        >
          {toasts.map((toast) => {
            const style = TONE_STYLES[toast.tone];
            return (
              <div
                key={toast.id}
                role={toast.tone === 'error' ? 'alert' : 'status'}
                class={`pointer-events-auto flex items-start justify-between gap-2.5 px-3.5 py-2.5 rounded-xl border shadow-xl backdrop-blur text-xs ${style.box}`}
              >
                <div class="flex items-start gap-2 min-w-0">
                  <NavIcon name={style.icon} size={15} class={`mt-0.5 shrink-0 ${ICON_COLOR[toast.tone]}`} />
                  <span class="break-words leading-snug">{toast.message}</span>
                </div>
                <button
                  type="button"
                  onClick={() => dismissToast(toast.id)}
                  aria-label="Dismiss notification"
                  class="text-slate-400 hover:text-slate-100 p-0.5 rounded shrink-0 transition-colors"
                >
                  <NavIcon name="close" size={13} />
                </button>
              </div>
            );
          })}
        </div>
      )}
    </ToastContext.Provider>
  );
}

export function useToast(): ToastApi {
  return useContext(ToastContext);
}
