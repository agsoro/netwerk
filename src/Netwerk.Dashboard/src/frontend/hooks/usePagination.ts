import { useEffect, useMemo, useState } from 'preact/hooks';

export interface PaginationResult<T> {
  page: number;
  setPage: (page: number) => void;
  totalPages: number;
  pageItems: T[];
  startIdx: number;
  endIdx: number;
  total: number;
}

export function usePagination<T>(
  items: ReadonlyArray<T>,
  pageSize = 50,
  resetKey?: unknown
): PaginationResult<T> {
  const safePageSize = Math.max(1, pageSize);
  const total = items.length;
  const totalPages = Math.max(1, Math.ceil(total / safePageSize));

  const [page, setPageState] = useState(1);

  useEffect(() => {
    setPageState(1);
  }, [resetKey, total]);

  const safePage = Math.min(Math.max(1, page), totalPages);

  const setPage = (next: number) => {
    setPageState(Math.min(Math.max(1, next), totalPages));
  };

  const pageItems = useMemo(() => {
    const offset = (safePage - 1) * safePageSize;
    return items.slice(offset, offset + safePageSize);
  }, [items, safePage, safePageSize]);

  const startIdx = total === 0 ? 0 : (safePage - 1) * safePageSize + 1;
  const endIdx = total === 0 ? 0 : Math.min(safePage * safePageSize, total);

  return {
    page: safePage,
    setPage,
    totalPages,
    pageItems,
    startIdx,
    endIdx,
    total
  };
}
