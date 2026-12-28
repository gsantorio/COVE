// Dev and test only. Fictional gate G2 records, shaped like fixtures/payroll/expected.json. Each mock keeps its own copy.
import facts from '../../../fixtures/facts/west/facts.json' with { type: 'json' };
import type { components } from '../src/api/schema.d.ts';
import { can, canVerify, eitherRole, rolesWith, type Permission } from '../src/lib/access.ts';
import { CRITICAL, EXTRA_SOURCES, NOW, PAYROLL, RELAY, USERS, uuid, type MockFlow, type MockSite, type MockUser } from './data.ts';
import { certificateMatch, matchOf } from './match.ts';
import { POLICY_TEMPLATES } from './policy.ts';
import { OPERATING_SYSTEMS, TAKES_READ_ON, takesFor } from './takes.ts';

type S = components['schemas'];

const FROM = '2026-12-01T00:00:00Z';
const TO = '2026-12-02T00:00:00Z';
const SCANNED = '2026-12-01T04:12:30Z';
const POLICY_AT = '2026-12-02T06:30:00Z';
const STEWARD = 'demo|steward.west';
const ANALYST = 'demo|analyst.west';
const REVIEWER = 'demo|reviewer.west';

export type Reply = (body: unknown, status?: number) => Response;
export type Fail = (status: number, code: string, title: string, detail?: string) => Response;

const rate = (numerator: number, denominator: number): S['Rate'] => ({
  numerator,
  denominator,
  rate: denominator === 0 ? null : numerator / denominator,
});

const owner = (name: string): S['Owner'] => ({ name, reference: null, supportGroup: null, effectiveFrom: null });

// --- systems and endpoints ----------------------------------------------------------------------

const SYSTEMS: [name: string, status: S['SystemCoverage']['status'], owner: string | null, criticality: string][] = [
  ['Payroll', 'partial', 'Dana Whitfield', CRITICAL.most],
  ['Timekeeping', 'partial', null, CRITICAL.most],
  ['HR Portal', 'full', 'Dana Whitfield', CRITICAL.somewhat],
  ['Directory Services', 'full', 'Ines Marchetti', CRITICAL.somewhat],
  ['Intranet', 'full', 'Ines Marchetti', CRITICAL.less],
  ['Document Archive', 'full', 'Ines Marchetti', CRITICAL.less],
  ['Service Desk', 'full', 'Ines Marchetti', CRITICAL.less],
  ['Benefits West', 'unseen', 'Dana Whitfield', CRITICAL.somewhat],
  ['Legacy Reporting', 'stale', null, CRITICAL.not],
  ['Training Lab', 'unseen', null, CRITICAL.not],
];
/** From the owner statements of the sample file, as `g3.ts` reads them for Designations. */
const stated = (attribute: string): Record<string, string | undefined> =>
  Object.fromEntries(
    facts.facts.flatMap((fact) => {
      const value = (fact.attributes as Record<string, string | undefined>)[attribute];
      return fact.kind === 'designation' && fact.subjectType === 'system' && value ? [[fact.subjectKey, value]] : [];
    }),
  );
const IMPACT = stated('impact');
const HIGH_VALUE = stated('highValue');
/** The day until which the owner of a system says its data must stay secret. */
export const SECRET_UNTIL = stated('sensitivityEndDate');
export const SYSTEM_NAMES = SYSTEMS.map(([name]) => name);
export const systemId = (name: string) => uuid(401 + SYSTEMS.findIndex((system) => system[0] === name));

const GAPS: Record<string, string[]> = {
  Payroll: ["No current traffic seen on path step 'Gateway → backend'."],
  Timekeeping: ["No current traffic seen on path step 'Clients → web'."],
  'Benefits West': ['No scan result yet.', 'No traffic seen yet.'],
  'Legacy Reporting': ['The newest scan is older than 8 days.', 'No traffic seen yet.'],
  'Training Lab': ['No scan result yet.', 'No traffic seen yet.'],
};

function systems(state: State, seen: boolean): S['SystemCoverage'][] {
  return SYSTEMS.map(([name, known, person, criticality]) => {
    const status = seen ? known : 'unseen';
    const approved = state.exclusions.find((item) => item.systemName === name && item.status === 'approved');
    const gaps = seen ? (GAPS[name] ?? []) : (GAPS['Benefits West'] ?? []);
    const scanned = status !== 'unseen';
    // Payroll's own machine connects to it, which is not the path step its rule is about.
    const onlyOffPath = state.full && scanned && name === 'Timekeeping';
    return {
      id: systemId(name),
      name,
      systemClass: 'Business application',
      criticality,
      impact: IMPACT[name] ?? null,
      owner: person ? owner(person) : null,
      status,
      excluded: approved !== undefined,
      exclusionReference: approved?.approvalReference ?? null,
      areas: [
        {
          area: 'scanner',
          status: status === 'stale' ? 'stale' : scanned ? 'current' : 'none',
          latestEvidenceAt: status === 'stale' ? '2026-10-12T04:00:00Z' : scanned ? SCANNED : null,
          freshnessHours: 192,
          gaps: [],
        },
        {
          area: 'observation',
          status: status === 'full' ? 'current' : name === 'Payroll' && scanned ? 'currentWithGap' : onlyOffPath ? 'currentWithGap' : 'none',
          latestEvidenceAt: status === 'full' || (name === 'Payroll' && scanned) ? '2026-12-01T16:22:36Z' : onlyOffPath ? '2026-12-01T09:10:00Z' : null,
          freshnessHours: 48,
          gaps: gaps.filter((gap) => gap.includes('path step')),
        },
      ],
      gaps,
    };
  });
}

function coverage(state: State, window: S['Window'], seen: boolean, detail: boolean): S['Coverage'] {
  const rows = (state.west ? systems(state, seen) : []).map((row) => (detail ? row : { ...row, areas: [], gaps: [] }));
  const eligible = rows.filter((row) => !row.excluded);
  const count = (status: string) => eligible.filter((row) => row.status === status).length;
  return {
    window,
    population: rows.length,
    excluded: rows.length - eligible.length,
    eligible: eligible.length,
    full: count('full'),
    partial: count('partial'),
    stale: count('stale'),
    unseen: count('unseen'),
    fullCoverage: rate(count('full'), eligible.length),
    systems: rows,
    detailHidden: !detail,
    definition:
      'A system counts as covered when every kind of evidence it needs is current. Systems left out by an approved exclusion are not counted.',
  };
}

const ENDPOINTS: [host: string, asset: string, system: string, service: string | null, S['EndpointCapability']['status'], ssh?: boolean][] = [
  ['payroll.example.test', 'gw-payroll-01', 'Payroll', 'Payroll', 'offered'],
  ['timekeeping.example.test', 'web-time-01', 'Timekeeping', 'Timekeeping', 'offered'],
  ['hr-portal.example.test', 'web-hr-01', 'HR Portal', null, 'negative'],
  ['benefits-west.example.test', 'web-ben-01', 'Benefits West', null, 'untested'],
  // The same HR server also answers SSH: the scan read its greeting, which names its operating system.
  ['hr-portal.example.test', 'web-hr-01', 'HR Portal', null, 'offered', true],
];
/** One server for each other answer to what it takes. For the sandbox: the tests count the small set above. */
const MORE_ENDPOINTS: typeof ENDPOINTS = [
  ['intranet.example.test', 'web-int-01', 'Intranet', null, 'negative'],
  ['archive.example.test', 'srv-arc-01', 'Document Archive', null, 'negative'],
  ['desk.example.test', 'srv-desk-01', 'Service Desk', null, 'negative'],
];
/** The servers a test found not quantum-safe, with their system, and the systems with a server nobody tested. */
export const openServers = (more: boolean) => {
  const all = [...ENDPOINTS, ...(more ? MORE_ENDPOINTS : [])];
  return {
    open: all.filter(([, , , , status]) => status === 'negative').map(([, asset, system]) => ({ asset, system })),
    untested: all.filter(([, , , , status]) => status === 'untested').map(([, , system]) => system),
  };
};
const REASON = {
  offered: 'The scan found that this server address accepts quantum-safe key exchange. Traffic shows whether anyone uses it.',
  negative: 'The scan found no quantum-safe key exchange on offer, on the path and at the time it tested.',
  conflicting: 'The newest scans disagree. Each is listed with its data source and its date.',
  untested: 'No scan has tested this server address yet.',
};

/** Payroll is the usual case. Timekeeping refuses classical groups, which says nothing of TLS 1.2. */
const classicalOf = (hostname: string, ssh: boolean | undefined): S['ClassicalFallback'] => {
  if (!ssh && hostname.startsWith('timekeeping'))
    return {
      ...{ state: 'notKnown', accepted: [], refused: ['X25519', 'secp256r1', 'secp384r1'] },
      reason: 'Refused X25519, secp256r1, secp384r1 in TLS 1.3. Not tested: whether a client that has only TLS 1.2 can still connect.',
    };
  if (ssh) return { state: 'required', accepted: [], refused: [], reason: 'The server lists quantum-safe methods only.' };
  const accepted = ['X25519', 'secp256r1'];
  return {
    ...{ state: 'alsoClassical', accepted, refused: [] },
    reason: `Also accepts ${accepted.join(', ')}. A client without quantum-safe key exchange can still connect.`,
  };
};

function capability(state: State, window: S['Window'], seen: boolean, detail: boolean, more: boolean): S['Capability'] {
  const endpoints = (state.west ? [...ENDPOINTS, ...(more ? MORE_ENDPOINTS : [])] : []).map(
    ([hostname, assetName, systemName, serviceName, known, ssh], index): S['EndpointCapability'] => {
      const status = seen ? known : 'untested';
      const groups = status !== 'offered' ? [] : ssh ? ['sntrup761x25519-sha512@openssh.com'] : ['X25519MLKEM768'];
      return {
        endpointId: uuid(501 + index),
        hostname,
        port: ssh ? 22 : 443,
        protocol: ssh ? 'SSH' : 'TLS',
        operatingSystem: OPERATING_SYSTEMS[assetName] ?? null,
        assetName,
        serviceName,
        systemName,
        status,
        offeredGroups: groups,
        standard: status !== 'offered' ? null : ssh ? 'other' : 'nist',
        reason: REASON[status],
        classical: status === 'offered' ? classicalOf(hostname, ssh) : null,
        lastTestedAt: status === 'untested' ? null : SCANNED,
        takes: takesFor(assetName, status, detail),
        // Quantum-safe key exchange with a classical certificate is the usual case; Timekeeping has both.
        authentication:
          status === 'untested' || (!ssh && hostname.startsWith('hr-portal'))
            ? null
            : ssh
              ? { state: 'notQuantumSafe', signature: null, keyAlgorithm: null, keyBits: null }
              : hostname.startsWith('timekeeping')
                ? { state: 'quantumSafe', signature: 'mldsa65', keyAlgorithm: 'ML-DSA-65', keyBits: null }
                : hostname.startsWith('intranet')
                  ? { state: 'notQuantumSafe', signature: 'ecdsa_secp384r1_sha384', keyAlgorithm: 'ECDSA', keyBits: 384 }
                  : { state: 'notQuantumSafe', signature: 'rsa_pss_rsae_sha256', keyAlgorithm: 'RSA', keyBits: 3072 },
        evidence:
          !detail || status === 'untested'
            ? []
            : [
                {
                  id: uuid(521 + index),
                  scanId: 'west-weekly-2026-12-01',
                  pluginId: '900001',
                  resultKind: status === 'offered' ? 'pqcOffered' : 'pqcNotOffered',
                  observedAt: SCANNED,
                  offeredGroups: groups,
                  source: 'Weekly TLS scan',
                  state: null,
                  evidenceId: null,
                  // An old cipher and an old MAC left on, beside good ones.
                  ...(ssh && {
                    hostKeys: ['rsa-sha2-512', 'rsa-sha2-256', 'ssh-ed25519'],
                    ciphers: ['chacha20-poly1305@openssh.com', 'aes256-gcm@openssh.com', 'aes256-ctr', 'aes128-cbc'],
                    macs: ['hmac-sha2-256-etm@openssh.com', 'hmac-sha2-256', 'hmac-md5'],
                    notes: [
                      'weak: cipher aes128-cbc. CBC mode is unsafe in SSH. OpenSSH servers switched it off by default in version 6.7.',
                      'weak: MAC hmac-md5. MACs that use MD5 or are cut to 96 bits are off by default since OpenSSH 7.2.',
                      'authentication: the server proves who it is with rsa-sha2-512, rsa-sha2-256, ssh-ed25519. None of these is post-quantum. Recorded sessions are not at risk from this: forging a host key needs a quantum computer at the moment of the login. Plan the change: OpenSSH 10.6 and later support ssh-mldsa44-ed25519',
                    ],
                  }),
                },
              ],
      };
    },
  );
  const count = (status: string) => endpoints.filter((endpoint) => endpoint.status === status).length;
  // Like the server: no machine for a role without details.
  for (const endpoint of detail ? [] : endpoints) endpoint.assetName = '';
  return {
    window,
    offered: count('offered'),
    negative: count('negative'),
    conflicting: count('conflicting'),
    untested: count('untested'),
    total: endpoints.length,
    offeredRate: rate(count('offered'), endpoints.length),
    endpoints,
    detailHidden: !detail,
    catalogReadOn: TAKES_READ_ON,
    definition: 'Server addresses that a current scan found to accept quantum-safe key exchange, over all server addresses in scope that people and programs connect to, untested ones included.',
  };
}

// --- policy -------------------------------------------------------------------------------------

const RULES: S['PolicyRule'][] = [
  {
    key: 'kx-clients',
    title: 'Payroll clients must use quantum-safe key exchange',
    family: 'pq-key-establishment',
    purpose: 'keyEstablishment',
    scope: { services: ['Payroll'], clientGroups: ['payroll-clients'] },
    acceptedAlgorithms: ['X25519MLKEM768'],
    requiredCompletion: 'endpointConfirmed',
    minimumSamples: 3,
    deadline: '2027-03-31',
    changeLeadDays: 30,
  },
  {
    key: 'auth-server',
    title: 'Payroll server must prove who it is with a quantum-safe signature',
    family: 'pq-authentication',
    purpose: 'handshakeAuthentication',
    scope: { services: ['Payroll'] },
    acceptedAlgorithms: ['ML-DSA-65'],
    requiredCompletion: 'endpointConfirmed',
    minimumSamples: 3,
    deadline: '2028-12-31',
  },
];
/** What the sample says about the second finding: an earlier check, because no traffic of Timekeeping is in the sample. */
const TIMEKEEPING = '4 connections were seen on this path step in the window; 1 of them uses a key exchange method the rule does not accept (X25519).';
const TIMEKEEPING_AT = '2026-11-20T06:30:00Z';
const TIMEKEEPING_SEEN = '2026-11-19T15:22:40Z';

