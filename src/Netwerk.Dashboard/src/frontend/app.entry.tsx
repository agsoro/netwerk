import { render } from 'preact';
import { useCallback, useEffect, useState } from 'preact/hooks';
import { api } from './api';
import { EntityModalHost } from './components/EntityModals';
import { GlobalSearchModal } from './components/GlobalSearchModal';
import {
  Button,
  EmptyState,
  LoadingState,
  NavIcon,
  StatusDot,
  ToastProvider,
  type NavIconName
} from './components/ui';
import { usePermissions, useSseReload } from './hooks';
import { getLocale, setLocale, t, type Locale } from './i18n';
import { hrefFor, navigateTo, parseRoute, subscribeRoute, type ParsedRoute } from './router';
import { sseClient, type SseStatus } from './sse';
import { UserIdentitySchema, type HeartbeatDto, type UserIdentity } from './types';
import { HomePage } from './pages/home';
import { LocationsPage } from './pages/locations';
import { DevicesPage } from './pages/devices';
import { InterfacesPage } from './pages/interfaces';
import { VlansPage } from './pages/vlans';
import { FirmwarePage } from './pages/firmware';
import { NetworksPage } from './pages/networks';
import { TestsPage } from './pages/tests';
import { TopologyPage } from './pages/topology';
import { BackupsPage } from './pages/backups';
import { DashboardsPage } from './pages/dashboards';
import { AlarmsPage } from './pages/alarms';
import { LogsPage } from './pages/logs';
import { HeartbeatPage } from './pages/heartbeat';
import { ConfigPage } from './pages/config';

declare const __APP_VERSION__: string;

interface NavItem {
  slug: string;
  labelKey: string;
  section: 'overview' | 'inventory' | 'operations' | 'system';
  moduleKey?: keyof UserIdentity['modules'];
  adminOnly?: boolean;
  icon: NavIconName;
}

const NAV_SECTIONS: { id: NavItem['section']; labelKey: string }[] = [
  { id: 'overview', labelKey: 'nav.section.overview' },
  { id: 'inventory', labelKey: 'nav.section.inventory' },
  { id: 'operations', labelKey: 'nav.section.operations' },
  { id: 'system', labelKey: 'nav.section.system' }
];

const NAV_ITEMS: NavItem[] = [
  { slug: '', labelKey: 'nav.home', section: 'overview', icon: 'home' },
  { slug: 'dashboards', labelKey: 'nav.dashboards', section: 'overview', moduleKey: 'dashboards', icon: 'dashboards' },
  { slug: 'locations', labelKey: 'nav.locations', section: 'inventory', moduleKey: 'devices', icon: 'locations' },
  { slug: 'devices', labelKey: 'nav.devices', section: 'inventory', moduleKey: 'devices', icon: 'devices' },
  { slug: 'interfaces', labelKey: 'nav.interfaces', section: 'inventory', moduleKey: 'devices', icon: 'interfaces' },
  { slug: 'vlans', labelKey: 'nav.vlans', section: 'inventory', moduleKey: 'vlans', icon: 'vlans' },
  { slug: 'networks', labelKey: 'nav.networks', section: 'inventory', moduleKey: 'vlans', icon: 'networks' },
  { slug: 'topology', labelKey: 'nav.topology', section: 'inventory', moduleKey: 'topology', icon: 'topology' },
  { slug: 'firmware', labelKey: 'nav.firmware', section: 'operations', moduleKey: 'devices', icon: 'firmware' },
  { slug: 'backups', labelKey: 'nav.backups', section: 'operations', moduleKey: 'backups', icon: 'backups' },
  { slug: 'tests', labelKey: 'nav.tests', section: 'operations', moduleKey: 'tests', icon: 'tests' },
  { slug: 'alarms', labelKey: 'nav.alarms', section: 'operations', moduleKey: 'alarms', icon: 'alarms' },
  { slug: 'logs', labelKey: 'nav.logs', section: 'system', moduleKey: 'logs', icon: 'logs' },
  { slug: 'heartbeat', labelKey: 'nav.heartbeat', section: 'system', moduleKey: 'heartbeat', icon: 'heartbeat' },
  { slug: 'config', labelKey: 'nav.config', section: 'system', adminOnly: true, icon: 'config' }
];

const FALLBACK_IDENTITY: UserIdentity = {
  user: '',
  name: '',
  email: '',
  groups: [],
  permissions: {
    canView: false,
    canManageInventory: false,
    canEditConfig: false,
    canRunTests: false,
    canBackupConfig: false,
    canAckAlarm: false,
    canEditDashboard: false,
    canWriteDevice: false,
    canUseTerminal: false
  },
  modules: {
    devices: true,
    vlans: true,
    tests: true,
    topology: true,
    backups: true,
    dashboards: true,
    alarms: true,
    logs: true,
    heartbeat: true,
    discovery: true,
    terminal: false
  }
};

