import { useCallback, useEffect, useRef, useState } from 'preact/hooks';

export interface UseAsyncDataOptions<T> {
  initialData: T;
  enabled?: boolean;
}

export interface UseAsyncDataResult<T> {
  data: T;
  loading: boolean;
  error: string | null;
  reload: () => Promise<void>;
  setData: (next: T | ((prev: T) => T)) => void;
  clearError: () => void;
}

/**
 * Manage async data loading with request cancellation (ignoring stale responses)
 * and visible error reporting.
 */
export function useAsyncData<T>(
  fetcher: () => Promise<T>,
  deps: ReadonlyArray<unknown>,
  options: UseAsyncDataOptions<T>
): UseAsyncDataResult<T>;
export function useAsyncData<T>(
  fetcher: () => Promise<T>,
  deps?: ReadonlyArray<unknown>,
  options?: { enabled?: boolean }
): UseAsyncDataResult<T | null>;
export function useAsyncData<T>(
  fetcher: () => Promise<T>,
  deps: ReadonlyArray<unknown> = [],
  options?: { initialData?: T; enabled?: boolean }
): UseAsyncDataResult<T | null> {
  const enabled = options?.enabled ?? true;
  const [data, setData] = useState<T | null>(
    options && 'initialData' in options ? (options.initialData as T) : null
  );
  const [loading, setLoading] = useState<boolean>(enabled);
  const [error, setError] = useState<string | null>(null);

  const fetcherRef = useRef(fetcher);
  fetcherRef.current = fetcher;

  const requestIdRef = useRef(0);
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const reload = useCallback(async () => {
    const reqId = ++requestIdRef.current;
    setLoading(true);
    try {
      const result = await fetcherRef.current();
      if (!mountedRef.current || reqId !== requestIdRef.current) return;
      setData(result);
      setError(null);
    } catch (err) {
      if (!mountedRef.current || reqId !== requestIdRef.current) return;
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      if (mountedRef.current && reqId === requestIdRef.current) {
        setLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    if (!enabled) {
      setLoading(false);
      return;
    }
    void reload();
  }, [enabled, reload, ...deps]);

  const clearError = useCallback(() => setError(null), []);

  return { data, loading, error, reload, setData, clearError };
}
