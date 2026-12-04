import type { ComponentChildren } from 'preact';

export { EntityLink } from '../router';

export { Badge, StatusDot } from './ui/Badge';
export type { BadgeProps, BadgeSize, BadgeVariant, StatusDotProps, StatusDotState } from './ui/Badge';

export { Button } from './ui/Button';
export type { ButtonProps, ButtonSize, ButtonVariant } from './ui/Button';

export { Card, StatCard } from './ui/Card';
export type { CardPadding, CardProps, CardTone, StatCardProps } from './ui/Card';

export { ConfirmDialog } from './ui/ConfirmDialog';
export type { ConfirmDialogProps, ConfirmTone } from './ui/ConfirmDialog';

export { DataTable, PaginationBar } from './ui/DataTable';
export type {
  DataTableColumn,
  DataTableProps,
  PaginationBarProps,
  SortDirection
} from './ui/DataTable';

export { EmptyState, LoadingState, NoticeBanner, TrafficCell } from './ui/Feedback';
export type {
  EmptyStateProps,
  LoadingStateProps,
  NoticeBannerProps,
  NoticeTone,
  TrafficCellProps
} from './ui/Feedback';

export { FilterBar, FilterSelect, SearchInput } from './ui/FilterBar';
export type {
  FilterBarProps,
  FilterSelectOption,
  FilterSelectProps,
  SearchInputProps
} from './ui/FilterBar';

export { FormField, Input, Select, Textarea } from './ui/FormField';
export type { FormFieldProps, InputProps, SelectProps, TextareaProps } from './ui/FormField';

export { Modal } from './ui/Modal';
export type { ModalLayer, ModalProps, ModalSize } from './ui/Modal';

export { NavIcon } from './ui/NavIcon';
export type { NavIconName, NavIconProps } from './ui/NavIcon';

export { SegmentedControl, Tabs } from './ui/Tabs';
export type { SegmentedControlProps, TabItem, TabsProps } from './ui/Tabs';

export { ToastProvider, useToast } from './ui/Toast';
export type { ToastApi, ToastItem, ToastOptions, ToastTone } from './ui/Toast';

export function PageHeader({
  title,
  subtitle,
  actions,
  breadcrumb
}: {
  title: ComponentChildren;
  subtitle?: string;
  actions?: ComponentChildren;
  breadcrumb?: ComponentChildren;
}) {
  return (
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div class="min-w-0">
        {breadcrumb && <div class="mb-1">{breadcrumb}</div>}
        <h2 class="text-xl font-semibold text-slate-100 flex items-center gap-2.5 flex-wrap">{title}</h2>
        {subtitle && <p class="text-xs text-slate-400 mt-0.5">{subtitle}</p>}
      </div>
      {actions && <div class="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}
