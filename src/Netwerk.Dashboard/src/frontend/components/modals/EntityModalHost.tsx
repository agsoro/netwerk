import { useCallback } from 'preact/hooks';
import { hrefFor, navigateTo, type ModalState } from '../../router';
import type { UserIdentity } from '../../types';
import { DeviceModal } from './DeviceModal';
import { InterfaceModal } from './InterfaceModal';
import { IpModal } from './IpModal';
import { NetworkModal } from './NetworkModal';
import { VlanModal } from './VlanModal';

export interface EntityModalHostProps {
  modal: ModalState;
  identity: UserIdentity;
}

export function EntityModalHost({ modal, identity }: EntityModalHostProps) {
  const closeModal = useCallback(() => {
    if (!modal) return;
    if (window.history.length > 1) {
      window.history.back();
      return;
    }
    switch (modal.kind) {
      case 'device':
        navigateTo(hrefFor.devices());
        break;
      case 'interface':
        navigateTo(hrefFor.device(modal.deviceId, 'interfaces'));
        break;
      case 'vlan':
        navigateTo(hrefFor.vlans());
        break;
      case 'network':
      case 'ip':
        navigateTo(hrefFor.networks());
        break;
    }
  }, [modal]);

  if (!modal) return null;

  switch (modal.kind) {
    case 'device':
      return (
        <DeviceModal
          deviceId={modal.deviceId}
          initialTab={modal.tab}
          identity={identity}
          onClose={closeModal}
        />
      );
    case 'interface':
      return (
        <InterfaceModal
          deviceId={modal.deviceId}
          interfaceName={modal.interfaceName}
          onClose={closeModal}
        />
      );
    case 'vlan':
      return <VlanModal vlanId={modal.vlanId} onClose={closeModal} />;
    case 'network':
      return <NetworkModal cidr={modal.cidr} onClose={closeModal} />;
    case 'ip':
      return <IpModal ip={modal.ip} onClose={closeModal} />;
  }
}