const policyVersion = (number: number, status: S['PolicyVersion']['status']): S['PolicyVersion'] => {
  const approved = status !== 'draft';
  return {
    id: uuid(600 + number),
    number,
    status,
    rules: { schema: 'cove.policy-rules/1', rules: RULES },
    reasoning: number === 1 ? 'First version for the synthetic demo.' : 'Proposed revision, not yet approved.',
    registryVersion: 'iana-tls-2026-11',
    effectiveFrom: approved ? '2026-12-01T00:00:00Z' : null,
    effectiveTo: null,
    createdBy: STEWARD,
    createdAt: '2026-11-30T09:00:00Z',
    approvedBy: approved ? REVIEWER : null,
    approvedAt: approved ? '2026-11-30T10:00:00Z' : null,
    activatedAt: approved ? '2026-11-30T10:05:00Z' : null,
    retiredAt: null,
    version: String(700 + number),
    retireRequestedBy: null,
    retireRequestedAt: null,
    retireReason: null,
  };
};

const FAILING = [1007, 1008].map(uuid);

function assess(number: number, extra: Partial<S['Assessment']> = {}): S['Assessment'][] {
  const base = {
    policyVersion: number,
    policyVersionId: uuid(600 + number),
    windowFrom: FROM,
    windowTo: TO,
    dataCutoff: POLICY_AT,
    snapshotId: null,
    simulated: false,
    trigger: 'manual',
    createdBy: ANALYST,
    createdAt: POLICY_AT,
    serviceId: PAYROLL.id,
    deadlineNotProven: false,
    otherEvidence: [],
    ...extra,
  };
  return [
    {
      ...base,
      id: uuid(610 + number * 10),
      ruleKey: 'kx-clients',
      purpose: 'keyEstablishment',
      result: 'fail',
      reason: '7 connections were seen on this path step in the window; 2 of them use a key exchange method the rule does not accept (X25519).',
      supportingFlowIds: FAILING,
      gaps: ['1 connection shows no known key exchange method.'],
      sampleCount: 7,
      failingCount: 2,
      segmentId: uuid(201),
      clientGroup: 'payroll-clients',
      findingId: base.simulated ? null : uuid(801),
    },
    ...[201, 202].map(
      (segment, index): S['Assessment'] => ({
        ...base,
        id: uuid(611 + number * 10 + index),
        ruleKey: 'auth-server',
        purpose: 'handshakeAuthentication',
        result: 'insufficientEvidence',
        reason: 'The handshake signature was not visible in any connection, so authentication cannot be judged.',
        supportingFlowIds: [],
        gaps: ['Authentication is encrypted in TLS 1.3 and was not reported'],
        sampleCount: 0,
        failingCount: 0,
        segmentId: uuid(segment),
        clientGroup: segment === 201 ? 'payroll-clients' : null,
        findingId: null,
      }),
    ),
  ];
}

// --- findings and work --------------------------------------------------------------------------

const ORDERING = 'highValue, longLivedSensitivity, identityDependency, affectedServices, deadlineSlack, changeLeadTime';

/** The two facts about the system come from what its owner stated and from the CMDB, by the rule of the server. */
const priority = (rank: number, system: string, slack = '119 days'): S['Priority'] => ({
  rank,
  override: null,
  ordering: ORDERING,
  factors: [
    {
      ...{ factor: 'highValue', missing: false },
      value: HIGH_VALUE[system] === 'true' || SYSTEMS.some(([name, , , how]) => name === system && how === CRITICAL.most) ? 'yes' : 'no',
    },
    { factor: 'longLivedSensitivity', value: SECRET_UNTIL[system] ?? null, missing: !SECRET_UNTIL[system] },
    { factor: 'identityDependency', value: 'no', missing: false },
    { factor: 'affectedServices', value: '1', missing: false },
    { factor: 'deadlineSlack', value: slack, missing: false },
    { factor: 'changeLeadTime', value: '30 days', missing: false },
  ],
});

type Finding = S['FindingDetail'];

const machine = (name: string, program: string, release: string, connections: number, lastSeenAt: string, observationId: string | null): S['FindingMachine'] => ({
  ...{ name, role: 'client', program, release, connections, lastSeenAt, observationId },
});

/** As the server writes a day in a ticket: always with its year. */
const ticketDay = (value: string | null | undefined) =>
  value ? new Date(value).toLocaleDateString('en-US', { dateStyle: 'medium', timeZone: 'UTC' }) : 'not known';

const NEEDS = { settingOnly: 'only a setting', upgrade: 'an upgrade', replace: 'a replacement' } as Record<string, string>;

/** As the server writes the old methods an SSH address still offers, also where its key exchange is fine. */
const weakLines = (servers: S['EndpointCapability'][], system: string) =>
  servers
    .filter(({ systemName }) => systemName === system)
    .flatMap(({ hostname, port, evidence }) => {
      const weak = (evidence[0]?.notes ?? []).flatMap((note) => /^weak: ((?:cipher|MAC) [^.]+)\./.exec(note)?.[1] ?? []);
      return weak.length > 0 ? [`Weak today on ${hostname}:${port}: ${weak.join('; ')}. Switch ${weak.length === 1 ? 'it' : 'them'} off.`] : [];
    });

/** The ticket for work that started from a system. None once nothing of it is left to fix. */
function systemTicketOf(item: S['WorkItem'], servers: S['EndpointCapability'][], owner: string | undefined): S['FindingTicket'] | null {
  const open = servers.filter(({ systemName, status }) => systemName === item.systemName && status === 'negative');
  if (!item.systemName || item.status === 'verifiedClosed' || open.length === 0) return null;
  const one = open.length === 1;
  return {
    title: item.title,
    body: [
      'What is wrong',
      one ? 'The server does not use quantum-safe key exchange.' : `${open.length} server addresses do not use quantum-safe key exchange.`,
      `Last checked: ${ticketDay(open[0]?.lastTestedAt)}.`,
      `Work item ${item.publicId}.`,
      '',
      'Why it matters',
      'Traffic recorded today could be read later with a quantum computer.',
      '',
      'Where',
      `System: ${item.systemName}`,
      `${one ? 'Server address' : 'Server addresses'}: ${open.map(({ hostname, port }) => `${hostname}:${port}`).join(', ')}`,
      `Machine: ${[...new Set(open.map(({ assetName }) => assetName))].join(', ')}`,
      `Owner: ${owner ?? 'none on record'}`,
      '',
      'What to do',
      ...open.map(({ takes }) => `What it takes: ${NEEDS[takes?.verdict ?? ''] ?? 'not known'}. ${takes?.step ?? 'Find out what it runs.'}`),
      ...weakLines(servers, item.systemName),
      item.dueDate ? `Finish by ${ticketDay(item.dueDate)}.${item.overdue ? ' That date has passed.' : ''}` : 'No due date is set.',
      'If it goes wrong: put back the version and the settings from before the change.',
      '',
      'How to check it is fixed',
      `Scan again after the change. The scan has to find every address of ${item.systemName} quantum-safe.`,
    ].join('\n'),
  };
}

/** The server writes this text from the same fields, in the same order. */
function ticketOf({ summary: f, nextAction: next, machines, assessments }: Finding, address: string): S['FindingTicket'] {
  return {
    title: f.title,
    body: [
      'What is wrong',
      assessments[0]?.reason ?? 'The rule is not met.',
      `Last seen: ${ticketDay(f.lastFailureObservedAt)}.`,
      `Finding ${f.publicId}, rule ${f.ruleKey}, to be met by ${ticketDay(f.policyDeadline)}. The policy is made up for a demonstration.`,
      '',
      'Why it matters',
      'Traffic recorded today could be read later with a quantum computer.',
      '',
      'Where',
      `System: ${f.systemName}`,
      `Service: ${f.serviceName}, path step ${f.segmentName}`,
      `Server address: ${address}`,
      'Machines to change:',
      ...(machines ?? []).map((m) => `- ${m.name} (${m.program}, ${m.release?.replace('|', ' ')})`),
      `Owner: ${f.owner?.name ?? 'none on record'}`,
      '',
      'What to do',
      next?.action ?? 'not known',
      ...(next?.knownGoodVersions.length ? [`Known to work: ${next.knownGoodVersions.join(', ')}.`] : []),
      `Finish by ${ticketDay(f.deadline)}.${f.overdue ? ' That date has passed.' : ''}`,
      `If it goes wrong: ${next?.rollback}`,
      '',
      'How to check it is fixed',
      next?.validation ?? 'not known',
    ].join('\n'),
  };
}

function finding(id: number, changes: Partial<S['FindingSummary']>, rest: Partial<Finding> = {}): Finding {
  return {
    summary: {
      id: uuid(800 + id),
      publicId: `fnd-${String(id).padStart(6, '0')}`,
      title: 'Payroll clients must use quantum-safe key exchange',
      status: 'open',
      currentResult: 'fail',
      purpose: 'keyEstablishment',
      ruleKey: 'kx-clients',
      policyFamily: 'pq-key-establishment',
      profileKey: 'fictional-pq-transition',
      fictionalPolicy: true,
      serviceId: PAYROLL.id,
      serviceName: 'Payroll',
      segmentId: uuid(201),
      segmentName: 'Clients → gateway',
      clientGroup: 'payroll-clients',
      owner: PAYROLL.owner,
      firstDetectedAt: POLICY_AT,
      lastAssessedAt: POLICY_AT,
      lastFailureObservedAt: '2026-12-01T14:41:27.515Z',
      supportingCount: 2,
      reopenCount: 0,
      workItem: null,
      exceptionStatus: null,
      deadline: '2027-03-31',
      overdue: false,
      priority: priority(id, 'Payroll'),
      reviewReasons: [],
      policyDeadline: '2027-03-31',
      dateWarnings: [],
      systemName: 'Payroll',
      ...changes,
    },
    nextAction: {
      action: 'Upgrade the TLS stack used by the affected payroll clients.',
      rationale: "2 connections on 'Clients → gateway' of Payroll use a method this rule does not accept. That shows what was used, not why.",
      impactedVersions: ['OpenJDK 17.0.9'],
      knownGoodVersions: ['OpenJDK 21.0.5'],
      changeOwner: 'Payroll Platform',
      validation: 
        'After the change, at least 3 new connections from the same client group on the same path must use an accepted method and be confirmed as completed, with none contradicting.',
      rollback: 'Restore the previous runtime from the software repository.',
    },
    assessments: assess(1).slice(0, 1),
    history: [
      {
        at: POLICY_AT,
        actor: 'policy evaluation',
        kind: 'detected',
        fromStatus: null,
        toStatus: 'open',
        note: '7 connections were seen on this path step in the window; 2 of them use a key exchange method the rule does not accept (X25519).',
        knownAsOf: POLICY_AT,
        details: null,
      },
    ],
    exceptions: [],
    evidenceFloor: null,
    version: String(800 + id),
    machines: [machine('batch-pay-01', 'java.exe', 'OpenJDK|17.0.9', 2, '2026-12-01T14:41:27.515Z', uuid(1008))],
    machineCount: 1,
    ...rest,
  };
}

const NEXT: Record<S['FindingStatus'], S['FindingStatus'][]> = {
  open: ['assigned'],
  assigned: ['inProgress', 'open'],
  inProgress: ['awaitingVerification', 'assigned'],
  awaitingVerification: ['verifiedClosed', 'inProgress'],
  verifiedClosed: [],
};

type Work = Omit<S['WorkItem'], 'findings' | 'allowedTransitions'> & { findingId: string | null };

function workItem(id: number, changes: Partial<Work>): Work {
  return {
    id: uuid(850 + id),
    publicId: `wk-${String(id).padStart(6, '0')}`,
    type: 'upgrade',
    title: 'Upgrade the runtime on the payroll batch clients',
    status: 'open',
    assignee: null,
    assigneeName: null,
    dueDate: null,
    overdue: false,
    blockers: null,
    changeReference: null,
    changeRecordedAt: null,
    implementer: null,
    verifiedBy: null,
    verifiedAt: null,
    createdBy: ANALYST,
    createdAt: POLICY_AT,
    updatedAt: POLICY_AT,
    version: String(900 + id),
    history: [{ at: POLICY_AT, actor: ANALYST, action: 'created', fromStatus: null, toStatus: 'open', note: null }],
    constraints: [],
    dateWarnings: [],
    findingId: uuid(801),
    ...changes,
  };
}

// --- connectors ---------------------------------------------------------------------------------

type MockConnector = S['Connector'] & { health: Omit<S['ConnectorHealth'], 'paused' | 'nextRunAt' | 'stoppedReason'> };

function connector(id: number, source: S['SourceStatus'], changes: Partial<S['Connector']> = {}): MockConnector {
  const base = {
    id: uuid(id),
    code: source.code,
    name: source.name,
    adapterKind: changes.adapterKind ?? source.adapterKind,
    scheduleMinutes: changes.scheduleMinutes ?? null,
    freshnessLimitMinutes: source.freshnessLimitMinutes ?? null,
    verification: source.verification ?? 'unverified',
  };
  const status = { fresh: 'ok', failed: 'failing', stale: 'stale', neverRun: 'neverRun', paused: 'paused' } as const;
  return {
    ...base,
    adapterVersion: source.adapterVersion,
    permittedEvidenceStates: ['observed'],
    authoritative: false,
    paused: false,
    nextRunAt: null,
    config: {},
    stoppedReason: null,
    pull: false,
    version: String(1000 + id),
    adapter: {
      kind: base.adapterKind,
      adapterVersion: source.adapterVersion,
      supportedSchemaVersions: ['1'],
      acceptedContentTypes: ['application/json'],
      recordKinds: ['record'],
      evidenceStates: ['observed'],
      idStrategy: 'Native key of each record',
      deletionSemantics: 'Absence removes nothing',
      minimumPrivileges: 'Read access to the exported file',
      healthCheck: 'Age of the newest accepted run',
      fieldAllowlist: [],
    },
    ...changes,
    health: {
      ...base,
      status: changes.stoppedReason ? 'stopped' : status[source.status],
      lastSuccessfulRunAt: source.lastSuccessfulRunAt ?? null,
      lastAttemptAt: source.lastAttemptAt ?? null,
      lastOutcome: source.lastAttemptAt ? (source.status === 'failed' ? 'failed' : 'succeeded') : null,
      lastFailure: source.lastFailure ?? null,
      lastRunEmpty: false,
      lagMinutes: null,
      stale: source.status === 'stale',
      backlog: 0,
      lastRunCounts: source.lastRunCounts ?? null,
      lastRunId: source.lastRunCounts ? 'imp-000043' : null,
      hasCheckpoint: changes.pull ?? false,
    },
  };
}

const extraSource = (code: string, name: string, adapterKind: string): S['SourceStatus'] => ({
  code,
  name,
  adapterKind,
  adapterVersion: '1.0.0',
  status: 'fresh',
  verification: 'fixture',
  lastSuccessfulRunAt: SCANNED,
  lastAttemptAt: SCANNED,
  freshnessLimitMinutes: null,
  lastRunCounts: { total: 4, accepted: 4, rejected: 0, duplicate: 0, unresolved: 0 },
});

