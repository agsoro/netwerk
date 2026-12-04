import type { ComponentChildren } from 'preact';
import { useMemo, useState } from 'preact/hooks';
import { Button } from './Button';
import { EmptyState, LoadingState } from './Feedback';
import { NavIcon, type NavIconName } from './NavIcon';

export type SortDirection = 'asc' | 'desc';

export interface DataTableColumn<T> {
  key: string;
  header: ComponentChildren;
  align?: 'left' | 'right' | 'center';
  sortable?: boolean;
  sortValue?: (row: T) => string | number | boolean | null | undefined;
  width?: string;
  class?: string;
  headerClass?: string;
  render: (row: T, index: number) => ComponentChildren;
}

export interface DataTableProps<T> {
  columns: DataTableColumn<T>[];
  rows: T[];
  rowKey: (row: T, index: number) => string | number;
  loading?: boolean;
  loadingLabel?: string;
  emptyTitle?: string;
  emptyDescription?: string;
  emptyIcon?: ComponentChildren | NavIconName;
  emptyAction?: ComponentChildren;
  onRowClick?: (row: T) => void;
  rowClass?: (row: T) => string;
  sortKey?: string | null;
  sortDir?: SortDirection;
  onSortChange?: (key: string, dir: SortDirection) => void;
  defaultSortKey?: string | null;
  defaultSortDir?: SortDirection;
  compact?: boolean;
  class?: string;
}

const ALIGN_CLASS: Record<'left' | 'right' | 'center', string> = {
  left: 'text-left',
  right: 'text-right',
  center: 'text-center'
};

function compareValues(
  a: string | number | boolean | null | undefined,
  b: string | number | boolean | null | undefined
): number {
  if (a == null && b == null) return 0;
  if (a == null) return 1;
  if (b == null) return -1;
  if (typeof a === 'number' && typeof b === 'number') return a - b;
  if (typeof a === 'boolean' && typeof b === 'boolean') return Number(a) - Number(b);
  return String(a).localeCompare(String(b), undefined, { numeric: true, sensitivity: 'base' });
}

