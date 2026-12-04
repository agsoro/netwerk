import { StackedPathCablingView } from '../../components/DeviceFaceplate';
import { EmptyState } from '../../components/ui';
import { hrefFor, navigateTo } from '../../router';
import type { TopologyNode, TopologyPath } from '../../types';
import { isManagedNodeId } from '../../utils/format';

export interface TopologyCablingViewProps {
  activePath: TopologyPath | null;
  pathNodes: TopologyNode[];
}

export function TopologyCablingView({ activePath, pathNodes }: TopologyCablingViewProps) {
  if (!activePath) {
    return (
      <div class="card">
        <EmptyState
          icon="interfaces"
          title="No Active Path Trace"
          description="Use the Trace Path (A ↔ B) bar above to trace between any two devices, IPs, or MACs and inspect their vendor-accurate faceplates and physical/virtual cables."
        />
      </div>
    );
  }

  return (
    <StackedPathCablingView
      path={activePath}
      pathNodes={pathNodes}
      onSelectDevice={(devId) => {
        if (isManagedNodeId(devId)) {
          navigateTo(hrefFor.device(devId));
        }
      }}
      onSelectPort={(devId, portName) => {
        if (isManagedNodeId(devId)) {
          navigateTo(hrefFor.interface(devId, portName));
        }
      }}
    />
  );
}
