import type { ComponentChildren } from 'preact';
import { useCallback, useState } from 'preact/hooks';
import type { ConfirmTone } from '../components/ui/ConfirmDialog';

export interface ConfirmRequest {
  title: string;
  message: ComponentChildren;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: ConfirmTone;
  onConfirm: () => void | Promise<void>;
}

export interface ConfirmState {
  open: boolean;
  title: string;
  message: ComponentChildren;
  confirmLabel: string;
  cancelLabel: string;
  tone: ConfirmTone;
  loading: boolean;
  onConfirm: () => Promise<void>;
  onCancel: () => void;
}

export interface UseConfirmResult {
  confirmState: ConfirmState;
  requestConfirm: (request: ConfirmRequest) => void;
  closeConfirm: () => void;
}

export function useConfirm(): UseConfirmResult {
  const [active, setActive] = useState<ConfirmRequest | null>(null);
  const [loading, setLoading] = useState(false);

  const closeConfirm = useCallback(() => {
    setLoading(false);
    setActive(null);
  }, []);

  const requestConfirm = useCallback((request: ConfirmRequest) => {
    setLoading(false);
    setActive(request);
  }, []);

  const handleConfirm = useCallback(async () => {
    if (!active) return;
    setLoading(true);
    try {
      await active.onConfirm();
      setActive(null);
    } finally {
      setLoading(false);
    }
  }, [active]);

  const confirmState: ConfirmState = {
    open: active !== null,
    title: active?.title ?? '',
    message: active?.message ?? '',
    confirmLabel: active?.confirmLabel ?? 'Confirm',
    cancelLabel: active?.cancelLabel ?? 'Cancel',
    tone: active?.tone ?? 'danger',
    loading,
    onConfirm: handleConfirm,
    onCancel: closeConfirm
  };

  return { confirmState, requestConfirm, closeConfirm };
}
