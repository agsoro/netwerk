# Supported Devices, Credential Setup & What to Expect

Netwerk supports multi-vendor routers, switches, firewalls, hypervisors, access points, and regular network hosts. This guide explains how to prepare each device type, how to configure its **Credential Profile** in Netwerk (`/ntwk/config` → **Credentials**), and what telemetry, topology, VLAN, backup, and alarm features you can expect.

> **Security Note:** All passwords, SNMP communities/passphrases, API secrets, and SSH private keys are encrypted at rest in SQLite using ASP.NET Core Data Protection. Netwerk v1 operates in **read-only** monitoring and backup mode — least-privilege / read-only accounts are strongly recommended on every device.

---

## Quick Reference Matrix

| Device Type | Recommended Driver | Vendor Profile | Default Ports | Credential Protocol | Auto-Detected? | Config Backup | Key Insights |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **MikroTik RouterOS** | `snmp+ssh` (or `snmp` / `ssh`) | `mikrotik-routeros` | UDP `161`, TCP `22` | `snmp+ssh` | Yes (WinBox `8291` / SNMP `sysDescr`) | Yes (`/export`) | Interfaces, bridge VLANs + port filter rules (`frame-types`, `ingress-filtering`), LLDP/MNDP neighbors, FDB, ARP, IPs, PoE |
| **OPNsense Firewall** | `opnsense-api` | `opnsense` | TCP `443` (or `8443`) | `opnsense-api` | Yes (HTTPS `443`/`8443` fingerprint or SNMP) | Yes (`config.xml`) | Gateways + `gateway_down` alarm, pf states, CPU/Mem/Temp, interfaces, named VLANs, ARP, IPs |
| **Proxmox VE** | `proxmox-api` | `proxmox` | TCP `8006` | `proxmox-api` | Yes (HTTPS `8006` fingerprint) | Yes (Node network config) | Running VMs & LXCs, Storage usage, CPU/Mem/Uptime, Linux bridges (`vmbr*`), VLANs, IPs |
| **Netgear Switches** | `snmp+ssh` (or `snmp`) | `netgear` | UDP `161`, TCP `22` | `snmp+ssh` or `snmpv2c` | Yes (SNMP `NETGEAR` / `ProSAFE` or hostname) | Yes (`show running-config`) | Interfaces, Q-BRIDGE VLANs, LLDP, FDB, PoE Watts, Netgear temp sensor |
| **Zyxel Access Points** | `snmp` (or `snmp+ssh`) | `zyxel-ap` | UDP `161`, TCP `22` | `snmpv2c` or `snmp+ssh` | Yes (SNMP `ZyXEL` / `NWA` / `WAX` or hostname) | Yes (`show running-config` via SSH) | Connected Wi-Fi Clients, Broadcast SSIDs, CPU/Mem, Model & Firmware, Interfaces, LLDP |
| **Generic SNMP Device** | `snmp` | `generic-posix` | UDP `161` | `snmpv2c` or `snmpv3` | Yes (SNMP `161`) | No | Standard MIB-II interfaces/traffic, Q-BRIDGE VLANs, LLDP, FDB, ARP, IP-MIB, PoE |
| **Linux / POSIX Server** | `ssh` (or `snmp+ssh`) | `generic-posix` | TCP `22` (UDP `161`) | `ssh` | Yes (TCP `22`) | Optional (`ip addr` / `/etc`) | Uptime, CPU/Mem/Kernel, `ip addr`, ARP, SSH ping diagnostics |
| **Regular Host / Endpoint** | `ping` (or `ssh`) | `generic-posix` | ICMP (or TCP `22`) | None required | Yes (ICMP / TCP `22`) | Skipped | Reachability, RTT latency, FDB+ARP switch-port correlation in Topology |

---

## How Credentials & Auto-Crawl Work in Netwerk

1. Go to **Config** (`/ntwk/config`) → **Credential Profiles** and create one profile per device class (e.g. `MikroTik Read-Only`, `OPNsense API`, `Proxmox Auditor`, `SNMP Public`).
2. When adding a device manually in **Devices** (`/ntwk/devices`) or importing from the **Subnet Scanner**, select the matching Credential Profile.
3. When **Auto-Crawl** runs across your RFC 1918 private networks, it automatically matches discovered devices to the first Credential Profile with the corresponding protocol (`opnsense-api`, `proxmox-api`, `snmp+ssh`, `snmpv2c`/`snmpv3`, `ssh`).
4. **Authentication Failure Behavior:**
   - **Regular hosts** (`generic-posix` without infrastructure tags like `router`, `switch`, `firewall`, `ap`): if SSH responds with `Permission denied (password)` or `Permission denied (publickey)`, Netwerk still marks the host **Online** (since the host actively answered on port 22) and raises **no alarm** (neither critical nor warning). Scheduled config backups are also skipped for regular hosts.
   - **Managed infrastructure devices** (routers, switches, firewalls, APs, hypervisors): authentication failures raise a **Warning** (`auth_failed`) rather than a **Critical** `device_down` alarm so you can immediately distinguish wrong credentials from an actual outage.

