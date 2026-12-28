// Synthetic, fictional data for UI development and tests. Every hostname is under example.test.
import type { components } from '../src/api/schema.d.ts';

type S = components['schemas'];

/**
 * The moment the sample was made for. Every mock takes its "today" from here and none from the clock of the computer, so an
 * age, a date in the plan and a goal count from the same day whenever the sample is opened.
 */
export const NOW = '2026-12-02T12:00:00Z';
export const TODAY = NOW.slice(0, 10);
export const inDays = (days: number, from = TODAY) =>
  new Date(Date.parse(from) + days * 86_400_000).toISOString().slice(0, 10);

/** How critical the CMDB calls each system. The first digit is what the server reads. As fixtures/payroll/west/cmdb-snapshot.json. */
export const CRITICAL = {
  most: '1 - most critical',
  somewhat: '2 - somewhat critical',
  less: '3 - less critical',
  not: '4 - not critical',
} as const;

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
/** A date inside a sentence, as `DateChecks.D` of the server writes it: "Mar 31, 2027". */
export const spoken = (date: string) => `${MONTHS[Number(date.slice(5, 7)) - 1]} ${Number(date.slice(8, 10))}, ${date.slice(0, 4)}`;

export const uuid = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

export type MockFlow = Omit<S['ObservationDetail'], 'facts' | 'source'> & {
  product: string | null;
  releaseVersion: string | null;
};

export type MockSegment = Pick<S['Segment'], 'id' | 'sequence' | 'name' | 'initiator' | 'target'>;

export type MockService = {
  id: string;
  name: string;
  owner: S['Owner'] | null;
  businessImpact: string | null;
  environment: string;
  lifecycle: string;
  segments: MockSegment[];
};

export type MockSite = {
  ref: S['SiteRef'];
  services: MockService[];
  flows: MockFlow[];
  sources: S['SourceStatus'][];
  /** The sandbox shows every kind of answer; the tests start from the plain site. */
  full?: true;
  imports: S['ImportRun'][];
  diagnostics: Record<string, S['RowDiagnostic'][]>;
};

export type MockUser = S['DemoUser'] & { subject: string; evidence: boolean; export?: boolean; approval?: boolean };

export const USERS: MockUser[] = [
  {
    user: 'analyst.west',
    subject: 'demo|analyst.west',
    displayName: 'Avery Lindqvist',
    roles: ['analyst'],
    sites: ['west'],
    evidence: true,
    export: true,
  },
  {
    user: 'analyst.east',
    subject: 'demo|analyst.east',
    displayName: 'Tomas Adeyemi',
    roles: ['analyst'],
    sites: ['east'],
    evidence: true,
    export: true,
  },
  {
    user: 'viewer.west',
    subject: 'demo|viewer.west',
    displayName: 'Priya Castellan',
    roles: ['executiveViewer'],
    sites: ['west'],
    evidence: false,
  },
  {
    user: 'analyst.both',
    subject: 'demo|analyst.both',
    displayName: 'Jordan Mbeki',
    roles: ['analyst'],
    sites: ['west', 'east'],
    evidence: true,
    export: true,
  },
  {
    user: 'owner.west',
    subject: 'demo|owner.west',
    displayName: 'Dana Whitfield',
    roles: ['serviceOwner'],
    sites: ['west'],
    evidence: false,
  },
  {
    user: 'steward.west',
    subject: 'demo|steward.west',
    displayName: 'Jordan Blake',
    roles: ['dataSteward'],
    sites: ['west'],
    evidence: false,
  },
  {
    user: 'reviewer.west',
    subject: 'demo|reviewer.west',
    displayName: 'Riley Chen',
    roles: ['reviewer'],
    sites: ['west'],
    evidence: true,
    approval: true,
  },
  {
    user: 'auditor.west',
    subject: 'demo|auditor.west',
    displayName: 'Casey Ito',
    roles: ['auditor'],
    sites: ['west'],
    evidence: true,
    export: true,
  },
  {
    user: 'helpdesk.west',
    subject: 'demo|helpdesk.west',
    displayName: 'Robin Vale',
    roles: ['helpDesk'],
    sites: ['west'],
    evidence: false,
  },
  {
    user: 'operator.both',
    subject: 'demo|operator.both',
    displayName: 'Sam Ortiz',
    roles: ['integrationOperator'],
    sites: ['west', 'east'],
    evidence: false,
  },
  {
    user: 'admin.both',
    subject: 'demo|admin.both',
    displayName: 'Pat Lindqvist',
    roles: ['platformAdministrator'],
    sites: ['west', 'east'],
    evidence: false,
  },
];