function readCurrentRoute(): ParsedRoute {
  return parseRoute(window.location.pathname, window.location.search);
}

function AppShell() {
  const [parsedRoute, setParsedRoute] = useState<ParsedRoute>(readCurrentRoute());
  const route = parsedRoute.page;
  const [identity, setIdentity] = useState<UserIdentity | null>(null);
  const [identityError, setIdentityError] = useState<string | null>(null);
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [collapsed, setCollapsed] = useState(false);
  const [locale, setLang] = useState<Locale>(getLocale());
  const [userPopover, setUserPopover] = useState(false);
  const [activeAlarms, setActiveAlarms] = useState<number>(0);
  const [sseStatus, setSseStatus] = useState<SseStatus>('connecting');
  const [searchOpen, setSearchOpen] = useState(false);

  const perms = usePermissions(identity ?? FALLBACK_IDENTITY);
  const canView = Boolean(identity && perms.canView);

  const loadIdentity = useCallback(() => {
    setIdentityError(null);
    api
      .get<unknown>('/user/identity')
      .then((raw) => {
        setIdentity(UserIdentitySchema.parse(raw));
        setIdentityError(null);
      })
      .catch((err) => {
        setIdentity(null);
        setIdentityError(err instanceof Error ? err.message : 'Unable to reach Netwerk API to verify user identity.');
      });
  }, []);

  const refreshHeartbeat = useCallback(() => {
    api
      .get<HeartbeatDto>('/heartbeat')
      .then((hb) => setActiveAlarms(hb.activeAlarms ?? 0))
      .catch(() => {});
  }, []);

  useEffect(() => {
    const onRoute = () => setParsedRoute(readCurrentRoute());
    const unsub = subscribeRoute(onRoute);
    loadIdentity();
    return unsub;
  }, [loadIdentity]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setSearchOpen((prev) => !prev);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  useEffect(() => {
    if (!canView) return;
    const unsubStatus = sseClient.subscribeStatus(setSseStatus);
    refreshHeartbeat();
    return unsubStatus;
  }, [canView, refreshHeartbeat]);

  useSseReload(['heartbeat', 'alarm', 'alarm_acked', 'alarm_cleared'], refreshHeartbeat, {
    debounceMs: 1000,
    enabled: canView,
    onPatch: (ev, payload) => {
      if (ev === 'heartbeat' && payload && typeof (payload as HeartbeatDto).activeAlarms === 'number') {
        setActiveAlarms((payload as HeartbeatDto).activeAlarms);
        return true;
      }
    }
  });

  const navigate = (slug: string) => {
    navigateTo(hrefFor.page(slug));
    setSidebarOpen(false);
  };

  const toggleLocale = () => {
    const next: Locale = locale === 'en' ? 'de' : 'en';
    setLocale(next);
    setLang(next);
  };

  const visibleNav = NAV_ITEMS.filter((item) => {
    if (!identity) return true;
    if (item.adminOnly && !perms.canEditConfig) return false;
    if (item.moduleKey && !perms.isModuleEnabled(item.moduleKey)) return false;
    return true;
  });

  const sseTitle =
    sseStatus === 'connected'
      ? 'Live updates connected (SSE)'
      : sseStatus === 'connecting'
        ? 'Connecting to live stream…'
        : 'Live stream reconnecting…';

  const renderPage = () => {
    if (identityError) {
      return (
        <div class="card p-8 max-w-lg mx-auto mt-12 text-center space-y-4 border-rose-500/30">
          <h2 class="text-lg font-semibold text-rose-400">Authentication / API Unavailable</h2>
          <p class="text-xs text-slate-300">
            Could not verify your session identity ({identityError}). Check that the Netwerk server is running and you are authenticated.
          </p>
          <div>
            <Button variant="primary" onClick={loadIdentity}>
              Retry Connection
            </Button>
          </div>
        </div>
      );
    }
    if (!identity) {
      return <LoadingState label={t('common.loading')} />;
    }
    if (!perms.canView) {
      return (
        <div class="card p-8 max-w-lg mx-auto mt-12 text-center space-y-2 border-rose-500/30">
          <h2 class="text-lg font-semibold text-rose-400">Access Denied</h2>
          <p class="text-xs text-slate-400">
            Your account ({identity.user}) is not a member of an authorized Netwerk group.
          </p>
        </div>
      );
    }

    const activeNav = NAV_ITEMS.find((i) => i.slug === route);
    const moduleDisabled =
      !perms.isModuleEnabled(route) ||
      Boolean(activeNav?.moduleKey && !perms.isModuleEnabled(activeNav.moduleKey));

    if (moduleDisabled) {
      return (
        <div class="card max-w-lg mx-auto mt-12">
          <EmptyState
            icon="alert"
            title="Module disabled"
            description="This module is currently disabled in your Netwerk configuration."
            action={
              <Button variant="primary" onClick={() => navigate('')}>
                Return to Overview
              </Button>
            }
          />
        </div>
      );
    }

    if (activeNav?.adminOnly && !perms.canEditConfig) {
      return (
        <div class="card max-w-lg mx-auto mt-12">
          <EmptyState
            icon="alert"
            title="Access Denied"
            description="Administrator permissions are required to access configuration settings."
            action={
              <Button variant="secondary" onClick={() => navigate('')}>
                Return to Overview
              </Button>
            }
          />
        </div>
      );
    }

    switch (route) {
      case 'locations':
        return <LocationsPage site={parsedRoute.site} identity={identity} />;
      case 'devices':
        return <DevicesPage identity={identity} initialSite={parsedRoute.params.site} />;
      case 'interfaces':
        return <InterfacesPage params={parsedRoute.params} />;
      case 'vlans':
        return <VlansPage />;
      case 'firmware':
        return <FirmwarePage identity={identity} />;
      case 'networks':
        return <NetworksPage />;
      case 'tests':
        return <TestsPage identity={identity} />;
      case 'topology':
        return <TopologyPage identity={identity} params={parsedRoute.params} />;
      case 'backups':
        return <BackupsPage identity={identity} />;
      case 'dashboards':
        return <DashboardsPage identity={identity} />;
      case 'alarms':
        return <AlarmsPage identity={identity} />;
      case 'logs':
        return <LogsPage />;
      case 'heartbeat':
        return <HeartbeatPage />;
      case 'config':
        return <ConfigPage identity={identity} />;
      default:
        return <HomePage onNavigate={navigate} identity={identity} />;
    }
  };

  return (
    <div class="min-h-screen flex bg-slate-950 text-slate-100">
      {/* Mobile overlay */}
      {sidebarOpen && (
        <div
          class="fixed inset-0 bg-black/60 z-30 lg:hidden"
          onClick={() => setSidebarOpen(false)}
        />
      )}

      {/* Sidebar */}
      <aside
        class={`fixed lg:static inset-y-0 left-0 z-40 flex flex-col bg-slate-900 border-r border-slate-800 transition-all duration-200 ${
          sidebarOpen ? 'translate-x-0' : '-translate-x-full lg:translate-x-0'
        } ${collapsed ? 'w-16' : 'w-60'}`}
      >
        <div class="h-14 flex items-center justify-between px-4 border-b border-slate-800">
          <button
            type="button"
            onClick={() => navigate('')}
            class="flex items-center gap-2 font-bold tracking-tight text-sky-400 text-lg"
          >
            <span class="w-7 h-7 rounded-lg bg-sky-500/20 border border-sky-500/40 flex items-center justify-center text-sm">
              N
            </span>
            {!collapsed && <span>Netwerk</span>}
          </button>
          <button
            type="button"
            onClick={() => setCollapsed(!collapsed)}
            class="hidden lg:inline-flex items-center justify-center text-slate-400 hover:text-slate-200 p-1 rounded hover:bg-slate-800"
            title="Toggle sidebar"
            aria-label="Toggle sidebar"
          >
            <NavIcon name={collapsed ? 'chevronRight' : 'chevronLeft'} size={14} />
          </button>
        </div>

        <nav class="flex-1 overflow-y-auto py-3 px-2 space-y-4" aria-label="Primary Navigation">
          {NAV_SECTIONS.map((sec) => {
            const items = visibleNav.filter((i) => i.section === sec.id);
            if (items.length === 0) return null;
            return (
              <div key={sec.id} class="space-y-0.5">
                {!collapsed && (
                  <div class="px-3 pb-1 text-[10px] font-semibold uppercase tracking-wider text-slate-500">
                    {t(sec.labelKey)}
                  </div>
                )}
                {items.map((item) => {
                  const active = route === item.slug;
                  return (
                    <a
                      key={item.slug || 'home'}
                      href={hrefFor.page(item.slug)}
                      title={collapsed ? t(item.labelKey) : undefined}
                      onClick={(e) => {
                        e.preventDefault();
                        navigate(item.slug);
                      }}
                      class={`flex items-center gap-3 px-3 py-1.5 rounded-lg text-sm font-medium transition ${
                        active
                          ? 'bg-sky-500/15 text-sky-300 border border-sky-500/30'
                          : 'text-slate-300 hover:bg-slate-800 hover:text-white border border-transparent'
                      }`}
                    >
                      <NavIcon name={item.icon} size={16} class={active ? 'text-sky-300' : 'text-slate-400'} />
                      {!collapsed && <span class="truncate flex-1">{t(item.labelKey)}</span>}
                      {item.slug === 'alarms' && activeAlarms > 0 && (
                        <span class="px-1.5 py-0.5 rounded-full bg-rose-500/25 text-rose-300 text-[10px] font-bold tabular">
                          {activeAlarms}
                        </span>
                      )}
                    </a>
                  );
                })}
              </div>
            );
          })}
        </nav>

        <div class="p-3 border-t border-slate-800 text-xs text-slate-500 flex items-center justify-between">
          {!collapsed && <span>v{typeof __APP_VERSION__ !== 'undefined' ? __APP_VERSION__ : '0.1.0'}</span>}
          <button
            type="button"
            onClick={toggleLocale}
            class="px-2 py-0.5 rounded bg-slate-800 text-slate-300 hover:bg-slate-700"
          >
            {locale.toUpperCase()}
          </button>
        </div>
      </aside>

      {/* Main Content */}
      <div class="flex-1 flex flex-col min-w-0">
        <header class="h-14 bg-slate-900/80 backdrop-blur border-b border-slate-800 flex items-center justify-between gap-3 px-4 sticky top-0 z-20">
          <div class="flex items-center gap-3 min-w-0">
            <button
              type="button"
              onClick={() => setSidebarOpen(true)}
              class="lg:hidden p-2 rounded-lg bg-slate-800 text-slate-200"
              aria-label="Open menu"
            >
              <NavIcon name="menu" size={18} />
            </button>
            <h1 class="text-sm font-semibold text-slate-200 capitalize truncate">
              {t(NAV_ITEMS.find((i) => i.slug === route)?.labelKey ?? 'nav.home')}
            </h1>
          </div>

          <div class="flex items-center gap-2.5">
            {canView && (
              <button
                type="button"
                onClick={() => setSearchOpen(true)}
                class="flex items-center gap-2 px-3 py-1.5 rounded-lg bg-slate-800/90 hover:bg-slate-700/90 text-xs text-slate-300 border border-slate-700 transition"
                title="Global Fleet Search (Ctrl+K)"
              >
                <NavIcon name="search" size={14} class="text-slate-400" />
                <span class="hidden sm:inline text-slate-400">Search fleet…</span>
                <kbd class="hidden md:inline-block px-1.5 py-0.5 text-[10px] font-mono rounded bg-slate-900 border border-slate-700 text-slate-400">
                  Ctrl+K
                </kbd>
              </button>
            )}

            {canView && (
              <div
                class="hidden sm:flex items-center gap-1.5 px-2.5 py-1.5 rounded-lg bg-slate-900 border border-slate-800 text-[11px] text-slate-400"
                title={sseTitle}
              >
                <StatusDot status={sseStatus} size="sm" />
                <span class="hidden md:inline">
                  {sseStatus === 'connected' ? 'Live' : sseStatus === 'connecting' ? 'Connecting' : 'Reconnecting'}
                </span>
              </div>
            )}

            <div class="relative">
              <button
                type="button"
                onClick={() => setUserPopover(!userPopover)}
                class="flex items-center gap-2 px-3 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-xs text-slate-200 border border-slate-700"
              >
                <StatusDot online={Boolean(identity)} size="sm" />
                <span>{identity?.name ?? (identityError ? 'Offline' : '…')}</span>
              </button>
              {userPopover && identity && (
                <>
                  <div class="fixed inset-0 z-40" onClick={() => setUserPopover(false)} />
                  <div class="absolute right-0 mt-2 w-60 card p-3 z-50 text-xs space-y-1.5">
                    <div class="font-semibold text-slate-100">{identity.name}</div>
                    <div class="text-slate-400">{identity.user}</div>
                    <div class="text-slate-400">
                      Groups: {identity.groups.length > 0 ? identity.groups.join(', ') : 'local'}
                    </div>
                  </div>
                </>
              )}
            </div>
          </div>
        </header>

        <main class="flex-1 p-4 lg:p-6 overflow-x-hidden">{renderPage()}</main>
      </div>
      {canView && identity && <EntityModalHost modal={parsedRoute.modal} identity={identity} />}
      {canView && <GlobalSearchModal open={searchOpen} onClose={() => setSearchOpen(false)} />}
    </div>
  );
}

function App() {
  return (
    <ToastProvider>
      <AppShell />
    </ToastProvider>
  );
}

const mount = document.getElementById('app');
if (mount) {
  render(<App />, mount);
}
