# Netwerk — Product Vision, Goals & Market Positioning

> **Role:** Product Management Specification  
> **Scope:** v1 (Read-Only Visibility, Diagnostics & Backup) through v2/v3 Roadmap  
> **Related Docs:** [Use Cases & User Journeys](use-cases.md) · [Technical Architecture Checklist](techoutline.md)

---

## 1. Executive Summary & Problem Statement

Managing a small-to-medium or prosumer network—especially one anchored by **MikroTik RouterOS** alongside switches, access points, and Linux hosts from other vendors—currently forces operators into an uncomfortable choice:

1. **Assemble a fragmented enterprise stack:** Combine **NetBox** (inventory/IPAM) + **LibreNMS** or **Checkmk** (SNMP monitoring) + **Oxidized** (config backups/diffs) + **SmokePing / Uptime Kuma** (synthetic tests) + **Grafana** (dashboards). This delivers deep capability, but carries heavy operational overhead, inconsistent UX, duplicated device inventories, and brittle glue scripts.
2. **Accept vendor lock-in or aging single-vendor tools:** **UniFi Network** delivers a polished single-pane UX but locks you into Ubiquiti hardware. **MikroTik The Dude** is MikroTik-native but feels dated, lacks modern web-first RBAC/SSO, has no structured cross-device VLAN matrix, and does not provide modern config-diff workflows.

**Netwerk** bridges this gap: a **lightweight, self-hosted, single-pane-of-glass WebGUI** for **discovering, monitoring, testing, auditing VLANs, backing up configurations, and alerting** across multi-vendor networks—with **first-class MikroTik RouterOS support** out of the box and clean abstractions for multi-vendor expansion.

---

## 2. Target Personas & RBAC Mapping

Netwerk's user personas map directly to its reverse-proxy group-based RBAC (`admins`, `operators`, `viewers`), ensuring security boundaries match real operational roles:

| Persona | Typical Environment | Primary Pain Points | RBAC Role (`DashboardAuth`) |
| :--- | :--- | :--- | :--- |
| **Network Architect / Lead Admin** | SMB IT lead, advanced homelab/prosumer, MSP engineer | Managing devices across CLI/WinBox/WebFig, tracking VLAN consistency across trunks, protecting credentials, preventing unreviewed config drift | `admins` (`canManageInventory`, `canEditConfig`, `canWriteDevice`, `canUseTerminal`) |
| **Network / NOC Operator** | On-call engineer, site technician, helpdesk L2 | Triaging outages quickly, running ping/traceroute/DNS/SSH-ping checks from the right vantage point, acknowledging alarms, triggering pre-change backups | `operators` (`canRunTests`, `canBackupConfig`, `canAckAlarm`, `canEditDashboard`) |
| **Stakeholder / Auditor** | IT manager, security auditor, junior support | Checking fleet uptime, reviewing VLAN segmentation, inspecting config history and audit trails without risk of mutating anything | `viewers` (`canView` — strict read-only) |

---

## 3. Product Goals & Non-Goals

### 3.1 Core Product Goals (v1)

1. **Zero-Friction Time-to-Value (Database-First Operations)**
   - Users should deploy via a single `docker compose up`, sign in, run a CIDR subnet discovery scan, attach a credential profile, and see live interfaces, VLANs, neighbors, and metrics in **under 10 minutes**—without hand-editing YAML/JSON files for every device.
2. **Unified Network Visibility Across 5 Core Pillars**
   - Consolidate **Device Health**, **Cross-Device 802.1Q VLAN Matrix**, **LLDP/CDP Topology**, **Config Backups & Side-by-Side Diffs**, and **On-Demand + Scheduled Synthetic Diagnostics** under one cohesive dark-mode SPA.
3. **MikroTik-First, Multi-Vendor-Native**
   - Deliver deep MikroTik RouterOS visibility (bridge VLANs, PVIDs, `/export terse` backups, router-originated `/ping`) while relying on open standards (ICMP, SNMPv2c/v3, IF-MIB, Q-BRIDGE-MIB, LLDP-MIB, SSH) so Cisco, Juniper, HP/Aruba, UniFi, and Linux hosts work seamlessly.
4. **Proactive Fault & Drift Detection**
   - Detect silent failures before users complain via built-in alarm rules (device unreachable, interface down, high CPU/temperature, failed synthetic check, unexpected config drift) with a clean `ACTIVE_UNACK → ACTIVE_ACK → CLEARED` workflow pushed in real time via SSE.
5. **Security & Auditability by Default**
   - Encrypt all device credentials at rest (ASP.NET Core DataProtection keys), enforce anti-spoofing CIDR validation for reverse-proxy SSO headers (Authelia/Authentik/Nginx), and record an immutable audit trail for every operational action—laying the groundwork for safe v2 write-back.
6. **Lightweight, Offline-Capable Footprint**
   - Run cleanly on modest hardware (Raspberry Pi / mini-PC / small VM) using SQLite (WAL) for operational state, optional InfluxDB 2.x for time-series history, and vendored static frontend assets with zero runtime CDN dependencies.

### 3.2 Explicit Non-Goals (to Prevent Scope Creep)