// --- state --------------------------------------------------------------------------------------

type State = ReturnType<typeof createState>;

const AUTHENTICATION = { purpose: 'handshakeAuthentication', ruleKey: 'auth-server', policyFamily: 'pq-authentication', deadline: '2028-12-31', policyDeadline: '2028-12-31', supportingCount: 1, lastFailureObservedAt: SCANNED } satisfies Partial<S['FindingSummary']>;
/** What a finding about the server itself holds: a scan showed it, so no client machine is named. */
const byScan = (name: string): Partial<Finding> => ({
  nextAction: {
    action: `Renew the certificate of ${name} with an ML-DSA key.`,
    rationale: `The newest scan read an RSA key on ${name}, which this rule does not accept.`,
    impactedVersions: [],
    knownGoodVersions: [],
    changeOwner: 'Owner of the server.',
    validation: 'A scan after the change has to find a quantum-safe signature on every address.',
    rollback: 'Put back the certificate from before the change.',
  },
  machines: [],
  machineCount: 0,
  assessments: [],
  history: [],
});

/** The two that the audit trail names: one still in force on a finding that still fails, one that ran out. */
const EXCEPTIONS: S['Exception'][] = [
  { n: 1, finding: 3, status: 'approved' as const, requestedAt: '2026-11-30T09:00:00Z', decidedAt: '2026-12-01T08:00:00Z', expiresAt: '2027-02-28T00:00:00Z', expiredAt: null, underlyingResult: 'fail' as const },
  { n: 2, finding: 4, status: 'expired' as const, requestedAt: '2026-10-30T09:00:00Z', decidedAt: '2026-11-01T08:00:00Z', expiresAt: '2026-12-01T07:30:00Z', expiredAt: '2026-12-01T07:30:00Z', underlyingResult: 'pass' as const },
].map(({ n, finding: about, ...own }) => ({
  id: uuid(1480 + n),
  publicId: `exc-00000${n}`,
  findingId: uuid(800 + about),
  findingPublicId: `fnd-00000${about}`,
  requestedBy: ANALYST,
  justification: 'The change needs a maintenance window.',
  compensatingMeasures: 'The server is reachable from the office network only.',
  residualExposure: 'Traffic recorded until the change could be read later.',
  approvalReference: `CHG-EX-00${n}`,
  decisionMaker: REVIEWER,
  reviewDate: own.expiresAt.slice(0, 10),
  version: String(1480 + n),
  ...own,
}));

function createState(site: MockSite) {
  const west = site.ref.code === 'west';
  const only = <T>(items: T[]): T[] => (west ? items : []);
  return {
    west,
    full: site.full ?? false,
    counter: 100,
    exclusions: only<S['Exclusion']>([
      {
        id: uuid(701),
        systemId: systemId('Training Lab'),
        systemName: 'Training Lab',
        reason: 'Isolated classroom equipment without production data.',
        status: 'approved',
        requestedBy: STEWARD,
        requestedAt: '2026-11-20T09:00:00Z',
        decidedBy: REVIEWER,
        decidedAt: '2026-11-21T09:00:00Z',
        approvalReference: 'FICTIONAL-EXC-014',
        effectiveFrom: '2026-11-21T00:00:00Z',
        expiresAt: '2027-06-30T00:00:00Z',
        version: '1',
      },
    ]),
    profiles: only<S['PolicyProfile']>([
      {
        id: uuid(600),
        key: 'fictional-pq-transition',
        name: 'Fictional PQ transition profile',
        description: 'Synthetic rules used to exercise assessment, findings and verification.',
        ownerName: 'Jordan Blake',
        reference: 'FICTIONAL-POL-001',
        fictional: true,
        activeVersion: 1,
        versions: [policyVersion(1, 'active'), policyVersion(2, 'draft')],
      },
    ]),
    assessments: only(assess(1)),
    findings: only([
      finding(1, { supportingCount: 2 }),
      finding(
        2,
        {
        title: 'Timekeeping clients must use quantum-safe key exchange',
        serviceId: uuid(102),
        serviceName: 'Timekeeping',
        segmentId: uuid(203),
        segmentName: 'Clients → web',
        clientGroup: 'office-workstations',
        owner: null,
        ruleKey: 'kx-timekeeping',
        systemName: 'Timekeeping',
        firstDetectedAt: TIMEKEEPING_AT,
        lastAssessedAt: TIMEKEEPING_AT,
        lastFailureObservedAt: TIMEKEEPING_SEEN,
        deadline: '2026-11-30',
        policyDeadline: '2026-11-30',
        priority: priority(2, 'Timekeeping', '-2 days'),
        overdue: true,
        supportingCount: 1,
        reviewReasons: ['No corrective work has been requested.'],
      },
        {
          nextAction: {
            action: 'Update the browser on the affected workstation.',
            rationale:
              "1 connection on 'Clients → web' of Timekeeping uses a method this rule does not accept. That shows what was used, not why.",
            impactedVersions: ['Firefox 115.9.0'],
            knownGoodVersions: ['Firefox 140.0.0'],
            changeOwner: 'Owner of the client release.',
            validation:
              'After the change, at least 3 new connections from the same client group on the same path must use an accepted method and be confirmed as completed, with none contradicting.',
            rollback: 'Restore the previous version from the software repository.',
          },
          machines: [machine('wks-time-07', 'firefox.exe', 'Firefox|115.9.0', 1, TIMEKEEPING_SEEN, null)],
          assessments: assess(1, { createdAt: TIMEKEEPING_AT, windowFrom: '2026-11-19T00:00:00Z', windowTo: '2026-11-20T00:00:00Z', dataCutoff: TIMEKEEPING_AT })
            .slice(0, 1)
            .map((row) => ({
              ...row,
              id: uuid(690),
              ruleKey: 'kx-timekeeping',
              reason: TIMEKEEPING,
              gaps: [],
              supportingFlowIds: [],
              sampleCount: 4,
              failingCount: 1,
              serviceId: uuid(102),
              segmentId: uuid(203),
              clientGroup: 'office-workstations',
              findingId: uuid(802),
            })),
          history: [
            {
              ...{ at: TIMEKEEPING_AT, actor: 'policy evaluation', kind: 'detected', fromStatus: null, toStatus: 'open' },
              ...{ note: TIMEKEEPING, knownAsOf: TIMEKEEPING_AT, details: null },
            },
          ],
        },
      ),
      // Those the exceptions are about.
      ...(site.full
        ? [
            finding(3, {
              ...AUTHENTICATION,
              title: 'Payroll server must prove who it is with a quantum-safe signature',
              ...{ priority: priority(3, 'Payroll', '760 days'), exceptionStatus: 'approved' },
            }, byScan('Payroll')),
            finding(4, {
              ...AUTHENTICATION,
              title: 'Timekeeping server must prove who it is with a quantum-safe signature',
              ...{ serviceId: uuid(102), serviceName: 'Timekeeping', systemName: 'Timekeeping', owner: null },
              ...{ segmentId: uuid(203), segmentName: 'Clients → web', clientGroup: 'office-workstations' },
              ...{ priority: priority(4, 'Timekeeping', '760 days'), status: 'verifiedClosed', currentResult: 'pass' },
            }, byScan('Timekeeping')),
          ]
        : []),
    ]),
    work: only([
      workItem(1, {
        status: 'awaitingVerification',
        assignee: 'demo|owner.west',
        assigneeName: 'Dana Whitfield',
        dueDate: '2027-01-15',
        changeReference: 'CHG-FICTIONAL-0042',
        changeRecordedAt: '2026-12-02T08:00:00Z',
        implementer: 'demo|owner.west',
        constraints: [
          {
            id: uuid(3990),
            serviceId: PAYROLL.id,
            serviceName: 'Payroll',
            kind: 'supplierResponse',
            product: 'Payroll Client',
            release: '4.2.0',
            linkedBy: 'installed',
            devices: ['ws-011'],
            summary: 'Payroll Client 4.2.0 needs release 5.0.0 (key establishment). Example Payroll Software promises it for Mar 31, 2027.',
            function: 'keyEstablishment',
            supplier: 'Example Payroll Software',
            response: 'plannedUpgrade',
            targetRelease: '5.0.0',
            committedDate: '2027-03-31',
            leadDays: null,
            earliestDate: '2027-03-31',
            reference: 'SUP-EX-0001',
            evidenceState: 'claimed',
            holdsUp: true,
          },
        ],
      }),
    ]),
    exceptions: site.full ? EXCEPTIONS : [],
    merges: [] as S['AssetMerge'][],
    snapshots: only([snapshot(1, 'Baseline before the change', FROM, TO, site.flows)]),
    matches: only<S['MatchCandidate']>([
      {
        id: uuid(951),
        observationId: uuid(1012),
        aspect: 'clientAsset',
        status: 'open',
        reasons: ["The sensor's computer name is an approved alias of more than one machine."],
        candidates: [
          { assetId: uuid(311), name: 'kiosk-04a' },
          { assetId: uuid(312), name: 'kiosk-04b' },
        ],
        createdAt: '2026-12-01T18:05:12Z',
        decidedAt: null,
        decidedBy: null,
        decisionReason: null,
        computer: 'KIOSK-04',
        serverName: 'files.example.test',
        observedAt: '2026-12-01T17:03:55.921Z',
      },
      {
        id: uuid(952),
        observationId: uuid(1011),
        aspect: 'endpoint',
        status: 'open',
        reasons: ["No server address in this site's inventory matches the name, port and transport of this connection."],
        candidates: null,
        createdAt: '2026-12-01T18:05:12Z',
        decidedAt: null,
        decidedBy: null,
        decisionReason: null,
        computer: 'LAB-PC-19',
        serverName: 'files.example.test',
        observedAt: '2026-12-01T16:40:09.318Z',
      },
      ...site.flows
        .filter(({ id, matchStatus }) => matchStatus === 'unresolved' && id !== uuid(1011))
        .map((flow, index): S['MatchCandidate'] => ({
          id: uuid(953 + index),
          observationId: flow.id,
          ...{ aspect: 'endpoint', status: 'open', reasons: flow.matched.reasons, candidates: null },
          createdAt: flow.ingestedAt,
          ...{ decidedAt: null, decidedBy: null, decisionReason: null },
          computer: flow.client.computer,
          serverName: flow.server.name ?? null,
          observedAt: flow.observedAt,
        })),
    ]),
    divers: [] as S['Diver'][],
    diverNames: {} as Record<string, S['DiverPublicName'][]>,
    certificateAlerts: [] as S['CertificateAlert'][],
    connectors: [
      ...site.sources.filter((source) => source !== RELAY && !EXTRA_SOURCES.includes(source)).map((source, index) => connector(1100 + index, source)),
      ...only([
        ...EXTRA_SOURCES.map((source, index) =>
          connector([1110, 1111, 1113, 1114, 1115, 1116][index] ?? 0, source, {
            permittedEvidenceStates: { cbom: ['declared'], context: ['claimed', 'declared'], 'west-facts': ['declared', 'claimed', 'tested'] }[source.code] ?? ['observed'],
          }),
        ),
        connector(
          1112,
          RELAY,
          {
            pull: true,
            scheduleMinutes: 15,
            stoppedReason: 'The source sequence went backwards',
            config: { server: 'relay.example.test', database: 'relay', credential: 'reference only' },
          },
        ),
      ]),
    ],
    runs: structuredClone(site.imports),
    reports: only<S['ReportJob']>([
      {
        id: 'rpt-000001',
        kind: 'executiveReadiness',
        format: 'pdf',
        status: 'succeeded',
        requestedBy: ANALYST,
        requestedAt: '2026-12-02T07:00:00Z',
        finishedAt: '2026-12-02T07:00:03Z',
        from: FROM,
        to: TO,
        asOf: null,
        fileName: 'cove-executive-readiness-rpt-000001.pdf',
        sizeBytes: 64,
        sha256: 'ab'.repeat(32),
        rowCount: 2,
        failureCode: null,
      },
    ]),
  };
}

function snapshot(id: number, name: string, from: string, to: string, held: MockFlow[]): S['Snapshot'] {
  const flows = held.filter((flow) => {
    const at = Date.parse(flow.observedAt ?? '');
    return at >= Date.parse(from) && at < Date.parse(to);
  });
  return {
    id: uuid(900 + id),
    publicId: `snp-${String(id).padStart(6, '0')}`,
    name,
    windowFrom: from,
    windowTo: to,
    dataCutoff: '2026-12-02T00:00:00Z',
    status: 'frozen',
    createdBy: ANALYST,
    createdAt: '2026-12-02T06:00:00Z',
    metadata: {
      timezone: 'UTC',
      registryVersion: 'iana-tls-2026-11',
      sources: [{ code: 'cipherazzi', adapterKind: 'cipherazzi.publisher-jsonl', verification: 'fixture' }],
      activePolicies: [{ profile: 'fictional-pq-transition', version: 1, versionId: uuid(601) }],
      exclusions: [{ systemId: systemId('Training Lab'), approvalReference: 'FICTIONAL-EXC-014' }],
      samplingRule: 'Every accepted flow in the window',
    },
    summary: { flows: flows.length, matched: flows.filter(({ matchStatus }) => matchStatus === 'matched').length, segments: [] },
    contentDigest: `sha256:${'cd'.repeat(32)}`,
  };
}

// --- static inventory ---------------------------------------------------------------------------

const asset = (id: number, name: string, system: string | null, changes: Partial<S['Asset']> = {}): S['Asset'] => ({
  id: uuid(id),
  name,
  assetClass: 'Server',
  operatingSystem: 'Linux',
  clientGroup: null,
  systemId: system && systemId(system),
  systemName: system,
  hostnames: [`${name}.west.example.test`],
  addresses: [],
  endpoints: [],
  software: [],
  source: 'CMDB snapshot',
  updatedAt: '2026-12-01T06:00:04Z',
  retiredAt: null,
  mergedInto: null,
  ...changes,
});

const ASSETS: S['Asset'][] = [
  asset(301, 'gw-payroll-01', 'Payroll', { assetClass: 'Gateway', endpoints: ['payroll.example.test:443'], software: ['Example Crypto Module 3.1.4 (installed)', 'Example Gateway Appliance 11.3 (installed)'] }),
  asset(302, 'app-payroll-01', 'Payroll', { software: ['ExampleTLS 3.2', 'Payroll Backend 7.3.0 (installed)', 'Payroll Server 9.4 (installed)'] }),
  asset(303, 'web-time-01', 'Timekeeping', { endpoints: ['timekeeping.example.test:443'] }),
  asset(304, 'batch-pay-01', 'Payroll', { clientGroup: 'payroll-clients', software: ['OpenJDK 17.0.9'] }),
  asset(305, 'ws-011', null, { operatingSystem: 'Windows 11 Enterprise', assetClass: 'Workstation', clientGroup: 'payroll-clients', software: ['Payroll Client 4.2.0 (installed)'] }),
  asset(306, 'web-hr-01', 'HR Portal', { operatingSystem: OPERATING_SYSTEMS['web-hr-01'] ?? null, hostnames: ['hr-portal.example.test'], endpoints: ['hr-portal.example.test:443', 'hr-portal.example.test:22'], software: ['OpenSSL 3.5.4 (installed)'] }),
  asset(311, 'kiosk-04a', null, { assetClass: 'Workstation' }),
  asset(312, 'kiosk-04b', null, { assetClass: 'Workstation' }),
  asset(313, 'old-payroll-gw', 'Payroll', { retiredAt: '2026-06-01T00:00:00Z' }),
];