---

## 1. MikroTik RouterOS (Routers & Switches)

Applies to CRS3xx/CRS5xx switches, RB5009/hEX/CCR routers, and RouterOS v6/v7 devices.

### Device-Side Setup
1. **Enable SNMP (read-only):**
   ```routeros
   /snmp community set [find default=yes] addresses=192.168.0.0/16 read-access=yes write-access=no
   /snmp set enabled=yes trap-version=2
   ```
   *(Replace `192.168.0.0/16` with your Netwerk server's IP or management subnet, and optionally create a custom community name.)*
2. **Create a read-only SSH user:**
   ```routeros
   /user group add name=netwerk-ro policy=ssh,read,sensitive,test,!write,!policy,!reboot
   /user add name=netwerk group=netwerk-ro password="CHANGE_ME_STRONG_PASSWORD"
   ```
   *(Note: `sensitive` is only needed if you want full `/export` config backups without `show-sensitive` redactions; omit `sensitive` if you prefer redacted backups.)*
3. **Ensure LLDP/MNDP is enabled** (for automatic Topology links):
   ```routeros
   /ip neighbor discovery-settings set discover-interface-list=all lldp-med-net-policy-vlan=disabled
   ```

### Netwerk Configuration
- **Credential Profile:**
  - **Protocol:** `snmp+ssh` (or `snmpv2c` if you don't want SSH)
  - **SNMP Community:** your community string (e.g. `public`)
  - **SSH Username:** `netwerk`
  - **SSH Password** (or **SSH Private Key PEM**): the user's password or private key
- **Device Settings:**
  - **Driver Type:** `snmp+ssh`
  - **Vendor Profile:** `mikrotik-routeros`
  - **SNMP Port:** `161` | **SSH Port:** `22`
  - **Tags:** `mikrotik`, `router` or `switch`

### What to Expect
- **System & Health:** Model, RouterOS version, uptime, CPU load, memory usage, temperature (where supported), and PoE total Watts (on PoE switches).
- **Interfaces & Traffic:** Full interface list with admin/oper status, link speed, MAC addresses, byte/error counters, and PVID/tagged/untagged VLANs.
- **VLANs & Port Filter Rules:** Parses `/interface/bridge/vlan`, `/interface/bridge/port`, and `/interface/vlan` — including `frame-types` (`admit-only-untagged-and-priority-tagged`, `admit-only-vlan-tagged`, `admit-all`), `ingress-filtering`, and active `current-tagged` / `current-untagged` state.
- **Topology & Networks:** Automatic L2/L3 links via LLDP/MNDP, FDB MAC table, ARP table, and configured IP subnets (`/ip/address`).
- **Config Backups & Diagnostics:** Automated `/export` backups with volatile timestamp normalization (so unchanged configs don't trigger false drift), plus remote `ssh-ping` tests sourced from the router.

---

## 2. OPNsense Firewalls

Applies to OPNsense 23.x / 24.x / 25.x+ firewalls.

### Device-Side Setup
1. In the OPNsense Web UI, go to **System → Access → Users** and create a dedicated user (e.g. `netwerk-api`).
2. Assign minimal read-only privileges (or `System - Status` / `Diagnostics` / `XMLRPC` / `Backup` pages needed by the API endpoints):
   - `/api/core/firmware/status`
   - `/api/core/backup/download/this` *(required for `config.xml` backups)*
   - `/api/diagnostics/system/*`
   - `/api/diagnostics/interface/*`
   - `/api/diagnostics/firewall/pf_statistics/info`
   - `/api/routes/gateway/status`
   - `/api/interfaces/vlan_settings/searchItem`
3. Click **Create and download API key** for that user. OPNsense downloads a `.txt` file containing `key=...` and `secret=...`.

### Netwerk Configuration
- **Credential Profile:**
  - **Protocol:** `opnsense-api`
  - **SSH Username (API Key):** paste the OPNsense `key`
  - **SSH Password (API Secret):** paste the OPNsense `secret`
- **Device Settings:**
  - **Driver Type:** `opnsense-api`
  - **Vendor Profile:** `opnsense`
  - **SSH / API Port:** `443` (or `8443` if your Web GUI runs on a custom port — self-signed TLS certificates are accepted automatically)
  - **Tags:** `opnsense`, `firewall`

### What to Expect
- **Firewall Insights:** OPNsense version, CPU load, memory usage, thermal sensor temperature, pf state table count & limit, and WAN/VPN gateway status (RTT, packet loss, online/offline).
- **Gateway Alerting:** Automatically raises a **Critical** `gateway_down` alarm if any monitored gateway goes offline, and clears it when recovered.
- **Named VLANs & Networks:** Reads human-readable VLAN descriptions from `vlan_settings` — these names take priority over generic `VLAN <id>` labels learned from switches. Populates all firewall subnets and ARP tables into **Networks** and **Topology**.
- **Config Backups:** Downloads the complete `config.xml` via `/api/core/backup/download/this` with revision history and diffing.

---

## 3. Proxmox VE Hypervisors

Applies to Proxmox VE 7.x / 8.x+ standalone nodes and cluster nodes.

### Device-Side Setup
1. In the Proxmox Web UI, go to **Datacenter → Permissions → Users** and create a user (e.g. `netwerk@pve`).
2. Go to **Datacenter → Permissions → API Tokens** → **Add**:
   - **User:** `netwerk@pve`
   - **Token ID:** `monitor`
   - **Privilege Separation:** Checked (recommended)
   - Copy the generated **Token ID** (`netwerk@pve!monitor`) and **Secret** (`xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`).
3. Go to **Datacenter → Permissions → Add → API Token Permission**:
   - **Path:** `/`
   - **API Token:** `netwerk@pve!monitor`
   - **Role:** `PVEAuditor` *(read-only access to nodes, VMs, LXCs, storage, and network config)*

### Netwerk Configuration
- **Credential Profile:**
  - **Protocol:** `proxmox-api`
  - **SSH Username (Token ID):** `netwerk@pve!monitor`
  - **SSH Password (Token Secret):** the UUID secret
- **Device Settings:**
  - **Driver Type:** `proxmox-api`
  - **Vendor Profile:** `proxmox`
  - **SSH / API Port:** `8006` (self-signed PVE certificates are accepted automatically)
  - **Tags:** `proxmox`, `hypervisor`

### What to Expect
- **Hypervisor Insights:** Proxmox VE version, node uptime, CPU load, memory usage, running/total **VMs (QEMU)**, running/total **LXC containers**, and **Storage** utilization summary.
- **Networking & VLANs:** Discovers physical NICs, Linux bridges (`vmbr0`, VLAN-aware bridges), bonds, VLAN sub-interfaces, and configured CIDR IP addresses.
- **Config Backups:** Captures a structured snapshot of the node's network configuration (`/api2/json/nodes/{node}/network`) for drift tracking.

---

## 4. Netgear Managed & Smart Switches

Applies to Netgear ProSAFE / Smart / Fully Managed switches (e.g., GS108T, GS308T, GS724T, GS728TP, M4100/M4250/M4300).

### Device-Side Setup
1. **Enable SNMP v2c (or v3):**
   - In the Netgear Web UI: **System → SNMP → SNMP v1/v2 → Community Configuration**
   - Add/enable a **Read-Only** community (e.g. `public` or a custom string) restricted to your Netwerk server's IP.
2. **Enable LLDP:**
   - **System → LLDP → Basic → LLDP Configuration** → Enable global LLDP and TX/RX on uplink ports.
3. **Optional SSH (for `show running-config` backups on Fully Managed models):**
   - **Security → Access → SSH → SSH Configuration** → Enable SSH (port `22`) and create a read-only user.
   - *(Smart switches without SSH CLI should use `Driver Type = snmp`.)*

### Netwerk Configuration
- **Credential Profile:**
  - **Protocol:** `snmpv2c` (or `snmp+ssh` if SSH CLI is enabled)
  - **SNMP Community:** your read-only community
  - **SSH Username / Password:** *(only if using `snmp+ssh`)*
- **Device Settings:**
  - **Driver Type:** `snmp` or `snmp+ssh`
  - **Vendor Profile:** `netgear`
  - **SNMP Port:** `161` | **SSH Port:** `22`
  - **Tags:** `netgear`, `switch`

### What to Expect
- **System & Hardware:** Model and firmware extracted from `sysDescr`, uptime, Netgear enterprise temperature sensor, and **PoE Power (Watts)** on PoE models (`POWER-ETHERNET-MIB`).
- **Switch Ports & VLANs:** Per-port link speed, admin/oper state, traffic/error counters, RFC 4363 Q-BRIDGE VLAN membership (PVID, untagged, tagged), and VLAN names.
- **Topology:** LLDP neighbor discovery + FDB MAC address table correlated with fleet ARP so endpoints appear attached to their exact switch ports.
- **Config Backups:** `show running-config` via SSH on models with CLI support.

---

## 5. Zyxel Access Points

Applies to Zyxel NWA50AX, NWA90AX, NWA110AX, NWA210AX, WAX510D, WAX610D, WAX650S, WAC/NAP series (Standalone or Nebula Flex).

### Device-Side Setup
1. **Enable SNMP:**
   - **Standalone Web UI:** **Configuration → System → SNMP** → Enable SNMP v2c and set a **Get Community** (e.g. `public`).
   - **Nebula Cloud Center:** **Site-wide → Configure → General settings → SNMP** → Enable SNMP v2c and set the Read Community.
2. **Enable LLDP** (optional, for switch uplink mapping):
   - Enabled by default on most NWA/WAX firmware; verify under **Configuration → Network → LLDP**.
3. **Optional SSH:**
   - Standalone APs expose SSH on port `22` (admin credentials). If managed via Nebula Cloud, use `Driver Type = snmp`.

### Netwerk Configuration
- **Credential Profile:**
  - **Protocol:** `snmpv2c` (or `snmp+ssh` for standalone CLI backups)
  - **SNMP Community:** your Get Community string
- **Device Settings:**
  - **Driver Type:** `snmp` (recommended) or `snmp+ssh`
  - **Vendor Profile:** `zyxel-ap`
  - **SNMP Port:** `161` | **SSH Port:** `22`
  - **Tags:** `zyxel`, `ap`

### What to Expect
- **WLAN Insights (Zyxel Enterprise MIB):** Total connected **Wi-Fi Clients** (`wlanStationCount`), active **Broadcast SSIDs** (`wlanSsid`), CPU load, and memory utilization — displayed directly in the Device Detail panel.
- **Hardware & Topology:** Model & firmware parsed from `sysDescr` (e.g. `NWA110AX`, `6.60(ABTD.2)`), cyan Access Point icon across Topology/Devices/Home, uplink interface stats, and LLDP neighbor link to its PoE switch.
- **Config Backups:** Supported when using `snmp+ssh` or `ssh` (`show running-config`).

---

## 6. Generic SNMP Devices (Other Switches, NAS, UPS, Printers)

Any device implementing standard SNMPv2c/v3 MIBs works out of the box.

### Setup
- Enable SNMPv2c (Read-Only community) or SNMPv3 on the device.
- **Driver Type:** `snmp` | **Vendor Profile:** `generic-posix` | **SNMP Port:** `161`.

### What to Expect
- System description, uptime, Host-Resources CPU/memory, MIB-II interfaces & counters, Q-BRIDGE VLANs, LLDP neighbors, FDB MAC tables, ARP, IP-MIB addresses, and `POWER-ETHERNET-MIB` PoE Watts — automatically populated for whichever MIBs the device exposes.

---

## 7. Linux / POSIX Servers & Regular Hosts (Workstations, IoT, Endpoints)

### Linux / POSIX Servers (Managed via SSH or SNMP)
- **Setup:** Create a non-root SSH user (or configure an SSH private key PEM in the Credential Profile).
- **Driver Type:** `ssh` (or `snmp+ssh` if `snmpd` is installed) | **Vendor Profile:** `generic-posix`.
- **What to Expect:** Hostname/kernel, uptime, CPU/memory, interface IP addresses (`ip addr`), ARP entries, and remote `ssh-ping` diagnostics.

### Regular Hosts & Auto-Crawled Endpoints
- **Setup:** No credentials required. Use `Driver Type = ping` (or leave auto-crawled hosts as-is).
- **What to Expect:**
  - ICMP latency and Online/Offline monitoring.
  - Even if port `22` is open and SSH rejects login (`Permission denied`), regular hosts remain **Online** with **zero false alarms**.
  - Automatic switch-port placement in **Topology** when their MAC/IP is seen in switch FDB + router/firewall ARP tables (multiple MACs per host are grouped under one device node).

---

## Troubleshooting

| Symptom | Cause & Fix |
| :--- | :--- |
| **SNMP poll timeout** | Verify UDP `161` is open, SNMP is enabled on the device, the community string matches, and any SNMP allowed-IP ACL includes the Netwerk host. |
| **`auth_failed` warning on a switch/router/AP** | The device is online, but SSH/API credentials were rejected. Check the assigned Credential Profile in `/ntwk/config`. |
| **OPNsense or Proxmox API fails** | Verify the **SSH / API Port** (`443`/`8443` for OPNsense, `8006` for Proxmox), ensure the API key/token has read permissions, and for Proxmox check that Token ID uses the full `user@realm!tokenid` format. |
| **Missing Topology links** | Ensure LLDP/MNDP is enabled on switches/routers/APs, and SNMP/SSH polling is succeeding on both ends. You can also add manual links in **Topology**. |
| **VLANs show `VLAN 20` instead of a name** | Poll your OPNsense firewall or a switch with named VLANs (`/interface/vlan` or Q-BRIDGE `dot1qVlanStaticName`). Netwerk automatically upgrades generic `VLAN <id>` names using the richest source. |
| **Auto-Crawl doesn't scan a subnet** | Auto-Crawl intentionally restricts scanning to RFC 1918 private IPv4 ranges (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`) and caps networks larger than `/24` to `/24` for safety. |