const INGESTED = '2026-12-01T18:05:12Z';

type FlowSeed = {
  id: number;
  at: string;
  group: string | null;
  classification: S['CryptoClass'];
  /** TLS 1.3 unless it says otherwise. */
  version?: '1.2';
  completion: S['HandshakeCompletion'];
  client: [name: string | null, computer: string, process: string | null];
  release: [product: string, version: string] | null;
  quality?: string[];
  match?: MockFlow['matchStatus'];
  importId?: string;
};

type Target = { service: MockService; segment: MockSegment; clientGroup: string };

function flow(seed: FlowSeed, target: Target | null, matched?: MockFlow['matched']): MockFlow {
  const { segment, service, clientGroup } = target ?? {};
  const first = uuid(seed.id + 5000);
  return {
    id: uuid(seed.id),
    observedAt: seed.at,
    ingestedAt: INGESTED,
    firstSeen: seed.at,
    lastSeen: seed.at,
    client: {
      name: seed.client[0],
      computer: seed.client[1],
      process: seed.client[2],
      release: seed.release?.join(' ') ?? null,
      clientGroup: clientGroup ?? null,
      assetId: null,
      address: null,
    },
    server: {
      name: segment?.target.hostname ?? 'files.example.test',
      address: segment ? '192.0.2.10' : '192.0.2.77',
      port: segment?.target.port ?? 443,
    },
    transport: 'TCP',
    protocol: 'TLS',
    version: seed.version ?? '1.3',
    selectedGroup: seed.group,
    classification: seed.classification,
    protection:
      seed.classification === 'hybrid' || seed.classification === 'postQuantum'
        ? 'quantumSafe'
        : seed.classification === 'classical'
          ? 'notQuantumSafe'
          : 'unreadable',
    direction: 'outbound',
    handshakeCompletion: seed.completion,
    peerVerification: 'unknown',
    captureQuality: seed.quality ?? ['encryptedAuthentication'],
    matchStatus: seed.match ?? 'matched',
    serviceId: service?.id ?? null,
    segmentId: segment?.id ?? null,
    revisionCount: 1,
    evidenceId: first,
    revisions: [
      { evidenceId: first, sourceRevision: '1', observedAt: seed.at, ingestedAt: INGESTED, changedFields: [] },
    ],
    matched: matched ?? {
      assetName: segment?.target.assetName ?? null,
      endpoint: segment ? `${segment.target.hostname}:${segment.target.port}` : null,
      segmentName: segment?.name ?? null,
      serviceName: service?.name ?? null,
      reasons: segment
        ? [
            "Server name, port and transport match one server address in this site's inventory.",
            `The client is one that path step '${segment.name}' starts from.`,
          ]
        : [],
    },
    uncertainty: [
      seed.version
        ? 'The server did not report how it proved who it is'
        : 'Server authentication is encrypted in TLS 1.3 and was not reported by the server',
      ...(seed.completion === 'unconfirmed' ? ['The server did not confirm that the connection was completed'] : []),
    ],
    product: seed.release?.[0] ?? null,
    releaseVersion: seed.release?.[1] ?? null,
  };
}

// --- west ---------------------------------------------------------------------------------------

