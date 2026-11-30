import { render } from 'preact';
import { useEffect, useState } from 'preact/hooks';
import { api } from './api';
import { EntityModalHost } from './components/EntityModals';
import { getLocale, setLocale, t, type Locale } from './i18n';
import { hrefFor, navigateTo, parseRoute, subscribeRoute, type ParsedRoute } from './router';
import { sseClient } from './sse';
import { UserIdentitySchema, type AlarmRecord, type UserIdentity } from './types';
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
  icon: string;
}

const NAV_SECTIONS: { id: NavItem['section']; labelKey: string }[] = [
  { id: 'overview', labelKey: 'nav.section.overview' },
  { id: 'inventory', labelKey: 'nav.section.inventory' },
  { id: 'operations', labelKey: 'nav.section.operations' },
  { id: 'system', labelKey: 'nav.section.system' }
];

const NAV_ITEMS: NavItem[] = [
  { slug: '', labelKey: 'nav.home', section: 'overview', icon: '◈' },
  { slug: 'dashboards', labelKey: 'nav.dashboards', section: 'overview', moduleKey: 'dashboards', icon: '⊞' },
  { slug: 'locations', labelKey: 'nav.locations', section: 'inventory', moduleKey: 'devices', icon: '◎' },
  { slug: 'devices', labelKey: 'nav.devices', section: 'inventory', moduleKey: 'devices', icon: '⛃' },
  { slug: 'interfaces', labelKey: 'nav.interfaces', section: 'inventory', moduleKey: 'devices', icon: '☍' },
  { slug: 'vlans', labelKey: 'nav.vlans', section: 'inventory', moduleKey: 'vlans', icon: '⌗' },
  { slug: 'networks', labelKey: 'nav.networks', section: 'inventory', moduleKey: 'vlans', icon: '◫' },
  { slug: 'topology', labelKey: 'nav.topology', section: 'inventory', moduleKey: 'topology', icon: '❖' },
  { slug: 'firmware', labelKey: 'nav.firmware', section: 'operations', moduleKey: 'devices', icon: '⇧' },
  { slug: 'backups', labelKey: 'nav.backups', section: 'operations', moduleKey: 'backups', icon: '⛁' },
  { slug: 'tests', labelKey: 'nav.tests', section: 'operations', moduleKey: 'tests', icon: '⚡' },
  { slug: 'alarms', labelKey: 'nav.alarms', section: 'operations', moduleKey: 'alarms', icon: '⚠' },
  { slug: 'logs', labelKey: 'nav.logs', section: 'system', moduleKey: 'logs', icon: '≡' },
  { slug: 'heartbeat', labelKey: 'nav.heartbeat', section: 'system', moduleKey: 'heartbeat', icon: '♥' },
  { slug: 'config', labelKey: 'nav.config', section: 'system', adminOnly: true, icon: '⚙' }
];

function readCurrentRoute(): ParsedRoute {
  return parseRoute(window.location.pathname, window.location.search);
}

