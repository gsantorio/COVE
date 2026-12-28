// Dev and test only. Answers the console's API from the synthetic data; counts are always computed from the flows.
import type { components } from '../src/api/schema.d.ts';
import { can, eitherRole, rolesWith } from '../src/lib/access.ts';
import { createAccounts, type Setup } from './accounts.ts';
import { createAssistant } from './assistant.ts';
import { createCboms } from './cboms.ts';
import { createCode } from './code.ts';
import { OUTSIDE_ID, SITES, TODAY, USERS, withOutgoing, type MockFlow, type MockService, type MockSite, type MockUser } from './data.ts';
import { fellBack } from './fellBack.ts';
import { createG2, machinesOf, SYSTEM_NAMES, systemId } from './g2.ts';
import { createG3 } from './g3.ts';
import { createGoals } from './goals.ts';
import { governance } from './governance.ts';
import type { OwnCertificate } from './serverCertificate.ts';
import { createWhere } from './where.ts';

type S = components['schemas'];

export const MOCK_CSRF = 'mock-csrf-token';

const json = (body: unknown, status = 200) => Response.json(body, { status });

const problem = (status: number, code: string, title: string, detail?: string) =>
  new Response(JSON.stringify({ title, status, code, detail } satisfies S['Problem']), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

const notFound = () => problem(404, 'not_found', 'Not found');

const rate = (numerator: number, denominator: number): S['Rate'] => ({
  numerator,
  denominator,
  rate: denominator === 0 ? null : numerator / denominator,
});

function keySelection(flows: MockFlow[]): S['KeySelectionCounts'] {
  const count = (value: S['CryptoClass']) => flows.filter((flow) => flow.classification === value).length;
  const hybrid = count('hybrid');
  const postQuantum = count('postQuantum');
  const classical = count('classical');
  const total = flows.length;
  return {
    hybrid,
    postQuantum,
    classical,
    unknown: total - hybrid - postQuantum - classical,
    total,
    pqRate: rate(hybrid + postQuantum, total),
  };
}

function confirmed(flows: MockFlow[]): S['ConfirmedCounts'] {
  const by = (value: S['HandshakeCompletion']) => flows.filter((flow) => flow.handshakeCompletion === value);
  return {
    ...keySelection(by('endpointConfirmed')),
    unconfirmed: by('unconfirmed').length,
    failed: by('failed').length,
  };
}

const releaseKey = (flow: MockFlow) => (flow.product ? `${flow.product}|${flow.releaseVersion}` : 'unknown');

const latest = (values: (string | null | undefined)[]) =>
  values
    .filter((value) => typeof value === 'string')
    .sort()
    .at(-1) ?? null;

function freshness(site: MockSite): S['Freshness'] {
  return {
    latestObservationAt: latest(site.flows.map((flow) => flow.observedAt)),
    latestIngestAt: latest(site.flows.flatMap((flow) => flow.revisions.map((revision) => revision.ingestedAt))),
    sources: site.sources,
  };
}

function summarize(service: MockService, flows: MockFlow[]): S['ServiceSummary'] {
  const own = flows.filter((flow) => flow.serviceId === service.id);
  const unobserved = service.segments.filter((segment) => !own.some((flow) => flow.segmentId === segment.id));
  const counts = keySelection(own);
  return {
    id: service.id,
    name: service.name,
    owner: service.owner,
    businessImpact: service.businessImpact,
    environment: service.environment,
    segmentCount: service.segments.length,
    unobservedSegments: unobserved.length,
    keySelection: counts,
    lastObservedAt: latest(own.map((flow) => flow.observedAt)),
    // As the server: the counts above are the reasons, and each page words them.
    reasons: [],
  };
}

function detail(
  site: MockSite,
  service: MockService,
  inWindow: MockFlow[],
  release: string | null,
  window: S['Window'],
): S['ServiceDetail'] {
  const all = inWindow.filter((flow) => flow.serviceId === service.id);
  const flows = release ? all.filter((flow) => releaseKey(flow) === release) : all;
  const segments = service.segments.map((segment): S['Segment'] => {
    const own = flows.filter((flow) => flow.segmentId === segment.id);
    return {
      ...segment,
      status: own.length ? 'observed' : 'unobserved',
      keyEstablishment: keySelection(own),
      confirmed: confirmed(own),
      authentication: {
        status: 'unknown',
        observed: 0,
        reason: own.length
          ? 'The certificate and signature are encrypted in TLS 1.3, and no server reported them.'
          : 'No connection seen on this step in this time window.',
      },
    };
  });
  const releases = Map.groupBy(all, releaseKey);
  return {
    ...service,
    system: SYSTEM_NAMES.includes(service.name) ? { id: systemId(service.name), name: service.name } : null,
    window,
    freshness: freshness(site),
    segments,
    keySelection: keySelection(flows),
    confirmed: confirmed(flows),
    clientReleases: [...releases].map(([key, own]) => {
      const { hybrid, postQuantum, classical, unknown } = keySelection(own);
      return {
        key,
        product: own[0]?.product ?? null,
        release: own[0]?.releaseVersion ?? null,
        flows: own.length,
        hybrid,
        postQuantum,
        classical,
        unknown,
      };
    }),
    evidenceGaps: [
      ...segments
        .filter((segment) => segment.status === 'unobserved')
        .map((segment) => ({
          code: 'segment_unobserved',
          message: `No traffic seen on path step '${segment.name}' in this time window, so its encryption is not known.`,
          segmentId: segment.id,
        })),
      ...segments
        .filter((segment) => segment.status === 'observed')
        .map((segment) => ({
          code: 'authentication_unknown',
          message: `Path step '${segment.name}': ${segment.authentication.reason}`,
          segmentId: segment.id,
        })),
      ...(service.owner
        ? []
        : [{ code: 'owner_missing', message: 'The CMDB snapshot lists no owner', segmentId: null }]),
    ],
  };
}

function summary(site: MockSite, flow: MockFlow): S['ObservationSummary'] {
  const { id, observedAt, ingestedAt, client, server, transport, protocol, version, selectedGroup, classification } =
    flow;
  const {
    protection,
    direction,
    handshakeCompletion,
    peerVerification,
    captureQuality,
    matchStatus,
    serviceId,
    segmentId,
    revisionCount,
    evidenceId,
  } = flow;
  return {
    ...{ id, observedAt, ingestedAt, client, server, transport, protocol, version, selectedGroup, classification },
    ...{
      protection,
      direction,
      handshakeCompletion,
      peerVerification,
      captureQuality,
      matchStatus,
      serviceId,
      segmentId,
      revisionCount,
      evidenceId,
    },
    source: { code: 'cipherazzi', name: site.sources[0]?.name ?? '' },
  };
}

function facts(flow: MockFlow): S['Fact'][] {
  // Without TLS there is nothing of it to tell.
  if (flow.protection === 'notEncrypted' || flow.protection === 'none') return [];
  const common = { evidenceState: 'observed', method: 'packet', role: 'client' } as const;
  const unknown = flow.classification === 'unknown';
  return [
    {
      ...common,
      function: 'keyEstablishment',
      value: flow.selectedGroup ?? null,
      rawId: { X25519MLKEM768: '0x11EC', X25519: '0x001D', MLKEM768: '0x0201' }[flow.selectedGroup ?? ''] ?? null,
      classification: flow.classification,
      family: { hybrid: 'Hybrid KEM', postQuantum: 'ML-KEM', classical: 'ECDH' }[flow.classification as string] ?? null,
      components: flow.classification === 'hybrid' ? ['X25519', 'ML-KEM-768'] : [],
      reason: unknown ? 'The capture missed the ServerHello, so the selected group was not seen' : null,
      registryVersion: 'iana-tls-2026-11',
    },
    {
      ...common,
      function: 'dataProtection',
      value: 'AES-256-GCM',
      rawId: '0x1302',
      classification: 'symmetric',
      family: 'AES',
      components: [],
      reason: null,
      registryVersion: 'iana-tls-2026-11',
    },
    {
      ...common,
      function: 'handshakeAuthentication',
      value: null,
      rawId: null,
      classification: 'unknown',
      family: null,
      components: [],
      role: 'server',
      reason: 'Encrypted in TLS 1.3 and not reported by the server',
      registryVersion: null,
    },
  ];
}

/** Like the server: without details no machine is named, nor the address that a machine connects to. */
function withoutMachines(service: S['ServiceDetail']): S['ServiceDetail'] {
  return {
    ...service,
    detailHidden: true,
    segments: service.segments.map((segment) => {
      const machine = segment.initiator.kind === 'asset';
      return {
        ...segment,
        initiator: machine ? { ...segment.initiator, label: '' } : segment.initiator,
        target: { ...segment.target, assetName: '', hostname: machine ? null : segment.target.hostname },
      };
    }),
  };
}

/** Like the server: per address that some connection shows to accept it, the clients that connected without it, by program and release. */
function clientsBehind(service: MockService, inWindow: MockFlow[], window: S['Window'], details: boolean): S['ServiceClients'] {
  const servers = service.segments.flatMap(({ id, target }): S['ServerClients'][] => {
    const flows = inWindow.filter((flow) => flow.segmentId === id && ['quantumSafe', 'notQuantumSafe', 'unreadable'].includes(flow.protection));
    const behind = flows.filter((flow) => flow.protection === 'notQuantumSafe');
    const safe = flows.filter((flow) => flow.protection === 'quantumSafe');
    if (behind.length === 0 || safe.length === 0) return [];
    const latest = (of: MockFlow[]) => of.map((flow) => flow.observedAt ?? '').sort().at(-1) || null;
    const by = (of: MockFlow[], key: (flow: MockFlow) => string) =>
      [...new Set(of.map(key))].map((value) => of.filter((flow) => key(flow) === value));
    return [
      {
        ...{ hostname: target.hostname ?? null, port: target.port, protocol: target.protocol ?? null },
        ...{ acceptedBy: 'traffic', acceptedAt: latest(safe), connections: flows.length, notQuantumSafe: behind.length },
        notRead: flows.length - behind.length - safe.length,
        machines: by(behind, (flow) => flow.client.name ?? '').length,
        programs: by(behind, (flow) => `${flow.client.process} ${flow.client.release}`).map((group): S['ClientProgram'] => {
          const machines = by(group, (flow) => flow.client.name ?? '');
          return {
            program: details ? (group[0]?.client.process ?? null) : null,
            release: group[0]?.product ? releaseKey(group[0]) : null,
            notQuantumSafe: group.length,
            lastSeenAt: latest(group),
            keyExchanges: [...new Set(group.flatMap((flow) => flow.selectedGroup ?? []))],
            step: 'Upgrade to Java (JDK or JRE) 25.0.5 or 27 or later.',
            machines: machines.length,
            seen: details
              ? machines.map((of) => ({
                  ...{ assetId: null, name: of[0]?.client.name ?? null, address: of[0]?.client.address ?? null },
                  ...{ notQuantumSafe: of.length, lastSeenAt: latest(of), alsoQuantumSafe: false },
                }))
              : [],
          };
        }),
        morePrograms: 0,
      },
    ];
  });
  return {
    ...{ window, servers, moreServers: 0, detailHidden: !details },
    ...{ ifRequired: requirements(service, inWindow, details), moreIfRequired: 0, clientsNotJudged: 0 },
  };
}

/** Like the server: per address, which of the clients seen would keep or lose the connection if it required more. */
function requirements(service: MockService, inWindow: MockFlow[], details: boolean): S['ServerRequirement'][] {
  return service.segments.flatMap(({ id, target }) => {
    const flows = inWindow.filter((flow) => flow.segmentId === id && ['quantumSafe', 'notQuantumSafe', 'unreadable'].includes(flow.protection));
    if (flows.length === 0) return [];
    const judged = (tls13: boolean): S['Requirement'] => {
      const what = tls13 ? 'TLS 1.3' : 'quantum-safe key exchange';
      const meets = (flow: MockFlow) => flow.protection === 'quantumSafe' || (tls13 && flow.version === '1.3');
      const lastOf = (of: MockFlow[]) => latest(of.map(({ observedAt }) => observedAt)) ?? '';
      const utcDay = (at: string) => new Date(at).toLocaleDateString('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' });
      const judge = (own: MockFlow[]): Pick<S['RequirementClients'], 'verdict' | 'reason'> =>
        own.every(meets)
          ? { verdict: 'keep', reason: `Used ${what} every time.` }
          : own.some(meets)
            ? lastOf(own.filter(meets)) >= lastOf(own.filter((flow) => !meets(flow)))
              ? { verdict: 'keep', reason: `Also used ${what} here.` }
              : { verdict: 'notKnown', reason: `Used ${what} ${utcDay(lastOf(own.filter(meets)))}, not since.` }
            : own.every(({ version }) => version === '1.2')
              ? { verdict: 'lose', reason: 'Used an older TLS version, although the server accepts TLS 1.3.' }
              : { verdict: 'notKnown', reason: 'Not seen with quantum-safe key exchange. It may still support it.' };
      const clients = [...Map.groupBy(flows, ({ client }) => `${client.computer} ${client.process} ${client.release}`).values()].map(
        (own) => ({ own, ...judge(own) }),
      );
      const count = (verdict: string) => clients.filter((client) => client.verdict === verdict).length;
      const order = ['lose', 'notKnown', 'keep'];
      return {
        ...{ keep: count('keep'), lose: count('lose'), notKnown: count('notKnown'), unnamed: 0, moreGroups: 0 },
        groups: [...Map.groupBy(clients, ({ own, verdict, reason }) => `${verdict} ${reason} ${own[0]?.client.process} ${own[0]?.client.release}`).values()]
          .map((group): S['RequirementClients'] => {
            const flow = group[0]?.own[0];
            return {
              ...{ verdict: group[0]?.verdict ?? 'notKnown', reason: group[0]?.reason ?? '', clients: group.length },
              program: details ? (flow?.client.process ?? null) : null,
              release: flow?.product ? releaseKey(flow) : null,
              seen: details
                ? group.map(({ own }) => ({
                    ...{ assetId: null, name: own[0]?.client.name ?? null, address: own[0]?.client.address ?? null },
                    lastSeenAt: latest(own.map(({ observedAt }) => observedAt)),
                  }))
                : [],
            };
          })
          .sort((a, b) => order.indexOf(a.verdict) - order.indexOf(b.verdict)),
      };
    };
    return [
      {
        ...{ hostname: target.hostname ?? null, port: target.port, protocol: target.protocol ?? null },
        ...{ accepts: flows.some((flow) => flow.protection === 'quantumSafe'), oneSided: false },
        ...{ quantumSafe: judged(false), tls13: judged(true) },
      },
    ];
  });
}