export const PAYROLL: MockService = {
  id: uuid(101),
  name: 'Payroll',
  owner: {
    name: 'Dana Whitfield',
    reference: 'EMP-0147',
    supportGroup: 'Payroll Platform',
    effectiveFrom: '2026-03-01T00:00:00Z',
  },
  businessImpact: CRITICAL.most,
  environment: 'Production',
  lifecycle: 'Operational',
  segments: [
    {
      id: uuid(201),
      sequence: 1,
      name: 'Clients → gateway',
      initiator: { kind: 'clientGroup', label: 'payroll-clients', assetId: null },
      target: {
        assetId: uuid(301),
        assetName: 'gw-payroll-01',
        assetClass: 'Gateway',
        hostname: 'payroll.example.test',
        port: 443,
        transport: 'TCP',
        protocol: 'TLS',
      },
    },
    {
      id: uuid(202),
      sequence: 2,
      name: 'Gateway → backend',
      initiator: { kind: 'asset', label: 'gw-payroll-01', assetId: uuid(301) },
      target: {
        assetId: uuid(302),
        assetName: 'app-payroll-01',
        assetClass: 'Application server',
        hostname: 'app-payroll-01.west.example.test',
        port: 8443,
        transport: 'TCP',
        protocol: 'TLS',
      },
    },
  ],
};

export const TIMEKEEPING: MockService = {
  id: uuid(102),
  name: 'Timekeeping',
  owner: null,
  businessImpact: CRITICAL.most,
  environment: 'Production',
  lifecycle: 'Operational',
  segments: [
    {
      id: uuid(203),
      sequence: 1,
      name: 'Clients → web',
      initiator: { kind: 'clientGroup', label: 'office-workstations', assetId: null },
      target: {
        assetId: uuid(303),
        assetName: 'web-time-01',
        assetClass: 'Web server',
        hostname: 'timekeeping.example.test',
        port: 443,
        transport: 'TCP',
        protocol: 'TLS',
      },
    },
  ],
};

const payrollTarget: Target = {
  service: PAYROLL,
  segment: PAYROLL.segments[0] as MockSegment,
  clientGroup: 'payroll-clients',
};
/** The runtime of the clients that agree on a quantum-safe key, as in the fixtures. */
const desktop: FlowSeed['release'] = ['OpenJDK', '21.0.5'];
const java: FlowSeed['release'] = ['OpenJDK', '17.0.9'];
const HYBRID = { group: 'X25519MLKEM768', classification: 'hybrid' } as const;
const X25519 = { group: 'X25519', classification: 'classical' } as const;

