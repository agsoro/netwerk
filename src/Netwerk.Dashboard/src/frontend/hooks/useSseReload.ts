import { useEffect, useRef } from 'preact/hooks';
import { createDebounced, subscribeSse } from '../sse';

export interface UseSseReloadOptions {
  /** Trailing debounce delay in milliseconds before invoking `onReload`. Defaults to 1500ms. */
  debounceMs?: number;
  /** Whether the SSE subscription is active. Defaults to true. */
  enabled?: boolean;
  /**
   * Optional incremental patch handler invoked immediately on matching SSE events.
   * Return `true` to indicate the event was fully handled and skip scheduling `onReload`.
   */
  onPatch?: (eventName: string, payload: unknown) => boolean | void;
}

/**
 * Subscribe to SSE topics and trigger a trailing-debounced reload (with optional incremental patch handling).
 */
export function useSseReload(
  topics: ReadonlyArray<string>,
  onReload: () => void,
  options: UseSseReloadOptions = {}
): void {
  const { debounceMs = 1500, enabled = true, onPatch } = options;

  const reloadRef = useRef(onReload);
  reloadRef.current = onReload;

  const patchRef = useRef(onPatch);
  patchRef.current = onPatch;

  const topicsKey = topics.join('|');

  useEffect(() => {
    if (!enabled) return;

    const debounced = createDebounced(() => {
      reloadRef.current();
    }, debounceMs);

    const unsubscribe = subscribeSse(topics, (eventName, payload) => {
      if (patchRef.current) {
        const handled = patchRef.current(eventName, payload);
        if (handled === true) return;
      }
      debounced.trigger();
    });

    return () => {
      debounced.cancel();
      unsubscribe();
    };
  }, [topicsKey, debounceMs, enabled]);
}