function App() {
  const [parsedRoute, setParsedRoute] = useState<ParsedRoute>(readCurrentRoute());
  const route = parsedRoute.page;
  const [identity, setIdentity] = useState<UserIdentity | null>(null);
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [collapsed, setCollapsed] = useState(false);
  const [locale, setLang] = useState<Locale>(getLocale());
  const [userPopover, setUserPopover] = useState(false);
  const [activeAlarms, setActiveAlarms] = useState<number>(0);

  useEffect(() => {
    const onRoute = () => setParsedRoute(readCurrentRoute());
    const unsub = subscribeRoute(onRoute);
    api
      .get<unknown>('/user/identity')
      .then((raw) => setIdentity(UserIdentitySchema.parse(raw)))
      .catch(() =>
        setIdentity(
          UserIdentitySchema.parse({
            user: 'local',
            name: 'Local Operator',
            email: '',
            groups: ['admins'],
            permissions: { canView: true, canEditConfig: true, canManageInventory: true, canRunTests: true, canBackupConfig: true, canAckAlarm: true, canEditDashboard: true },
            modules: {}
          })
        )
      );
    return unsub;
  }, []);

  useEffect(() => {
    if (!identity?.permissions.canView || !identity.modules.alarms) return;
    const refreshAlarmCount = () => {
      api
        .get<AlarmRecord[]>('/alarms?includeCleared=false&limit=200')
        .then((list) => setActiveAlarms(list.length))
        .catch(() => {});
    };
    refreshAlarmCount();
    return sseClient.subscribe((ev) => {
      if (ev.startsWith('alarm')) refreshAlarmCount();
    });
  }, [identity]);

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
    if (item.adminOnly && !identity.permissions.canEditConfig) return false;
    if (item.moduleKey && !identity.modules[item.moduleKey]) return false;
    return true;
  });

  const renderPage = () => {
    if (!identity) {
      return <div class="p-8 text-slate-400">{t('common.loading')}</div>;
    }
    if (!identity.permissions.canView) {
      return (
        <div class="card p-8 max-w-lg mx-auto mt-12 text-center space-y-2 border-rose-500/30">
          <h2 class="text-lg font-semibold text-rose-400">Access Denied</h2>
          <p class="text-xs text-slate-400">
            Your account ({identity.user}) is not a member of an authorized Netwerk group.
          </p>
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
        return <HomePage onNavigate={navigate} />;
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
            onClick={() => navigate('')}
            class="flex items-center gap-2 font-bold tracking-tight text-sky-400 text-lg"
          >
            <span class="w-7 h-7 rounded-lg bg-sky-500/20 border border-sky-500/40 flex items-center justify-center text-sm">
              N
            </span>
            {!collapsed && <span>Netwerk</span>}
          </button>
          <button
            onClick={() => setCollapsed(!collapsed)}
            class="hidden lg:inline-flex text-slate-400 hover:text-slate-200 text-xs px-1.5 py-1 rounded hover:bg-slate-800"
            title="Toggle sidebar"
          >
            {collapsed ? '»' : '«'}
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
                      href={item.slug ? `/ntwk/${item.slug}` : '/ntwk/'}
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
                      <span class="text-base w-5 text-center shrink-0">{item.icon}</span>
                      {!collapsed && <span class="truncate flex-1">{t(item.labelKey)}</span>}
                      {item.slug === 'alarms' && activeAlarms > 0 && (
                        <span class="px-1.5 py-0.5 rounded-full bg-rose-500/25 text-rose-300 text-[10px] font-bold">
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
          <button onClick={toggleLocale} class="px-2 py-0.5 rounded bg-slate-800 text-slate-300 hover:bg-slate-700">
            {locale.toUpperCase()}
          </button>
        </div>
      </aside>

      {/* Main Content */}
      <div class="flex-1 flex flex-col min-w-0">
        <header class="h-14 bg-slate-900/80 backdrop-blur border-b border-slate-800 flex items-center justify-between px-4 sticky top-0 z-20">
          <div class="flex items-center gap-3">
            <button
              onClick={() => setSidebarOpen(true)}
              class="lg:hidden p-2 rounded-lg bg-slate-800 text-slate-200"
              aria-label="Open menu"
            >
              ☰
            </button>
            <h1 class="text-sm font-semibold text-slate-200 capitalize">
              {t(NAV_ITEMS.find((i) => i.slug === route)?.labelKey ?? 'nav.home')}
            </h1>
          </div>

          <div class="relative">
            <button
              onClick={() => setUserPopover(!userPopover)}
              class="flex items-center gap-2 px-3 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-xs text-slate-200 border border-slate-700"
            >
              <span class="w-2 h-2 rounded-full bg-emerald-400" />
              <span>{identity?.name ?? '...'}</span>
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
        </header>

        <main class="flex-1 p-4 lg:p-6 overflow-x-hidden">{renderPage()}</main>
      </div>
      {identity && <EntityModalHost modal={parsedRoute.modal} identity={identity} />}
    </div>
  );
}

const mount = document.getElementById('app');
if (mount) {
  render(<App />, mount);
}