const west: MockFlow[] = [
  flow(
    {
      id: 1001,
      at: '2026-12-01T09:02:11.417Z',
      ...HYBRID,
      completion: 'endpointConfirmed',
      client: ['wks-pay-01', 'WKS-PAY-01', 'payroll.exe'],
      release: desktop,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1002,
      at: '2026-12-01T09:14:40.002Z',
      ...HYBRID,
      completion: 'endpointConfirmed',
      client: ['wks-pay-02', 'WKS-PAY-02', 'payroll.exe'],
      release: desktop,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1003,
      at: '2026-12-01T10:21:05.880Z',
      ...HYBRID,
      completion: 'endpointConfirmed',
      client: ['wks-pay-03', 'WKS-PAY-03', 'payroll.exe'],
      release: desktop,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1004,
      at: '2026-12-01T11:47:52.133Z',
      ...HYBRID,
      completion: 'endpointConfirmed',
      client: ['wks-pay-04', 'WKS-PAY-04', 'payroll.exe'],
      release: desktop,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1005,
      at: '2026-12-01T12:30:19.640Z',
      ...HYBRID,
      completion: 'endpointConfirmed',
      client: ['wks-pay-05', 'WKS-PAY-05', 'payroll.exe'],
      release: desktop,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1006,
      at: '2026-12-01T13:08:44.201Z',
      ...HYBRID,
      completion: 'unconfirmed',
      client: ['wks-pay-06', 'WKS-PAY-06', 'payroll.exe'],
      release: desktop,
      quality: ['encryptedAuthentication', 'processBestEffort'],
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1007,
      at: '2026-12-01T14:11:03.090Z',
      ...X25519,
      completion: 'endpointConfirmed',
      client: ['batch-pay-01', 'BATCH-PAY-01', 'java.exe'],
      release: java,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1008,
      at: '2026-12-01T14:41:27.515Z',
      ...X25519,
      completion: 'endpointConfirmed',
      client: ['batch-pay-01', 'BATCH-PAY-01', 'java.exe'],
      release: java,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1009,
      at: '2026-12-01T15:00:00Z',
      ...X25519,
      // The gateway accepts TLS 1.3, so this client does not offer it.
      version: '1.2',
      completion: 'unconfirmed',
      client: ['batch-pay-02', 'BATCH-PAY-02', 'java.exe'],
      release: java,
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1010,
      at: '2026-12-01T16:22:36.704Z',
      group: null,
      classification: 'unknown',
      completion: 'unconfirmed',
      client: ['wks-pay-07', 'WKS-PAY-07', null],
      release: null,
      quality: ['partialNegotiation', 'metadataUnavailable'],
    },
    payrollTarget,
  ),
  flow(
    {
      id: 1011,
      at: '2026-12-01T16:40:09.318Z',
      ...X25519,
      completion: 'unconfirmed',
      client: [null, 'LAB-PC-19', 'labtool.exe'],
      release: null,
      match: 'unresolved',
      quality: ['processBestEffort'],
    },
    null,
    {
      assetName: null,
      endpoint: null,
      segmentName: null,
      serviceName: null,
      reasons: ["No server address in this site's inventory matches the name, port and transport of this connection."],
    },
  ),
  flow(
    {
      id: 1012,
      at: '2026-12-01T17:03:55.921Z',
      ...HYBRID,
      completion: 'unknown',
      client: [null, 'KIOSK-04', 'browser.exe'],
      release: null,
      match: 'ambiguous',
    },
    null,
    {
      assetName: null,
      endpoint: null,
      segmentName: null,
      serviceName: null,
      reasons: ["The sensor's computer name is an approved alias of more than one machine."],
    },
  ),
];

// One flow was updated by a later snapshot. It still counts once.
const updated = west[3];
if (updated) {
  const latest = uuid(6004);
  updated.revisionCount = 2;
  updated.evidenceId = latest;
  updated.lastSeen = '2026-12-01T11:58:10.000Z';
  updated.revisions = [
    ...updated.revisions,
    {
      evidenceId: latest,
      sourceRevision: '2',
      observedAt: '2026-12-01T11:58:10.000Z',
      ingestedAt: '2026-12-01T18:20:31Z',
      changedFields: ['lastSeen', 'packetCount'],
    },
  ];
}

const cipherazzi = { code: 'cipherazzi', name: 'Cipherazzi Publisher' };
const cmdb = { code: 'cmdb', name: 'CMDB snapshot' };