/** What the software lists above call installed. The other lists of the sample that name software on a machine read it from here. */
export const INSTALLED = ASSETS.filter(({ retiredAt }) => !retiredAt).flatMap(({ name: device, software }) =>
  software.flatMap((text) => {
    const [, product, release] = /^(.+) (\S+) \(installed\)$/.exec(text) ?? [];
    return product && release ? [{ device, product, release }] : [];
  }),
);

/** The machines of a system, by name. */
export const machinesOf = (system: string) => ASSETS.filter((row) => row.systemName === system).map(({ name }) => name);

export const assetId = (name: string) => ASSETS.find((row) => row.name === name)?.id;

/** The issuing authority and the root are both on record, and no public list names them. */
const OWN: S['CertificateIssuer'] = {
  ...{ kind: 'own', certain: false, isAuthority: false },
  basis: 'Its chain leads to Example Test Root CA, which is not on the list of public roots.',
};
const PUBLIC: S['CertificateIssuer'] = {
  ...{ kind: 'public', certain: false, isAuthority: false },
  basis: 'Its chain names Example Public Root, a public root of Example Trust Services (fictional).',
};
const NO_CHAIN: S['CertificateIssuer'] = {
  ...{ kind: 'unknown', certain: false, isAuthority: false },
  basis: 'Only the name of its issuer is on record, not the chain above it.',
};

/** As the server says it: the keys above are on record, of the sample's own authorities and of the public ones. */
const CLEAR: S['ChainDistrust'] = {
  ...{ answer: 'notAffected', date: null, days: null, beforeEnd: false, programs: [] },
  chainRead: true,
  basis: `${OWN.basis} No authority in the chain on record has a 256-bit elliptic curve key.`,
};
const CLEAR_PUBLIC: S['ChainDistrust'] = {
  ...CLEAR,
  basis:
    'No authority in the chain on record has a 256-bit elliptic curve key, and Example Public Root is a public root without one.',
};
const CHAIN_UNKNOWN: S['ChainDistrust'] = {
  ...{ ...CLEAR, answer: 'unknown', beforeEnd: true, chainRead: false },
  basis: NO_CHAIN.basis,
};

const certificate = (id: number, name: string, changes: Partial<S['Certificate']>): S['Certificate'] => ({
  id: uuid(id),
  sha256: String(id).padStart(4, '0').repeat(16),
  subjectCommonName: name,
  subjectAlternativeNames: [name],
  issuerCommonName: 'Example Test Issuing CA',
  serialNumber: String(id),
  notBefore: '2026-01-01T00:00:00Z',
  notAfter: '2027-01-01T00:00:00Z',
  daysToExpiry: 30,
  subjectKeyAlgorithm: 'RSA',
  subjectKeyBits: 3072,
  subjectKeyClassification: 'classical',
  signatureAlgorithm: 'sha256WithRSAEncryption',
  signatureClassification: 'classical',
  origin: 'context',
  evidenceState: 'declared',
  observedUses: 0,
  binding: 'Not seen in use. An issued certificate does not show where, or whether, a server uses it.',
  uses: [],
  evidenceId: null,
  source: 'Context files',
  replaced: false,
  issuer: OWN,
  renewalLimitDays: null,
  renewalLimitBy: null,
  chainDistrust: CLEAR,
  ...changes,
});

/** Seen by the scan, in this place of the chain a server sent. */
const presented = (role: string, chainPosition: number, hostname: string): Partial<S['Certificate']> => ({
  observedUses: 1,
  binding: 'Seen in use once.',
  evidenceState: 'observed',
  source: 'Weekly TLS scan',
  uses: [
    {
      ...{ role, chainPosition, hostname, port: 443, observationId: null },
      ...{ evidenceState: 'observed', method: 'scan', observedAt: SCANNED },
    },
  ],
});

const CERTIFICATES: S['Certificate'][] = [
  // Issued for a year by a public authority: still valid, and the next one has to be shorter.
  certificate(1201, 'payroll.example.test', {
    issuerCommonName: 'Example Public TLS CA 1',
    issuer: PUBLIC,
    chainDistrust: CLEAR_PUBLIC,
    renewalLimitDays: 200,
    observedUses: 1,
    binding: 'Seen in use at 1 place.',
    evidenceState: 'observed',
    source: 'Weekly TLS scan',
    uses: [
      {
        role: 'serverLeaf',
        chainPosition: 0,
        observationId: null,
        hostname: 'payroll.example.test',
        port: 443,
        evidenceState: 'observed',
        method: 'scan',
        observedAt: SCANNED,
      },
    ],
  }),
  certificate(1202, 'future-payroll.example.test', {
    issuerCommonName: 'Example Partner CA',
    issuer: NO_CHAIN,
    chainDistrust: CHAIN_UNKNOWN,
    subjectKeyAlgorithm: 'ML-DSA-65',
    subjectKeyBits: null,
    subjectKeyClassification: 'postQuantum',
    daysToExpiry: 395,
    notAfter: '2028-01-01T00:00:00Z',
    // An export puts it on the gateway. Nobody has seen it there, so it is not in use.
    observedUses: 1,
    binding: 'Declared at 1 place, not seen in use.',
    uses: [
      {
        ...{ role: 'serverLeaf', chainPosition: null, observationId: null, hostname: 'payroll.example.test', port: 443 },
        ...{ evidenceState: 'declared', method: 'statement', observedAt: null },
      },
    ],
  }),
  certificate(1203, 'reports.example.test', { daysToExpiry: -12, notAfter: '2026-11-20T00:00:00Z' }),
  // Renewed by a tool, and already shorter than any limit but the last. The status page is a second name on this server.
  certificate(1207, 'status.example.test', {
    ...presented('serverLeaf', 0, 'timekeeping.example.test'),
    issuerCommonName: 'Example Public TLS CA 1',
    issuer: PUBLIC,
    chainDistrust: CLEAR_PUBLIC,
    notBefore: '2026-11-01T00:00:00Z',
    notAfter: '2027-01-30T00:00:00Z',
    daysToExpiry: 60,
  }),
  certificate(1204, 'timekeeping.example.test', {
    ...presented('serverLeaf', 0, 'timekeeping.example.test'),
    issuerCommonName: 'Example Test Post-Quantum CA',
    issuer: NO_CHAIN,
    chainDistrust: CHAIN_UNKNOWN,
    subjectKeyAlgorithm: 'ML-DSA-65',
    subjectKeyBits: null,
    subjectKeyClassification: 'postQuantum',
    signatureAlgorithm: 'ML-DSA-87',
    signatureClassification: 'postQuantum',
    daysToExpiry: 212,
    notAfter: '2027-07-02T00:00:00Z',
  }),
  // Its public authority has a P-256 key, so it stops being trusted before it ends.
  certificate(1208, 'intranet.example.test', {
    ...presented('serverLeaf', 0, 'intranet.example.test'),
    issuerCommonName: 'Example Public ECC CA 2',
    issuer: PUBLIC,
    renewalLimitDays: 100,
    notBefore: '2026-06-01T00:00:00Z',
    notAfter: '2027-06-01T00:00:00Z',
    daysToExpiry: 181,
    subjectKeyAlgorithm: 'id-ecPublicKey',
    subjectKeyBits: 384,
    signatureAlgorithm: 'ecdsa-with-SHA256',
    chainDistrust: {
      ...{ answer: 'affected', date: '2027-03-15', days: 102, beforeEnd: true, chainRead: true },
      programs: ['chrome', 'edge', 'firefox', 'apple'],
      basis: 'Example Public ECC CA 2, an authority in its chain, has a 256-bit elliptic curve key.',
    },
  }),
  certificate(1205, 'Example Test Issuing CA', {
    chainDistrust: null,
    issuer: { ...OWN, isAuthority: true },
    subjectAlternativeNames: [],
    issuerCommonName: 'Example Test Root CA',
    daysToExpiry: 1490,
    notAfter: '2031-01-01T00:00:00Z',
  }),
  // The kind of authority that is still trusted when a threat date such as 2035 comes.
  certificate(1206, 'Example Test Root CA', {
    chainDistrust: null,
    issuer: { ...OWN, isAuthority: true },
    subjectAlternativeNames: [],
    issuerCommonName: 'Example Test Root CA',
    subjectKeyBits: 4096,
    daysToExpiry: 6970,
    notAfter: '2046-01-01T00:00:00Z',
  }),
];

/** The authority that the intranet server sends with its certificate. For the sandbox: the tests count the small set above. */
const MORE_CERTIFICATES: S['Certificate'][] = [
  certificate(1209, 'Example Public ECC CA 2', {
    ...presented('intermediate', 1, 'intranet.example.test'),
    chainDistrust: null,
    issuer: { ...PUBLIC, isAuthority: true },
    issuerCommonName: 'Example Public Root',
    subjectAlternativeNames: [],
    subjectKeyAlgorithm: 'id-ecPublicKey',
    subjectKeyBits: 256,
    daysToExpiry: 1490,
    notAfter: '2031-01-01T00:00:00Z',
  }),
];

const losesTrust = (row: S['Certificate'], alert: S['CertificateAlert']) =>
  row.chainDistrust?.answer === 'affected' && row.chainDistrust.beforeEnd && (row.chainDistrust.days ?? Infinity) <= alert.daysBefore;

/** As the server ships them. */
const ROOT_PROGRAMS: S['RootPrograms'] = {
  readOn: '2026-12-27',
  programs: [
    {
      ...{ id: 'windows', name: 'Windows', date: '2027-02-23' },
      says: 'Microsoft will remove trust in the ECDSA P-256 root certificates of its program. It names roots only.',
      title: 'Microsoft Trusted Root Program, December 4, 2026',
      url: 'https://raw.githubusercontent.com/TrustedRootProgram/Program-Requirements/main/Announcements.md',
    },
    {
      ...{ id: 'chrome', name: 'Chrome', date: '2027-03-15' },
      says: 'Site certificates under a root of the Chrome Root Store are blocked if any authority in the chain has a P-256 key, whenever they were issued. Private authorities trusted locally are not affected. The date could move earlier.',
      title: 'Chrome Root Program, CCADB list',
      url: 'https://groups.google.com/a/ccadb.org/g/public/c/E4M_IG6VT_o',
    },
    {
      ...{ id: 'edge', name: 'Edge', date: '2027-03-15' },
      says: 'By this date, site certificates that chain to an authority with a P-256 key get a full-page warning, also in apps with WebView2. The post does not mention private authorities.',
      title: 'Microsoft Edge Blog, December 4, 2026',
      url: 'https://blogs.windows.com/msedgedev/2026/12/04/post-quantum-certificate-changes-coming-to-microsoft-edge/',
    },
    {
      ...{ id: 'firefox', name: 'Firefox', date: '2027-03-15' },
      says: 'Intermediate and root certificates with a P-256 key are no longer trusted in public chains, for TLS.',
      title: 'Mozilla, dev-security-policy, December 10, 2026',
      url: 'https://groups.google.com/a/mozilla.org/g/dev-security-policy/c/Hz2eddjL68c',
    },
    {
      ...{ id: 'apple', name: 'Apple', date: '2027-03-15' },
      says: 'Every authority certificate in Apple’s program with a P-256 key is blocked, for every purpose, email included.',
      title: 'Apple Root Program policy 2.1, section 1.7.1',
      url: 'https://raw.githubusercontent.com/apple/apple-root-program/main/policy.md',
    },
  ],
};

/** What osquery found in a store: one that the list has, and one that nobody has seen in use. */
const ON_MACHINES: S['InstalledCertificates'] = {
  total: 2,
  items: [
    {
      ...{ certificateId: null, sha1: 'ab'.repeat(20), subjectCommonName: 'batch.example.test', issuerCommonName: 'Example Issuing CA 2' },
      ...{ serialNumber: 'a41', notBefore: '2026-01-15T00:00:00Z', notAfter: '2027-01-15T00:00:00Z', daysToExpiry: 44 },
      ...{ keyAlgorithm: 'RSA', keySize: '2048', keyClassification: 'classical' },
      ...{ signatureAlgorithm: 'sha256WithRSAEncryption', signatureClassification: 'classical', evidenceState: 'installed' },
      ...{ machines: 4, on: ['app-041.example.test', 'app-042.example.test', 'app-043.example.test', 'app-044.example.test'], sources: ['osquery'] },
    },
    {
      ...{ certificateId: CERTIFICATES[0]?.id ?? null, sha1: 'cd'.repeat(20), subjectCommonName: 'payroll.example.test', issuerCommonName: 'Example Public TLS CA 1' },
      ...{ serialNumber: 'b42', notBefore: null, notAfter: CERTIFICATES[0]?.notAfter ?? null, daysToExpiry: CERTIFICATES[0]?.daysToExpiry ?? null },
      ...{ keyAlgorithm: 'RSA', keySize: '2048', keyClassification: 'classical' },
      ...{ signatureAlgorithm: 'sha256WithRSAEncryption', signatureClassification: 'classical', evidenceState: 'installed' },
      ...{ machines: 1, on: ['app-041.example.test'], sources: ['osquery'] },
    },
  ],
};

/** The steps as the server ships them, and the renewals of the three public certificates above. */
const publicLifetimes = (owners: boolean): S['PublicLifetimes'] => ({
  source: {
    title: 'CA/Browser Forum, Baseline Requirements 2.3.2, section 6.3.2',
    url: 'https://cabforum.org/working-groups/server/baseline-requirements/requirements/',
    readOn: '2026-12-27',
  },
  steps: [
    { from: '2026-03-15', days: 200 },
    { from: '2027-03-15', days: 100 },
    { from: '2029-03-15', days: 47 },
  ],
  ...{ certificates: 3, longer: 2, renewalsPerYear: [9, 13, 24], issuerLimits: [] },
  owners: owners
    ? [
        { name: 'Ines Marchetti', certificates: 1, renewalsPerYear: [2, 4, 8] },
        { name: 'Dana Whitfield', certificates: 1, renewalsPerYear: [2, 4, 8] },
        { name: null, certificates: 1, renewalsPerYear: [5, 5, 8] },
      ]
    : null,
});

