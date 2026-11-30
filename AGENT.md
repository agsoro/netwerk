# AGENT.md — Netwerk Developer & Agent Guide

## Architecture Overview
Netwerk is a .NET 10 + Preact/Vite/Tailwind WebGUI for testing, monitoring, and managing network devices (primarily MikroTik, built multi-vendor first via SNMP + SSH CLI).

### Directory Layout
- `src/Netwerk.Core` — Bootstrap config models (`Config.cs`), domain entities, `LogBuffer`, driver interfaces (`INetworkDeviceDriver`, `IConfigBackupDriver`, `INetworkDiagnosticDriver`, `INetworkDeviceWriter`), shared DTOs.
- `src/Netwerk.Storage` — SQLite WAL stores (`InventoryStore`, `AlarmStore`, `ConfigBackupStore`, `TestStore`, `AuditLogStore`), `DashboardStore` (JSON), and `TelemetryStore` (InfluxDB 2.x).
- `src/Netwerk.Drivers` — `DeviceDriverFactory`, `PingIcmpDriver`, `SnmpDriver`, `SshCliDriver` (`MikroTikRouterOsCliProfile`), `HostDiagnosticRunner`, `NetworkScanService`.
- `src/Netwerk.Dashboard` — ASP.NET Core RCL (`DashboardServer`, `DashboardAuth`, `DashboardDataService` partials, `ApiController` partials) + Preact/Vite/Tailwind SPA under `src/frontend/` outputting to `wwwroot/dist/`.
- `src/Netwerk.Host` — Executable host (`Netwerk.dll`), background polling/test/backup loops, Docker build.
- `tests/` — xUnit test projects (`Netwerk.Core.Tests`, `Netwerk.Storage.Tests`, `Netwerk.Drivers.Tests`, `Netwerk.Dashboard.Tests`).
- `testing/` — Containerized test stack: `auth-proxy`, `snmp-sim`, `ssh-sim`.
- `scripts/run-e2e-docker.sh` — Runs Playwright E2E inside Docker attached to `netwerk_default`.

## Build & Test Commands

### Backend (.NET 10)
```powershell
dotnet build Netwerk.sln
dotnet test Netwerk.sln
```
Pass `-p:SkipVersionIncrement=true` to avoid bumping `version.txt` during repeated local builds.

### Frontend (Preact + Vite + Tailwind)
```powershell
cd src/Netwerk.Dashboard
npm install
npm run build:js
npm run build:css
npm run test
```

### Docker Test Stack & E2E
```bash
docker compose -f docker-compose.yml -f docker-compose.test.yml up -d
bash scripts/run-e2e-docker.sh
```
- App: `http://localhost:5000/ntwk/`
- User Proxy (`users,viewers`): `http://localhost:5001/ntwk/`
- Admin Proxy (`admins,users,viewers`): `http://localhost:5002/ntwk/`

## Key Gotchas
- **Database-first**: `netwerk.json` only stores bootstrap/infra config. Devices, encrypted credentials (`data/keys`), VLANs, and synthetic tests live in SQLite under `data/`.
- **Anti-spoofing**: `Remote-User` / `Remote-Groups` headers are stripped unless the connecting IP matches `server.auth.trustedProxies`.
- **Playwright version**: `@playwright/test` in `src/Netwerk.Dashboard/package.json` MUST be pinned to an exact version matching `scripts/run-e2e-docker.sh` (no `^`).
- **Docker network**: Never use `--network host` for Playwright E2E; attach to `netwerk_default`.