const trafficCounts = (flows: MockFlow[]): S['TrafficCounts'] => {
  const count = (value: S['Protection']) => flows.filter((flow) => flow.protection === value).length;
  return {
    quantumSafe: count('quantumSafe'),
    notQuantumSafe: count('notQuantumSafe'),
    unreadable: count('unreadable'),
    notEncrypted: count('notEncrypted'),
    none: count('none'),
  };
};

/** What the machines of a service connected to in the window, counted from the same connections as Traffic and Services. */
function connectedFrom(site: MockSite, serviceId: string, inWindow: MockFlow[]): S['TrafficGroups'] {
  const service = site.services.find(({ id }) => id === serviceId);
  const machines = service ? machinesOf(service.name) : [];
  const flows = inWindow.filter((flow) => machines.includes(flow.client.name ?? '') && flow.serviceId !== serviceId);
  const nameOf = (flow: MockFlow) =>
    site.services.find(({ id }) => id === flow.serviceId)?.name ?? flow.server.name ?? 'No destination recorded';
  return {
    own: trafficCounts(flows.filter((flow) => flow.serviceId && flow.serviceId !== OUTSIDE_ID)),
    outside: trafficCounts(flows.filter((flow) => flow.serviceId === OUTSIDE_ID)),
    unmatched: trafficCounts(flows.filter((flow) => !flow.serviceId)),
    inbound: 0,
    byDay: [],
    destinations: [...Map.groupBy(flows, nameOf)]
      .map(([name, own]): S['TrafficGroup'] => {
        const { quantumSafe, notQuantumSafe, unreadable, notEncrypted } = trafficCounts(own);
        const to = own[0]?.serviceId ?? null;
        return {
          ...{ name, serviceId: to, systemName: to && name, outside: to === OUTSIDE_ID, connections: own.length },
          ...{ quantumSafe, notQuantumSafe, unreadable, notEncrypted },
        };
      })
      .sort((a, b) => b.connections - a.connections),
    moreDestinations: 0,
    programs: [],
    morePrograms: 0,
  };
}