const BOM: S['BomSummary'] = {
  id: uuid(1301),
  serialNumber: 'urn:uuid:00000000-0000-4000-8000-000000001301',
  documentVersion: 1,
  specVersion: '1.6',
  rootName: 'Payroll Backend',
  rootVersion: '7.3.0',
  supplierName: 'Example Software Ltd (fictional)',
  artifactDigest: null,
  componentCount: 8,
  dependencyCount: 1,
  cryptoAssets: 7,
  unresolvedReferences: ['pkg:generic/missing-lib@1.0'],
  hadSignature: false,
  matchMethod: 'productAndVersion',
  deployedOn: 'app-payroll-01',
  evidenceState: 'declared',
  createdAt: '2026-11-01T00:00:00Z',
  knownAt: SCANNED,
  source: 'CycloneDX files',
  evidenceId: null,
};

const component = (id: number, name: string, changes: Partial<S['BomComponent']>): S['BomComponent'] => ({
  id: uuid(id),
  bomRef: name,
  parentBomRef: null,
  componentType: 'library',
  name,
  version: null,
  purl: null,
  cryptoAssetType: null,
  primitive: null,
  parameterSetIdentifier: null,
  function: null,
  classification: null,
  observedInUse: false,
  evidenceId: null,
  ...changes,
});

/** The seven that the CBOM of this bill lists in cboms.ts. */
const BOM_CRYPTO = (
  [
    ['RSA-2048', 'algorithm', 'signature', '2048', 'signature', 'classical'],
    ['X25519', 'algorithm', 'key-agree', null, 'keyEstablishment', 'classical'],
    ['AES-256-GCM', 'algorithm', 'ae', '256', 'dataProtection', 'symmetric'],
    ['SHA-256', 'algorithm', 'hash', '256', 'hash', 'hash'],
    ['TLS 1.3', 'protocol', null, null, null, null],
    ['ML-KEM-768', 'algorithm', 'kem', '768', 'keyEstablishment', 'postQuantum'],
    ['X25519MLKEM768', 'algorithm', 'combiner', null, 'keyEstablishment', 'hybrid'],
  ] as const
).map(([name, cryptoAssetType, primitive, parameterSetIdentifier, use, classification], index) =>
  component(1312 + index, name, {
    bomRef: `crypto/${cryptoAssetType}/${name.toLowerCase().replace(' ', '-')}`,
    componentType: 'cryptographic-asset',
    cryptoAssetType,
    primitive,
    parameterSetIdentifier,
    function: use,
    classification,
  }),
);

const LEADERS = new Set(['executiveReadiness', 'baselineComparison']);
const REPORT_KINDS: S['ReportKind'][] = [
  {
    kind: 'executiveReadiness',
    title: 'Executive readiness',
    description:
      'One front page for leaders: how many servers accept quantum-safe key exchange, certificates, biggest risks, cost, finish dates and what is not known. The figures behind it follow.',
    formats: ['pdf', 'json'],
    audience: 'aggregate',
  },
  {
    kind: 'baselineComparison',
    title: 'Baseline comparison',
    description:
      'Two dated snapshots compared: what is seen now and was not before, changed policies, and connections that behave differently.',
    formats: ['pdf', 'json'],
    audience: 'aggregate',
  },
  {
    kind: 'findings',
    title: 'Findings and work',
    description: 'Open findings with owner, due date and evidence age.',
    formats: ['csv', 'json'],
    audience: 'detail',
  },
  {
    kind: 'migrationPlan',
    title: 'Migration plan',
    description: 'Obligations, risk order, dependencies, milestones by date track, staffing and cost, pilots, training and what is unresolved.',
    formats: ['pdf', 'xlsx', 'csv', 'json'],
    audience: 'detail',
  },
  {
    kind: 'federalPlan',
    title: 'Federal migration plan',
    description: 'The migration plan in the nine parts OMB M-26-15 requires. Each missing part is named, with where to record it.',
    formats: ['pdf', 'xlsx', 'csv', 'json'],
    audience: 'detail',
  },
  {
    kind: 'federalInventory',
    title: 'Federal cryptographic inventory',
    description: 'One row for each system and quantum-vulnerable algorithm, with the items OMB M-23-02 lists. Missing items are counted at the top.',
    formats: ['xlsx', 'csv', 'json'],
    audience: 'detail',
  },
  {
    kind: 'protocolRegister',
    title: 'Protocol and cipher suite register',
    description: 'Protocols and cipher suites in use, with purpose and place, for PCI DSS requirement 12.3.3.',
    formats: ['xlsx', 'csv', 'json'],
    audience: 'detail',
  },
  {
    kind: 'certificateRegister',
    title: 'Certificate and device register',
    description: 'Certificates and the devices that present them, critical or important functions first, for the EU rules under DORA.',
    formats: ['xlsx', 'csv', 'json'],
    audience: 'detail',
  },
];

const identityUse = (use: Partial<S['IdentityUse']> & Pick<S['IdentityUse'], 'name' | 'classification'>): S['IdentityUse'] => ({
  kind: 'algorithm',
  use: 'signing',
  for: null,
  weakness: null,
  weaknessReason: null,
  unknownReason: null,
  note: null,
  basis: 'stated',
  keyId: null,
  certificateSha256: null,
  certificateName: null,
  notAfter: null,
  ...use,
});

/** What two uploaded files state: the sign-in provider of Payroll, and a domain that is about no system. */
const IDENTITY: S['IdentitySource'][] = [
  {
    id: uuid(1381),
    origin: 'dnssec',
    name: 'example.test',
    system: null,
    unresolvedReason: null,
    evidenceState: 'declared',
    savedAt: '2026-11-30T09:00:00Z',
    source: 'Sign-in and domain files',
    uses: [
      identityUse({ kind: 'key', for: 'keySigningKey', name: '13 (ECDSAP256SHA256)', classification: 'classical', basis: 'read', keyId: '20326' }),
      identityUse({ kind: 'delegation', use: 'digest', for: 'parentRecord', name: '2 (SHA-256)', classification: 'hash', basis: 'read', keyId: '20326' }),
    ],
  },
  {
    id: uuid(1382),
    origin: 'samlMetadata',
    name: 'https://login.example.test/saml',
    system: { id: uuid(101), name: 'Payroll' },
    unresolvedReason: null,
    evidenceState: 'declared',
    savedAt: '2026-11-30T09:00:00Z',
    source: 'Sign-in and domain files',
    uses: [
      identityUse({
        kind: 'certificate',
        for: 'identityProvider',
        name: 'RSA 2048',
        classification: 'classical',
        basis: 'read',
        certificateSha256: 'c3'.repeat(32),
        certificateName: 'login.example.test',
        notAfter: '2027-09-01T00:00:00Z',
      }),
      identityUse({
        for: 'identityProvider',
        name: 'rsa-sha1',
        classification: 'classical',
        weakness: 'disallowed',
        weaknessReason: 'SHA-1 is not allowed in new signatures.',
      }),
    ],
  },
];

function cryptoUses(flows: MockFlow[], west: boolean): S['CryptoUse'][] {
  const groups = Map.groupBy(
    flows.filter((flow) => flow.serviceId),
    (flow) => `${flow.segmentId}|${flow.selectedGroup}`,
  );
  const base = { parameters: null, peer: null, registryVersion: 'iana-tls-2026-11' };
  const observed = [...groups.values()].flatMap((own): S['CryptoUse'][] => {
    const [first] = own;
    if (!first) return [];
    const times = own.map((flow) => flow.observedAt).sort();
    return [
      {
        ...base,
        function: 'keyEstablishment',
        algorithm: first.selectedGroup ?? 'Unknown',
        rawId: null,
        classification: first.classification,
        family: null,
        components: first.classification === 'hybrid' ? ['X25519', 'ML-KEM-768'] : [],
        evidenceState: 'observed',
        method: 'packet',
        subjectKind: 'segment',
        subject: [first.matched.serviceName, first.matched.segmentName].filter(Boolean).join(' / '),
        serviceId: first.serviceId ?? null,
        segmentId: first.segmentId ?? null,
        provider: [...new Set(own.map((flow) => flow.client.release ?? 'unknown client'))].join(', '),
        peer: first.server.name ?? null,
        count: own.length,
        firstSeen: times[0] ?? null,
        lastSeen: times.at(-1) ?? null,
        unknownReason: first.selectedGroup ? null : 'The capture missed the ServerHello',
      },
    ];
  });
  if (!west) return observed;
  return [
    ...observed,
    {
      ...base,
      function: 'keyEstablishment',
      algorithm: 'ML-KEM-768',
      rawId: null,
      classification: 'postQuantum',
      family: 'ML-KEM',
      components: [],
      evidenceState: 'declared',
      method: 'bom',
      subjectKind: 'bom',
      subject: 'Payroll Backend 7.3.0',
      serviceId: null,
      segmentId: null,
      provider: 'ExampleTLS',
      count: 1,
      firstSeen: null,
      lastSeen: null,
      unknownReason: null,
    },
  ];
}

// --- requests -----------------------------------------------------------------------------------

const READS: Record<string, Permission> = {
  coverage: 'aggregates.read',
  scope: 'detail.read',
  snapshots: 'aggregates.read',
  reports: 'aggregates.read',
  connectors: 'connectors.read',
  observations: 'detail.read',
  imports: 'imports.read',
  assets: 'detail.read',
  applications: 'detail.read',
  certificates: 'certificates.read',
  'scan-results': 'detail.read',
  'certificate-alerts': 'certificates.read',
  'asset-merges': 'detail.read',
  'crypto-uses': 'detail.read',
  'identity-signatures': 'detail.read',
  boms: 'detail.read',
  matches: 'detail.read',
  findings: 'findings.read',
  'work-items': 'findings.read',
  exceptions: 'findings.read',
  policies: 'findings.read',
  'policy-templates': 'findings.read',
  assessments: 'findings.read',
};
const WRITES: Record<string, Permission> = {
  findings: 'work.write',
  'work-items': 'work.write',
  exceptions: 'exceptions.request',
  policies: 'policy.evaluate',
  'policy-templates': 'policy.write',
  scope: 'scope.write',
  snapshots: 'snapshots.write',
  matches: 'matches.decide',
  assets: 'matches.decide',
  'asset-merges': 'matches.decide',
  'priority-overrides': 'plan.write',
  connectors: 'connectors.write',
  divers: 'connectors.write',
  'certificate-alerts': 'policy.write',
  imports: 'imports.write',
};

export type G2Context = {
  request: Request;
  user: MockUser;
  site: MockSite;
  segments: string[];
  params: URLSearchParams;
  window: S['Window'];
  flows: MockFlow[];
  json: Reply;
  fail: Fail;
  /** The threat date in force, for a role that may read it. */
  threat?: () => Promise<S['ThreatDate'] | null>;
};

/**
 * Made-up history for the console's development server and tests: tests arrive, one server is upgraded, two days have no
 * record. The last day equals what `capability` answers. The real demo has no such history: COVE never fills in days.
 */
function capabilityHistory(state: State, window: S['Window'], seen: boolean, more: boolean): S['CapabilityHistory'] {
  const extra = more ? MORE_ENDPOINTS.length : 0;
  const counts = (offered: number, nist: number, negative: number, untested: number): S['CapabilityCounts'] => ({
    ...{ total: offered + negative + untested, offered, nist, negative, conflicting: 0, untested, stale: 0 },
  });
  const day = (date: number): S['CapabilityDay'] => {
    const at = new Date(Date.UTC(2026, 10, date)).toISOString().slice(0, 10);
    const [all, tls, ssh] =
      date < 15
        ? [counts(1, 0, 2 + extra, 2), counts(0, 0, 2 + extra, 2), counts(1, 0, 0, 0)]
        : date < 24
          ? [counts(2, 1, 2 + extra, 1), counts(1, 1, 2 + extra, 1), counts(1, 0, 0, 0)]
          : [counts(3, 2, 1 + extra, 1), counts(2, 2, 1 + extra, 1), counts(1, 0, 0, 0)];
    return { day: at, recordedAt: `${at}T23:59:00Z`, all, tls, ssh };
  };
  const recorded = state.west && seen ? Array.from({ length: 23 }, (_, index) => day(index + 9)).filter(({ day: at }) => !['2026-11-18', '2026-11-19'].includes(at)) : [];
  const [from, to] = [(window.from ?? '2026-11-02').slice(0, 10), window.to ?? window.asOf];
  const days = recorded.filter(({ day: at }) => at >= from && `${at}T00:00:00Z` < to);
  return { window, recordedSince: days.length > 0 ? '2026-11-09' : null, days, definition: 'Server addresses by result at the end of each UTC day.' };
}

