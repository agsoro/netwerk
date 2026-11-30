# Netwerk — Project Bootstrap & Technical Architecture Checklist

Use this checklist to bootstrap **Netwerk** (WebGUI for testing, monitoring, and managing network devices, VLANs, configurations, and alerts — primarily MikroTik, built multi-vendor first). Built cleanly from scratch following this architectural template.

---

## 0. Architectural Decisions (v1 Scope)

- **Driver Strategy**: Generic multi-vendor first (**ICMP Ping + SNMP v2c/v3 + SSH CLI** with vendor profiles starting with **MikroTik RouterOS CLI**). Vendor-neutral abstractions so **MikroTik REST API (RouterOS v7)** plugs in cleanly later.
- **Configuration & VLAN Management**:
  - **v1**: Read-only inventory (devices, interfaces, cross-device VLAN/PVID/tagged/untagged membership, LLDP/CDP/ARP/MAC) + scheduled/on-demand **config backups & side-by-side diffs** with hash deduplication.
  - **v2**: Write-back (`INetworkDeviceWriter`) for port/VLAN/PoE mutations. Keep interfaces, RBAC (`CanWriteDevice`), and `AuditLogStore` wired in from day one.
- **Network Testing**: On-demand diagnostics from the Web GUI + scheduled synthetic checks (host-originated ping, traceroute, TCP port, DNS, plus MikroTik SSH-originated `/ping` & reachability checks) feeding failures directly into `AlarmStore`.
- **Persistence (Database-First)**:
  - `netwerk.json` holds **bootstrap/infra settings only** (`Server`, `Auth`, `Rights`, `Modules`, `InfluxDb`, global polling defaults).
  - All **devices, DataProtection-encrypted credential profiles (`data/keys`), VLAN metadata, and synthetic test definitions** live in SQLite (WAL) and are managed via the Web GUI (with optional test fixture seeding for Docker E2E).
  - **InfluxDB 2.x sidecar** (`TelemetryStore` with non-blocking startup & retries) for historical interface traffic, CPU/RAM/temp, and ping/test latency charts.
- **Alerting**: Web GUI + SSE alarms only in v1 (`ACTIVE_UNACK → ACTIVE_ACK → CLEARED`, deduplicated by `(originator, type)`) with built-in rules (device down, interface down/flapping, high CPU/temp, failed synthetic test, config drift). External push notifiers deferred to v2.
- **Web GUI**: 11 `ModulesConfig`-gated pages — `Home`, `Devices`, `VLANs`, `Tests`, `Topology`, `Backups`, `Dashboards`, `Alarms`, `Logs`, `Heartbeat`, and `Config`.
- **Test Stack**: Deterministic containerized simulators (`snmp-sim` with IF-MIB/Q-BRIDGE-MIB/LLDP-MIB + `ssh-sim` emulating MikroTik RouterOS CLI `/export`, bridge VLANs, and `/ping`), `auth-proxy`, `influxdb`, and Playwright E2E inside Docker.

---

## 1. Repository & Build System Bootstrap

- [ ] Initialize Git repository (`netwerk`) with `.gitignore`, `.gitattributes`, `.editorconfig`, and `LICENSE`.
- [ ] Create `version.txt` initialized to `1`.
- [ ] Create `Directory.Build.props` at repo root:
  - [ ] Set `<TargetFramework>net10.0</TargetFramework>`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`.
  - [ ] Enable `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>` and `<AnalysisLevel>latest</AnalysisLevel>`.
  - [ ] Configure `<VersionMajor>0</VersionMajor>`, `<VersionMinor>1</VersionMinor>`, and read `<VersionBuild>` from `version.txt`.
  - [ ] Set `<RootNamespace>Netwerk.$(MSBuildProjectName.Replace('Netwerk.', ''))</RootNamespace>`.
- [ ] Create `Directory.Build.targets` at repo root to auto-increment `version.txt` on `Netwerk.Host` builds (skipped when `DOTNET_RUNNING_IN_CONTAINER == true`).
- [ ] Create `Directory.Packages.props` with Central Package Management (`ManagePackageVersionsCentrally=true`, `CentralPackageTransitivePinningEnabled=true`) and pin:
  - [ ] `Microsoft.Data.Sqlite` + `SQLitePCLRaw.lib.e_sqlite3`
  - [ ] `Microsoft.AspNetCore.OpenApi`
  - [ ] `InfluxDB.Client` (time-series metrics)
  - [ ] `SSH.NET` (SSH CLI execution, config backup, remote ping/diagnostics)
  - [ ] `Lextm.SharpSnmpLib` (SNMP v2c/v3 polling: IF-MIB, Q-BRIDGE-MIB, LLDP-MIB)
  - [ ] `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `coverlet.collector`
