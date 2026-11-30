# Netwerk — Use Cases & Operational User Journeys

> **Role:** Product Management — Functional Use Case Catalog  
> **Scope:** All individual use cases across v1 (implemented) and v2 (planned)  
> **Related Docs:** [Product Vision & Goals](product-vision.md) · [Technical Architecture Checklist](techoutline.md)

---

## 1. Use Case Overview & Traceability Matrix

| ID | Use Case | Release | Primary Persona | FCAPS Pillar | UI Page(s) | Core Backend Components |
| :--- | :--- | :---: | :--- | :--- | :--- | :--- |
| **UC-01** | Subnet Discovery & Device Onboarding | `v1` | Admin | Configuration | `Config`, `Devices` | `NetworkScanService`, `InventoryStore` |
| **UC-02** | Secure Credential Management & Multi-Protocol Polling | `v1` | Admin | Security / Perf | `Config`, `Devices` | `DataProtectionSecretProtector`, `DeviceDriverFactory` |
| **UC-03** | Fleet Health Monitoring & Interface Inspection | `v1` | Operator / Viewer | Performance | `Home`, `Devices` | `DashboardDataService`, `TelemetryStore` |
| **UC-04** | Cross-Device 802.1Q VLAN Auditing | `v1` | Admin / Operator | Configuration | `VLANs` | `VlanAndTopologyService`, `SnmpDriver`, `SshCliDriver` |
| **UC-05** | L2/L3 Network Topology Mapping | `v1` | Operator / Viewer | Configuration | `Topology` | `VlanAndTopologyService`, `InventoryStore` |
| **UC-06** | Automated Config Backup, Diff & Drift Detection | `v1` | Admin / Operator | Configuration | `Backups`, `Alarms` | `BackupAndHeartbeatService`, `ConfigBackupStore` |
| **UC-07** | On-Demand Network Diagnostics (Host & Router) | `v1` | Operator | Fault | `Tests` | `TestRunnerService`, `HostDiagnosticRunner`, `SshCliDriver` |
| **UC-08** | Scheduled Synthetic Monitoring & SLA Trending | `v1` | Admin / Operator | Performance / Fault | `Tests`, `Alarms` | `TestRunnerService`, `TestStore`, `TelemetryStore` |
| **UC-09** | Real-Time Alarm Lifecycle & Incident Triage | `v1` | Operator | Fault | `Alarms`, `Home` | `AlarmStore`, SSE (`/ntwk/api/sse`) |
| **UC-10** | Customizable NOC Dashboards | `v1` | Operator / Viewer | Performance | `Dashboards` | `DashboardStore` |
| **UC-11** | Delegated RBAC, Proxy Anti-Spoofing & Audit Trail | `v1` | Admin / Auditor | Security | `Config`, `Logs` | `DashboardAuth`, `AuditLogStore` |
| **UC-12** | Platform Self-Monitoring & Operational Logs | `v1` | Admin / Operator | Fault / Perf | `Heartbeat`, `Logs` | `BackupAndHeartbeatService`, `LogBuffer` |
| **UC-13** | Controlled Device Write-Back & Config Restore | `v2` | Admin | Configuration | `Devices`, `VLANs`, `Backups` | `INetworkDeviceWriter`, `MikroTikRestDriver`, `AuditLogStore` |
| **UC-14** | External Alert Routing & Live Web Terminal | `v2` | Admin / Operator | Fault / Security | `Alarms`, `Terminal` | Notifier plugins, WebSockets + SSH |

---

## 2. Detailed Use Cases (`v1` — Current Scope)

---

### UC-01: Automated Subnet Discovery & Guided Device Onboarding
- **Release:** `v1`
- **Primary Actor:** Network Architect / Admin (`canManageInventory`)
- **Goal:** Rapidly discover active hosts on one or more local subnets and onboard them into Netwerk's inventory without manual IP-by-IP data entry.
- **Preconditions:** Netwerk host has L3 reachability to the target CIDR subnet; `modules.discovery` is enabled.
- **Main Flow:**
  1. Admin opens **Config → Network Discovery** and enters a CIDR range (e.g., `192.168.88.0/24`).
  2. `NetworkScanService` probes the subnet (ICMP / TCP / SNMP) and returns a list of responsive hosts with detected open ports, sysDescr/vendor hints, and whether each IP is already managed.
  3. Admin selects unmanaged hosts, assigns a `CredentialProfile`, `DriverType` (`ping`, `snmp`, `ssh`, or `snmp+ssh`), `VendorProfile` (`mikrotik-routeros` or `generic-posix`), site, and tags.
  4. Admin saves; devices are persisted in `InventoryStore` (SQLite) and immediately scheduled for polling.