/** Answers gate G2 routes. Undefined means the route belongs to someone else. */
export function createG2(more = false) {
  const states = new Map<string, State>();

  async function handle(context: G2Context): Promise<Response | undefined> {
    const { request, user, site, segments, params, window, json, fail } = context;
    const [resource = '', id, child] = segments;
    const now = NOW;
    const write = request.method !== 'GET';
    const me = { roles: user.roles, entitlements: { evidence: user.evidence, export: false, approval: !!user.approval } };
    const state = states.get(site.ref.code) ?? createState(site);
    states.set(site.ref.code, state);

    const list = <T>(items: T[]) => json({ items, total: items.length, cut: false });
    const missing = () => fail(404, 'not_found', 'Not found');
    const stale = () => fail(409, 'stale_version', 'Conflict', 'The record changed after you read it. Read it again and retry.');
    const next = () => ++state.counter;
    const contains = (text: string | null | undefined) =>
      (text ?? '').toLowerCase().includes((params.get('search') ?? '').toLowerCase());
    const is = (key: string, value: unknown) => !params.has(key) || params.get(key) === String(value);
    const isStatus = (status: string) =>
      params.get('status') === 'active' ? status !== 'verifiedClosed' : is('status', status);

    // Deciding is a matter of the approval entitlement, everything else of the role.
    const decision =
      write && ((resource !== 'matches' && child === 'decisions') || segments[3] === 'decisions' || isPolicyAction(resource, child));
    const needed: Permission | undefined = !write
      ? READS[resource]
      : child === 'priority-override'
        ? 'plan.write'
        : resource === 'policies' && !id
          ? 'policy.write'
          : WRITES[resource];
    // Asking for the active policy to be retired is open to whoever may write policies. Confirming it is a decision.
    const asks = resource === 'policies' && (child === 'retire' || child === 'keep') && can(me, 'policy.write');
    if (decision ? !me.entitlements.approval && !asks : needed && !can(me, needed)) {
      return fail(403, 'forbidden', 'Forbidden', !decision && needed ? `This needs the role ${eitherRole(rolesWith(needed))}.` : 'Deciding this needs an account that may approve.');
    }
    const isForm = request.headers.get('Content-Type')?.includes('multipart/form-data');
    const body = write && !isForm ? ((await request.json().catch(() => ({}))) as Record<string, unknown>) : {};
    const seen = Date.parse(window.to ?? TO) > Date.parse('2026-12-01T12:00:00Z') && Date.parse(window.asOf) > Date.parse(SCANNED);

    const viewWork = (item: Work): S['WorkItem'] => {
      const { findingId, ...rest } = item;
      return {
        ...rest,
        overdue: item.status !== 'verifiedClosed' && item.dueDate !== null && item.dueDate < now.slice(0, 10),
        findings: state.findings
          .filter(({ summary }) => summary.id === findingId)
          .map(({ summary: { id: key, publicId, title, currentResult } }) => ({
            ...{ id: key, publicId, title, status: item.status, currentResult },
          })),
        allowedTransitions: NEXT[item.status],
      };
    };
    const viewSummary = ({ summary }: Finding): S['FindingSummary'] => {
      const item = state.work.find((candidate) => candidate.findingId === summary.id);
      return {
        ...summary,
        status: item?.status ?? summary.status,
        workItem: item
          ? {
              id: item.id,
              publicId: item.publicId,
              status: item.status,
              assignee: item.assignee,
              assigneeName: item.assigneeName,
              dueDate: item.dueDate,
            }
          : null,
        exceptionStatus: state.exceptions.find((exception) => exception.findingId === summary.id)?.status ?? null,
      };
    };

    switch (resource) {
      case 'coverage':
        return json(coverage(state, window, seen, can(me, 'detail.read')));
      case 'capability':
        if (id === 'history') return json(capabilityHistory(state, window, seen, more));
        return json(capability(state, window, seen, can(me, 'detail.read'), more));

      case 'scope': {
        if (id !== 'exclusions') return missing();
        if (!write) return list(state.exclusions);
        const existing = state.exclusions.find((candidate) => candidate.id === child);
        if (child) {
          if (!existing) return missing();
          return decide(existing, body, user, now, String(next()), fail) ?? json(existing);
        }
        const system = SYSTEMS.find(([name]) => systemId(name) === body.systemId);
        if (!system) return missing();
        if (tooFar(body.expiresAt)) return fail(422, 'expiry_too_far', 'Invalid', 'An exclusion expires within 366 days.');
        const created: S['Exclusion'] = {
          id: uuid(700 + next()),
          systemId: String(body.systemId),
          systemName: system[0],
          reason: String(body.reason),
          status: 'requested',
          requestedBy: user.subject,
          requestedAt: now,
          decidedBy: null,
          decidedAt: null,
          approvalReference: null,
          effectiveFrom: (body.effectiveFrom as string | undefined) ?? null,
          expiresAt: String(body.expiresAt),
          version: String(next()),
        };
        state.exclusions.push(created);
        return json(created, 201);
      }

      case 'assets': {
        if (write) {
          const [kept, merged] = [id, body.mergedAssetId].map((wanted) => ASSETS.find((row) => row.id === wanted));
          if (!kept || !merged || child !== 'merge') return missing();
          if (kept === merged) return fail(422, 'same_asset', 'Invalid', 'An asset cannot be merged with itself.');
          if (state.merges.some((row) => row.status === 'active' && row.mergedAssetId === merged.id)) {
            return fail(409, 'merge_exists', 'Conflict', 'This asset is already merged into another one.');
          }
          const created: S['AssetMerge'] = {
            id: uuid(1600 + next()),
            siteId: uuid(1),
            survivingAssetId: kept.id,
            mergedAssetId: merged.id,
            status: 'active',
            decidedBy: user.subject,
            decidedAt: now,
            reason: String(body.reason),
            reversedBy: null,
            reversedAt: null,
            reverseReason: null,
          };
          state.merges.unshift(created);
          return json(created, 201);
        }
        const into = (row: S['Asset']) =>
          state.merges.find((merge) => merge.status === 'active' && merge.mergedAssetId === row.id)?.survivingAssetId ?? null;
        return list(
          (state.west ? ASSETS : []).map((row) => ({ ...row, mergedInto: into(row) })).filter(
            (row) => (contains(row.name) || contains(row.clientGroup)) && (!row.retiredAt || params.get('includeRetired') === 'true'),
          ),
        );
      }
      case 'asset-merges': {
        if (!write) return list(state.merges);
        const merge = state.merges.find((row) => row.id === id);
        if (!merge) return missing();
        if (merge.status === 'reversed') return fail(409, 'already_reversed', 'Conflict', 'This merge has already been reversed.');
        Object.assign(merge, { status: 'reversed', reversedBy: user.subject, reversedAt: now, reverseReason: body.reason });
        return json(merge);
      }
      case 'priority-overrides': {
        const held = state.findings.find(({ summary }) => summary.priority.override?.id === id);
        if (!held) return fail(409, 'already_ended', 'Conflict', 'This override has already ended.');
        held.summary.priority.override = null;
        return json({ id: id ?? '', endedAt: now, endedBy: user.subject, endReason: String(body.reason) } satisfies S['EndedPriorityOverride']);
      }
      case 'applications':
        return list(
          (state.west ? systems(state, true) : [])
            .filter((row) => contains(row.name))
            .map(
              (row): S['Application'] => ({
                id: row.id,
                name: row.name,
                systemClass: row.systemClass,
                environment: 'Production',
                lifecycle: 'Operational',
                criticality: row.criticality,
                highValue: HIGH_VALUE[row.name] === undefined ? null : HIGH_VALUE[row.name] === 'true',
                dataSensitivityEndDate: SECRET_UNTIL[row.name] ?? null,
                owner: row.owner,
                services: site.services.filter((service) => service.name === row.name).length,
                assets: ASSETS.filter((item) => item.systemName === row.name && !item.retiredAt).length,
                excluded: row.excluded,
                retiredAt: null,
              }),
            ),
        );
      case 'certificates': {
        const within = params.get('expiringWithinDays');
        const items = (state.west ? [...CERTIFICATES, ...(state.full ? MORE_CERTIFICATES : [])] : []).filter(
          (row) =>
            (contains(row.subjectCommonName) || contains(row.issuerCommonName) || contains(row.sha256)) &&
            (!params.get('uses') || certificateMatch(params.get('uses') ?? '', row) !== 'no') &&
            (within === null || (row.daysToExpiry !== null && row.daysToExpiry <= Number(within))),
        );
        const threat = params.has('search') || within !== null || params.has('goal') ? null : await context.threat?.();
        const outliving = items
          .filter(
            (row) =>
              row.issuer?.isAuthority &&
              row.subjectKeyClassification === 'classical' &&
              Date.parse(row.notAfter ?? '') > Date.parse(threat?.date ?? ''),
          )
          .sort((a, b) => (b.notAfter ?? '').localeCompare(a.notAfter ?? ''));
        return json({
          ...{ items, total: items.length, cut: false },
          outlivingAuthorities: threat?.date
            ? { threatDate: threat.date, yearOnly: threat.yearOnly, total: outliving.length, items: outliving }
            : null,
          publicLifetimes:
            state.west && !params.has('search') && within === null && !params.has('goal')
              ? publicLifetimes(can(me, 'aggregates.read'))
              : null,
          rootPrograms: ROOT_PROGRAMS,
          onMachines:
            state.west && !params.has('search') && within === null && !params.has('goal') && can(me, 'detail.read')
              ? ON_MACHINES
              : null,
        });
      }
      case 'crypto-uses':
        return list(
          cryptoUses(context.flows, state.west).filter(
            (row) =>
              is('function', row.function) &&
              is('classification', row.classification) &&
              (!params.has('seenIn') || params.get('seenIn') === (row.subjectKind === 'bom' ? 'products' : 'traffic')) &&
              (!params.get('algorithm') || matchOf(params.get('algorithm') ?? '', row.algorithm) !== 'no'),
          ),
        );
      case 'identity-signatures': {
        const about = params.get('serviceId');
        const items = state.west ? IDENTITY.filter(({ system }) => !about || system?.id === about) : [];
        return json({ items, total: items.length, cut: false, namesRead: '2026-12-27' });
      }
      case 'boms': {
        if (!id) return list(state.west ? [BOM] : []);
        if (!state.west || id !== BOM.id) return missing();
        return json({
          summary: BOM,
          components: [
            component(1311, 'ExampleTLS', { version: '3.2', purl: 'pkg:generic/exampletls@3.2' }),
            ...BOM_CRYPTO,
          ],
          dependencies: [{ ref: 'ExampleTLS', dependsOn: [], provides: BOM_CRYPTO.map(({ bomRef }) => bomRef) }],
          note: 'Declared by the supplier. It does not show that an algorithm is enabled or used.',
        } satisfies S['BomDetail']);
      }
      case 'findings': {
        if (!id) {
          return list(
            state.findings
              .map(viewSummary)
              .sort((a, b) => placement(a) - placement(b))
              .map((row, index) => ({ ...row, priority: { ...row.priority, rank: index + 1 } }))
              .filter(
                (row) =>
                  isStatus(row.status) &&
                  is('purpose', row.purpose) &&
                  is('result', row.currentResult) &&
                  is('overdue', row.overdue) &&
                  is('serviceId', row.serviceId),
              ),
          );
        }
        const found = state.findings.find(({ summary }) => summary.publicId === id || summary.id === id);
        if (!found) return missing();
        if (!write) {
          return json({
            ...found,
            ticket: ticketOf(found, `${(found.summary.systemName ?? '').toLowerCase().replace(' ', '-')}.example.test:443`),
            summary: viewSummary(found),
            exceptions: state.exceptions.filter((exception) => exception.findingId === found.summary.id),
            evidenceFloor: state.work.find((item) => item.findingId === found.summary.id)?.changeRecordedAt ?? null,
          } satisfies Finding);
        }
        if (child === 'priority-override') {
          const override: S['PriorityOverride'] = {
            id: uuid(1700 + next()),
            placement: body.placement as S['PriorityOverride']['placement'],
            reason: String(body.reason),
            decidedBy: user.subject,
            decidedAt: now,
            reviewDate: (body.reviewDate as string | undefined) ?? null,
          };
          found.summary.priority.override = override;
          return json(override, 201);
        }
        if (child !== 'work-items') return missing();
        const existing = state.work.find((item) => item.findingId === found.summary.id && item.status !== 'verifiedClosed');
        if (existing) return json(viewWork(existing));
        const created = workItem(state.work.length + 1, {
          type: body.type as S['WorkType'],
          title: (body.title as string | undefined) ?? found.summary.title,
          createdBy: user.subject,
          createdAt: now,
          updatedAt: now,
          findingId: found.summary.id,
        });
        state.work.push(created);
        return json(viewWork(created), 201);
      }

      case 'work-items': {
        if (!id && write) {
          const servers = capability(state, window, true, true, more).endpoints;
          const chosen = servers.find(({ endpointId }) => endpointId === body.endpointId);
          if (!chosen) return missing();
          const name = chosen.systemName ?? chosen.assetName;
          const active = state.work.find((item) => item.systemName === name && item.status !== 'verifiedClosed');
          if (active) return json(viewWork(active));
          if (!servers.some((server) => server.systemName === name && server.status === 'negative'))
            return fail(409, 'nothing_to_fix', 'Conflict', 'No current test shows that this system is not quantum-safe, so there is nothing to start work on.');
          const started = workItem(state.work.length + 1, {
            type: (body.type as S['WorkType'] | undefined) ?? 'investigation',
            title: (body.title as string | undefined) ?? `Make ${name} quantum-safe`,
            createdBy: user.subject,
            createdAt: now,
            updatedAt: now,
            findingId: null,
            systemName: name,
            history: [{ at: now, actor: user.subject, action: 'created', fromStatus: null, toStatus: 'open', note: `Started from the system ${name}.` }],
          });
          state.work.push(started);
          return json(viewWork(started), 201);
        }
        if (!id) {
          return list(state.work.filter((item) => isStatus(item.status) && is('assignee', item.assignee)).map(viewWork));
        }
        const item = state.work.find((candidate) => candidate.publicId === id || candidate.id === id);
        if (!item) return missing();
        if (!write) {
          const view = viewWork(item);
          const owner = systems(state, true).find(({ name }) => name === view.systemName)?.owner?.name;
          const ticket = can(user, 'detail.read') ? systemTicketOf(view, capability(state, window, true, true, more).endpoints, owner) : null;
          return json({ ...view, ticket });
        }
        return transition(item, body as S['TransitionRequest'], user, now, String(next()), fail) ?? json(viewWork(item));
      }

      case 'exceptions': {
        if (!write) return list(state.exceptions.filter((exception) => is('status', exception.status)));
        if (id) {
          const existing = state.exceptions.find((candidate) => candidate.id === id || candidate.publicId === id);
          if (!existing) return missing();
          const refused = decide(existing, body, user, now, String(next()), fail);
          if (!refused) existing.decisionMaker = user.subject;
          return refused ?? json(existing);
        }
        const found = state.findings.find(({ summary }) => summary.id === body.findingId);
        if (!found) return missing();
        if (Date.parse(String(body.expiresAt)) <= Date.parse(NOW)) {
          return fail(422, 'expiry_in_past', 'Invalid', 'An exception must expire in the future.');
        }
        if (tooFar(body.expiresAt)) return fail(422, 'expiry_too_far', 'Invalid', 'An exception expires within 366 days.');
        if (!body.compensatingMeasures) return fail(422, 'compensating_measures_required', 'Invalid', 'State what limits the risk meanwhile.');
        if (!body.residualExposure) return fail(422, 'residual_exposure_required', 'Invalid', 'State what stays exposed meanwhile.');
        const created: S['Exception'] = {
          id: uuid(1500 + next()),
          publicId: `exc-${String(state.exceptions.length + 1).padStart(6, '0')}`,
          findingId: found.summary.id,
          findingPublicId: found.summary.publicId,
          status: 'requested',
          requestedBy: user.subject,
          requestedAt: now,
          justification: String(body.justification),
          compensatingMeasures: (body.compensatingMeasures as string | undefined) ?? null,
          residualExposure: (body.residualExposure as string | undefined) ?? null,
          approvalReference: null,
          decisionMaker: null,
          decidedAt: null,
          reviewDate: (body.reviewDate as string | undefined) ?? null,
          expiresAt: String(body.expiresAt),
          expiredAt: null,
          version: String(next()),
          underlyingResult: found.summary.currentResult,
        };
        state.exceptions.push(created);
        return json(created, 201);
      }

      case 'policy-templates': {
        if (!write) return list(POLICY_TEMPLATES);
        const template = POLICY_TEMPLATES.find(({ key }) => key === id);
        if (!template) return missing();
        if (state.profiles.some(({ key }) => key === template.key)) {
          return fail(409, 'draft_exists', 'Conflict', 'A draft of this template is already waiting in this site. Review or change that one.');
        }
        const profile: S['PolicyProfile'] = {
          id: uuid(1800 + next()),
          key: template.key,
          name: template.name,
          description: `${template.notice} ${template.summary}`,
          ownerName: null,
          reference: `${template.sources[0]?.title}, ${template.sources[0]?.url}`,
          fictional: false,
          activeVersion: null,
          versions: [
            {
              ...policyVersion(1, 'draft'),
              id: uuid(1800 + next()),
              rules: template.rules,
              reasoning: `${template.notice} This starting point is not advice, and meeting it is not a statement of compliance.`,
              createdBy: user.subject,
              createdAt: now,
            },
          ],
        };
        state.profiles.push(profile);
        return json(profile, 201);
      }

      case 'policies': {
        if (!write) return list(state.profiles);
        if (!id) {
          const { profileKey, rules, reasoning, ...rest } = body as S['PolicyDraftRequest'];
          const problems = checkRules(rules);
          if (problems.length > 0) return fail(422, 'invalid_rules', 'Invalid', problems.join(' '));
          let target = state.profiles.find(({ key }) => key === profileKey);
          if (!target) {
            target = {
              id: uuid(1800 + next()),
              key: profileKey,
              name: rest.name ?? profileKey,
              description: rest.description ?? null,
              ownerName: rest.ownerName ?? null,
              reference: rest.reference ?? null,
              fictional: rest.fictional ?? false,
              activeVersion: null,
              versions: [],
            };
            state.profiles.push(target);
          }
          target.versions.push({
            ...policyVersion(target.versions.length + 1, 'draft'),
            id: uuid(1800 + next()),
            rules,
            reasoning: reasoning ?? null,
            createdBy: user.subject,
            createdAt: now,
          });
          return json(target, 201);
        }
        const profile = state.profiles.find(({ versions }) => versions.some((version) => version.id === id));
        const version = profile?.versions.find((candidate) => candidate.id === id);
        if (!profile || !version) return missing();
        if (child === 'evaluate') {
          const { simulate, snapshotId } = body as S['EvaluateRequest'];
          if (simulate && !snapshotId) {
            return fail(422, 'snapshot_required', 'Invalid', 'A simulation runs against a snapshot.');
          }
          if (!simulate && version.status !== 'active') {
            return fail(409, 'policy_not_active', 'Conflict', 'Only the active version can be evaluated.');
          }
          const fits = Date.parse(String(body.from)) <= Date.parse(FROM) && Date.parse(String(body.to)) >= Date.parse(TO);
          const made = fits
            ? assess(version.number, {
                windowFrom: String(body.from),
                windowTo: String(body.to),
                snapshotId: snapshotId ?? null,
                simulated: simulate ?? false,
                createdAt: now,
                createdBy: user.subject,
              }).map((row) => ({ ...row, id: uuid(20_000 + next()) }))
            : [];
          state.assessments.push(...made);
          return json({
            assessments: made,
            priorAssessments: [],
            note: simulate
              ? 'Simulation only. Findings, work items and the active policy are unchanged.'
              : 'Evaluated against the active version. A failure opens or updates a finding.',
          } satisfies S['Evaluation']);
        }
        if (body.version !== version.version) return stale();
        if (child === 'approve') {
          if (version.status !== 'draft') return fail(409, 'invalid_transition', 'Conflict', 'Only a draft can be approved.');
          Object.assign(version, { status: 'approved', approvedBy: user.subject, approvedAt: now });
        } else if (child === 'activate') {
          for (const other of profile.versions) if (other.status === 'active') Object.assign(other, { status: 'retired', effectiveTo: now });
          Object.assign(version, { status: 'active', effectiveFrom: now, activatedAt: now });
          profile.activeVersion = version.number;
        } else if (child === 'keep') {
          if (!version.retireRequestedBy) return fail(409, 'nothing_to_reverse', 'Conflict', 'Nobody asked for this version to be retired.');
          Object.assign(version, { retireRequestedBy: null, retireRequestedAt: null, retireReason: null });
        } else if (version.status === 'active' && !version.retireRequestedBy) {
          if (!body.reason) return fail(422, 'reason_required', 'Invalid', 'State why the active policy should be retired.');
          Object.assign(version, { retireRequestedBy: user.subject, retireRequestedAt: now, retireReason: String(body.reason) });
        } else if (version.status === 'active' && version.retireRequestedBy === user.subject) {
          return fail(409, 'self_approval', 'Conflict', 'Someone else has to confirm this.');
        } else {
          if (version.status === 'active') profile.activeVersion = null;
          Object.assign(version, { status: 'retired', retiredAt: now, effectiveTo: now });
        }
        version.version = String(next());
        return json(version);
      }
      case 'assessments':
        return list(
          state.assessments.filter(
            (row) => is('policyVersionId', row.policyVersionId) && is('snapshotId', row.snapshotId) && is('result', row.result),
          ),
        );

      case 'snapshots': {
        if (id === 'compare') {
          const [baseline, current] = ['baseline', 'current'].map((key) =>
            state.snapshots.find((candidate) => candidate.publicId === params.get(key)),
          );
          if (!can(me, 'detail.read')) return fail(403, 'forbidden', 'Forbidden');
          if (!baseline || !current) return missing();
          const counts = { hybrid: 6, postQuantum: 0, classical: 3, unknown: 1, total: 10, confirmed: 7, confirmedPq: 5 };
          const moved = baseline.windowFrom !== current.windowFrom || baseline.windowTo !== current.windowTo;
          return json({
            baseline: baseline.publicId,
            current: current.publicId,
            flowsOnlyInBaseline: moved ? site.flows.length : 0,
            flowsOnlyInCurrent: 0,
            flowsInBoth: moved ? 0 : site.flows.length,
            selectionChanged: 0,
            completionChanged: 0,
            changedFlowIds: [],
            segments: [
              { serviceId: PAYROLL.id, segmentId: uuid(201), baseline: counts, current: moved ? null : counts, coverage: moved ? 'lost' : 'both' },
            ],
            policyChanges: [],
            notes: moved ? ['The windows differ, so a change in counts may come from a different sample.'] : [],
          } satisfies S['SnapshotComparison']);
        }
        if (!write) return list(state.snapshots);
        const created = {
          ...snapshot(
            state.snapshots.length + 1,
            String(body.name),
            String(body.from),
            String(body.to),
            site.flows,
          ),
          createdBy: user.subject,
          createdAt: now,
        };
        state.snapshots.unshift(created);
        return json(created, 201);
      }

      case 'matches': {
        const status = params.get('status') ?? 'open';
        if (!write) return list(state.matches.filter((match) => match.status === status));
        const match = state.matches.find((candidate) => candidate.id === id);
        if (!match) return missing();
        const wanted = body.decision as S['MatchDecisionRequest']['decision'];
        if (wanted === 'confirm' && match.aspect === 'clientAsset' && !body.assetId) {
          return fail(422, 'asset_required', 'Invalid', 'Choose an asset from this site.');
        }
        const open = wanted === 'reverse';
        Object.assign(match, {
          status: open ? 'open' : wanted === 'confirm' ? 'confirmed' : 'rejected',
          decidedAt: open ? null : now,
          decidedBy: open ? null : user.subject,
          decisionReason: open ? null : body.reason,
        });
        return json(match);
      }

      case 'scan-results':
        return json({
          total: 1,
          items: [
            {
              address: '198.51.100.99',
              hostname: null,
              ports: [443],
              results: 1,
              lastTestedAt: SCANNED,
              sources: ['Weekly TLS scan (synthetic)'],
            },
          ],
        } satisfies S['ScannedOutside']);

      case 'certificate-alerts': {
        const firing = (alert: S['CertificateAlert']): S['CertificateAlert']['firing'] =>
          (state.west ? CERTIFICATES : [])
            .filter(
              (row) =>
                ((row.daysToExpiry !== null && row.daysToExpiry <= alert.daysBefore) || losesTrust(row, alert)) &&
                (!alert.subjectContains ||
                  (row.subjectCommonName ?? '').toLowerCase().includes(alert.subjectContains.toLowerCase())),
            )
            .map((row) => ({
              certificateId: row.id,
              subject: row.subjectCommonName,
              notAfter: row.notAfter,
              daysToExpiry: row.daysToExpiry ?? 0,
              stopsBeingTrustedOn: losesTrust(row, alert) ? (row.chainDistrust?.date ?? null) : null,
              daysToDistrust: losesTrust(row, alert) ? (row.chainDistrust?.days ?? null) : null,
              addresses: row.uses.flatMap((use) => (use.hostname && use.port ? [`${use.hostname}:${use.port}`] : [])),
            }));
        if (!write)
          return json({
            items: state.certificateAlerts.map((alert) => ({ ...alert, firing: firing(alert) })),
            sentOut: false,
          });
        if (request.method === 'DELETE') {
          state.certificateAlerts = state.certificateAlerts.filter((alert) => alert.id !== id);
          return new Response(null, { status: 204 });
        }
        const alert: S['CertificateAlert'] = {
          id: crypto.randomUUID(),
          name: String(body.name ?? ''),
          daysBefore: Number(body.daysBefore),
          subjectContains: body.subjectContains ? String(body.subjectContains) : null,
          createdBy: 'mock',
          createdAt: now,
          firing: [],
        };
        if (!alert.name || !Number.isInteger(alert.daysBefore) || alert.daysBefore < 0)
          return fail(422, 'invalid_days', 'Invalid', 'Give the number of days before expiry, from 0 to 3650.');
        state.certificateAlerts.push(alert);
        return json({ ...alert, firing: firing(alert) }, 201);
      }

      case 'divers': {
        const kinds: S['DiverKind'][] = [
          {
            kind: 'cipherazzi',
            name: 'Cipherazzi',
            summary: 'Watches connections on a host and reports which key exchange each one selected.',
            brings: 'Observed connections',
            standIn: true,
            available: true,
            platform: 'posix',
            installs: ['Creates one folder holding the diver\'s key.', 'To remove it: delete the folder.'],
            reportsEveryMinutes: null,
          },
          {
            kind: 'cipherazzi-windows',
            name: 'Cipherazzi on Windows',
            summary: 'Sends the connections Cipherazzi observes on a Windows computer.',
            brings: 'Observed connections',
            standIn: false,
            available: true,
            platform: 'windows',
            installs: ['Creates one folder holding the diver\'s key.', 'To remove it: delete the folder.'],
            reportsEveryMinutes: null,
          },
          {
            kind: 'tls-scan',
            name: 'TLS scan',
            summary: 'Finds TLS and SSH services in a network range you name and tests which key exchange each one accepts.',
            brings: 'Hosts, endpoints, scan results and certificates',
            standIn: false,
            available: true,
            platform: 'posix',
            installs: ['Creates one folder holding the diver\'s key.', 'To remove it: delete the folder.'],
            reportsEveryMinutes: null,
          },
          {
            kind: 'nessus',
            name: 'Nessus scanner',
            summary: 'Tests endpoints in a stated range and reports what each one can offer.',
            brings: 'Scan results',
            standIn: true,
            available: true,
            platform: 'posix',
            installs: ['Creates one folder holding the diver\'s key.', 'To remove it: delete the folder.'],
            reportsEveryMinutes: null,
          },
        ];
        if (id === 'kinds') return json({ items: kinds });
        if (id && child === 'names') {
          if (!state.divers.some((row) => row.id === id && row.kind === 'tls-scan')) return missing();
          const listed = (state.diverNames[id] ??= []);
          if (!write) return json({ items: listed, max: 50 });
          if (!user.roles.includes('platformAdministrator')) {
            return fail(403, 'forbidden', 'Forbidden', 'Only a platform administrator lists a public name for a scan.');
          }
          if (request.method === 'DELETE') {
            const at = listed.findIndex((row) => row.name === segments[3]);
            if (at < 0) return missing();
            listed.splice(at, 1);
            return new Response(null, { status: 204 });
          }
          const name = String(body.name ?? '').trim().replace(/\.$/, '').toLowerCase();
          if (!/^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*\.[a-z]{2,63}$/.test(name)) {
            return fail(422, 'invalid_name', 'Invalid', 'Give one full host name, for example www.example.com. An address, a range, a wildcard or a web address with https:// is not accepted.');
          }
          if (body.basis !== 'owned' && body.basis !== 'permitted') {
            return fail(422, 'basis_required', 'Invalid', 'Say whether your organization owns this name or has written permission to test it.');
          }
          if (body.confirmed !== true) {
            return fail(422, 'confirmation_required', 'Invalid', 'Confirm that your organization owns this name or has written permission to test it.');
          }
          if (listed.some((row) => row.name === name)) {
            return fail(409, 'name_listed', 'Conflict', "That name is already on this diver's list.");
          }
          const made: S['DiverPublicName'] = { name, basis: body.basis, addedBy: user.subject, addedAt: now, lastState: null, lastScanAt: null };
          listed.push(made);
          listed.sort((a, b) => a.name.localeCompare(b.name));
          return json(made, 201);
        }
        if (!write) return json({ items: state.divers });
        const install = (): S['DiverInstall'] => {
          const token = `${site.ref.code}.mock-token-${next()}`;
          return { token, path: `/divers/install/${token}`, expiresAt: new Date(Date.parse(NOW) + 3_600_000).toISOString() };
        };
        if (!id) {
          if (!user.roles.includes('platformAdministrator')) {
            return fail(403, 'forbidden', 'Forbidden', 'Only a platform administrator deploys a diver.');
          }
          const kind = kinds.find((row) => row.kind === body.kind);
          if (!kind)
            return fail(422, 'unknown_diver_kind', 'Invalid', 'This release has no diver of that kind.');
          if (!body.name)
            return fail(422, 'invalid_name', 'Invalid', 'Give the diver a name (200 characters at most).');
          if (!body.target) {
            return fail(
              422,
              'target_required',
              'Invalid',
              'Say where the diver will run and what it may observe (400 characters at most).',
            );
          }
          const made = install();
          const code = `diver-${String(next()).padStart(8, '0')}`;
          const diver: S['Diver'] = {
            id: `00000000-0000-4000-8000-0000000d${String(next()).padStart(4, '0')}`,
            code,
            name: String(body.name),
            kind: kind.kind,
            kindName: kind.name,
            brings: kind.brings,
            standIn: kind.standIn,
            target: String(body.target),
            status: 'awaiting',
            sourceCode: code,
            hostname: null,
            reportedVersion: null,
            requestedBy: user.subject,
            requestedAt: now,
            enrolledAt: null,
            lastSeenAt: null,
            lastDeliveryAt: null,
            revokedAt: null,
            installExpiresAt: made.expiresAt,
            reportsEveryMinutes: null,
            overdue: false,
            updateAvailable: false,
          };
          state.divers.unshift(diver);
          return json({ diver, install: made } satisfies S['DiverCreated'], 201);
        }
        const diver = state.divers.find((row) => row.id === id);
        if (!diver) return missing();
        if (child === 'install') {
          if (diver.status === 'revoked') {
            return fail(409, 'diver_revoked', 'Conflict', 'A revoked diver cannot be installed again. Deploy a new one.');
          }
          const made = install();
          diver.installExpiresAt = made.expiresAt;
          return json(made);
        }
        Object.assign(diver, { status: 'revoked', revokedAt: now, installExpiresAt: null });
        return json(diver);
      }

      case 'connectors': {
        if (id === 'health') return undefined;
        if (id === 'status') {
          return json({
            items: state.connectors.map(({ health, paused, nextRunAt, stoppedReason }) => ({
              ...health,
              ...{ paused, nextRunAt, stoppedReason },
              status: paused ? 'paused' : health.status,
            })) satisfies S['ConnectorHealth'][],
          });
        }
        const operator = can(me, 'connectors.write');
        const view = (row: MockConnector): S['Connector'] => {
          const { health, ...rest } = row;
          return { ...rest, freshnessLimitMinutes: health.freshnessLimitMinutes, config: operator ? rest.config : null };
        };
        const admin = user.roles.includes('platformAdministrator');
        if (id === 'adapters') {
          return list([...new Map(state.connectors.map(({ adapter }) => [adapter.kind, adapter])).values()]);
        }
        if (holdsSecret(body.config)) {
          return fail(422, 'secret_in_configuration', 'Invalid', 'Store the credential on the server and put only its name in the settings.');
        }
        if (/"not-stored"/.test(JSON.stringify(body.config ?? {}))) {
          return fail(422, 'credential_not_stored', 'Invalid', `No credential is stored under one of these names. ${WHERE_TO_STORE}`);
        }
        if (write && !id) {
          if (!admin) return fail(403, 'forbidden', 'Forbidden', 'Only a platform administrator creates connections.');
          const code = String(body.code);
          if (state.connectors.some((row) => row.code === code)) {
            return fail(409, 'code_in_use', 'Conflict', 'A connection with this code already exists in this site.');
          }
          const created = connector(
            1900 + next(),
            {
              ...extraSource(code, String(body.name), String(body.adapterKind)),
              status: 'neverRun',
              verification: 'unverified',
              lastSuccessfulRunAt: null,
              lastAttemptAt: null,
              lastRunCounts: null,
              freshnessLimitMinutes: (body.freshnessLimitMinutes as number | undefined) ?? null,
            },
            {
              permittedEvidenceStates: body.permittedEvidenceStates as string[],
              config: (body.config as Record<string, unknown> | undefined) ?? {},
            },
          );
          state.connectors.push(created);
          return json(view(created), 201);
        }
        if (!id) return list(state.connectors.map(view));
        const found = state.connectors.find((candidate) => candidate.id === id);
        if (!found) return missing();
        if (request.method === 'PATCH') {
          if (body.version !== found.version) return stale();
          if ((body.config !== undefined || body.name !== undefined || body.authoritative !== undefined) && !admin) {
            return fail(403, 'forbidden', 'Forbidden', 'Only a platform administrator changes connection settings.');
          }
          const every = body.scheduleMinutes as number | undefined;
          if (every !== undefined && (every < 5 || every > 44_640)) {
            return fail(422, 'invalid_schedule', 'Invalid', 'A schedule is 5 to 44640 minutes.');
          }
          if (typeof body.name === 'string') {
            if (state.connectors.some((row) => row !== found && row.name === body.name)) {
              return fail(409, 'name_in_use', 'Conflict', 'A connection with this name already exists in this site.');
            }
            found.name = body.name;
          }
          if (typeof body.authoritative === 'boolean') found.authoritative = body.authoritative;
          if (typeof body.paused === 'boolean') found.paused = body.paused;
          if (every !== undefined) found.scheduleMinutes = every;
          if (body.clearSchedule === true) found.scheduleMinutes = null;
          if (typeof body.freshnessLimitMinutes === 'number') {
            found.health.freshnessLimitMinutes = body.freshnessLimitMinutes > 0 ? body.freshnessLimitMinutes : null;
          }
          if (body.config !== undefined) {
            Object.assign(found, { config: body.config, verification: 'unverified' });
          }
          found.version = String(next());
          return json(view(found));
        }
        if (child === 'removal') {
          if (!admin) return fail(403, 'forbidden', 'Forbidden', 'Only a platform administrator removes a connection.');
          const counts: S['RemovalCounts'] = {
            systems: 1,
            services: 1,
            assets: 4,
            flows: 0,
            scanResults: 0,
            certificates: 0,
            facts: 0,
            shared: 2,
          };
          if (!write) {
            const { name, version } = found;
            return json({ id, name, version, counts, divers: 0, busy: false } satisfies S['RemovalPreview']);
          }
          if (body.name !== found.name) return fail(422, 'name_mismatch', 'Invalid', "Type the connection's name exactly.");
          if (body.version !== found.version) return stale();
          state.connectors.splice(state.connectors.indexOf(found), 1);
          return json(counts);
        }
        if (child === 'test') {
          return json({
            ok: false,
            code: found.pull ? 'network_unreachable' : 'file_source',
            safeMessage: found.pull
              ? 'The server did not answer. Nothing was read.'
              : 'This connection receives files, so there is no address to test.',
            facts: null,
          } satisfies S['ConnectionTest']);
        }
        if (child === 'runs') {
          if (!found.pull) return fail(409, 'not_a_pull_source', 'Conflict', 'This connection receives files or events.');
          if (found.paused) return fail(409, 'source_paused', 'Conflict', 'Resume the source first.');
          if (found.stoppedReason) return fail(409, 'source_stopped', 'Conflict', `${found.stoppedReason}. Reconcile it first.`);
          return json(accepted(startRun(state, found, 'commit', now)), 202);
        }
        return missing();
      }

      case 'imports': {
        if (!write) {
          const run = state.runs.find((candidate) => candidate.id === id);
          // A run finishes the first time it is asked about after it was accepted.
          if (run && !child && run.status === 'queued') run.status = 'running';
          else if (run && !child && run.status === 'running') {
            Object.assign(run, { status: run.mode === 'preview' ? 'previewed' : 'succeeded', finishedAt: now });
          }
          return undefined;
        }
        if (id === 'preview') {
          const form = await request.formData();
          const manifest = JSON.parse(String(form.get('manifest'))) as S['FileManifest'];
          const source = state.connectors.find((candidate) => candidate.code === manifest.sourceCode);
          if (!source || !form.get('file')) return fail(422, 'invalid_manifest', 'Invalid', 'Name a source and send a file.');
          return json(accepted(startRun(state, source, 'preview', now)), 202);
        }
        const preview = state.runs.find((candidate) => candidate.id === id);
        if (!preview || child !== 'commit') return missing();
        const source = state.connectors.find((candidate) => candidate.code === preview.source.code);
        return source ? json(accepted(startRun(state, source, 'commit', now)), 202) : missing();
      }

      case 'reports': {
        if (id === 'kinds') return list(REPORT_KINDS);
        if (!write && !id) {
          for (const job of state.reports) if (job.status === 'queued') Object.assign(job, { status: 'succeeded', finishedAt: now });
          // As in ReportEndpoints.cs: totals for everyone here, and who holds the right as roles, never as people.
          const items = state.reports.filter(({ kind }) => can(me, 'detail.read') || LEADERS.has(kind));
          const makers = USERS.filter((account) => account.export && account.sites.includes(site.ref.code)).flatMap(
            ({ roles }) => roles.filter((role) => can({ roles: [role] }, 'plan.read')),
          );
          return json({ items, total: items.length, makers: [...new Set(makers)].sort() });
        }
        const leader = child === 'download' && can(me, 'reports.leadership');
        const fetched = state.reports.find((candidate) => candidate.id === id);
        if ((write || child === 'download') && !user.export && !(leader && fetched && LEADERS.has(fetched.kind))) {
          return fail(403, 'export_entitlement_required', 'Forbidden', 'Creating a report needs an account that may create and download reports.');
        }
        if (write) {
          const wanted = body as S['ReportRequest'];
          const created: S['ReportJob'] = {
            id: `rpt-${String(state.reports.length + 1).padStart(6, '0')}`,
            kind: wanted.kind,
            format: wanted.format,
            status: 'queued',
            requestedBy: user.subject,
            requestedAt: now,
            finishedAt: null,
            from: wanted.from,
            to: wanted.to,
            asOf: wanted.asOf ?? null,
            fileName: `cove-${wanted.kind}-${site.ref.code}.${wanted.format}`,
            sizeBytes: 64,
            sha256: 'ef'.repeat(32),
            rowCount: 2,
            failureCode: null,
          };
          state.reports.unshift(created);
          return json({ id: created.id, status: 'queued', statusUrl: `/api/v1/reports/${created.id}` }, 202);
        }
        const job = state.reports.find((candidate) => candidate.id === id);
        if (!job) return missing();
        if (child !== 'download') return json(job);
        return new Response('service,result\r\nPayroll,fail\r\n', { headers: { 'Content-Type': 'text/csv' } });
      }
      default:
        return undefined;
    }

    function accepted(run: S['ImportRun']): S['ImportAccepted'] {
      return { id: run.id, status: run.status, statusUrl: `/api/v1/imports/${run.id}` };
    }
  }

  /** The runs of one site, including those started in this mock. */
  const runs = (site: MockSite) => states.get(site.ref.code)?.runs ?? site.imports;
  return { handle, runs };
}

