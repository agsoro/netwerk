# Netwerk

**Netwerk** is a lightweight, self-hosted network operations, discovery, and topology platform built with **.NET 10** and **Preact + Tailwind CSS**.

It provides unified visibility across routers, switches, firewalls, access points, and hypervisors—combining live telemetry, 802.1Q VLAN mapping, interactive topology diagrams, versioned configuration backups, firmware tracking, synthetic SLA checks, and real-time alerting in a single binary or container.

---

## Features

- **Inventory & Hierarchy:** Organize devices by typed locations (Site, Rack, Room, Datacenter, Proxmox Cluster, Cloud) with drill-down from Location → Device → Bridge → Interface (MAC) → VLAN → Subnet / IP.
- **Discovery & Onboarding:** Parallel CIDR subnet scanner and scheduled RFC 1918 auto-crawl probing ICMP, SSH, SNMP v2c, MikroTik WinBox, OPNsense HTTPS, and Proxmox VE APIs.
- **Interactive Topology:** Location-grouped L2/L3 network map and hierarchy tree with VLAN filtering, link tagging/mismatch indicators, drag-and-drop layout persistence, and manual link overrides.
- **VLANs & IP Networks:** 802.1Q VLAN port membership matrix (tagged/untagged, PVID, frame types, ingress filtering) and auto-detected IPv4/IPv6 subnets with active host/ARP correlation.
- **Firmware & Updates:** Fleet-wide firmware inventory, pending OS/package updates (OPNsense, Proxmox VE, MikroTik RouterOS), reboot-required tracking, and same-model version drift detection.
- **Config Backups & Diffs:** Scheduled and on-demand OS and Proxmox VM/LXC configuration snapshots stored in SQLite with SHA-256 deduplication and side-by-side revision diffs.
- **Diagnostics & Synthetic Tests:** On-demand ICMP ping, traceroute, TCP port probe, DNS lookup, and remote MikroTik SSH `/ping`, plus scheduled SLA checks with latency thresholds.
- **Alarms, Logs & Live Updates:** Real-time Server-Sent Events (SSE) push updates, active/historical alarm acknowledgment, live log streaming, and operational heartbeat monitoring.
- **Security & RBAC:** Encrypted credential profiles (SQLite + ASP.NET Core DataProtection), reverse-proxy authentication (`Remote-User` / `Remote-Groups` with anti-spoofing trusted proxy validation), and full audit trail.

---

## Supported Devices & Protocols

| Platform / Type | Protocols | Highlights |
| :--- | :--- | :--- |
| **MikroTik RouterOS** | SNMP v2c/v3 + SSH | Interfaces, bridges, 802.1Q VLANs, MNDP/LLDP neighbors, ARP, `/export` backups, firmware status, remote `/ping` |
| **OPNsense** | REST API (HTTPS) | Gateways, PF states, interfaces, DHCP leases, firmware/package updates, reboot status, config backups |
| **Proxmox VE** | REST API (HTTPS :8006) | Cluster/node health, QEMU VMs & LXC containers, bridges, VLANs, storage, APT updates, VM/LXC config backups |
| **Netgear Switches** | SNMP v2c/v3 | Port status, speeds, 802.1Q VLANs, LLDP/FDB discovery |
| **Zyxel Access Points** | SNMP / HTTP(S) / ICMP | Model fingerprinting, Wi-Fi clients, SSIDs |
| **AVM FRITZ!Box** | HTTP(S) XML / ICMP | Model & FRITZ!OS version detection |
| **Generic SNMP / Linux / Hosts** | SNMP, SSH, ICMP | Reachability, latency, CPU/memory/temp, interfaces, IP tables |

See [docs/devices-and-credentials.md](docs/devices-and-credentials.md) for detailed credential and permission requirements per vendor.

---

## Project Structure

```text
src/
  Netwerk.Core/         # Shared domain models, configuration, DTOs, logging
  Netwerk.Drivers/      # SNMP, SSH CLI, OPNsense API, Proxmox API, ICMP, scanner, diagnostics
  Netwerk.Storage/      # SQLite (WAL) stores (inventory, alarms, backups, tests, audit) & InfluxDB telemetry
  Netwerk.Dashboard/    # ASP.NET Core API, Razor host, SSE hub, and Preact/TypeScript/Tailwind SPA
  Netwerk.Host/         # Executable entrypoint, periodic schedulers, and Dockerfile
tests/
  Netwerk.Core.Tests/
  Netwerk.Drivers.Tests/
  Netwerk.Storage.Tests/
  Netwerk.Dashboard.Tests/
docs/                   # Vision, use cases, architecture, and device setup guides
scripts/                # Docker E2E test runner
```

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js 20+](https://nodejs.org/) (for building the Preact/Tailwind frontend)
- Optional: [Docker & Docker Compose](https://docs.docker.com/compose/) (for containerized deployment and InfluxDB)

### Run Locally

1. **Create a configuration file:**
   ```bash
   cp netwerk.example.json netwerk.json
   ```

2. **Build the frontend assets:**
   ```bash
   cd src/Netwerk.Dashboard
   npm ci
   npm run build:js
   npm run build:css
   cd ../..
   ```

3. **Run the host:**
   ```bash
   dotnet run --project src/Netwerk.Host/Netwerk.Host.csproj
   ```

4. Open **http://localhost:5000/ntwk/** in your browser.

### Run with Docker Compose

Build the frontend assets first (if not already built), copy `netwerk.example.json` to `netwerk.json`, and start Netwerk + InfluxDB:

```bash
cp netwerk.example.json netwerk.json
docker compose up -d --build
```

> **Linux / Docker Note:** ICMP ping and TTL-based traceroute require `CAP_NET_RAW` (or `iputils-ping` for basic ping) on Linux. When running in Docker and scanning your host LAN with Auto-Crawl, consider adding `cap_add: [NET_RAW]` and/or `network_mode: host`.

---

## Configuration

Netwerk resolves configuration in the following order:
1. First CLI argument (`dotnet Netwerk.dll /path/to/netwerk.json`)
2. `NETWERK_CONFIG` environment variable
3. `netwerk.json` in the application or working directory (falls back to defaults if absent)

Key sections in [`netwerk.example.json`](netwerk.example.json):
- `server`: Listen `port` (default `5000`), `basePath` (default `/ntwk`), `dataDirectory`, `auth.trustedProxies`, and `rights` (RBAC group mappings).
- `modules`: Feature flags to enable/disable individual UI modules.
- `polling`: Default poll interval, ICMP interval, backup cadence, auto-crawl schedule, and CPU/temperature alarm thresholds.
- `influxDb`: Optional InfluxDB 2.x time-series metrics sink.

---

## Development & Testing

### Backend Unit & Integration Tests
```bash
dotnet test Netwerk.sln
```

### Frontend Unit Tests & Watch Mode
```bash
cd src/Netwerk.Dashboard
npm test              # Vitest unit tests
npm run dev:js        # Vite dev server
npm run watch:css     # Tailwind CSS watcher
```

### End-to-End Tests (Docker + Playwright)
```bash
docker compose -f docker-compose.yml -f docker-compose.test.yml up -d --build
./scripts/run-e2e-docker.sh
```

---

## Documentation

- [Documentation Index](docs/README.md)
- [Supported Devices & Credential Setup](docs/devices-and-credentials.md)
- [Product Vision & Roadmap](docs/product-vision.md)
- [Use Cases & Operational Journeys](docs/use-cases.md)
- [Technical Architecture Checklist](docs/techoutline.md)

---

## License

Licensed under the [MIT License](LICENSE).