- **Edge Cases & Failure Modes:**
  - Invalid or overly broad CIDR (e.g., `/8`) is rejected with a clear validation error to prevent accidental network flooding.
  - Hosts blocking ICMP but responding on TCP/22 or UDP/161 are still surfaced accurately.
- **Industry Benchmark:** LibreNMS auto-discovery & NetAlertX subnet onboarding, simplified into a single modal workflow.

---

### UC-02: Secure Credential Lifecycle & Multi-Protocol Polling
- **Release:** `v1`
- **Primary Actor:** Network Architect / Admin (`canEditConfig`, `canManageInventory`)
- **Goal:** Store reusable SNMPv2c, SNMPv3, and SSH credentials securely once and bind them to many devices without ever exposing plaintext secrets in `netwerk.json` or API responses.
- **Preconditions:** DataProtection key directory (`data/keys`) is writable and persistent across container restarts.
- **Main Flow:**
  1. Admin creates a `CredentialProfile` (e.g., *"Core MikroTik SNMPv3+SSH"*) with SNMPv3 auth/priv passwords and SSH username/password or PEM private key.
  2. Backend encrypts all secret fields via `DataProtectionSecretProtector` before storing in SQLite; API responses return masked/redacted secret indicators.
  3. Admin attaches the profile to devices; `DeviceDriverFactory` polls each device using the configured protocol combination (`SnmpDriver`, `SshCliDriver`, `PingIcmpDriver`).
  4. When credentials rotate, Admin updates the single `CredentialProfile` and all bound devices adopt the new credentials on the next poll cycle.
- **Edge Cases & Failure Modes:**
  - Authentication failures surface clearly on the device card and in `LogBuffer` without leaking secret material in logs.
  - Missing `data/keys` persistence is warned about in documentation and health checks.
- **Industry Standard:** RFC 3414 (SNMPv3 USM) & RFC 4252 (SSH public-key/password auth) with encrypted-at-rest secret management.

---

### UC-03: Fleet Health Monitoring & Interface Inspection
- **Release:** `v1`
- **Primary Actor:** Network Operator / Viewer (`canView`)
- **Goal:** Maintain continuous situational awareness of device reachability, hardware health (CPU, RAM, temperature, uptime, firmware), and per-port link/traffic/error state.
- **Preconditions:** Devices are onboarded and enabled; InfluxDB 2.x is optionally running for historical charts.
- **Main Flow:**
  1. User opens **Home** for an executive summary: online/offline device counts, active alarms, synthetic test pass rate, and recent config changes.
  2. User opens **Devices**, filters by site, tag, driver, or search string, and clicks a device to open its detail view.
  3. Detail view displays system metadata (`model`, `firmwareVersion`, `uptime`, `sysDescr`), live resource gauges (`CPU`, `RAM`, `Temp`), historical InfluxDB charts, and the full interface table (`adminStatus`, `operStatus`, `speedMbps`, `MAC`, `in/out octets`, `in/out errors`, `PVID`, tagged/untagged VLANs).
  4. Live updates stream automatically via SSE (`/ntwk/api/sse`) without manual page refreshes.
- **Edge Cases & Failure Modes:**
  - If InfluxDB is temporarily offline, real-time polling and UI remain fully operational (`TelemetryStore` buffers and retries non-blockingly).
  - Devices using `PingIcmpDriver` gracefully hide unsupported SNMP/interface panels based on `DriverCapabilities`.
- **Industry Benchmark:** LibreNMS device/port view + UniFi's scannable dark-mode status cards.

---

### UC-04: Cross-Device 802.1Q VLAN Auditing & Trunk/PVID Verification
- **Release:** `v1`
- **Primary Actor:** Network Architect / Operator (`canView`)
- **Goal:** Verify end-to-end VLAN consistency across routers and switches in seconds—catching missing trunk tags, mismatched PVIDs, or unintended access-port assignments.
- **Preconditions:** Managed switches/routers are polled via SNMP (`Q-BRIDGE-MIB`) and/or SSH (`MikroTikRouterOsCliProfile` bridge VLAN/port tables).
- **Main Flow:**
  1. User opens **VLANs** to view the aggregated cross-device VLAN matrix built by `VlanAndTopologyService`.
  2. User filters by VLAN ID (e.g., `VLAN 20 — IoT` or `VLAN 100 — Mgmt`) or by device name.
  3. The matrix displays every device and port carrying that VLAN, clearly distinguishing **PVID / Untagged (Access)** vs. **Tagged (Trunk)** vs. **Hybrid** memberships.
  4. Operator immediately spots if an uplink trunk port on an intermediate switch is missing the tag for VLAN 20.