const placement = ({ priority: { override } }: S['FindingSummary']) =>
  override ? (override.placement === 'first' ? -1 : 1) : 0;

const tooFar = (expiresAt: unknown) => Date.parse(String(expiresAt)) > Date.parse(NOW) + 366 * 86_400_000;
const WHERE_TO_STORE =
  'Ask the person who runs the COVE server to store it: one file that holds only the password or key, in the server\'s folder for credentials (.local/connection-keys with Docker Compose; an entry in the Secret named by connectors.existingSecret with Helm). The name of that file is the name to write here.';

const holdsSecret = (config: unknown) => /"(password|secret|token|key)"/i.test(JSON.stringify(config ?? {}));

/** The checks of the real API that a person meets first. */
function checkRules(rules: Partial<S['PolicyRuleSet']> | undefined): string[] {
  const own = Array.isArray(rules?.rules) ? rules.rules : [];
  return [
    ...(rules?.schema === 'cove.policy-rules/1' ? [] : ['schema must be cove.policy-rules/1.']),
    ...(own.length > 0 ? [] : ['rules must contain between 1 and 200 rules.']),
    ...own
      .filter(({ purpose, acceptedAlgorithms }) => !acceptedAlgorithms?.length && (purpose === 'keyEstablishment' || purpose === 'handshakeAuthentication'))
      .map((rule) => `rule '${rule.key}': acceptedAlgorithms must list between 1 and 100 algorithm names.`),
  ];
}