- [ ] Create `Netwerk.sln` with the core projects:
  - [ ] `src/Netwerk.Core/Netwerk.Core.csproj` (`Microsoft.NET.Sdk`)
  - [ ] `src/Netwerk.Storage/Netwerk.Storage.csproj` (`Microsoft.NET.Sdk`)
  - [ ] `src/Netwerk.Drivers/Netwerk.Drivers.csproj` (`Microsoft.NET.Sdk`)
  - [ ] `src/Netwerk.Dashboard/Netwerk.Dashboard.csproj` (`Microsoft.NET.Sdk.Web`, `<OutputType>Library</OutputType>`)
  - [ ] `src/Netwerk.Host/Netwerk.Host.csproj` (`Microsoft.NET.Sdk.Web`, `<OutputType>Exe</OutputType>`, `<AssemblyName>Netwerk</AssemblyName>`)
  - [ ] `tests/Netwerk.Core.Tests`, `tests/Netwerk.Storage.Tests`, `tests/Netwerk.Drivers.Tests`, `tests/Netwerk.Dashboard.Tests`
- [ ] Create root configuration files (bootstrap/infra only — devices & credentials live in SQLite):
  - [ ] `netwerk.example.json` (committed template)
  - [ ] `netwerk.testing.json` (committed Docker-internal DNS config + optional E2E seed flag for simulators)
  - [ ] `netwerk.json` (added to `.gitignore` for local/production bootstrap settings)
- [ ] Create `AGENT.md` documenting directory layout, build/test commands, E2E runner, and gotchas.

---

## 2. `Netwerk.Core` (Domain, Config & Abstractions)

- [ ] Define bootstrap configuration models (`Config.cs`) & validator (`ConfigValidator.cs`):
  - [ ] `ServerConfig` (port, base path `/ntwk`, `AuthConfig` with `TrustedProxies` CIDRs, `RightsConfig` group mappings)
  - [ ] `ModulesConfig` (feature flags: `Dashboards`, `Devices`, `Vlans`, `Tests`, `Topology`, `Backups`, `Alarms`, `Logs`, `Heartbeat`, `Discovery`, `Terminal` [reserved v2])
  - [ ] `PollingConfig` (global default poll interval, backup schedule cron/interval, synthetic test scheduler tick)
  - [ ] `InfluxDbConfig` (URL, org, bucket, token, batching/retry settings)
- [ ] Implement `LogBuffer.cs` (thread-safe dual ring buffer separating `Debug` from `Info`/`Warning`/`Error` + static `Log` facade).
- [ ] Define domain entities (stored in SQLite, not `netwerk.json`):
  - [ ] `ManagedDevice` (id, name, host/IP, port overrides, driver type, vendor profile e.g. `mikrotik-routeros`, credential profile ID, site/group, tags, poll interval override, enabled)
  - [ ] `CredentialProfile` (id, name, type: SNMPv2c/SNMPv3/SSH, encrypted secret payload)
  - [ ] `VlanDefinition` & `PortVlanMembership` (VLAN ID, name, device ID, interface name, mode: access/trunk/hybrid, PVID, tagged/untagged membership)
  - [ ] `NetworkTestDefinition` & `NetworkTestResult` (id, name, type: `ping` | `traceroute` | `tcp` | `dns` | `ssh-ping`, source: `host` | `<deviceId>`, target, interval, thresholds, enabled, last result/latency/status)
