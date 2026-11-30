import { z } from 'zod';

export const ModulesSchema = z.object({
  dashboards: z.boolean().default(true),
  devices: z.boolean().default(true),
  vlans: z.boolean().default(true),
  tests: z.boolean().default(true),
  topology: z.boolean().default(true),
  backups: z.boolean().default(true),
  alarms: z.boolean().default(true),
  logs: z.boolean().default(true),
  heartbeat: z.boolean().default(true),
  discovery: z.boolean().default(true),
  terminal: z.boolean().default(false)
});

export const UserIdentitySchema = z.object({
  user: z.string(),
  name: z.string(),
  email: z.string().default(''),
  groups: z.array(z.string()).default([]),
  permissions: z.record(z.boolean()).default({}),
  modules: ModulesSchema
});

export type UserIdentity = z.infer<typeof UserIdentitySchema>;

export interface ManagedDevice {
  id: string;
  name: string;
  host: string;
  snmpPort?: number | null;
  sshPort?: number | null;
  driverType: string;
  vendorProfile: string;
  credentialProfileId?: string | null;
  site: string;
  tags: string[];
  pollIntervalSeconds?: number | null;
  enabled: boolean;
  notes?: string | null;
}

export interface DeviceInterface {
  ifIndex: number;
  name: string;
  description?: string;
  adminStatus: string;
  operStatus: string;
  speedMbps: number;
  macAddress?: string;
  inOctets: number;
  outOctets: number;
  inErrors: number;
  outErrors: number;
  pvid?: number;
  taggedVlans: number[];
  untaggedVlans: number[];
}

export interface PortVlanMembership {
  deviceId: string;
  deviceName: string;
  vlanId: number;
  vlanName: string;
  interfaceName: string;
  mode: string;
  isTagged: boolean;
  isPvid: boolean;
  frameTypes?: string | null;
  ingressFiltering?: boolean | null;
}

export interface InterfaceIpAddress {
  ipAddress: string;
  prefixLength: number;
  networkCidr: string;
  interfaceName: string;
  vlanId?: number | null;
  comment?: string | null;
}

export interface ProxmoxGuestInfo {
  vmid: number;
  name: string;
  type: string;
  node: string;
  status: string;
  macAddresses: string[];
  ipAddresses: string[];
  bridges: string[];
  vlanIds: number[];
}

export interface DeviceRuntimeState {
  device: ManagedDevice;
  isOnline: boolean;
  latencyMs: number;
  sysDescr?: string;
  model?: string;
  firmwareVersion?: string;
  uptimeSeconds?: number;
  cpuLoadPercent?: number;
  memoryUsagePercent?: number;
  temperatureCelsius?: number;
  interfaceCount: number;
  interfacesUp: number;
  vlanCount: number;
  lastPolledAt?: string;
  lastError?: string;
  interfaces: DeviceInterface[];
  vlans: PortVlanMembership[];
  ipAddresses?: InterfaceIpAddress[];
  arpTable?: { ipAddress: string; macAddress: string; interfaceName?: string }[];
  proxmoxGuests?: ProxmoxGuestInfo[];
  extendedProperties?: Record<string, string>;
}

export interface VlanMatrixRow {
  vlanId: number;
  vlanName: string;
  deviceCount: number;
  portCount: number;
  memberships: PortVlanMembership[];
}

export interface DetectedNetwork {
  cidr: string;
  name: string;
  vlanId?: number | null;
  source: 'device' | 'inferred' | string;
  gateways: string[];
  deviceNames: string[];
  interfaces: string[];
  activeHostCount: number;
  activeHosts: string[];
  vlanMemberships: PortVlanMembership[];
}

export interface NetworksOverview {
  networks: DetectedNetwork[];
  vlans: VlanMatrixRow[];
}

export interface TopologyVlanSummary {
  vlanId: number;
  vlanName: string;
  nodeCount: number;
  linkCount: number;
}