const isPolicyAction = (resource: string, child: string | undefined) =>
  resource === 'policies' && ['approve', 'activate', 'retire', 'keep'].includes(child ?? '');

/** What the mock says every checked file holds: more records than the ten it names. */
const PREVIEW_COUNTS = { total: 12, accepted: 12, rejected: 0, duplicate: 0, unresolved: 0 };
const PREVIEW_NAMES = Array.from({ length: 10 }, (_, index) => `ws-${String(index + 11).padStart(3, '0')}.example.test`);

function startRun(state: State, source: MockConnector, mode: S['ImportRun']['mode'], now: string): S['ImportRun'] {
  const run: S['ImportRun'] = {
    id: `imp-${String(++state.counter).padStart(6, '0')}`,
    status: 'queued',
    mode,
    source: { code: source.code, name: source.name },
    adapterKind: source.adapterKind,
    adapterVersion: source.adapterVersion,
    counts: mode === 'preview' ? { ...PREVIEW_COUNTS } : { total: 3, accepted: 3, rejected: 0, duplicate: 0, unresolved: 0 },
    ...(mode === 'preview' && { sample: PREVIEW_NAMES.map((name) => ({ kind: 'asset', name })) }),
    createdAt: now,
  };
  state.runs.unshift(run);
  return run;
}

type Decidable = {
  status: string;
  requestedBy: string;
  version: string;
  approvalReference: string | null;
  decidedAt: string | null;
};

/** Returns the refusal, or undefined after changing the record. */
function decide(
  record: Decidable & { decidedBy?: string | null },
  body: Record<string, unknown>,
  user: MockUser,
  now: string,
  version: string,
  fail: Fail,
): Response | undefined {
  if (body.version !== record.version) return fail(409, 'stale_version', 'Conflict', 'The record changed after you read it.');
  if (body.decision !== 'revoke') {
    if (record.status !== 'requested') return fail(409, 'already_decided', 'Conflict', 'This has already been decided.');
    if (record.requestedBy === user.subject) {
      return fail(409, 'self_approval', 'Conflict', 'The person who requested it cannot decide it.');
    }
    if (body.decision === 'approve' && !body.approvalReference) {
      return fail(422, 'approval_reference_required', 'Invalid', 'Give the approval reference for this decision.');
    }
  }
  record.status = { approve: 'approved', reject: 'rejected', revoke: 'revoked' }[String(body.decision)] ?? record.status;
  record.approvalReference = (body.approvalReference as string | undefined) ?? record.approvalReference;
  record.decidedAt = now;
  if ('decidedBy' in record) record.decidedBy = user.subject;
  record.version = version;
  return undefined;
}

/** Returns the refusal, or undefined after moving the work item. Nothing here holds evidence after a change, so nothing verifies. */
function transition(
  item: Work,
  body: S['TransitionRequest'],
  user: MockUser,
  now: string,
  version: string,
  fail: Fail,
): Response | undefined {
  if (body.version !== item.version) {
    return fail(409, 'stale_version', 'Conflict', 'The work item changed after you read it. Read it again and retry.');
  }
  if (!NEXT[item.status].includes(body.to)) {
    return fail(409, 'invalid_transition', 'Conflict', `A work item cannot move from ${item.status} to ${body.to}.`);
  }
  if (body.to === 'verifiedClosed') {
    const me = { roles: user.roles, entitlements: { evidence: false, export: false, approval: !!user.approval } };
    if (!canVerify(me)) return fail(403, 'not_authorized_to_verify', 'Forbidden', 'Verification needs the reviewer role.');
    if (item.implementer === user.subject || item.assignee === user.subject) {
      return fail(409, 'self_approval', 'Conflict', 'The person who did the change cannot verify it.');
    }
    return fail(
      409,
      'stale_evidence',
      'Conflict',
      'There is not enough fresh evidence collected after the recorded change to verify it. 0 of 3 required samples.',
    );
  }
  if (body.to === 'assigned') {
    item.assignee = body.assignee ?? item.assignee;
    item.assigneeName = body.assigneeName ?? item.assigneeName;
    item.dueDate = body.dueDate ?? item.dueDate;
  }
  if (body.to === 'awaitingVerification') {
    item.changeReference = body.changeReference ?? null;
    item.changeRecordedAt = body.changeRecordedAt ?? null;
    item.implementer = user.subject;
  }
  item.blockers = body.blockers ?? item.blockers;
  item.history.push({
    at: now,
    actor: user.subject,
    action: 'statusChanged',
    fromStatus: item.status,
    toStatus: body.to,
    note: body.note ?? null,
  });
  item.status = body.to;
  item.updatedAt = now;
  item.version = version;
  return undefined;
}