const WEST: MockSite = {
  ref: { code: 'west', name: 'West' },
  services: [PAYROLL, TIMEKEEPING],
  flows: west,
  sources: [
    {
      ...cipherazzi,
      adapterKind: 'cipherazzi.publisher-jsonl',
      adapterVersion: '1.0.0',
      status: 'fresh',
      verification: 'fixture',
      lastSuccessfulRunAt: '2026-12-01T18:20:31Z',
      lastAttemptAt: '2026-12-01T18:20:31Z',
      lastFailure: null,
      freshnessLimitMinutes: 1440,
      lastRunCounts: { total: 14, accepted: 12, rejected: 1, duplicate: 1, unresolved: 2 },
    },
    {
      ...cmdb,
      adapterKind: 'cmdb.snapshot',
      adapterVersion: '1.0.0',
      status: 'fresh',
      verification: 'fixture',
      lastSuccessfulRunAt: '2026-12-01T06:00:04Z',
      lastAttemptAt: '2026-12-01T06:00:04Z',
      lastFailure: null,
      freshnessLimitMinutes: 2880,
      lastRunCounts: { total: 7, accepted: 7, rejected: 0, duplicate: 0, unresolved: 0 },
    },
    {
      code: 'custom',
      name: 'Custom observations',
      adapterKind: 'cove.observations',
      adapterVersion: '1.0.0',
      status: 'neverRun',
      verification: 'unverified',
      lastSuccessfulRunAt: null,
      lastAttemptAt: null,
      lastFailure: null,
      freshnessLimitMinutes: null,
      lastRunCounts: null,
    },
  ],
  imports: [
    {
      id: 'imp-000043',
      status: 'partial',
      mode: 'commit',
      source: cipherazzi,
      adapterKind: 'cipherazzi.publisher-jsonl',
      adapterVersion: '1.0.0',
      schemaVersion: 'cipherazzi.event/1',
      counts: { total: 14, accepted: 12, rejected: 1, duplicate: 1, unresolved: 2 },
      createdAt: '2026-12-01T18:20:28Z',
      startedAt: '2026-12-01T18:20:29Z',
      finishedAt: '2026-12-01T18:20:31Z',
    },
    {
      id: 'imp-000041',
      status: 'succeeded',
      mode: 'commit',
      source: cmdb,
      adapterKind: 'cmdb.snapshot',
      adapterVersion: '1.0.0',
      schemaVersion: 'cove.cmdb/1',
      counts: { total: 7, accepted: 7, rejected: 0, duplicate: 0, unresolved: 0 },
      createdAt: '2026-12-01T06:00:00Z',
      startedAt: '2026-12-01T06:00:01Z',
      finishedAt: '2026-12-01T06:00:04Z',
    },
  ],
  diagnostics: {
    'imp-000043': [
      {
        rowLocator: 'line 9',
        outcome: 'rejected',
        code: 'missing_field',
        message: 'A required field is missing',
        field: 'observedAt',
      },
      {
        rowLocator: 'line 13',
        outcome: 'duplicate',
        code: 'duplicate_record',
        message: 'Same record and revision as line 4',
        field: null,
      },
    ],
    'imp-000041': [],
  },
};

// --- east ---------------------------------------------------------------------------------------

const WAREHOUSE: MockService = {
  id: uuid(151),
  name: 'Warehouse',
  owner: {
    name: 'Marcus Oyelaran',
    reference: 'EMP-0912',
    supportGroup: 'Logistics Platform',
    effectiveFrom: '2026-01-15T00:00:00Z',
  },
  businessImpact: CRITICAL.somewhat,
  environment: 'Production',
  lifecycle: 'Operational',
  segments: [
    {
      id: uuid(251),
      sequence: 1,
      name: 'Scanners → web',
      initiator: { kind: 'clientGroup', label: 'handheld-scanners', assetId: null },
      target: {
        assetId: uuid(351),
        assetName: 'web-wh-01',
        assetClass: 'Web server',
        hostname: 'warehouse.example.test',
        port: 443,
        transport: 'TCP',
        protocol: 'TLS',
      },
    },
  ],
};

const warehouseTarget: Target = {
  service: WAREHOUSE,
  segment: WAREHOUSE.segments[0] as MockSegment,
  clientGroup: 'handheld-scanners',
};
const scanner: FlowSeed['release'] = ['ScanLink', '9.1'];