- [ ] Define network device driver interfaces (`INetworkDeviceDriver.cs`):
  - [ ] `INetworkDeviceDriver`: `DriverName`, `IsBusy`, `PollAsync(...)` (status, system info, interfaces, VLANs, neighbors/LLDP/CDP, metrics), `GetCapabilities()`, `GetExtendedPropertiesAsync(...)`
  - [ ] `IConfigBackupDriver`: `ExportRunningConfigAsync(...)` (`RestoreConfigAsync(...)` reserved for v2)
  - [ ] `INetworkDiagnosticDriver`: `RunDiagnosticAsync(...)` (e.g., MikroTik SSH `/ping`, `/tool/traceroute`)
  - [ ] `INetworkDeviceWriter` (interface defined in v1, implementations in v2): `ApplyChangeAsync(...)` (port admin state, VLAN assignment, PoE toggle, reboot)
- [ ] Define shared DTOs (`MonitoringDtos.cs`): device summary, interface/port DTO, VLAN matrix DTO, neighbor/topology link DTO, network test DTO, alarm DTO, config snapshot/diff DTO, heartbeat/uptime DTO.

---

## 3. `Netwerk.Storage` (Persistence)

- [ ] Implement `AlarmStore.cs` (SQLite WAL: `PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;`):
  - [ ] State machine: `ACTIVE_UNACK → ACTIVE_ACK → CLEARED`
  - [ ] Deduplication by `(originator, type)`
- [ ] Implement `DashboardStore.cs` (thread-safe JSON persistence with in-memory cache in `data/dashboards.json`).
- [ ] Implement Netwerk-specific SQLite stores (WAL mode under `data/`):
  - [ ] `InventoryStore.cs` — managed devices, encrypted credential profiles (via `IDataProtector` backed by `data/keys`), interfaces, VLAN memberships, MAC/ARP/LLDP snapshots, manual topology links
  - [ ] `ConfigBackupStore.cs` — timestamped running-config revisions, SHA-256 hashes (deduplicate unchanged backups), unified/side-by-side diff helpers
  - [ ] `TestStore.cs` — synthetic test definitions and recent execution history
  - [ ] `AuditLogStore.cs` — who ran what action/backup/config change/diagnostic and when (tied to `Remote-User`, ready for v2 device writes)
- [ ] Implement `TelemetryStore.cs` (InfluxDB 2.x) with non-blocking startup, buffered writes, and internal retries for interface throughput/errors, CPU/RAM/temp, and ping/synthetic test latency trends.

---

## 4. `Netwerk.Drivers` (Device Protocols, Diagnostics & Discovery)

- [ ] Create `DeviceDriverFactory.cs` mapping `driverType` + `vendorProfile` strings to driver implementations.
- [ ] Implement v1 protocol drivers:
  - [ ] `PingIcmpDriver` (reachability + RTT latency + packet loss baseline for any host)
  - [ ] `SnmpDriver` (SNMP v2c/v3 via `Lextm.SharpSnmpLib`: `sysDescr`, `sysUpTime`, `HOST-RESOURCES-MIB` CPU/RAM, `ifTable`/`ifXTable`, `Q-BRIDGE-MIB` VLANs, `LLDP-MIB`/CDP neighbors)
  - [ ] `SshCliDriver` (via `SSH.NET` with pluggable `IVendorCliProfile`; ship `MikroTikRouterOsCliProfile` first for `/system/resource/print`, `/interface/bridge/vlan/print`, `/interface/bridge/port/print`, `/export terse`, and `/ping count=N <target>`, plus a generic Linux/POSIX profile)
  - [ ] Reserve `MikroTikRestDriver` (RouterOS v7 `/rest/...`) for v2
- [ ] Implement `HostDiagnosticRunner` (host-originated ICMP ping, traceroute, TCP port probe, DNS lookup) and unify with `INetworkDiagnosticDriver` for SSH-originated tests.
- [ ] Implement `NetworkScanService` for CIDR subnet discovery (ICMP/TCP/SNMP probe to onboard devices into `InventoryStore` from the UI).

