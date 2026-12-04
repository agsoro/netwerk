import { useMemo } from 'preact/hooks';
import type { UserIdentity } from '../types';

export interface ResolvedPermissions {
  canView: boolean;
  canManageInventory: boolean;
  canEditConfig: boolean;
  canManage: boolean;
  canRunTests: boolean;
  canBackupConfig: boolean;
  canAckAlarm: boolean;
  canEditDashboard: boolean;
  canWriteDevice: boolean;
  canUseTerminal: boolean;
  isModuleEnabled: (slug: string) => boolean;
}

const MODULE_KEY_ALIASES: Record<string, keyof UserIdentity['modules']> = {
  dashboards: 'dashboards',
  devices: 'devices',
  vlans: 'vlans',
  tests: 'tests',
  topology: 'topology',
  backups: 'backups',
  alarms: 'alarms',
  logs: 'logs',
  heartbeat: 'heartbeat',
  discovery: 'discovery',
  terminal: 'terminal'
};

export function getPermissions(identity: UserIdentity): ResolvedPermissions {
  const perms = identity.permissions ?? {};
  const canView = perms.canView !== false;
  const canManageInventory = Boolean(perms.canManageInventory);
  const canEditConfig = Boolean(perms.canEditConfig);
  const canManage = canManageInventory || canEditConfig;
  const canRunTests = Boolean(perms.canRunTests || canManage);
  const canBackupConfig = Boolean(perms.canBackupConfig || canManage);
  const canAckAlarm = Boolean(perms.canAckAlarm || canManage);
  const canEditDashboard = Boolean(perms.canEditDashboard || canManage);
  const canWriteDevice = Boolean(perms.canWriteDevice || canEditConfig);
  const canUseTerminal = Boolean(perms.canUseTerminal && identity.modules?.terminal);

  const isModuleEnabled = (slug: string): boolean => {
    const key = MODULE_KEY_ALIASES[slug.toLowerCase()];
    if (!key) return true;
    return identity.modules?.[key] !== false;
  };

  return {
    canView,
    canManageInventory,
    canEditConfig,
    canManage,
    canRunTests,
    canBackupConfig,
    canAckAlarm,
    canEditDashboard,
    canWriteDevice,
    canUseTerminal,
    isModuleEnabled
  };
}

export function usePermissions(identity: UserIdentity): ResolvedPermissions {
  return useMemo(() => getPermissions(identity), [identity]);
}