export interface TopologyPort {
  name: string;
  adminStatus: string;
  operStatus: string;
  speedMbps: number;
  mode: 'access' | 'trunk' | 'hybrid' | 'routed' | string;
  pvid?: number | null;
  frameTypes?: string | null;
  ingressFiltering?: boolean | null;
  taggedVlans: number[];
  untaggedVlans: number[];
  connectedToNodeId?: string | null;
  connectedToLabel?: string | null;
  connectedToInterface?: string | null;
  linkProtocol?: string | null;
  learnedMacs?: string[];
}

export interface TopologyNode {
  id: string;
  label: string;
  host: string;
  site: string;
  vendorProfile: string;
  model?: string | null;
  isOnline: boolean;
  isManaged: boolean;
  interfaceCount: number;
  interfacesUp: number;
  vlanIds: number[];
  ipAddresses?: string[];
  macAddresses?: string[];
  ports: TopologyPort[];
}

export interface TopologyEdge {
  id: string;
  source: string;
  target: string;
  sourceInterface: string;
  targetInterface: string;
  protocol: string;
  label?: string;
  sourcePortMode?: string | null;
  targetPortMode?: string | null;
  sourcePvid?: number | null;
  targetPvid?: number | null;
  sourceVlans: number[];
  targetVlans: number[];
  vlans: number[];
  vlanMismatch: boolean;
  speedMbps?: number | null;
  operStatus?: string | null;
}

export interface TopologyGraph {
  nodes: TopologyNode[];
  edges: TopologyEdge[];
  availableVlans: TopologyVlanSummary[];
}

export interface NetworkTestDefinition {
  id: string;
  name: string;
  testType: string;
  source: string;
  target: string;
  port?: number | null;
  intervalSeconds: number;
  timeoutMs: number;
  maxLatencyMs?: number | null;
  enabled: boolean;
}

export interface NetworkTestResult {
  id: number;
  testId?: string;
  testName: string;
  testType: string;
  source: string;
  target: string;
  success: boolean;
  latencyMs: number;
  packetLossPercent: number;
  summary: string;
  rawOutput?: string;
  executedAt: string;
}

export interface ConfigSnapshot {
  id: number;
  deviceId: string;
  deviceName: string;
  configType?: string;
  sha256: string;
  content?: string;
  triggeredBy: string;
  capturedAt: string;
}

export interface ConfigDiffLine {
  kind: 'unchanged' | 'added' | 'removed';
  leftLineNumber?: number;
  rightLineNumber?: number;
  leftText: string;
  rightText: string;
}

export interface AlarmRecord {
  id: number;
  originator: string;
  type: string;
  severity: string;
  state: 'ACTIVE_UNACK' | 'ACTIVE_ACK' | 'CLEARED';
  message: string;
  acknowledgedBy?: string;
  firstSeenAt: string;
  lastSeenAt: string;
  acknowledgedAt?: string;
  clearedAt?: string;
}

export interface LogEntry {
  sequence: number;
  timestamp: string;
  severity: string;
  source: string;
  message: string;
}

export interface HeartbeatDto {
  version: string;
  startedAt: string;
  uptimeSeconds: number;
  managedDevices: number;
  onlineDevices: number;
  activeAlarms: number;
  totalBackups: number;
  scheduledTests: number;
  totalPolls: number;
  lastPollCycleAt?: string;
  influxDbEnabled: boolean;
  influxDbHealthy: boolean;
  sqliteStatus: string;
}

export interface CredentialProfileSummary {
  id: string;
  name: string;
  protocol: string;
  snmpUsername?: string;
  snmpAuthProtocol?: string;
  snmpPrivProtocol?: string;
  sshUsername?: string;
  hasSnmpCommunity: boolean;
  hasSnmpAuthPassword?: boolean;
  hasSnmpPrivPassword?: boolean;
  hasSshPassword: boolean;
  hasSshPrivateKey: boolean;
  updatedAt: string;
}

export interface DiscoveredHost {
  ipAddress: string;
  pingReachable: boolean;
  latencyMs: number;
  sshOpen: boolean;
  snmpOpen: boolean;
  winBoxOpen: boolean;
  opnsenseDetected?: boolean;
  proxmoxDetected?: boolean;
  httpsPort?: number | null;
  sysDescr?: string;
  hostname?: string;
  suggestedDriver: string;
  suggestedVendor: string;
  alreadyManaged: boolean;
}

