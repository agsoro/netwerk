import { useEffect, useState } from 'preact/hooks';
import { Button, FormField, Modal, NoticeBanner } from '../../components/ui';
import type { TopologyNode } from '../../types';
import { INITIAL_MANUAL_LINK_FORM, type ManualLinkFormState } from './topologyUtils';

export interface ManualLinkModalProps {
  open: boolean;
  managedNodes: TopologyNode[];
  onClose: () => void;
  onSubmit: (form: ManualLinkFormState) => Promise<void>;
}

export function ManualLinkModal({
  open,
  managedNodes,
  onClose,
  onSubmit
}: ManualLinkModalProps) {
  const [form, setForm] = useState<ManualLinkFormState>(INITIAL_MANUAL_LINK_FORM);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setError(null);
    }
  }, [open]);

  const handleClose = () => {
    if (submitting) return;
    setError(null);
    onClose();
  };

  const submitForm = async () => {
    if (!form.sourceDeviceId || !form.targetDeviceId) {
      setError('Select both a source and target device.');
      return;
    }
    if (!form.sourceInterface.trim() || !form.targetInterface.trim()) {
      setError('Enter both source and target interface names.');
      return;
    }

    setSubmitting(true);
    setError(null);
    try {
      await onSubmit(form);
      setForm(INITIAL_MANUAL_LINK_FORM);
      onClose();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to add manual link.');
    } finally {
      setSubmitting(false);
    }
  };

  const handleSubmit = (e: Event) => {
    e.preventDefault();
    void submitForm();
  };

  return (
    <Modal
      open={open}
      onClose={handleClose}
      size="sm"
      title="Add Manual Topology Link"
      subtitle="Define a static physical or virtual link between two managed devices."
      closeOnBackdrop={!submitting}
      closeOnEscape={!submitting}
      footer={
        <>
          <Button variant="secondary" onClick={handleClose} disabled={submitting}>
            Cancel
          </Button>
          <Button variant="primary" loading={submitting} onClick={() => void submitForm()}>
            Add Link
          </Button>
        </>
      }
    >
      <form onSubmit={handleSubmit} class="space-y-3">
        {error && <NoticeBanner message={error} tone="error" onDismiss={() => setError(null)} />}

        <FormField label="Source Device" htmlFor="manual-link-src-device" required>
          <select
            id="manual-link-src-device"
            required
            value={form.sourceDeviceId}
            onChange={(e) =>
              setForm({ ...form, sourceDeviceId: (e.target as HTMLSelectElement).value })
            }
            class="input-field"
          >
            <option value="">Select device…</option>
            {managedNodes.map((n) => (
              <option key={n.id} value={n.id}>
                {n.label} ({n.host})
              </option>
            ))}
          </select>
        </FormField>

        <FormField label="Source Interface" htmlFor="manual-link-src-if" required>
          <input
            id="manual-link-src-if"
            required
            type="text"
            value={form.sourceInterface}
            onInput={(e) =>
              setForm({ ...form, sourceInterface: (e.target as HTMLInputElement).value })
            }
            class="input-field font-mono"
          />
        </FormField>

        <FormField label="Target Device" htmlFor="manual-link-dst-device" required>
          <select
            id="manual-link-dst-device"
            required
            value={form.targetDeviceId}
            onChange={(e) =>
              setForm({ ...form, targetDeviceId: (e.target as HTMLSelectElement).value })
            }
            class="input-field"
          >
            <option value="">Select device…</option>
            {managedNodes.map((n) => (
              <option key={n.id} value={n.id}>
                {n.label} ({n.host})
              </option>
            ))}
          </select>
        </FormField>

        <FormField label="Target Interface" htmlFor="manual-link-dst-if" required>
          <input
            id="manual-link-dst-if"
            required
            type="text"
            value={form.targetInterface}
            onInput={(e) =>
              setForm({ ...form, targetInterface: (e.target as HTMLInputElement).value })
            }
            class="input-field font-mono"
          />
        </FormField>

        <div class="grid grid-cols-2 gap-3">
          <FormField label="Cable Type" htmlFor="manual-link-cable">
            <select
              id="manual-link-cable"
              value={form.cableType}
              onChange={(e) =>
                setForm({ ...form, cableType: (e.target as HTMLSelectElement).value })
              }
              class="input-field"
            >
              <option value="copper">Copper (RJ45)</option>
              <option value="fiber">Optical Fiber (SFP)</option>
              <option value="lag">LAG / Bond</option>
              <option value="virtual">Virtual / Bridge</option>
              <option value="wireless">Wireless</option>
            </select>
          </FormField>

          <FormField label="Label (optional)" htmlFor="manual-link-label">
            <input
              id="manual-link-label"
              type="text"
              value={form.label}
              onInput={(e) => setForm({ ...form, label: (e.target as HTMLInputElement).value })}
              placeholder="e.g. Rack-A Uplink"
              class="input-field"
            />
          </FormField>
        </div>
      </form>
    </Modal>
  );
}