function evidence(site: MockSite, id: string): S['Evidence'] | undefined {
  for (const flow of site.flows) {
    const revision = flow.revisions.find((candidate) => candidate.evidenceId === id);
    if (!revision) continue;
    const line = site.flows.indexOf(flow) + 1;
    return {
      id,
      recordKind: 'cipherazzi.event/1',
      nativeKey: `flow-${flow.id.slice(-4)}`,
      sourceRevision: revision.sourceRevision,
      revisionMethod: 'source',
      source: {
        code: 'cipherazzi',
        name: 'Cipherazzi Publisher',
        adapterKind: 'cipherazzi.publisher-jsonl',
        adapterVersion: '1.0.0',
        schemaVersion: 'cipherazzi.event/1',
      },
      import: { id: 'imp-000043', receivedAt: revision.ingestedAt },
      observedAt: revision.observedAt,
      ingestedAt: revision.ingestedAt,
      contentDigest: `sha256:${id.slice(-4).repeat(16)}`,
      rowLocator: `line ${line}`,
      retained: 'extract',
      extract: {
        computer: flow.client.computer,
        process: flow.client.process,
        serverName: flow.server.name,
        serverPort: flow.server.port,
        tlsVersion: flow.version,
        selectedGroup: flow.selectedGroup,
        cipherSuite: 'TLS_AES_256_GCM_SHA384',
        captureQuality: flow.captureQuality,
      },
    };
  }
  return undefined;
}