---

## 5. `Netwerk.Dashboard` — Backend (ASP.NET Core RCL)

- [ ] Implement `DashboardServer.cs`:
  - [ ] Embedded Kestrel builder with CamelCase JSON (`DefaultIgnoreCondition.WhenWritingNull`)
  - [ ] Persist DataProtection keys to `data/keys` (used for encrypting stored device credentials in `InventoryStore`)
  - [ ] `FindDashboardWwwRoot()` static asset discovery for Dev, Published, and RCL layouts
  - [ ] Serve static files under `/ntwk` (with `.woff2`/`.woff`/`.ttf` MIME mappings)
  - [ ] Add `X-Netwerk-Version` response header middleware on `/ntwk/api/*`
  - [ ] Add anti-spoofing middleware: validate `RemoteIpAddress` against `TrustedProxies` (exact IP + CIDR, IPv4-mapped IPv6 normalized) and strip `Remote-User`, `Remote-Name`, `Remote-Email`, `Remote-Groups` otherwise
  - [ ] Enable `UseForwardedHeaders(...)` and `UseWebSockets()` (for future live SSH/console terminal)
  - [ ] Redirect `/` → `/ntwk/`
- [ ] Implement `DashboardAuth.cs`:
  - [ ] Group-based RBAC checks (`CanEditConfig`, `CanManageInventory`, `CanWriteDevice`, `CanBackupConfig`, `CanRunTests`, `CanUseTerminal`, `CanAckAlarm`, `CanEditDashboard`, plus per-module access)
  - [ ] Fallback to allow-all when `Rights.Enabled == false`
- [ ] Implement `DashboardDataService` as `partial class` split across `Services/`:
  - [ ] `DeviceStateService.cs` (`ConcurrentDictionary` + `lock` snapshot pattern + built-in alarm evaluation rules)
  - [ ] `VlanService.cs` (aggregates per-device VLANs & port memberships into a cross-device VLAN matrix)
  - [ ] `TestRunnerService.cs` (executes on-demand diagnostics & scheduled synthetic checks, records results to `TestStore` + `TelemetryStore`, raises/clears alarms)
  - [ ] `TopologyService.cs` (LLDP/CDP + manual links graph builder)
  - [ ] `BackupService.cs` (scheduled & on-demand config backups + diff + config-drift alarm)
  - [ ] `HeartbeatService.cs` (system health, uptime, poll rates, InfluxDB & SQLite status)
  - [ ] `WriteBackService.cs` (scaffolded with audit logging & RBAC; returns `501 Not Implemented` until v2 device writers are enabled)
- [ ] Implement `ApiController` as `partial class` (`[Route("ntwk/api")]`):
  - [ ] `IActionFilter.OnActionExecuting` to enforce `Modules` + `DashboardAuth` gating (`403` on disabled/unauthorized routes)
  - [ ] `GET /ntwk/api/user/identity` returning `{ user, name, email, groups, permissions, modules }`
  - [ ] `GET /ntwk/api/sse` (`text/event-stream` with keep-alive comments) for real-time status/interface/test/alarm updates
  - [ ] Domain endpoints: `/devices`, `/devices/{id}/interfaces`, `/devices/{id}/backups`, `/credentials`, `/vlans`, `/tests`, `/tests/run`, `/topology`, `/alarms`, `/logs`, `/heartbeat`, `/dashboards`, `/telemetry`, `/config`, `/discover`

---

## 6. `Netwerk.Dashboard` — Frontend (Preact + Vite + Tailwind)

- [ ] Initialize `src/Netwerk.Dashboard/package.json`:
  - [ ] Dependencies: `preact`, `zod`
  - [ ] DevDependencies: `vite`, `@preact/preset-vite`, `typescript`, `tailwindcss` (v3), `postcss`, `autoprefixer`, `vitest`, `@playwright/test` (**pinned exact version** matching Docker image, no `^`)
  - [ ] Scripts: `dev:js`, `build:js` (`tsc && vite build`), `build:css`, `watch:css`, `test` (`vitest run`), `test:e2e`