export function DataTable<T>({
  columns,
  rows,
  rowKey,
  loading = false,
  loadingLabel = 'Loading data…',
  emptyTitle = 'No results found',
  emptyDescription,
  emptyIcon,
  emptyAction,
  onRowClick,
  rowClass,
  sortKey: controlledSortKey,
  sortDir: controlledSortDir,
  onSortChange,
  defaultSortKey = null,
  defaultSortDir = 'asc',
  compact = false,
  class: className = ''
}: DataTableProps<T>) {
  const [internalSortKey, setInternalSortKey] = useState<string | null>(defaultSortKey);
  const [internalSortDir, setInternalSortDir] = useState<SortDirection>(defaultSortDir);

  const isControlledSort = controlledSortKey !== undefined;
  const activeSortKey = isControlledSort ? controlledSortKey : internalSortKey;
  const activeSortDir = controlledSortDir ?? internalSortDir;

  const handleSortClick = (col: DataTableColumn<T>) => {
    if (!col.sortable) return;
    const nextDir: SortDirection = activeSortKey === col.key && activeSortDir === 'asc' ? 'desc' : 'asc';
    if (onSortChange) {
      onSortChange(col.key, nextDir);
    }
    if (!isControlledSort) {
      setInternalSortKey(col.key);
      setInternalSortDir(nextDir);
    }
  };

  const sortedRows = useMemo(() => {
    if (!activeSortKey) return rows;
    const col = columns.find((c) => c.key === activeSortKey);
    if (!col?.sortValue) return rows;
    const mult = activeSortDir === 'asc' ? 1 : -1;
    return [...rows].sort((a, b) => compareValues(col.sortValue!(a), col.sortValue!(b)) * mult);
  }, [rows, columns, activeSortKey, activeSortDir]);

  const cellPad = compact ? 'px-3 py-1.5' : 'px-3.5 py-2.5';

  if (loading && rows.length === 0) {
    return (
      <div class={`card overflow-hidden ${className}`.trim()}>
        <LoadingState label={loadingLabel} />
      </div>
    );
  }

  if (!loading && rows.length === 0) {
    return (
      <div class={`card overflow-hidden ${className}`.trim()}>
        <EmptyState
          icon={emptyIcon}
          title={emptyTitle}
          description={emptyDescription}
          action={emptyAction}
        />
      </div>
    );
  }

  return (
    <div class={`card overflow-hidden ${className}`.trim()}>
      <div class="overflow-x-auto">
        <table class="w-full text-xs border-collapse">
          <thead class="table-head">
            <tr>
              {columns.map((col) => {
                const align = ALIGN_CLASS[col.align ?? 'left'];
                const isSorted = activeSortKey === col.key;
                return (
                  <th
                    key={col.key}
                    style={col.width ? { width: col.width } : undefined}
                    class={`${cellPad} ${align} whitespace-nowrap select-none ${col.headerClass ?? ''}`.trim()}
                    aria-sort={
                      col.sortable
                        ? isSorted
                          ? activeSortDir === 'asc'
                            ? 'ascending'
                            : 'descending'
                          : 'none'
                        : undefined
                    }
                  >
                    {col.sortable ? (
                      <button
                        type="button"
                        onClick={() => handleSortClick(col)}
                        class={`inline-flex items-center gap-1 hover:text-slate-200 transition-colors ${
                          col.align === 'right' ? 'flex-row-reverse' : ''
                        }`}
                      >
                        <span>{col.header}</span>
                        <span class={isSorted ? 'text-sky-400' : 'text-slate-600'}>
                          <NavIcon
                            name={isSorted && activeSortDir === 'desc' ? 'chevronDown' : 'chevronUp'}
                            size={12}
                          />
                        </span>
                      </button>
                    ) : (
                      col.header
                    )}
                  </th>
                );
              })}
            </tr>
          </thead>
          <tbody class="divide-y divide-slate-800/80">
            {sortedRows.map((row, idx) => (
              <tr
                key={rowKey(row, idx)}
                onClick={onRowClick ? () => onRowClick(row) : undefined}
                class={`transition-colors ${
                  onRowClick ? 'hover:bg-slate-800/60 cursor-pointer' : 'hover:bg-slate-800/35'
                } ${rowClass ? rowClass(row) : ''}`.trim()}
              >
                {columns.map((col) => (
                  <td
                    key={col.key}
                    class={`${cellPad} ${ALIGN_CLASS[col.align ?? 'left']} ${col.class ?? ''}`.trim()}
                  >
                    {col.render(row, idx)}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

export interface PaginationBarProps {
  page: number;
  totalPages: number;
  total: number;
  pageSize?: number;
  startIdx?: number;
  endIdx?: number;
  onPageChange: (page: number) => void;
  itemLabel?: string;
  class?: string;
}

export function PaginationBar({
  page,
  totalPages,
  total,
  pageSize,
  startIdx,
  endIdx,
  onPageChange,
  itemLabel,
  class: className = ''
}: PaginationBarProps) {
  if (total === 0) return null;

  const computedStart = startIdx ?? (pageSize ? (page - 1) * pageSize + 1 : 1);
  const computedEnd = endIdx ?? (pageSize ? Math.min(page * pageSize, total) : total);
  const safeTotalPages = Math.max(1, totalPages);

  return (
    <div
      class={`flex flex-wrap items-center justify-between gap-2 text-xs text-slate-400 ${className}`.trim()}
    >
      <div class="tabular-nums">
        Showing <span class="text-slate-200 font-medium">{computedStart}</span>–
        <span class="text-slate-200 font-medium">{computedEnd}</span> of{' '}
        <span class="text-slate-200 font-medium">{total}</span>
        {itemLabel ? ` ${itemLabel}` : ''}
      </div>
      {safeTotalPages > 1 && (
        <div class="flex items-center gap-2">
          <Button
            variant="secondary"
            size="sm"
            disabled={page <= 1}
            onClick={() => onPageChange(Math.max(1, page - 1))}
          >
            ← Previous
          </Button>
          <span class="tabular-nums text-[11px] text-slate-400 px-1">
            Page {page} / {safeTotalPages}
          </span>
          <Button
            variant="secondary"
            size="sm"
            disabled={page >= safeTotalPages}
            onClick={() => onPageChange(Math.min(safeTotalPages, page + 1))}
          >
            Next →
          </Button>
        </div>
      )}
    </div>
  );
}