export type Mock = {
  user: string | null;
  demo: boolean;
  pageSize: number;
  handle: (request: Request) => Promise<Response>;
};

/**
 * `demo: true` (the default) is the sample installation: accounts to enter with a click. `demo: false` is an installation
 * with accounts of its own (mock/accounts.ts): the same people by username, `root`, and a few more. `setup: 'required'`
 * is its first launch.
 */
export function createMock(
  options: {
    user?: string | null;
    demo?: boolean;
    pageSize?: number;
    setup?: Setup;
    certificate?: OwnCertificate;
    /** Adds a server for each answer to what it takes (mock/takes.ts). */
    everyAnswer?: boolean;
  } = {},
): Mock {
  const sample = options.demo ?? options.setup === undefined;
  const mock: Mock = {
    user: options.user ?? null,
    demo: sample,
    pageSize: options.pageSize ?? 50,
    handle,
  };

  const sites = options.everyAnswer ? SITES.map(withOutgoing) : SITES;
  const g2 = createG2(options.everyAnswer);
  const g3 = createG3(options.everyAnswer);
  const assistant = createAssistant();
  const code = createCode();
  const cboms = createCboms();
  const goals = createGoals(g2.handle, g3);
  const where = createWhere(async (context) => (await code(context, page)) ?? (await g3(context)) ?? (await g2.handle(context)));

  const accounts = createAccounts(
    options.setup ?? 'done',
    sample,
    { json, fail: problem, page },
    options.certificate,
  );

  function me(user: MockUser, site: MockSite): S['Me'] {
    return {
      ...accounts.me(user),
      subject: user.subject,
      displayName: user.displayName,
      roles: user.roles,
      sites: SITES.filter((candidate) => user.sites.includes(candidate.ref.code)).map((candidate) => candidate.ref),
      activeSite: site.ref,
      entitlements: { evidence: user.evidence, export: user.export ?? false, approval: user.approval ?? false },
      demo: mock.demo,
      environment: mock.demo ? 'Demo' : 'Test',
    };
  }

  function page<T>(items: T[], params: URLSearchParams): { items: T[]; nextCursor: string | null } {
    const start = Number(atob(params.get('cursor') ?? '') || 0);
    const end = start + Number(params.get('limit') ?? mock.pageSize);
    return { items: items.slice(start, end), nextCursor: end < items.length ? btoa(String(end)) : null };
  }

  async function handle(request: Request): Promise<Response> {
    const url = new URL(request.url);
    const params = url.searchParams;
    const path = url.pathname;

    if (path === '/auth/demo/users') {
      if (!mock.demo) return notFound();
      return json({
        users: USERS.map(({ user, displayName, roles, sites }) => ({ user, displayName, roles, sites })),
        synthetic: true,
      });
    }
    // Outside the session: it answers to an upload key, and the mock knows none by its secret.
    if (path === '/pipeline/code-scans') return problem(401, 'unauthenticated', 'Authentication is required.');
    if (request.method !== 'GET' && request.headers.get('X-CSRF-Token') !== MOCK_CSRF) {
      return problem(403, 'csrf_failed', 'The request could not be verified');
    }
    const answered = await accounts.auth(request, path, (name) => {
      mock.user = name;
    });
    if (answered) return answered;
    if (path === '/auth/demo/login' && request.method === 'POST') {
      const body = (await request.json()) as { user: string };
      const found = USERS.find((user) => user.user === body.user);
      const site = SITES.find((candidate) => found?.sites.includes(candidate.ref.code));
      if (!mock.demo || !found || !site) return notFound();
      mock.user = found.user;
      return json(me(found, site));
    }

    if (accounts.needsSetup() && path.startsWith('/api/'))
      return problem(403, 'setup_required', 'COVE is not set up yet.', 'Open COVE in a browser and make the root administrator first.');
    const user = accounts.needsSetup() ? undefined : accounts.person(mock.user);
    if (!user) return problem(401, 'unauthenticated', 'Sign in required');
    if (path === '/auth/logout') {
      mock.user = null;
      return new Response(null, { status: 204 });
    }

    if (path.startsWith('/api/v1/')) {
      const shared = await accounts.api(request, path.slice('/api/v1/'.length).split('/'), params, user);
      if (shared) return shared;
    }
    if (user.sites.length === 0)
      return problem(
        403,
        'no_role',
        'Forbidden.',
        `You are signed in, but neither your account (${user.subject}) nor a group you are in has a role.`,
      );

    const wanted = request.headers.get('X-Cove-Site') ?? user.sites[0];
    const site = sites.find((candidate) => candidate.ref.code === wanted && user.sites.includes(candidate.ref.code));
    if (!site) return problem(403, 'site_forbidden', 'Not authorized for this site');
    if (path === '/auth/session') return json(me(user, site));
    if (!path.startsWith('/api/v1/')) return notFound();

    const asOf = params.get('asOf');
    const window: S['Window'] = {
      from: params.get('from'),
      to: params.get('to'),
      asOf: asOf ?? `${TODAY}T00:00:00Z`,
      timezone: 'UTC',
    };
    const time = (value: string | null | undefined) => Date.parse(value ?? '');
    const known = site.flows.filter((flow) => !asOf || time(flow.ingestedAt) <= time(asOf));
    const inWindow = known.filter(
      (flow) =>
        (!window.from || time(flow.observedAt) >= time(window.from)) &&
        (!window.to || time(flow.observedAt) < time(window.to)),
    );
    const segments = path.slice('/api/v1/'.length).split('/');
    const [resource, id, child] = segments;
    const context = { request, user, site, segments, params, window, flows: inWindow, json, fail: problem };
    const answer =
      governance(context, page) ??
      (await code(context, page)) ??
      cboms(context) ??
      (await goals(context)) ??
      (await where(context)) ??
      (await assistant(context)) ??
      (await g3(context)) ??
      (await g2.handle({
        ...context,
        // What the certificates page needs of the plan. A role that may not read it gets no date.
        threat: async () => {
          const read = await g3({ ...context, segments: ['exposure'], params: new URLSearchParams() });
          return read?.ok ? ((await read.json()) as S['Exposures']).threatDate : null;
        },
      }));
    if (answer) return answer;
    if (request.method !== 'GET') return notFound();

    if (resource !== 'me') {
      const needed = resource === 'readiness' ? 'home.read' : 'aggregates.read';
      if (!can(user, needed))
        return problem(403, 'forbidden', 'Forbidden.', `This needs the role ${eitherRole(rolesWith(needed))}.`);
    }

    switch (resource) {
      case 'me':
        return json(me(user, site));
      case 'readiness': {
        const matched = inWindow.filter((flow) => flow.matchStatus === 'matched');
        // As the server counts: outside services are in the figure, a connection without encryption is not.
        const scoped = matched;
        return json({
          window,
          freshness: freshness(site),
          observedPqKeySelection: keySelection(scoped),
          confirmedPqKeyEstablishment: confirmed(scoped),
          servicesNeedingAction: site.services
            .map((service) => summarize(service, inWindow))
            .filter(
              ({ keySelection: { classical, unknown }, segmentCount, unobservedSegments }) =>
                classical + unknown + unobservedSegments > 0 || segmentCount === 0,
            ),
          unresolvedObservations: inWindow.length - matched.length,
        } satisfies S['Readiness']);
      }
      case 'services': {
        if (id) {
          const service = site.services.find((candidate) => candidate.id === id);
          if (service && child === 'clients') return json(clientsBehind(service, inWindow, window, can(user, 'detail.read')));
          if (!service || child) return notFound();
          const whole = detail(site, service, inWindow, params.get('clientRelease'), window);
          return json(can(user, 'detail.read') ? whole : withoutMachines(whole));
        }
        const search = params.get('search')?.toLowerCase() ?? '';
        const owner = params.get('owner')?.toLowerCase() ?? '';
        const found = site.services.filter(
          (service) =>
            service.name.toLowerCase().includes(search) && (service.owner?.name ?? '').toLowerCase().includes(owner),
        );
        return json(
          page(
            found.map((service) => summarize(service, inWindow)),
            params,
          ) satisfies S['ServicePage'],
        );
      }
      case 'traffic-groups': {
        const from = params.get('fromServiceId');
        const details = can(user, 'detail.read');
        if (from && !details) return problem(403, 'forbidden', 'Forbidden');
        if (from) return json(connectedFrom(site, from, inWindow));
        const seen = inWindow.map((item) => summary(site, item));
        const fold = (nameOf: (flow: S['ObservationSummary']) => string, linked: boolean) => {
          const groups = new Map<string, S['TrafficGroup']>();
          for (const flow of seen) {
            const name = nameOf(flow);
            const group = groups.get(name) ?? {
              name,
              serviceId: linked ? (flow.serviceId ?? null) : null,
              systemName: linked && flow.serviceId ? name : null,
              outside: linked && flow.serviceId === OUTSIDE_ID,
              connections: 0,
              quantumSafe: 0,
              notQuantumSafe: 0,
              unreadable: 0,
              notEncrypted: 0,
            };
            group.connections += 1;
            if (flow.protection === 'quantumSafe') group.quantumSafe += 1;
            if (flow.protection === 'notQuantumSafe') group.notQuantumSafe += 1;
            if (flow.protection === 'unreadable') group.unreadable += 1;
            if (flow.protection === 'notEncrypted') group.notEncrypted += 1;
            groups.set(name, group);
          }
          return [...groups.values()].sort((a, b) => b.connections - a.connections);
        };
        const service = (flow: S['ObservationSummary']) =>
          site.services.find((candidate) => candidate.id === flow.serviceId)?.name;
        return json({
          own: trafficCounts(inWindow.filter((flow) => flow.serviceId && flow.serviceId !== OUTSIDE_ID)),
          outside: trafficCounts(inWindow.filter((flow) => flow.serviceId === OUTSIDE_ID)),
          unmatched: trafficCounts(inWindow.filter((flow) => !flow.serviceId)),
          inbound: 0,
          // Like the server: without details only the systems of the site, and no program.
          destinations: fold(
            (flow) => service(flow) ?? flow.server.name ?? flow.server.address ?? 'No destination recorded',
            true,
          ).filter(({ systemName }) => details || systemName !== null),
          moreDestinations: 0,
          programs: details ? fold((flow) => flow.client.process ?? 'Program not known', false) : [],
          morePrograms: 0,
          // Per day, only connections whose key exchange was read.
          byDay: [...new Set(seen.map((flow) => (flow.observedAt ?? '').slice(0, 10)))]
            .filter(Boolean)
            .sort()
            .map((day) => {
              const of = seen.filter((flow) => flow.serviceId && (flow.observedAt ?? '').startsWith(day));
              return {
                day,
                quantumSafe: of.filter((flow) => flow.protection === 'quantumSafe').length,
                notQuantumSafe: of.filter((flow) => flow.protection === 'notQuantumSafe').length,
              };
            })
            .filter((row) => row.quantumSafe + row.notQuantumSafe > 0),
        } satisfies S['TrafficGroups']);
      }
      case 'systems':
        if (id !== 'evidence') return notFound();
        return can(user, 'detail.read')
          ? json({
              items: site.services
                .filter(({ name }) => SYSTEM_NAMES.includes(name))
                .map((service): S['SystemEvidence'] => {
                  const own = inWindow.filter((flow) => flow.serviceId === service.id);
                  const of = (value: S['Protection']) => own.filter((flow) => flow.protection === value).length;
                  const traffic = {
                    quantumSafe: of('quantumSafe'),
                    notQuantumSafe: of('notQuantumSafe'),
                    unreadable: of('unreadable'),
                    notEncrypted: of('notEncrypted'),
                    none: of('none'),
                  };
                  return { id: systemId(service.name), name: service.name, outside: false, traffic, certificates: [] };
                }),
            })
          : problem(403, 'forbidden', 'Forbidden');
      case 'changes': {
        const until = window.to ?? window.asOf;
        const since = params.get('since') ?? new Date(time(until) - 86_400_000).toISOString();
        const detail = can(user, 'detail.read');
        const programs = [...new Set(inWindow.map((flow) => flow.client.process).filter((name) => name != null))];
        const group = (kind: S['ChangeKind'], names: string[]): S['ChangeGroup'] => ({
          kind,
          total: names.length,
          items: names.slice(0, 20).map((name) => ({ id: null, name, detail: null, at: until })),
        });
        return json({
          since,
          until,
          groups: [
            ...(['systems', 'serverAddresses', 'worseServers'] as const).map((kind) => group(kind, [])),
            ...(detail ? [group('outsideDestinations', []), group('programs', programs), group('certificates', [])] : []),
            ...(['quietConnections', 'quietDivers'] as const).map((kind) => group(kind, [])),
          ],
          notShown: detail ? [] : ['outsideDestinations', 'programs', 'certificates'],
        } satisfies S['Changes']);
      }
      case 'fell-back': {
        const serviceId = params.get('serviceId');
        if (serviceId && !site.services.some((service) => service.id === serviceId)) return notFound();
        return json(fellBack(window, site.ref.code === 'west', can(user, 'detail.read'), serviceId));
      }
      case 'events': {
        if (!can(user, 'detail.read') || !can(user, 'findings.read') || !user.export) return problem(403, 'forbidden', 'Forbidden');
        // Two pages, so that a reader has to come back for the second.
        const second = params.get('after') === 'page-2';
        const line = { schema: 'cove.event/1', id: second ? 'finding:2' : 'finding:1', at: window.asOf, site: site.ref.code };
        return new Response(`${JSON.stringify(line)}\n`, {
          headers: {
            'Content-Type': 'application/x-ndjson',
            'X-Cove-Cursor': second ? 'done' : 'page-2',
            'X-Cove-More': second ? 'false' : 'true',
          },
        });
      }
      case 'observations': {
        if (id && id !== 'export') {
          const flow = known.find((candidate) => candidate.id === id);
          if (!flow) return notFound();
          const { firstSeen, lastSeen, matched, revisions, uncertainty } = flow;
          return json({
            ...summary(site, flow),
            firstSeen,
            lastSeen,
            matched,
            revisions,
            uncertainty,
            facts: facts(flow),
          } satisfies S['ObservationDetail']);
        }
        const is = (key: string, value: string | null | undefined) => !params.has(key) || params.get(key) === value;
        const found = inWindow
          .filter(
            (flow) =>
              is('serviceId', flow.serviceId) &&
              is('segmentId', flow.segmentId) &&
              is('classification', flow.classification) &&
              is('protection', flow.protection) &&
              is('direction', flow.direction) &&
              is('completion', flow.handshakeCompletion) &&
              is('clientRelease', releaseKey(flow)) &&
              is('matchStatus', flow.matchStatus) &&
              is('selectedGroup', flow.selectedGroup) &&
              [flow.client.name, flow.client.computer, flow.client.address, flow.client.process, flow.server.name, flow.server.address].some(
                (text) => (text ?? '').toLowerCase().includes(params.get('contains')?.toLowerCase() ?? ''),
              ) &&
              (flow.client.process ?? '').toLowerCase().includes(params.get('process')?.toLowerCase() ?? ''),
          )
          .sort((a, b) => time(b.observedAt) - time(a.observedAt));
        if (id) {
          if (!user.export) return problem(403, 'forbidden', 'Forbidden');
          const lines = found.map((flow) => [flow.observedAt, flow.client.computer, flow.server.name, flow.id].join(','));
          return new Response(['observedAtUtc,client,serverName,id', ...lines, ''].join('\n'), {
            headers: { 'Content-Type': 'text/csv; charset=utf-8' },
          });
        }
        return json({
          ...page(
            found.map((flow) => summary(site, flow)),
            params,
          ),
          total: found.length,
        } satisfies S['ObservationPage']);
      }
      case 'evidence': {
        const record = id ? evidence(site, id) : undefined;
        if (!record) return notFound();
        return user.evidence
          ? json(record)
          : problem(403, 'evidence_entitlement_required', 'Not entitled to source evidence');
      }
      case 'connectors':
        return json({ items: site.sources });
      case 'imports': {
        const runs = g2.runs(site);
        if (!id) return json(page(runs, params));
        const run = runs.find((candidate) => candidate.id === id);
        if (!run) return notFound();
        return json(child === 'errors' ? page(site.diagnostics[id] ?? [], params) : run);
      }
      default:
        return notFound();
    }
  }

  return mock;
}
