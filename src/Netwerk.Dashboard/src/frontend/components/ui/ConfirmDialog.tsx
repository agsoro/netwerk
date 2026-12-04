import type { ComponentChildren } from 'preact';
import { Button } from './Button';
import { Modal } from './Modal';
import { NavIcon } from './NavIcon';

export type ConfirmTone = 'danger' | 'warning' | 'primary';

export interface ConfirmDialogProps {
  open: boolean;
  title: string;
  message: ComponentChildren;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: ConfirmTone;
  loading?: boolean;
  onConfirm: () => void | Promise<void>;
  onCancel: () => void;
}

export function ConfirmDialog({
  open,
  title,
  message,
  confirmLabel = 'Confirm',
  cancelLabel = 'Cancel',
  tone = 'danger',
  loading = false,
  onConfirm,
  onCancel
}: ConfirmDialogProps) {
  const buttonVariant = tone === 'danger' ? 'danger' : 'primary';
  const iconToneClass =
    tone === 'danger'
      ? 'bg-rose-500/15 text-rose-400 border-rose-500/30'
      : tone === 'warning'
        ? 'bg-amber-500/15 text-amber-300 border-amber-500/30'
        : 'bg-sky-500/15 text-sky-400 border-sky-500/30';

  return (
    <Modal
      open={open}
      onClose={loading ? () => {} : onCancel}
      size="sm"
      layer="nested"
      closeOnBackdrop={!loading}
      closeOnEscape={!loading}
      title={
        <span class="flex items-center gap-2.5">
          <span class={`inline-flex items-center justify-center w-7 h-7 rounded-lg border ${iconToneClass}`}>
            <NavIcon name={tone === 'primary' ? 'info' : 'alert'} size={15} />
          </span>
          <span>{title}</span>
        </span>
      }
      footer={
        <>
          <Button variant="secondary" onClick={onCancel} disabled={loading}>
            {cancelLabel}
          </Button>
          <Button variant={buttonVariant} onClick={onConfirm} loading={loading}>
            {confirmLabel}
          </Button>
        </>
      }
    >
      <div class="text-xs text-slate-300 leading-relaxed">{message}</div>
    </Modal>
  );
}