- [ ] Create `vite.config.mts`:
  - [ ] Read `VersionMajor`/`VersionMinor` from `Directory.Build.props` + patch from `version.txt` → inject `__APP_VERSION__`
  - [ ] Output to `./wwwroot/dist` with `entryFileNames: 'js/[name].bundle.js'`
  - [ ] Configure Vitest exclude list (`tests/e2e/**`)
- [ ] Create `tailwind.config.js` (`darkMode: 'class'`, `Inter` font, scanning `.cshtml` and `src/frontend/**/*.{ts,tsx}`).
- [ ] Vendor static offline libraries into `wwwroot/lib/`:
  - [ ] `fontawesome.min.css` + `webfonts/`
  - [ ] `flowbite.min.css` + `flowbite.min.js`
  - [ ] `apexcharts.js`
  - [ ] `gridstack.min.css` + `gridstack-all.js`
- [ ] Create catch-all SPA Razor shell `Pages/ntwk/Index.cshtml` (`@page "{*url}"`, `Layout = null`, dark `bg-slate-900 text-slate-50`, `#app` mount, `@Html.AntiForgeryToken()`, `<script type="module" src="/ntwk/dist/js/app.bundle.js">`).
- [ ] Build core frontend utilities in `src/frontend/`:
  - [ ] `app.entry.tsx` (SPA router via `pushState`/`popstate`, identity fetch, collapsible desktop sidebar + mobile drawer, user popover)
  - [ ] `i18n.ts` (`en`/`de` translation dictionary + `t()` helper)
  - [ ] `sse.ts` (`EventSource` client for `/ntwk/api/sse` with reconnect)
- [ ] Build Netwerk pages (`src/frontend/pages/`):
  - [ ] `home.tsx` (fleet overview: online/offline counts, active alarms, test pass rate, recent config changes, ApexCharts summary)
  - [ ] `devices.tsx` (device CRUD, credential profile picker, search/filter, detail drawer with interfaces/ports, VLANs, metrics charts)
  - [ ] `vlans.tsx` (cross-device VLAN matrix, PVID/tagged/untagged port membership, search/filter by VLAN ID or device)
  - [ ] `tests.tsx` (on-demand diagnostic runner: ping/traceroute/TCP/DNS/MikroTik SSH-ping + scheduled synthetic check CRUD, pass/fail history & latency charts)
  - [ ] `topology.tsx` (interactive SVG/Canvas L2/L3 network graph built from LLDP/CDP + manual links)
  - [ ] `backups.tsx` (config snapshots + side-by-side diff viewer + on-demand backup trigger)
  - [ ] `dashboards.tsx` (GridStack customizable dashboards)
  - [ ] `alarms.tsx` (active/cleared alarms with acknowledge workflow)
  - [ ] `logs.tsx` (live view of `LogBuffer` with severity filter & `data-testid="log-container"` for E2E masking)
  - [ ] `heartbeat.tsx` (poller health, uptime, SQLite & InfluxDB storage stats)
  - [ ] `config.tsx` (admin-only bootstrap config & credential profile manager + network discovery modal)

---

## 7. `Netwerk.Host` & Docker Deployment

- [ ] Implement `Program.cs` → `NetwerkHost.RunAsync()`:
  - [ ] Resolve `netwerk.json` (walking up from `AppContext.BaseDirectory`)
  - [ ] Initialize `LogBuffer`, DataProtection, SQLite stores (`InventoryStore`, `AlarmStore`, `ConfigBackupStore`, `TestStore`, `AuditLogStore`), `DashboardStore`, `TelemetryStore` (InfluxDB 2.x), driver instances, `DashboardDataService`, `DashboardServer`
  - [ ] Support optional deterministic seed on startup when configured (used by `netwerk.testing.json` to pre-register `snmp-sim` and `ssh-sim`)
  - [ ] Start background polling loop, scheduled synthetic test loop, scheduled config backup loop, and Kestrel with shared `CancellationToken` for clean SIGINT/SIGTERM shutdown