- **Edge Cases & Failure Modes:**
  - Heterogeneous environments (e.g., MikroTik RouterOS bridge VLAN filtering + generic SNMP Q-BRIDGE-MIB switch) are normalized into a single `PortVlanMembership` schema.
- **Industry Standard:** IEEE 802.1Q / RFC 4363 (`Q-BRIDGE-MIB`).

---

### UC-05: L2/L3 Network Topology Mapping (Auto + Manual)
- **Release:** `v1`
- **Primary Actor:** Network Operator / Viewer (`canView`) / Admin (`canManageInventory` for manual links)
- **Goal:** Visualize how devices interconnect across the network to accelerate root-cause analysis (e.g., identifying a single upstream switch causing 5 downstream alerts).
- **Preconditions:** LLDP (IEEE 802.1AB) and/or CDP is enabled on managed devices, or manual links are defined.
- **Main Flow:**
  1. `SnmpDriver` / `SshCliDriver` collects LLDP/CDP neighbor tables (`NeighborLink`) during regular polling.
  2. `VlanAndTopologyService` merges discovered links with admin-defined `ManualTopologyLink` entries (useful for unmanaged media converters, ISP handoffs, or non-LLDP gear).
  3. User opens **Topology** to inspect the interactive network graph showing device health status badges and port-to-port link labels.
  4. Clicking a node highlights connected links and navigates directly to that device's detail panel.
- **Edge Cases & Failure Modes:**
  - Bidirectional LLDP advertisements (A→B and B→A) are deduplicated into a single clean visual edge.
  - Unknown/unmanaged LLDP neighbors (e.g., VoIP phones, ISP routers) can be surfaced distinctly without breaking graph layout.
- **Industry Standard:** IEEE 802.1AB (LLDP) & Cisco CDP.

---

### UC-06: Automated Configuration Backup, Deduplication & Drift Detection
- **Release:** `v1`
- **Primary Actor:** Network Architect / Operator (`canBackupConfig` for on-demand; automated scheduler for periodic)
- **Goal:** Guarantee recoverable configuration history for every SSH-managed router/switch and immediately detect unauthorized or unexpected configuration changes.
- **Preconditions:** Device has an SSH-capable driver (`SshCliDriver` with vendor profile such as `mikrotik-routeros` exporting `/export terse`).
- **Main Flow:**
  1. On schedule (`polling.backupIntervalMinutes`) or on-demand click in **Backups**, `BackupAndHeartbeatService` invokes `ExportRunningConfigAsync`.
  2. `ConfigBackupStore` computes the SHA-256 hash of the exported configuration (normalizing volatile header timestamps where applicable).
  3. If the hash matches the latest snapshot, no duplicate row is stored; if the hash differs, a new `ConfigSnapshot` is persisted and a **Config Drift** alarm is raised in `AlarmStore`.
  4. User selects any two revisions in **Backups** to inspect a **side-by-side diff** (`ConfigDiffLine`: added/removed/unchanged lines) showing exact lines modified.
- **Edge Cases & Failure Modes:**
  - SSH timeout or partial export fails safely without overwriting or corrupting prior snapshots, logging the failure and raising a backup-failure alarm.
- **Industry Benchmark:** Oxidized / RANCID automated config versioning & diffing, integrated directly into the NMS UI.

---

### UC-07: On-Demand Network Diagnostics (Host & Remote Router Vantage Points)
- **Release:** `v1`
- **Primary Actor:** Network Operator (`canRunTests`)
- **Goal:** Troubleshoot connectivity, routing, firewall, or DNS issues interactively from the WebGUI—including running diagnostics *from inside a remote MikroTik router* (not just the Netwerk server).
- **Preconditions:** `modules.tests` is enabled; operator has `canRunTests` permission.
- **Main Flow:**
  1. Operator opens **Tests → On-Demand Runner**.
  2. Operator selects test type (`ping`, `traceroute`, `tcp`, `dns`, or `ssh-ping`), source (`host` or a specific managed device ID), target IP/hostname, optional TCP port, and timeout.
  3. `TestRunnerService` dispatches to `HostDiagnosticRunner` (for host-originated checks) or `INetworkDiagnosticDriver` (for router-originated `/ping` via SSH).
  4. Results (pass/fail, RTT latency, packet loss %, summary, and expandable raw CLI output) display immediately and are logged in `AuditLogStore`.