export interface FirmwareDeviceRow {
  deviceId: string;
  deviceName: string;
  host: string;
  site: string;
  vendorProfile: string;
  driverType: string;
  model?: string;
  isOnline: boolean;
  currentVersion?: string;
  latestVersion?: string;
  updateStatus: string;
  updatesAvailable: number;
  rebootRequired: boolean;
  channel?: string;
  summary?: string;
  pendingItems: string[];
  fleetNewestVersion?: string;
  hasFleetDrift: boolean;
  lastPolledAt?: string;
}

export interface FirmwareOverview {
  totalDevices: number;
  upToDateCount: number;
  updatesAvailableCount: number;
  rebootRequiredCount: number;
  fleetDriftCount: number;
  unknownCount: number;
  totalPendingUpdates: number;
  devices: FirmwareDeviceRow[];
}

export interface LocationSummary {
  id?: string;
  name: string;
  locationType: string;
  parentLocation?: string;
  description?: string;
  deviceCount: number;
  onlineDevices: number;
  bridgeCount: number;
  interfaceCount: number;
  vlanCount: number;
  networkCount: number;
  ipCount: number;
  vlanIds: number[];
  networkCidrs: string[];
  deviceIds: string[];
}

export interface HierarchyInterface {
  deviceId: string;
  deviceName: string;
  site: string;
  vendorProfile: string;
  model?: string;
  deviceOnline: boolean;
  name: string;
  description?: string;
  bridgeName?: string;
  isBridge: boolean;
  macAddress?: string;
  adminStatus: string;
  operStatus: string;
  speedMbps: number;
  inOctets: number;
  outOctets: number;
  inErrors: number;
  outErrors: number;
  mode: string;
  pvid?: number;
  taggedVlans: number[];
  untaggedVlans: number[];
  frameTypes?: string;
  ingressFiltering?: boolean;
  ipAddresses: string[];
  connectedToDeviceId?: string;
  connectedToLabel?: string;
  connectedToInterface?: string;
  linkProtocol?: string;
  fdbMacs: string[];
}

export interface HierarchyIp {
  ipAddress: string;
  prefixLength?: number;
  networkCidr?: string;
  deviceId?: string;
  deviceName: string;
  site: string;
  vendorProfile?: string;
  bridgeName?: string;
  interfaceName?: string;
  vlanId?: number;
  vlanName?: string;
  macAddresses: string[];
  source: string;
  isOnline: boolean;
}

export interface HierarchyOverview {
  locations: LocationSummary[];
  interfaces: HierarchyInterface[];
  ips: HierarchyIp[];
}

export interface DashboardWidget {
  id: string;
  type: string;
  title: string;
  x: number;
  y: number;
  w: number;
  h: number;
  settings: Record<string, string>;
}

export interface DashboardLayout {
  id: string;
  name: string;
  widgets: DashboardWidget[];
  updatedAt?: string;
}

export interface AuditLogEntry {
  id: number;
  timestamp: string;
  actor: string;
  action: string;
  target: string;
  details: string;
  success: boolean;
}

export interface AutoCrawlResult {
  subnetsScanned: string[];
  hostsDiscovered: number;
  devicesAdded: number;
  devicesPolled: number;
  addedDeviceNames: string[];
  completedAt: string;
}

export interface NetwerkConfigDto {
  modules: Record<string, boolean>;
  polling: {
    defaultPollIntervalSeconds: number;
    icmpPollIntervalMinutes?: number;
    backupIntervalMinutes: number;
    testSchedulerTickSeconds: number;
    highCpuThresholdPercent: number;
    highTempThresholdCelsius: number;
    autoCrawlEnabled?: boolean;
    autoCrawlIntervalMinutes?: number;
  };
  influxDb: {
    enabled: boolean;
    url: string;
    org: string;
    bucket: string;
    token?: string;
    batchSize: number;
    flushIntervalSeconds: number;
  };
}
