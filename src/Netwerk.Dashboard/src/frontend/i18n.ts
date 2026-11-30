export type Locale = 'en' | 'de';

const DICT: Record<Locale, Record<string, string>> = {
  en: {
    'nav.home': 'Overview',
    'nav.locations': 'Locations',
    'nav.devices': 'Devices',
    'nav.interfaces': 'Interfaces',
    'nav.vlans': 'VLANs',
    'nav.networks': 'Networks & IPs',
    'nav.firmware': 'Firmware',
    'nav.tests': 'Network Tests',
    'nav.topology': 'Topology',
    'nav.backups': 'Config Backups',
    'nav.dashboards': 'Dashboards',
    'nav.alarms': 'Alarms',
    'nav.logs': 'Logs',
    'nav.heartbeat': 'Heartbeat',
    'nav.config': 'Configuration',
    'nav.section.overview': 'Overview',
    'nav.section.inventory': 'Inventory',
    'nav.section.operations': 'Operations',
    'nav.section.system': 'System',
    'status.online': 'Online',
    'status.offline': 'Offline',
    'common.refresh': 'Refresh',
    'common.save': 'Save',
    'common.delete': 'Delete',
    'common.cancel': 'Cancel',
    'common.loading': 'Loading...'
  },
  de: {
    'nav.home': 'Übersicht',
    'nav.locations': 'Standorte',
    'nav.devices': 'Geräte',
    'nav.interfaces': 'Schnittstellen',
    'nav.vlans': 'VLANs',
    'nav.networks': 'Netzwerke & IPs',
    'nav.firmware': 'Firmware',
    'nav.tests': 'Netzwerktests',
    'nav.topology': 'Topologie',
    'nav.backups': 'Konfig-Backups',
    'nav.dashboards': 'Dashboards',
    'nav.alarms': 'Alarme',
    'nav.logs': 'Protokolle',
    'nav.heartbeat': 'Systemstatus',
    'nav.config': 'Konfiguration',
    'nav.section.overview': 'Übersicht',
    'nav.section.inventory': 'Inventar',
    'nav.section.operations': 'Betrieb',
    'nav.section.system': 'System',
    'status.online': 'Online',
    'status.offline': 'Offline',
    'common.refresh': 'Aktualisieren',
    'common.save': 'Speichern',
    'common.delete': 'Löschen',
    'common.cancel': 'Abbrechen',
    'common.loading': 'Lade...'
  }
};

let currentLocale: Locale = 'en';

export function setLocale(locale: Locale): void {
  currentLocale = locale;
}

export function getLocale(): Locale {
  return currentLocale;
}

export function t(key: string): string {
  return DICT[currentLocale][key] ?? DICT.en[key] ?? key;
}