- **Edge Cases & Failure Modes:**
  - Target input is strictly validated/sanitized before invoking CLI/SSH diagnostic commands to prevent command injection.
  - Concurrent diagnostic floods are bounded by timeouts and per-driver busy checks.
- **Industry Benchmark:** Looking-glass / MikroTik WinBox Ping & Traceroute tools, unified across sites with RBAC.

---

### UC-08: Scheduled Synthetic Monitoring & SLA Latency Trending
- **Release:** `v1`
- **Primary Actor:** Network Architect / Operator (`canRunTests`)
- **Goal:** Continuously validate critical network paths (WAN gateways, VPN tunnels, internal DNS resolvers, key application ports) and detect latency degradation or packet loss before users report slowness.
- **Preconditions:** Synthetic test definitions configured in **Tests** (`TestStore`).
- **Main Flow:**
  1. Admin/Operator creates a `NetworkTestDefinition` (e.g., *"Branch-to-HQ VPN SSH-Ping"*, interval `60s`, `maxLatencyMs: 45`).
  2. Background scheduler (`testSchedulerTickSeconds`) executes due tests automatically.
  3. Each `NetworkTestResult` is stored in `TestStore` (recent history) and pushed to `TelemetryStore` (InfluxDB 2.x) for long-term latency & packet-loss charts.
  4. If a test fails or breaches `maxLatencyMs`, `TestRunnerService` raises a deduplicated alarm in `AlarmStore`; when subsequent runs recover, the alarm automatically transitions to `CLEARED`.
- **Edge Cases & Failure Modes:**
  - Single-packet transient blips vs. sustained outages are visible in the recent execution history and latency sparklines.
- **Industry Benchmark:** SmokePing & Uptime Kuma synthetic probing, tightly coupled to device inventory and alarms.

---

### UC-09: Real-Time Alarm Lifecycle & Incident Triage
- **Release:** `v1`
- **Primary Actor:** Network Operator (`canAckAlarm`) / Viewer (`canView`)
- **Goal:** Provide a noise-free, deduplicated incident queue where active problems are immediately visible, assignable/acknowledgeable, and auto-clearing upon recovery.
- **Preconditions:** Built-in alarm rules are active (device down, interface down/flapping, high CPU `> 85%`, high temp `> 70°C`, failed synthetic test, config drift).
- **Main Flow:**
  1. When a fault occurs, `AlarmStore` upserts an alarm deduplicated by `(originator, type)` in state `ACTIVE_UNACK` and broadcasts an SSE event.
  2. Sidebar badge and **Alarms** page update immediately without page reload.
  3. Operator investigates, clicks **Acknowledge** (`ACTIVE_UNACK → ACTIVE_ACK`), recording `acknowledgedBy` (`Remote-User`) and `acknowledgedAt`.
  4. Once the underlying condition resolves (device comes back online, CPU drops, test passes), the alarm automatically transitions to `CLEARED` with `clearedAt` preserved for post-mortem review.
- **Edge Cases & Failure Modes:**
  - Repeated poll failures on an already-down device update `LastSeenAt` rather than spawning duplicate alarm rows (preventing alert fatigue).
- **Industry Standard:** ITU-T X.733 / FCAPS Fault Management alarm state machine.

---

### UC-10: Customizable NOC Dashboards
- **Release:** `v1`
- **Primary Actor:** Network Operator (`canEditDashboard`) / Viewer (`canView`)
- **Goal:** Allow teams to assemble tailored wallboard/NOC views (e.g., Executive Fleet KPIs, WAN Latency Wallboard, Core Switch Health) using drag-and-drop widgets.
- **Preconditions:** `modules.dashboards` is enabled.
- **Main Flow:**
  1. Operator opens **Dashboards**, enters edit mode, and adds/resizes/rearranges GridStack widgets (`kpi`, charts, alarm summary, test status).
  2. Operator saves the `DashboardLayout`, persisted via `DashboardStore` (`data/dashboards.json`).
  3. Viewers and NOC screens display the saved layout in read-only mode with live SSE/telemetry updates.
- **Edge Cases & Failure Modes:**
  - Users without `canEditDashboard` see clean read-only widgets with edit controls hidden (and API mutations blocked with `403`).
- **Industry Benchmark:** Grafana / Checkmk custom NOC views, simplified with zero query-language barrier.