- [ ] Create `src/Netwerk.Host/docker/Dockerfile`:
  - [ ] Stage 1: `mcr.microsoft.com/dotnet/sdk:10.0` → `dotnet publish src/Netwerk.Host/Netwerk.Host.csproj -c Release -o /app`
  - [ ] Stage 2: `mcr.microsoft.com/dotnet/aspnet:10.0` → `ENTRYPOINT ["dotnet", "Netwerk.dll"]`
- [ ] Create `docker-compose.yml` (Production):
  - [ ] `netwerk` service mounting `./netwerk.json:/app/netwerk.json:ro` and `netwerk-data:/app/data`
  - [ ] `influxdb:2.7` service with persistent volume and healthcheck

---

## 8. Test Stack, Simulators & E2E Pipeline

- [ ] Create `testing/auth-proxy/nginx.conf` (fake Authelia proxy injecting `Remote-Groups: users,viewers` on port `80`/`5001` and `admins,users,viewers` on port `81`/`5002`).
- [ ] Create deterministic containerized network device simulators under `testing/`:
  - [ ] `testing/snmp-sim/` (Python/snmpsim or lightweight UDP agent responding to SNMP v2c/v3 with MikroTik-like `sysDescr`, `sysUpTime`, `ifTable`/`ifXTable`, `Q-BRIDGE-MIB` VLANs, and `LLDP-MIB` neighbors)
  - [ ] `testing/ssh-sim/` (lightweight Python `asyncssh` server emulating MikroTik RouterOS CLI: `/system/resource/print`, `/interface/bridge/vlan/print`, `/interface/bridge/port/print`, `/export terse`, and `/ping`)
- [ ] Create `docker-compose.test.yml` overlay:
  - [ ] Bind-mount `./src/Netwerk.Host/bin/Debug/net10.0:/app` and `./src/Netwerk.Dashboard/wwwroot:/app/wwwroot:ro`
  - [ ] Mount `./netwerk.testing.json:/app/netwerk.json:ro`
  - [ ] Add `snmp-sim`, `ssh-sim`, `auth-proxy`, and `influxdb` test config
- [ ] Create `scripts/run-e2e-docker.sh`:
  - [ ] Attach `mcr.microsoft.com/playwright:v<PINNED>-jammy` to `netwerk_default` bridge network (never `--network host`)
  - [ ] Pass `DASHBOARD_URL=http://netwerk:5000` and `ADMIN_PROXY_URL=http://auth-proxy:81`
  - [ ] Write HTML + JSON reports to `src/Netwerk.Dashboard/playwright-report/` and `test-results/`
- [ ] Add starter Playwright E2E specs (`src/Netwerk.Dashboard/tests/e2e/`):
  - [ ] `fixtures.ts` (shared helpers + mocked identity route)
  - [ ] `ui-audit.spec.ts` (full-page screenshots across all 11 pages with dynamic log/timestamp masking, icon/font/layout checks)
  - [ ] `devices-integration.spec.ts` (seeded simulator polling, interface & VLAN matrix, config backup/diff, synthetic test execution, admin vs read-only RBAC checks)

---

## 9. First Milestone Verification

Before adding v2 features (write-back, MikroTik REST API, external alert notifiers), verify the entire pipeline end-to-end:

- [ ] `dotnet build` → `0 Warning(s), 0 Error(s)`
- [ ] `dotnet test` → all backend xUnit tests pass
- [ ] `cd src/Netwerk.Dashboard && npm run build:js && npm run build:css && npm run test` → frontend builds & Vitest passes
- [ ] `docker compose -f docker-compose.yml -f docker-compose.test.yml up -d` → app reachable at `http://localhost:5000/ntwk/`, user proxy at `:5001`, admin proxy at `:5002`
- [ ] `bash scripts/run-e2e-docker.sh` → Playwright E2E & visual audit pass inside Docker