- **Not a full DCIM / Rack-Elevation / Cable-Plant tool** (like NetBox). Netwerk tracks logical topology and device inventory, not physical rack units, power feeds, or patch-panel inventories.
- **Not a full SIEM or Log Aggregation platform** (like Graylog/ELK). Netwerk provides an internal operational log viewer and audit log, not high-volume firewall syslog ingestion.
- **Not a general-purpose Server/APM/Application Monitor** (like Checkmk/Datadog). Focus stays sharply on network infrastructure, reachability, and L2/L3 health.
- **No unguarded device mutations in v1.** v1 is intentionally read-only toward managed network gear (backups and diagnostics only); write-back is gated behind v2 with explicit RBAC, dry-run/diff previews, and audit logging.

---

## 4. Alignment with Industry Standards

Netwerk's architecture and feature set are aligned with established telecommunications and IETF/IEEE network management standards:

### 4.1 FCAPS Framework (ISO/IEC 7498-4)

| FCAPS Pillar | Industry Standard Practice | Netwerk Coverage |
| :--- | :--- | :--- |
| **F — Fault Management** | Real-time detection, deduplication, severity classification, alarm lifecycle, root-cause isolation | **v1:** `AlarmStore` (`ACTIVE_UNACK → ACTIVE_ACK → CLEARED`), deduplication by `(originator, type)`, SSE live push, host + router-originated diagnostics. **v2:** Webhook/Email/Slack/Telegram routing. |
| **C — Configuration Management** | Automated backups, version history, diffing, drift detection, transactional change control | **v1:** Scheduled & on-demand `/export` backups, SHA-256 deduplication, side-by-side diff, config-drift alarms. **v2:** Controlled write-back (`INetworkDeviceWriter`) & config restore. |
| **A — Accounting Management** | Resource & utilization tracking per interface/site for capacity planning | **v1:** Interface octet/error counters (`ifTable`/`ifXTable`) persisted to InfluxDB 2.x for throughput trending. **v3:** NetFlow/IPFIX/sFlow summary views. |
| **P — Performance Management** | Continuous KPI trending (CPU, RAM, temp, RTT, packet loss) + proactive synthetic probes | **v1:** SNMP/SSH resource polling + InfluxDB charts + scheduled synthetic checks (`ping`, `traceroute`, `tcp`, `dns`, `ssh-ping`) with latency thresholds. |
| **S — Security Management** | Encrypted credential storage, least-privilege RBAC, AAA/SSO integration, immutable audit logs | **v1:** DataProtection-encrypted `CredentialProfile`, SNMPv3 auth/priv support, trusted-proxy anti-spoofing, group RBAC (`admins`/`operators`/`viewers`), `AuditLogStore`. |

### 4.2 Protocol & MIB Standards

| Standard | Reference | Role in Netwerk |
| :--- | :--- | :--- |
| **SNMPv2c / SNMPv3** | RFC 3411–3418 | Vendor-neutral telemetry polling; SNMPv3 recommended for authenticated + encrypted polling |
| **IF-MIB / HOST-RESOURCES-MIB** | RFC 2863 / RFC 2790 | Interface status, speed, MAC, traffic/error counters, CPU & memory utilization |
| **IEEE 802.1Q / Q-BRIDGE-MIB** | IEEE 802.1Q / RFC 4363 | Cross-device VLAN IDs, PVIDs, access/trunk/hybrid port memberships |
| **LLDP (IEEE 802.1AB)** & **CDP** | IEEE 802.1AB | Automated Layer 2 neighbor discovery for topology graph generation |
| **SSHv2** | RFC 4251–4254 | Secure CLI polling, MikroTik `/export terse` config backups, and router-originated `/ping` |
| **MikroTik RouterOS REST API** | RouterOS v7+ | **v2:** Structured JSON telemetry & transactional write-back without CLI screen-scraping |
| **NETCONF / RESTCONF + YANG** | RFC 6241 / RFC 8040 | **v3:** Vendor-neutral model-driven configuration management |

---

## 5. Competitive Landscape & Best-Practice Benchmarks

Rather than reinventing wheels, Netwerk intentionally borrows proven UX and operational patterns from best-in-class tools while combining them into a single cohesive workflow:

| Solution | Category | What It Does Great (Patterns to Adopt) | Where It Falls Short for Netwerk's Audience |
| :--- | :--- | :--- | :--- |
| **LibreNMS** | Open-Source NMS | Zero-config SNMP auto-discovery, rich MikroTik MIB support, clean interface traffic graphs, LLDP maps | Heavy LAMP/RRD stack; no built-in config diffing (needs Oxidized); weak synthetic testing; dated PHP UI |
| **NetBox** | DCIM / IPAM Source of Truth | Gold-standard data modeling for sites, devices, interfaces, VLANs, and IP prefixes | Passive documentation only—does not poll devices, run diagnostics, back up configs, or raise alarms |
| **Oxidized** | Config Backup | Automated multi-vendor config export, deduplicated revisions, instant diffs for drift/rollback | Single-purpose CLI/daemon tool; no monitoring, topology, VLAN matrix, or alerting UI |
| **Checkmk / Zabbix** | Enterprise Infrastructure Monitoring | Powerful rule-based alerting, scalable polling, deep host & service checks | Steep learning curve; overkill for pure network ops; lacks native cross-device VLAN matrix & config backup/diff |
| **MikroTik The Dude** | Vendor-Specific NMS | Native RouterOS integration, visual network map, quick ping/service probes | Legacy desktop/WinBox-centric UX; no modern web RBAC/SSO; no config diffing; MikroTik-centric |
| **UniFi Network** | Vendor-Locked Controller | Best-in-class modern dark UI, intuitive topology, port/VLAN overview, low friction | Strictly locked to Ubiquiti hardware; unusable in MikroTik or multi-vendor networks |
| **Uptime Kuma / SmokePing** | Synthetic & Latency Probing | Clean synthetic check UX (ping, TCP, DNS) and intuitive latency/packet-loss visualization | No device inventory, SNMP interface metrics, VLANs, topology, or config backups |

### Netwerk's Positioning Summary
> **"UniFi's clarity + LibreNMS's SNMP/LLDP awareness + Oxidized's config diffing + SmokePing's synthetic checks—built MikroTik-first, multi-vendor-ready, in one lightweight self-hosted container."**

---

## 6. Product Success Metrics (KPIs)

| Metric | Target (v1) | How It Is Measured |
| :--- | :--- | :--- |
| **Time to First Monitored Fleet** | < 10 minutes from `docker compose up` to 5+ devices polled | Onboarding walkthrough / E2E benchmark |
| **Config Backup Coverage** | 100% of SSH-capable devices backed up on schedule with zero duplicate revisions | `ConfigBackupStore` SHA-256 deduplication ratio & schedule compliance |
| **Fault Detection Latency** | < 60 seconds from outage/failure to live SSE alarm in UI | Poll interval (default 30s) + test scheduler tick (10s) |
| **VLAN Audit Time** | < 30 seconds to verify a VLAN's tagged/untagged path across all switches | Cross-device VLAN matrix filter vs. manual per-device CLI checks |
| **UI & API Reliability** | 100% green backend xUnit + frontend Vitest + Docker Playwright E2E across all 11 pages | CI / `run-e2e-docker.sh` |
| **Resource Footprint** | < 250 MB RAM idle for `Netwerk` container monitoring 50 devices | Docker container stats |

---

## 7. Phased Product Roadmap

### Phase 1 — v1: Complete Read-Only Visibility, Diagnostics & Backups *(Current Milestone)*
- Database-first device & encrypted credential management (`InventoryStore` + DataProtection).
- CIDR subnet discovery (`NetworkScanService`).
- Multi-vendor polling (`PingIcmpDriver`, `SnmpDriver` v2c/v3, `SshCliDriver` with `MikroTikRouterOsCliProfile` & `generic-posix`).
- Cross-device 802.1Q VLAN matrix (`vlans.tsx`) and LLDP/CDP + manual topology graph (`topology.tsx`).
- Scheduled & on-demand config backups with SHA-256 deduplication, side-by-side diff, and config-drift alarms (`backups.tsx`).
- Host-originated (`ping`, `traceroute`, `tcp`, `dns`) and router-originated (`ssh-ping`) on-demand & scheduled synthetic tests (`tests.tsx`).
- Real-time SSE alarm workflow (`alarms.tsx`), customizable GridStack dashboards (`dashboards.tsx`), InfluxDB 2.x telemetry charts, live logs (`logs.tsx`), and system heartbeat (`heartbeat.tsx`).
- Reverse-proxy SSO anti-spoofing, group RBAC, and `AuditLogStore`.

### Phase 2 — v2: Controlled Write-Back, RouterOS REST API & External Alerting
- **MikroTik RouterOS v7 REST API Driver** (`MikroTikRestDriver`) for structured JSON polling and reliable transactional mutations.
- **Controlled Device Write-Back** (`INetworkDeviceWriter`): port admin enable/disable, PoE power-cycle, access/trunk VLAN assignment, controlled reboot, and config restore—always paired with RBAC (`canWriteDevice`), pre-change backup, and `AuditLogStore`.
- **External Alert Notifiers:** Webhook (generic JSON), Slack, Discord, Microsoft Teams, Telegram, and SMTP email with severity/quiet-hours routing.
- **Web SSH Terminal** (`modules.terminal`): audited, admin-only live WebSocket console to managed devices.

### Phase 3 — v3: Network Automation, Compliance & Deep Telemetry
- **IPAM & MAC/ARP Tracking:** Subnet utilization view, rogue/new MAC detection, and IP-to-switch-port locator.
- **Configuration Compliance Rules:** Golden-config templates & automated policy checks (e.g., flag devices with SNMPv2c enabled, outdated RouterOS firmware, or unpruned VLANs).
- **Modern Model-Driven Drivers:** NETCONF/RESTCONF (RFC 6241/8040) and additional vendor profiles (Cisco IOS-XE, Aruba/HPE, Juniper Junos, UniFi/EdgeOS).
- **Flow Telemetry:** Optional NetFlow/IPFIX/sFlow top-talker summaries.