---

### UC-11: Delegated Access Control, Anti-Spoofing & Audit Accountability
- **Release:** `v1`
- **Primary Actor:** Security-Conscious Admin / Auditor
- **Goal:** Integrate Netwerk cleanly behind an enterprise/homelab SSO reverse proxy (Authelia, Authentik, Traefik, Nginx) with strict role enforcement and full accountability.
- **Preconditions:** `server.rights.enabled: true` and `server.auth.trustedProxies` configured with reverse-proxy CIDRs.
- **Main Flow:**
  1. User authenticates at the reverse proxy, which forwards `Remote-User`, `Remote-Name`, `Remote-Email`, and `Remote-Groups`.
  2. `DashboardServer` middleware validates `RemoteIpAddress` against `TrustedProxies` (normalizing IPv4-mapped IPv6) and strips identity headers from any untrusted source.
  3. `DashboardAuth` resolves group memberships (`admins`, `operators`, `viewers`) and enforces route-level permissions via `ApiController` action filters (`403 Forbidden` on unauthorized calls).
  4. Sensitive actions (device CRUD, credential updates, manual backups, diagnostics, alarm acknowledgements) write an `AuditLogEntry` (`timestamp`, `actor`, `action`, `target`, `details`, `success`) to `AuditLogStore`.
- **Edge Cases & Failure Modes:**
  - Direct access bypassing the reverse proxy cannot spoof `Remote-Groups: admins`.
  - Local single-user homelab deployments can set `rights.enabled: false` for frictionless local-admin mode.
- **Industry Standard:** Zero-Trust ForwardAuth / NIST RBAC & Audit Logging.

---

### UC-12: Platform Self-Monitoring & Operational Logs
- **Release:** `v1`
- **Primary Actor:** Network Architect / Operator (`canView`)
- **Goal:** Ensure operators can trust the monitoring tool itself by inspecting poller health, storage status, uptime, and live diagnostic logs inside the UI.
- **Preconditions:** `modules.heartbeat` and `modules.logs` are enabled.
- **Main Flow:**
  1. User opens **Heartbeat** to verify Netwerk uptime, build version, active poll rates, SQLite store health, and InfluxDB connection/buffer status.
  2. If a device fails to poll or a backup errors out, user opens **Logs** to inspect the live dual-ring `LogBuffer` filtered by severity (`Debug`, `Info`, `Warning`, `Error`).
- **Edge Cases & Failure Modes:**
  - High-volume `Debug` messages live in a separate ring buffer so they never evict critical `Warning`/`Error` operational logs.

---

## 3. Planned Use Cases (`v2` Roadmap)

---

### UC-13: Controlled Device Write-Back & Configuration Restore `[v2]`
- **Release:** `v2` *(interfaces, RBAC `canWriteDevice`, and `AuditLogStore` already scaffolded in v1)*
- **Primary Actor:** Network Architect / Admin (`canWriteDevice`)
- **Goal:** Execute common, high-frequency operational changes safely from the WebGUI without dropping to CLI/WinBox:
  - Toggle port admin state (`up` / `down`)
  - Power-cycle PoE on a stuck AP or camera
  - Assign access VLAN / PVID or add a tagged VLAN to a trunk port
  - Trigger a controlled device reboot
  - Restore a previous `ConfigSnapshot`
- **Safety Guardrails (Required for v2):**
  1. Strictly gated behind `canWriteDevice` (`admins` only).
  2. Automatic pre-change config backup snapshot before any mutation.
  3. Explicit confirmation dialog showing target device, interface, and exact change diff.
  4. Full `AuditLogStore` record (actor, timestamp, operation, before/after state, result).
  5. Prefer structured transactional APIs (`MikroTikRestDriver` for RouterOS v7+) over raw CLI scraping.

---

### UC-14: External Alert Routing & Live Web Terminal `[v2]`
- **Release:** `v2` *(WebSocket middleware & `modules.terminal` flag already scaffolded in v1)*
- **Primary Actor:** Network Admin / On-Call Operator
- **Goal:**
  1. **External Alerting:** Route `ACTIVE_UNACK` and `CLEARED` alarm transitions to external channels (Webhook, Slack, Discord, Telegram, Email) with severity filtering and deduplication/cooldown windows so on-call engineers don't need to keep the browser open.
  2. **Live Web Terminal:** Open an admin-only, audited WebSocket SSH session directly from a device's detail page when deep CLI troubleshooting is required, without exposing SSH ports directly to user workstations.