const EAST: MockSite = {
  ref: { code: 'east', name: 'East' },
  services: [WAREHOUSE],
  flows: [
    flow(
      {
        id: 2001,
        at: '2026-12-01T08:10:00Z',
        group: 'MLKEM768',
        classification: 'postQuantum',
        completion: 'endpointConfirmed',
        client: ['scan-01', 'SCAN-01', 'scanlink'],
        release: scanner,
      },
      warehouseTarget,
    ),
    flow(
      {
        id: 2002,
        at: '2026-12-01T08:45:00Z',
        ...HYBRID,
        completion: 'endpointConfirmed',
        client: ['scan-02', 'SCAN-02', 'scanlink'],
        release: scanner,
      },
      warehouseTarget,
    ),
    flow(
      {
        id: 2003,
        at: '2026-12-01T09:05:00Z',
        ...X25519,
        completion: 'endpointConfirmed',
        client: ['scan-03', 'SCAN-03', 'scanlink'],
        release: ['ScanLink', '8.4'],
      },
      warehouseTarget,
    ),
    flow(
      {
        id: 2004,
        at: '2026-12-01T09:30:00Z',
        ...X25519,
        completion: 'failed',
        client: ['scan-04', 'SCAN-04', 'scanlink'],
        release: ['ScanLink', '8.4'],
      },
      warehouseTarget,
    ),
  ],
  sources: [
    {
      ...cipherazzi,
      adapterKind: 'cipherazzi.publisher-jsonl',
      adapterVersion: '1.0.0',
      status: 'stale',
      verification: 'fixture',
      lastSuccessfulRunAt: '2026-12-01T18:05:12Z',
      lastAttemptAt: '2026-12-01T18:05:12Z',
      lastFailure: null,
      freshnessLimitMinutes: 60,
      lastRunCounts: { total: 4, accepted: 4, rejected: 0, duplicate: 0, unresolved: 0 },
    },
    {
      ...cmdb,
      adapterKind: 'cmdb.snapshot',
      adapterVersion: '1.0.0',
      status: 'failed',
      verification: 'fixture',
      lastSuccessfulRunAt: '2026-11-29T06:00:03Z',
      lastAttemptAt: '2026-12-01T06:00:02Z',
      lastFailure: 'unsupported_schema',
      freshnessLimitMinutes: 2880,
      lastRunCounts: { total: 0, accepted: 0, rejected: 0, duplicate: 0, unresolved: 0 },
    },
  ],
  imports: [
    {
      id: 'imp-000042',
      status: 'succeeded',
      mode: 'commit',
      source: cipherazzi,
      adapterKind: 'cipherazzi.publisher-jsonl',
      adapterVersion: '1.0.0',
      counts: { total: 4, accepted: 4, rejected: 0, duplicate: 0, unresolved: 0 },
      createdAt: '2026-12-01T18:05:10Z',
      startedAt: '2026-12-01T18:05:11Z',
      finishedAt: '2026-12-01T18:05:12Z',
    },
    {
      id: 'imp-000040',
      status: 'failed',
      mode: 'commit',
      source: cmdb,
      adapterKind: 'cmdb.snapshot',
      adapterVersion: '1.0.0',
      counts: { total: 0, accepted: 0, rejected: 0, duplicate: 0, unresolved: 0 },
      failure: { code: 'unsupported_schema', message: 'Snapshot version 9 is not supported' },
      createdAt: '2026-12-01T06:00:00Z',
      startedAt: '2026-12-01T06:00:01Z',
      finishedAt: '2026-12-01T06:00:02Z',
    },
  ],
  diagnostics: { 'imp-000042': [], 'imp-000040': [] },
};

export const SITES: MockSite[] = [WEST, EAST];

/** A service that is not this site's. */
export const OUTSIDE_ID = uuid(190);

/** One connection that a machine of Payroll opens to another system. */
function outgoing(id: number, at: string, client: string, server: MockFlow['server'], more: Partial<MockFlow>): MockFlow {
  const batch = client === 'batch-pay-01';
  const known = more.serviceId != null;
  const base = flow(
    {
      ...{ id, at, group: null, classification: 'unknown', completion: known ? 'endpointConfirmed' : 'unknown' },
      client: [client, client.toUpperCase(), batch ? 'java.exe' : 'payroll-server'],
      release: batch ? java : ['ExampleTLS', '3.2'],
      match: known ? 'matched' : 'unresolved',
    },
    null,
    {
      ...{ assetName: null, endpoint: null, segmentName: null },
      serviceName: more.serviceId === TIMEKEEPING.id ? TIMEKEEPING.name : null,
      reasons: [
        known
          ? 'Server name, port and transport match one known server address.'
          : "No server address in this site's inventory matches the name, port and transport of this connection.",
      ],
    },
  );
  const plain = more.protection === 'notEncrypted' || more.protection === 'none';
  return { ...base, server, ...(plain && { protocol: null, version: null, uncertainty: [] }), ...more };
}
const on = (name: string, port: number): MockFlow['server'] => ({ name, address: '192.0.2.88', port });

