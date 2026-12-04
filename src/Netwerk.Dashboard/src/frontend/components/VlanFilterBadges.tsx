import { DOMAIN_COLORS, STATUS_COLORS } from '../design/tokens';
import { Badge, type BadgeVariant } from './ui';

export function formatFrameTypeBadge(
  frameTypes?: string | null
): { label: string; title: string; cls: string; variant: BadgeVariant } | null {
  switch ((frameTypes ?? '').toLowerCase()) {
    case 'admit-only-untagged-and-priority-tagged':
      return {
        label: 'Untagged',
        title: 'Untagged & priority-tagged only (admit-only-untagged-and-priority-tagged)',
        cls: STATUS_COLORS.online.badgeClass,
        variant: 'success'
      };
    case 'admit-only-vlan-tagged':
      return {
        label: 'Tagged',
        title: 'VLAN-tagged frames only (admit-only-vlan-tagged)',
        cls: DOMAIN_COLORS.virtual.badgeClass,
        variant: 'vlan'
      };
    case 'admit-all':
      return {
        label: 'All',
        title: 'Admit all frames — tagged & untagged (admit-all)',
        cls: STATUS_COLORS.warning.badgeClass,
        variant: 'warning'
      };
    default:
      return null;
  }
}

export function VlanFilterBadges({
  frameTypes,
  ingressFiltering
}: {
  frameTypes?: string | null;
  ingressFiltering?: boolean | null;
}) {
  const ft = formatFrameTypeBadge(frameTypes);
  if (!ft && ingressFiltering == null) {
    return null;
  }

  return (
    <span class="inline-flex flex-wrap items-center gap-1">
      {ft && (
        <Badge variant={ft.variant} size="xs" title={ft.title} class={ft.cls}>
          {ft.label}
        </Badge>
      )}
      {ingressFiltering != null && (
        <Badge
          variant={ingressFiltering ? 'neutral' : 'danger'}
          size="xs"
          title={ingressFiltering ? 'Ingress filtering enabled' : 'Ingress filtering disabled'}
          class={ingressFiltering ? 'font-mono text-emerald-300' : 'font-mono'}
        >
          {ingressFiltering ? 'IF ✓' : 'IF ✕'}
        </Badge>
      )}
    </span>
  );
}