/** For the sandbox: what the machines of Payroll connect to. Traffic, Services and Dependencies all count these same rows. */
const OUTGOING: MockFlow[] = [
  ...['06:10', '07:10', '08:10', '09:10'].map((at, index) =>
    outgoing(1101 + index, `2026-12-01T${at}:00Z`, 'app-payroll-01', on('timekeeping.example.test', 443), {
      ...{ serviceId: TIMEKEEPING.id, selectedGroup: HYBRID.group, classification: HYBRID.classification },
      protection: 'quantumSafe',
    }),
  ),
  ...['10:05', '12:05', '14:05'].map((at, index) =>
    outgoing(1105 + index, `2026-12-01T${at}:00Z`, 'batch-pay-01', on('bank.example.test', 443), {
      ...{ serviceId: OUTSIDE_ID, selectedGroup: X25519.group, classification: X25519.classification },
      protection: 'notQuantumSafe',
    }),
  ),
  ...['06:09', '10:04'].map((at, index) =>
    outgoing(1108 + index, `2026-12-01T${at}:00Z`, 'app-payroll-01', on('ns1.example.test', 53), { protection: 'none' }),
  ),
  outgoing(1110, '2026-12-01T16:45:00Z', 'batch-pay-01', on('ledger-old.example.test', 1433), { protection: 'notEncrypted' }),
];

/** Stopped, as Connections says of it, so All figures says so too. */
export const RELAY: S['SourceStatus'] = {
  code: 'relay',
  name: 'Cipherazzi relay',
  adapterKind: 'cipherazzi.relay-sqlserver',
  adapterVersion: '1.0.0',
  status: 'stale',
  verification: 'unverified',
  lastSuccessfulRunAt: '2026-12-01T04:12:30Z',
  lastAttemptAt: '2026-12-01T04:12:30Z',
  lastFailure: 'invalid_checkpoint',
  freshnessLimitMinutes: null,
  lastRunCounts: { total: 4, accepted: 4, rejected: 0, duplicate: 0, unresolved: 0 },
};

/** The other connections of the sandbox. Connections lists them, and All figures counts the same ones. */
export const EXTRA_SOURCES: S['SourceStatus'][] = [
  ['cbom', 'CycloneDX files', 'cyclonedx.json'],
  ['context', 'Context files', 'cove.context'],
  ['west-facts', 'Owner templates', 'cove.facts'],
  ['west-adcs', 'AD CS export', 'adcs.export'],
  ['west-sccm', 'Configuration Manager export', 'sccm.inventory-export'],
  ['west-defender', 'Defender export', 'defender.vulnerability-export'],
].map(([code = '', name = '', adapterKind = '']) => ({ ...RELAY, code, name, adapterKind, status: 'fresh', verification: 'fixture', lastFailure: null }));

/** A site with those connections, and with the import that brought them counting them too. */
export function withOutgoing(site: MockSite): MockSite {
  if (site !== WEST) return site;
  const more = <T extends { total: number; accepted: number; unresolved: number }>(counts: T): T => ({
    ...counts,
    total: counts.total + OUTGOING.length,
    accepted: counts.accepted + OUTGOING.length,
    unresolved: counts.unresolved + OUTGOING.filter(({ matchStatus }) => matchStatus === 'unresolved').length,
  });
  return {
    ...site,
    full: true,
    flows: [...site.flows, ...OUTGOING],
    // Connections does not list the one that never delivered as a problem, so the sandbox leaves it out.
    sources: [...site.sources.filter(({ code }) => code !== 'custom'), RELAY, ...EXTRA_SOURCES].map((source) =>
      source.code === cipherazzi.code && source.lastRunCounts ? { ...source, lastRunCounts: more(source.lastRunCounts) } : source,
    ),
    imports: site.imports.map((run) => (run.source.code === cipherazzi.code ? { ...run, counts: more(run.counts) } : run)),
  };
}
