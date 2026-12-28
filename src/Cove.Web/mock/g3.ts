// Dev and test only. Gate G3: owner statements come straight from the owner-template fixture, so the mock cannot drift from
// fixtures/facts/expected.json. The plan itself is fictional. Each mock keeps its own copy.
import library from '../../Cove.Data/Planning/obligation-library.json' with { type: 'json' };
import facts from '../../../fixtures/facts/west/facts.json' with { type: 'json' };
import type { components } from '../src/api/schema.d.ts';
import { can, eitherRole, rolesWith, type Permission } from '../src/lib/access.ts';
import { inDays, NOW, PAYROLL, spoken, TIMEKEEPING, TODAY, uuid, type MockSite } from './data.ts';
import { FINDINGS } from './code.ts';
import { storedProtection } from './stored.ts';
import { assetId, INSTALLED, openServers, SECRET_UNTIL, SYSTEM_NAMES, systemId, type G2Context } from './g2.ts';
import { takesFor } from './takes.ts';

type S = components['schemas'];

const ANALYST = 'demo|analyst.west';
const STEWARD = 'demo|steward.west';
const REVIEWER = 'demo|reviewer.west';
const PLANNED_AT = '2026-12-02T09:00:00Z';
const DAY = 86_400_000;

const addDays = (date: string, days: number) => inDays(days, date);
const daysBetween = (from: string, to: string) => Math.round((Date.parse(to) - Date.parse(from)) / DAY);
const distinct = <T>(values: T[]) => [...new Set(values)];

// --- statements ---------------------------------------------------------------------------------

type Supplied = {
  kind: S['FactKind'];
  subjectType: S['FactSubjectType'];
  subjectKey: string;
  product?: string;
  release?: string;
  reference?: string;
  validFrom?: string;
  validTo?: string;
  evidenceState: S['EvidenceState'];
  attributes: Record<string, string>;
};

function resolve({ subjectType, subjectKey }: Supplied): Partial<S['EvidenceFact']> {
  const segment = [PAYROLL, TIMEKEEPING].flatMap((service) =>
    service.segments.filter(({ name }) => name === subjectKey).map(({ id }) => ({ segmentId: id, serviceId: service.id })),
  )[0];
  switch (subjectType) {
    case 'system':
      return SYSTEM_NAMES.includes(subjectKey)
        ? { systemId: systemId(subjectKey) }
        : { unresolvedReason: 'No system in this site has this name.' };
    case 'service': {
      const service = [PAYROLL, TIMEKEEPING].find(({ name }) => name === subjectKey);
      return service ? { serviceId: service.id } : { unresolvedReason: 'No service in this site has this name.' };
    }
    case 'serviceSegment':
      return segment ?? { unresolvedReason: 'No path step in this site has this name.' };
    case 'asset': {
      const id = assetId(subjectKey);
      return id ? { assetId: id } : { unresolvedReason: 'No asset in this site has this name.' };
    }
    default:
      return {};
  }
}

const FACTS = (facts.facts as unknown as Supplied[]).map(
  (fact, index): S['EvidenceFact'] => ({
    id: uuid(3000 + index),
    kind: fact.kind,
    subjectType: fact.subjectType,
    subjectKey: fact.subjectKey,
    product: fact.product ?? null,
    release: fact.release ?? null,
    attributes: fact.attributes,
    validFrom: fact.validFrom ?? null,
    validTo: fact.validTo ?? null,
    reference: fact.reference ?? null,
    evidenceState: fact.evidenceState,
    observedAt: facts.generatedAt,
    systemId: null,
    serviceId: null,
    segmentId: null,
    assetId: null,
    unresolvedReason: null,
    ...resolve(fact),
  }),
);
const ofKind = (kind: S['FactKind']) => FACTS.filter((fact) => fact.kind === kind);

const KINDS = distinct(FACTS.map(({ kind }) => kind)).map(
  (kind): S['FactKindInfo'] => ({ kind, attributes: distinct(ofKind(kind).flatMap((fact) => Object.keys(fact.attributes))) }),
);

const STATED = ['highValue', 'mission', 'environment', 'impact', 'sensitivityEndDate'] as const;

function designations(site: MockSite): S['Designation'][] {
  const row = (
    subjectKind: 'system' | 'service',
    subjectId: string,
    name: string,
    inventory: Partial<Record<(typeof STATED)[number], string | null>>,
  ): S['Designation'] => {
    const fact = ofKind('designation').find((item) => (subjectKind === 'system' ? item.systemId : item.serviceId) === subjectId);
    const values = Object.fromEntries(
      STATED.map((attribute): [string, S['StatedValue']] => {
        const stated = fact?.attributes[attribute];
        const known = inventory[attribute] ?? null;
        return [attribute, stated ? { value: stated, source: 'designation' } : { value: known, source: known && 'inventory' }];
      }),
    ) as Record<(typeof STATED)[number], S['StatedValue']>;
    return { subjectKind, subjectId, name, ...values, missing: STATED.filter((attribute) => values[attribute].value === null) };
  };
  return [
    ...SYSTEM_NAMES.map((name) => row('system', systemId(name), name, { environment: 'production' })),
    ...site.services.map((service) =>
      row('service', service.id, service.name, { environment: service.environment, impact: service.businessImpact }),
    ),
  ];
}

function training(): S['Training'] {
  const values = (kind: S['FactKind'], subject: string, attribute: string) =>
    distinct(
      ofKind(kind)
        .filter((fact) => fact.subjectKey === subject)
        .flatMap((fact) => fact.attributes[attribute] ?? []),
    ).sort();
  const people = distinct([...ofKind('roleAssignment'), ...ofKind('trainingAttendance')].map((fact) => fact.subjectKey)).sort();
  const items = people.map((person): S['TrainingPerson'] => {
    const roles = values('roleAssignment', person, 'role');
    const required = distinct(roles.flatMap((role) => values('trainingRequirement', role, 'course'))).sort();
    const completed = values('trainingAttendance', person, 'course');
    return { person, roles, required, completed, missing: required.filter((course) => !completed.includes(course)) };
  });
  return {
    people: items.length,
    withMissingCourses: items.filter(({ missing }) => missing.length > 0).length,
    items,
    rolesWithoutRequirements: distinct(items.flatMap(({ roles }) => roles)).filter(
      (role) => values('trainingRequirement', role, 'course').length === 0,
    ),
  };
}

/** What an owner stated about a product on a machine. */
const factOf = (device: string, product: string) =>
  ofKind('softwareInstall').find((fact) => fact.subjectKey === device && fact.product === product);

/** Installed releases, from inventory and owner statements, joined with what is stated about their lifecycle. */
function lifecycle(): S['Lifecycle'][] {
  const deployed = INSTALLED.map(({ device, product, release }) => ({
    ...{ product, release },
    state: factOf(device, product) ? 'declared' : 'installed',
  }));
  const stated = ofKind('productLifecycle');
  const same = (a: { product: string | null; release: string | null }, b: { product: string | null; release: string | null }) =>
    a.product === b.product && a.release === b.release;
  const row = (product: string, release: string | null, devices: number, evidenceStates: string[]): S['Lifecycle'] => {
    const fact = stated.find((candidate) => same(candidate, { product, release }));
    const text = (name: string) => fact?.attributes[name] ?? null;
    return {
      ...{ product, release, devices, evidenceStates, deployed: devices > 0 },
      edition: text('edition'),
      maintainer: text('maintainer'),
      releaseDate: text('releaseDate'),
      endOfSupportDate: text('endOfSupportDate'),
      endOfLifeDate: text('endOfLifeDate'),
      supportCommitment: text('supportCommitment'),
      lifecycleKnown: fact !== undefined,
      supportCommitmentKnown: text('supportCommitment') !== null,
    };
  };
  return deployed
    .map(({ product, release, state }) => row(product, release, 1, [state]))
    .sort((a, b) => a.product.localeCompare(b.product));
}

/** The same rule as `ThreatExposure.Judge` in Cove.Domain. */
function judge(threat: string | null, until: string | null, fix: string | null, path: string | null) {
  const secretAfterThreat = threat && until ? until > threat : null;
  const verdict = (threatState: S['Exposure']['threatState'], threatMissing: S['Exposure']['threatMissing'] = []) => ({
    ...{ threatState, secretAfterThreat, exposedMonths: null, exposedDays: null, threatMissing },
  });
  if (secretAfterThreat === false || (threat && path === 'none')) return verdict('safe');
  if (!threat || !until || !fix || !path) {
    return verdict('cannotSay', [
      ...(threat ? [] : (['threatDate'] as const)),
      ...(until ? [] : (['secrecyDate'] as const)),
      ...(fix ? [] : (['fixDate'] as const)),
      ...(path ? [] : (['exposedPath'] as const)),
    ]);
  }
  const [year = 0, month = 0, date = 0] = until.split('-').map(Number);
  const [fromYear = 0, fromMonth = 0, fromDate = 0] = threat.split('-').map(Number);
  const exposedMonths = (year - fromYear) * 12 + month - fromMonth - (date < fromDate ? 1 : 0);
  return { ...verdict('exposed'), exposedMonths, exposedDays: daysBetween(threat, until) };
}

function exposures(rows: S['Exposure'][], threatDate: S['ThreatDate'] | null, knownAt: string): S['Exposures'] {
  const rank = { exposed: 0, cannotSay: 1, safe: 2 };
  const states = new Map<string, S['Exposure']['threatState']>();
  for (const { subjectName, threatState } of rows) {
    const known = states.get(subjectName);
    if (!known || rank[threatState] < rank[known]) states.set(subjectName, threatState);
  }
  const count = (state: S['Exposure']['threatState']) => [...states.values()].filter((value) => value === state).length;
  const items = threatDate ? [...rows].sort((a, b) => rank[a.threatState] - rank[b.threatState] || (b.exposedDays ?? 0) - (a.exposedDays ?? 0)) : rows;
  return {
    items,
    total: rows.length,
    threatDate,
    knownAt,
    summary: {
      systems: states.size,
      exposed: count('exposed'),
      safe: count('safe'),
      cannotSay: count('cannotSay'),
      // A system whose owner stated a day in its designation is not one that nobody spoke for.
      notStated: rows.length === 0 ? 0 : SYSTEM_NAMES.filter((name) => !states.has(name) && !SECRET_UNTIL[name]).length,
      longestMonths: threatDate ? (items[0]?.exposedMonths ?? null) : null,
      longestDays: threatDate ? (items[0]?.exposedDays ?? null) : null,
    },
  };
}

function exposure(asOf: string, threat: string | null): S['Exposure'][] {
  return ofKind('dataLifetime').map((fact) => {
    const { dataSet, protectUntil, exposedPath, replacementLeadDays } = fact.attributes;
    const lead = replacementLeadDays === undefined ? null : Number(replacementLeadDays);
    const earliestReplacement = lead === null ? null : addDays(asOf, lead);
    const marginDays = protectUntil && earliestReplacement ? daysBetween(earliestReplacement, protectUntil) : null;
    return {
      factId: fact.id,
      subjectKind: fact.subjectType,
      subjectName: fact.subjectKey,
      systemId: fact.systemId,
      serviceId: fact.serviceId,
      dataSet: dataSet ?? null,
      protectUntil: protectUntil ?? null,
      exposedPath: exposedPath ?? null,
      replacementLeadDays: lead,
      earliestReplacement,
      marginDays,
      longLivedExposure: marginDays === null || !exposedPath ? null : marginDays > 0,
      missingInputs: [
        ...(protectUntil ? [] : ['protectUntil or protectYears']),
        ...(exposedPath ? [] : ['exposedPath']),
        ...(lead === null ? ['replacementLeadDays'] : []),
      ],
      ...judge(threat, protectUntil ?? null, earliestReplacement, exposedPath ?? null),
    };
  });
}

function installed(site: MockSite, serviceId: string | null): S['InstalledSoftware'][] {
  const segments = site.services.filter(({ id }) => id === serviceId).flatMap((service) => service.segments);
  const clients = segments.some(({ initiator }) => initiator.label === 'payroll-clients') ? [assetId('ws-011')] : [];
  const assets = [...segments.flatMap(({ initiator, target }) => [initiator.assetId, target.assetId]), ...clients];
  return INSTALLED.map((row, index) => ({ ...row, fact: factOf(row.device, row.product), assetId: assetId(row.device) ?? null, index }))
    .filter((row) => serviceId === null || (row.assetId !== null && assets.includes(row.assetId)))
    .map(({ device, product, release, fact, index, ...row }) => ({
      factId: fact?.id ?? uuid(3900 + index),
      assetId: row.assetId,
      ...{ device, product, release },
      category: fact?.attributes.category ?? null,
      provider: fact?.attributes.provider ?? null,
      lastInventoryAt: fact?.attributes.lastInventoryAt ?? null,
      evidenceState: fact?.evidenceState ?? 'installed',
      runtimeUse: 'notEstablished',
    }));
}

const CLAIM = 'A supplier statement is a claim about a release. It changes no observed or tested result.';

/** What suppliers said: one statement of a context file, and every answer in the owner template. The page Suppliers lists these. */
const STATEMENTS: S['SupplierStatement'][] = [
  {
    id: uuid(1401),
    supplier: 'Example Software Ltd (fictional)',
    product: 'Payroll Backend',
    release: '7.3.0',
    statementKind: 'plannedUpgrade',
    targetRelease: '8.0.0',
    committedDate: null,
    capability: 'Hybrid key exchange',
    reference: 'SUP-EX-0011',
    followUpDate: '2027-02-01',
    evidenceState: 'claimed',
    statedAt: '2026-10-15T00:00:00Z',
    deployedOn: 1,
    source: 'Context files',
    evidenceId: null,
    note: CLAIM,
  },
  ...ofKind('supplierResponse').map(
    ({ id, product, release, attributes, reference, evidenceState, observedAt }): S['SupplierStatement'] => ({
      id,
      supplier: attributes.supplier ?? 'Not stated',
      product: product ?? '',
      release,
      statementKind: attributes.response ?? 'other',
      targetRelease: attributes.targetRelease ?? null,
      committedDate: attributes.committedDate ?? null,
      capability: attributes.explanation ?? null,
      reference,
      followUpDate: attributes.nextReviewDate ?? null,
      evidenceState,
      statedAt: observedAt,
      deployedOn: INSTALLED.filter((row) => row.product === product && row.release === release).length,
      source: 'Owner templates',
      evidenceId: null,
      note: CLAIM,
    }),
  ),
];

/** What ties a product to a service: Payroll runs the client on ws-011, the backend on app-payroll-01 and the gateway on gw-payroll-01. Timekeeping is tied to the gateway only by the shared upgrade, which names both services. */
type Tie = { linkedBy: S['ServiceConstraint']['linkedBy']; devices: string[] };
const GATEWAY = 'Example Gateway Appliance 11.3';
const USES: Record<string, Record<string, Tie>> = {
  [PAYROLL.id]: {
    'Payroll Client 4.2.0': { linkedBy: 'installed', devices: ['ws-011'] },
    'Payroll Backend 7.3.0': { linkedBy: 'installed', devices: ['app-payroll-01'] },
    [GATEWAY]: { linkedBy: 'installed', devices: ['gw-payroll-01'] },
  },
  [TIMEKEEPING.id]: { [GATEWAY]: { linkedBy: 'sharedUpgrade', devices: [] } },
};

/** The one place that says what holds a service up. Dependencies, Suppliers and the dates of the Plan all read it. */
function constraints(serviceId: string | null): S['ServiceConstraint'][] {
  const uses = USES[serviceId ?? ''];
  if (!serviceId || !uses) return [];
  const row = (
    { id, product, release, reference, evidenceState }: Pick<S['EvidenceFact'], 'id' | 'product' | 'release' | 'reference' | 'evidenceState'>,
    more: Partial<S['ServiceConstraint']> & Pick<S['ServiceConstraint'], 'kind' | 'summary'>,
  ): S['ServiceConstraint'][] => {
    const tie = uses[`${product} ${release}`];
    if (!tie) return [];
    return [
      {
        id,
        serviceId,
        serviceName: [PAYROLL, TIMEKEEPING].find(({ id: own }) => own === serviceId)?.name ?? '',
        product: product ?? '',
        release,
        ...tie,
        function: null,
        supplier: null,
        response: null,
        targetRelease: null,
        committedDate: null,
        leadDays: null,
        earliestDate: null,
        reference,
        evidenceState,
        holdsUp: true,
        ...more,
      },
    ];
  };
  return [
    ...STATEMENTS.flatMap((said) => {
      const name = `${said.product} ${said.release}`;
      const use = FACTS.find(({ id }) => id === said.id)?.attributes.function ?? null;
      const about = use ? ` (${use.replace(/[A-Z]/g, (letter) => ` ${letter.toLowerCase()}`)})` : '';
      return row(said, {
        kind: 'supplierResponse',
        summary:
          said.statementKind === 'noResponse'
            ? `${said.supplier} has not answered about ${name}${about}.`
            : `${name} needs release ${said.targetRelease}${about}. ${said.supplier} ${said.committedDate ? `promises it for ${spoken(said.committedDate)}` : 'has given no date'}.`,
        function: use,
        supplier: said.supplier,
        response: said.statementKind,
        targetRelease: said.targetRelease,
        committedDate: said.committedDate,
        earliestDate: said.committedDate,
      });
    }),
    ...ofKind('changePath').flatMap((fact) => {
      const days = Number(fact.attributes.leadDays);
      return row(fact, {
        kind: 'changePath',
        summary: `Changing ${fact.product} ${fact.release} takes ${days} days' notice.`,
        leadDays: days,
        earliestDate: addDays(TODAY, days),
      });
    }),
  ];
}

const HARDEST: S['AgilityVerdict'][] = ['equipment', 'release', 'notKnown', 'configuration'];
const HOW: Record<string, [S['AgilityVerdict'], string]> = {
  configuration: ['configuration', 'changes by configuration'],
  code: ['release', 'changes by a new version of its code'],
  supplier: ['release', 'changes by a release of its supplier'],
  equipment: ['equipment', 'needs new equipment to change'],
};

/** What is on record about changing a service. The servers of both services are quantum-safe already, so they say nothing here. */
function agility(serviceId: string, west: boolean): S['ServiceAgility'] {
  const uses = (west && USES[serviceId]) || {};
  const installedAs = ({ product, release }: S['EvidenceFact']) => uses[`${product} ${release}`]?.linkedBy === 'installed';
  const stated = ({ evidenceState, reference }: S['EvidenceFact']) => ({ evidenceState, reference });
  const inPrograms = FINDINGS.filter(({ classification, path }) => classification === 'classical' && !/(\.conf|_config)$/.test(path));
  const found: S['AgilityFact'][] = [
    ...ofKind('changePath').filter(installedAs).map((fact): S['AgilityFact'] => {
      const [verdict, how] = HOW[fact.attributes.pathKind ?? ''] ?? ['notKnown', 'has a change path nobody can read'];
      const text = `${fact.product} ${fact.release} ${how}, with ${fact.attributes.leadDays} days' notice.`;
      return { verdict, kind: 'changePath', text, ...stated(fact) };
    }),
    ...ofKind('signingTrust')
      .filter((fact) => fact.attributes.anchorUpdatable === 'false' && installedAs(fact))
      .map((fact): S['AgilityFact'] => {
        const { purpose } = fact.attributes;
        const firmware = purpose === 'firmware';
        const text = `${fact.product} ${fact.release} trusts a ${purpose} signing key that cannot be updated${firmware ? '' : ' in place'}.`;
        return { verdict: firmware ? 'equipment' : 'release', kind: 'signingTrust', text, ...stated(fact) };
      }),
    ...(west && serviceId === PAYROLL.id
      ? [
          {
            verdict: 'release' as const,
            kind: 'codeReview' as const,
            text: `Code review Payroll: the code itself names public-key algorithms that are not quantum-safe in ${inPrograms.length} places.`,
            ...{ evidenceState: null, reference: null },
          },
        ]
      : []),
  ];
  const facts = found.sort(
    (a, b) =>
      HARDEST.indexOf(a.verdict) - HARDEST.indexOf(b.verdict) || a.kind.localeCompare(b.kind) || a.text.localeCompare(b.text),
  );
  const modules = ofKind('moduleValidation').flatMap(
    ({ id, product, release, reference, evidenceState, attributes: said }): S['ModuleValidation'][] => {
      const installed = INSTALLED.filter((row) => west && serviceId === PAYROLL.id && row.product === product).map((row) => row.release);
      return installed.length === 0
        ? []
        : [
            {
              ...{ id, product: product ?? '', release, reference, evidenceState, installed },
              ...{ certificate: said.validationReference ?? null, certificateUrl: null, standard: said.standard ?? null },
              ...{ moduleName: said.moduleName ?? null, moduleVersion: said.moduleVersion ?? null, mode: said.mode ?? null },
              ...{ environment: said.operatingEnvironment ?? null, statusOnRecord: said.status ?? null },
              verdict: 'notKnown',
              reason: `The record is about release ${release}. Installed: ${installed.join(', ')}.`,
              postQuantum: ['ML-KEM', 'ML-DSA'],
              checkedOn: said.assuranceReviewDate ?? null,
            },
          ];
    },
  );
  return { serviceId, verdict: facts[0]?.verdict ?? 'notKnown', facts, modules };
}

/** As PlanSchedule of the server: work on a service is not done before the latest date a statement about its products allows. */
const holding = ({ serviceId, track }: Pick<StoredMilestone, 'serviceId' | 'track'>) =>
  track === 'other'
    ? undefined
    : constraints(serviceId)
        .filter(({ earliestDate }) => earliestDate)
        .sort((a, b) => (a.earliestDate ?? '').localeCompare(b.earliestDate ?? ''))
        .at(-1);
const setsDate = ({ kind, product, release, leadDays, supplier, targetRelease, earliestDate }: S['ServiceConstraint']) =>
  kind === 'changePath'
    ? `A change to ${product} ${release} takes ${leadDays} days' notice.`
    : `${supplier} promises release ${targetRelease} of ${product} for ${spoken(earliestDate ?? '')}.`;

/** As Blockers of the server: what each server takes, joined with what the suppliers hold up. */
function blockers(items: S['SupplierWait'][], more: boolean): Pick<S['SuppliersWaiting'], 'blockers' | 'notKnown'> {
  const { open, untested } = openServers(more);
  const known = [PAYROLL, TIMEKEEPING];
  const service = (name: string) => ({ id: known.find((one) => one.name === name)?.id ?? systemId(name), name });
  const servers = open.map(({ asset, system }) => ({ system: service(system), takes: takesFor(asset, 'negative', true) }));
  const waits = [
    ...items.flatMap(({ supplier, products }) => products.flatMap(({ services }) => services.map((one) => ({ kind: 'supplier' as const, name: supplier, one, takes: null })))),
    ...servers.map(({ system, takes }) => ({ kind: takes?.basis[0]?.product === 'OpenSSL' ? ('library' as const) : ('product' as const), name: takes?.basis[0]?.product ?? '', one: system, takes })),
  ];
  const others = (id: string, name: string) => [
    ...new Set([
      ...waits.filter((wait) => wait.one.id === id && wait.name !== name).map((wait) => wait.name || 'a server address, and nothing on record says what it needs'),
      ...untested.filter((system) => service(system).id === id).map(() => 'a server address without a current test'),
    ]),
  ];
  const named = [...new Map(waits.filter(({ name }) => name).map((wait) => [wait.name, wait])).values()];
  const ranked = named.map(({ kind, name }): S['Blocker'] => {
    const mine = waits.filter((wait) => wait.name === name);
    const systems = [...new Map(mine.map(({ one }) => [one.id, one])).values()];
    return {
      kind,
      name,
      addresses: mine.filter(({ takes }) => takes).length,
      steps: mine.flatMap(({ takes }) =>
        takes?.step ? [{ verdict: takes.verdict as S['Blocker']['steps'][number]['verdict'], step: takes.step, addresses: 1 }] : [],
      ),
      frees: systems.filter(({ id }) => others(id, name).length === 0),
      alsoHeld: systems.map((one) => ({ ...one, by: others(one.id, name) })).filter(({ by }) => by.length > 0),
    };
  });
  const unknown = servers.filter(({ takes }) => takes?.verdict === 'notKnown');
  return {
    blockers: ranked.sort(
      (a, b) => b.frees.length - a.frees.length || b.addresses - a.addresses || b.alsoHeld.length - a.alsoHeld.length || a.name.localeCompare(b.name),
    ),
    notKnown: { addresses: unknown.length, services: unknown.map(({ system }) => system) },
  };
}

/** As SupplierWaits and SupplierRequest of the server. */
function waiting(west: boolean, more: boolean): S['SuppliersWaiting'] {
  const limits = west ? [PAYROLL, TIMEKEEPING].flatMap(({ id }) => constraints(id)) : [];
  const items = STATEMENTS.flatMap((said): S['SupplierWait'][] => {
    const holds = limits.filter(({ id }) => id === said.id);
    if (holds.length === 0) return [];
    const silent = said.statementKind === 'noResponse';
    const notices = limits.flatMap(({ leadDays, product }) => (leadDays && product === said.product ? [leadDays] : []));
    // The bill on this page is of exactly this product and release. The two others have none.
    const algorithms = said.product === 'Payroll Backend' ? ['RSA-2048', 'X25519'] : null;
    const answer = silent
      ? 'We have no answer from you yet.'
      : said.committedDate
        ? `You promised release ${said.targetRelease} for ${spoken(said.committedDate)}.`
        : `You announced release ${said.targetRelease} without a date.`;
    return [
      {
        supplier: said.supplier,
        latestDate: said.committedDate,
        products: [
          {
            id: said.id,
            product: said.product,
            release: said.release,
            function: holds[0]?.function ?? null,
            response: said.statementKind as S['WaitedProduct']['response'],
            targetRelease: said.targetRelease,
            promisedDate: said.committedDate,
            noAnswerSince: silent ? '2026-09-07' : null,
            noAnswerDays: silent ? daysBetween('2026-09-07', TODAY) : null,
            followUpDate: said.followUpDate,
            noticeDays: notices.length > 0 ? Math.max(...notices) : null,
            reference: said.reference,
            evidenceState: said.evidenceState,
            services: holds.map(({ serviceId, serviceName }) => ({ id: serviceId, name: serviceName })),
            bomId: algorithms && uuid(1301),
            notQuantumSafe: algorithms,
          },
        ],
        request: [
          `Subject: Post-quantum support in ${said.product} ${said.release}`,
          '',
          'Hello,',
          '',
          'We are moving to post-quantum cryptography and need your answer about:',
          '',
          `${said.product} ${said.release} (reference ${said.reference})`,
          `- ${answer}`,
          algorithms
            ? `- Not quantum-safe, by your bill of materials: ${algorithms.join(', ')}.`
            : '- We have no list of the cryptography in it.',
          `- Waiting for it: ${holds.map(({ serviceName }) => serviceName).join(', ')}.`,
          '',
          'Please tell us:',
          '1. Which release supports ML-KEM for key exchange and ML-DSA for signatures?',
          '2. Is that on by default, or a setting?',
          '3. Is the cryptographic module validated? If so, under which certificate?',
          '4. Can you send a cryptographic bill of materials (CBOM)?',
          '5. How do you sign firmware and updates?',
          '6. By what date will each of these be available?',
          '',
          'Please answer by [date].',
          '',
          'Thank you.',
        ].join('\n'),
      },
    ];
  }).sort((a, b) => (b.latestDate ?? '').localeCompare(a.latestDate ?? '') || age(b) - age(a));
  return {
    asOf: TODAY,
    items,
    total: items.length,
    ...(west ? blockers(items, more) : { blockers: [], notKnown: { addresses: 0, services: [] } }),
    withoutService: 0,
    purchaseClause: [
      'Products bought after [date] must support ML-KEM (FIPS 203) for key exchange and ML-DSA (FIPS 204) for signatures, on by default or by a documented setting.',
      '',
      'The supplier must:',
      '- name the first release that supports both;',
      '- state whether the cryptographic module is validated;',
      '- provide a cryptographic bill of materials (CBOM) with each release;',
      '- state how firmware and updates are signed, and by when with a post-quantum algorithm.',
    ].join('\n'),
  };
}
const age = ({ products }: S['SupplierWait']) => products[0]?.noAnswerDays ?? -1;

const buildDependencies = (): S['BuildDependency'][] =>
  ofKind('buildDependency').map((fact, index) => {
    // The mock's inventory carries the digest of the first statement only, to show both outcomes.
    const matched = index === 0;
    return {
      factId: fact.id,
      product: fact.product,
      release: fact.release,
      artifactDigest: fact.attributes.artifactDigest ?? null,
      dependencyName: fact.attributes.dependencyName ?? null,
      dependencyVersion: fact.attributes.dependencyVersion ?? null,
      dependencyDigest: fact.attributes.dependencyDigest ?? null,
      dependencyType: fact.attributes.dependencyType ?? null,
      deployedOn: matched ? 1 : 0,
      assets: matched ? ['ws-011'] : [],
      unmatchedReason: matched ? null : 'No deployed release in this site has this digest.',
    };
  });

function segmentResponsibilities(service: MockSite['services'][number]): S['ServiceResponsibilities'] {
  const segments = service.segments.map(({ id, sequence, name }): S['SegmentResponsibility'] => {
    const party = (wanted: string) =>
      ofKind('segmentResponsibility').filter((fact) => fact.segmentId === id && fact.attributes.party === wanted);
    const [customer, provider] = [party('customer'), party('provider')];
    return { segmentId: id, sequence, name, customer, provider, complete: customer.length > 0 && provider.length > 0 };
  });
  return {
    serviceId: service.id,
    serviceName: service.name,
    complete: segments.length > 0 && segments.every(({ complete }) => complete),
    segments,
  };
}

// --- plan ---------------------------------------------------------------------------------------

type StoredMilestone = Omit<S['Milestone'], 'late' | 'lateBecause' | 'earliestDate' | 'slipDays' | 'drivenBy' | 'prerequisites'>;
type StoredUpgrade = Pick<S['SharedUpgrade'], 'warnings' | 'earliestDate' | 'id' | 'key' | 'title' | 'product' | 'targetRelease' | 'ownerName' | 'status' | 'consumers'>;
type StoredLine = S['BudgetLine'];
type PlanLink = { prerequisite: string; dependent: string; lagDays: number };

const TRACKS: S['PlanTrack'][] = ['tls', 'keyEstablishment', 'signature', 'serviceClosure', 'other'];

/** The mock has no evidence behind any milestone, so a completion is always one person's word. */
const markedDone = (by: string, at: string): S['MilestoneCompletion'] => ({
  markedBy: by,
  markedAt: at,
  evidence: 'none',
  statement: `Marked done by ${by} on ${spoken(at)}. No evidence supports it.`,
  gaps: ['No check covers this kind of work.'],
});

const milestone = (
  id: number,
  key: string,
  title: string,
  track: S['PlanTrack'],
  targetDate: string,
  changes: Partial<StoredMilestone> = {},
): StoredMilestone => ({
  id: uuid(id),
  key,
  title,
  track,
  serviceId: PAYROLL.id,
  serviceName: PAYROLL.name,
  ownerName: 'Dana Whitfield',
  targetDate,
  forecastDate: targetDate,
  durationDays: 0,
  status: 'planned',
  completedOn: null,
  version: String(id),
  warnings: [],
  completion: null,
  ...changes,
});

const obligation = (version: number, changes: Partial<S['Obligation']>): S['Obligation'] => ({
  id: uuid(4300 + version),
  key: 'fictional-kx',
  version,
  title: 'Fictional key exchange directive',
  description: 'Invented for the synthetic demo. It names no real requirement.',
  status: 'approved',
  authority: 'Fictional Review Board',
  contractBasis: 'Fictional policy FP-1',
  effectiveFrom: '2026-10-01',
  effectiveTo: null,
  fictional: true,
  createdBy: STEWARD,
  createdAt: '2026-09-20T09:00:00Z',
  approvedBy: REVIEWER,
  approvedAt: '2026-09-28T09:00:00Z',
  approvalReference: 'FICTIONAL-APP-1',
  rowVersion: String(4300 + version),
  ...changes,
});

const scopeEntry = (id: number, changes: Partial<S['ObligationScope']>): S['ObligationScope'] => ({
  id: uuid(id),
  obligationKey: 'fictional-kx',
  subjectKind: 'service',
  subjectId: PAYROLL.id,
  subjectName: 'Payroll',
  status: 'pending',
  proposedBy: ANALYST,
  proposedAt: '2026-10-02T09:00:00Z',
  decidedBy: null,
  decidedAt: null,
  reason: null,
  version: String(id),
  ...changes,
});

const assignment = (id: number, changes: Partial<S['ResponsibilityAssignment']>): S['ResponsibilityAssignment'] => ({
  id: uuid(id),
  responsibility: 'service',
  ownerName: 'Dana Whitfield',
  ownerReference: null,
  supportGroup: 'Payroll Platform',
  escalationContact: null,
  effectiveFrom: '2026-01-01T00:00:00Z',
  effectiveTo: null,
  assignedBy: null,
  reason: null,
  fromSource: true,
  ...changes,
});

const line = (id: number, key: string, changes: Partial<StoredLine>): StoredLine => ({
  id: uuid(id),
  key,
  period: '2027-02',
  category: 'labour',
  description: key,
  hours: null,
  rate: null,
  amount: 0,
  currency: 'EUR',
  milestoneKey: null,
  upgradeKey: null,
  serviceId: null,
  serviceName: null,
  basis: null,
  withdrawn: false,
  ...changes,
});

type State = ReturnType<typeof createState>;

function createState(site: MockSite) {
  const west = site.ref.code === 'west';
  const only = <T>(items: T[]): T[] => (west ? items : []);
  return {
    west,
    counter: 5000,
    threatDates: [] as S['ThreatDate'][],
    obligations: only([
      obligation(2, { status: 'draft', authority: null, approvedBy: null, approvedAt: null, approvalReference: null, effectiveFrom: null }),
      obligation(1, {}),
    ]),
    scope: only([
      scopeEntry(4351, { status: 'confirmed', decidedBy: REVIEWER, decidedAt: '2026-10-05T09:00:00Z', reason: 'Payroll handles the covered data.' }),
      scopeEntry(4352, { subjectId: TIMEKEEPING.id, subjectName: 'Timekeeping' }),
    ]),
    assignments: only([
      { subjectId: PAYROLL.id, ...assignment(4401, { effectiveFrom: '2026-07-01T00:00:00Z', assignedBy: STEWARD, reason: 'Team change.', fromSource: false, escalationContact: 'payroll-oncall@example.test' }) },
      { subjectId: PAYROLL.id, ...assignment(4402, { ownerName: 'Ines Marchetti', effectiveTo: '2026-07-01T00:00:00Z' }) },
      { subjectId: PAYROLL.id, ...assignment(4403, { responsibility: 'technical', ownerName: 'Sam Ortiz' }) },
    ]),
    milestones: only([
      milestone(4001, 'gw-upgrade', 'Gateway accepts hybrid groups', 'tls', '2027-02-15', {
        status: 'inProgress',
        forecastDate: '2027-03-10',
        warnings: ["A change to Example Gateway Appliance 11.3 takes 270 days' notice. Asked for today, that is Aug 29, 2027, after the due date of Feb 15, 2027."],
      }),
      milestone(4002, 'client-rollout', 'Payroll clients on release 5.0', 'keyEstablishment', '2027-03-31', {
        durationDays: 30,
        warnings: ["A change to Payroll Client 4.2.0 takes 120 days' notice. Asked for today, that is Apr 1, 2027, after the due date of Mar 31, 2027."],
      }),
      milestone(4003, 'hybrid-default', 'Hybrid group preferred everywhere', 'keyEstablishment', '2027-04-30', { ownerName: 'Ines Marchetti', durationDays: 14 }),
      milestone(4004, 'code-signing', 'Client updates signed with ML-DSA', 'signature', '2028-06-30', { ownerName: null }),
      milestone(4005, 'payroll-close', 'Payroll closed for key exchange', 'serviceClosure', '2027-05-31', { durationDays: 10 }),
      milestone(4006, 'pilot', 'Hybrid pilot finished', 'other', '2026-11-20', {
        status: 'done',
        completedOn: '2026-11-19',
        completion: markedDone('demo|analyst.west', '2026-11-19T10:00:00Z'),
      }),
      milestone(4007, 'closure-review', 'Payroll segment review', 'serviceClosure', '2027-06-30'),
    ]),
    links: only<PlanLink>([
      { prerequisite: 'pilot', dependent: 'client-rollout', lagDays: 0 },
      { prerequisite: 'gw-upgrade', dependent: 'client-rollout', lagDays: 7 },
      { prerequisite: 'client-rollout', dependent: 'hybrid-default', lagDays: 0 },
      { prerequisite: 'hybrid-default', dependent: 'payroll-close', lagDays: 5 },
    ]),
    upgrades: only<StoredUpgrade>([
      {
        id: uuid(4101),
        key: 'gateway-12',
        title: 'Gateway appliance release 12',
        product: 'Example Gateway Appliance',
        targetRelease: '12.0',
        warnings: [
          "Payroll: the window on Feb 6, 2027 is too early. A change to Example Gateway Appliance 11.3 takes 270 days' notice, so Aug 29, 2027 at the earliest if asked for today.",
        ],
        earliestDate: '2027-08-29',
        ownerName: 'Ines Marchetti',
        status: 'planned',
        consumers: [
          { serviceId: PAYROLL.id, serviceName: 'Payroll', windowStart: '2027-02-06T20:00:00Z', windowEnd: '2027-02-07T04:00:00Z', ownerName: 'Dana Whitfield', note: 'Not in the last week of a month' },
          { serviceId: TIMEKEEPING.id, serviceName: 'Timekeeping', windowStart: '2027-02-13T20:00:00Z', windowEnd: '2027-02-14T02:00:00Z', ownerName: null, note: null },
        ],
      },
      {
        id: uuid(4102),
        key: 'tls-library',
        title: 'Shared TLS library 3.5',
        product: 'ExampleTLS',
        targetRelease: '3.5',
        warnings: [],
        earliestDate: null,
        ownerName: null,
        status: 'planned',
        consumers: [
          { serviceId: TIMEKEEPING.id, serviceName: 'Timekeeping', windowStart: null, windowEnd: null, ownerName: null, note: null },
        ],
      },
    ]),
    lines: only([
      line(4201, 'client-work', { description: 'Client rollout work', hours: 120, rate: 85, amount: 10_200, serviceId: PAYROLL.id, serviceName: 'Payroll', milestoneKey: 'client-rollout', basis: 'Estimate of the platform team' }),
      line(4202, 'gateway-license', { description: 'Gateway release 12 license', category: 'purchase', amount: 48_000, upgradeKey: 'gateway-12', basis: 'Fictional quote FQ-12' }),
      line(4203, 'gateway-work', { description: 'Gateway installation', period: '2027-03', hours: 40, rate: 95, amount: 3800, upgradeKey: 'gateway-12' }),
      line(4204, 'old-estimate', { description: 'Superseded estimate', period: '2027-03', category: 'purchase', amount: 9000, serviceId: PAYROLL.id, serviceName: 'Payroll', withdrawn: true }),
    ]),
  };
}

/** Earliest = the later of its own forecast and each prerequisite's earliest date plus lag and its own duration. */
function compute(milestones: StoredMilestone[], links: PlanLink[]): S['Milestone'][] {
  const known = new Map<string, S['Milestone']>();
  const visit = (row: StoredMilestone): S['Milestone'] => {
    const seen = known.get(row.key);
    if (seen) return seen;
    let earliestDate = row.completedOn ?? row.forecastDate;
    let drivenBy: string | null = null;
    let because = `The forecast is ${spoken(row.forecastDate)}.`;
    const incoming = links.filter(({ dependent }) => dependent === row.key);
    if (row.status !== 'done' && row.status !== 'cancelled') {
      const held = holding(row);
      if (held?.earliestDate && held.earliestDate > earliestDate) {
        earliestDate = held.earliestDate;
        because = setsDate(held);
      }
      for (const { prerequisite, lagDays } of incoming) {
        const other = milestones.find(({ key }) => key === prerequisite);
        if (!other || other.status === 'cancelled') continue;
        const date = addDays(visit(other).earliestDate, lagDays + row.durationDays);
        if (date > earliestDate) {
          [earliestDate, drivenBy] = [date, prerequisite];
          because = `Waits for ${other.title}, ${spoken(visit(other).earliestDate)} at the earliest.`;
        }
      }
    }
    const late = earliestDate > row.targetDate && row.status !== 'done' && row.status !== 'cancelled';
    const done = {
      ...row,
      ...{ earliestDate, drivenBy, late },
      slipDays: daysBetween(row.targetDate, earliestDate),
      lateBecause: late ? because : null,
      prerequisites: incoming.map(({ prerequisite }) => prerequisite).sort(),
    };
    known.set(row.key, done);
    return done;
  };
  return milestones.map(visit).sort((a, b) => a.earliestDate.localeCompare(b.earliestDate) || a.key.localeCompare(b.key));
}

function schedule(state: State): S['Schedule'] {
  const milestones = compute(state.milestones, state.links);
  return {
    asOf: TODAY,
    milestones,
    tracks: TRACKS.map((track) => {
      const live = milestones.filter((row) => row.track === track && row.status !== 'cancelled');
      return {
        track,
        milestones: live.length,
        late: live.filter((row) => row.late).length,
        lastTargetDate: live.map((row) => row.targetDate).sort().at(-1) ?? null,
        lastEarliestDate: live.map((row) => row.earliestDate).sort().at(-1) ?? null,
      };
    }),
  };
}

function slip(state: State, id: string, forecastDate: string): S['SlipEffect'][] {
  const before = new Map(compute(state.milestones, state.links).map((row) => [row.key, row.earliestDate]));
  const changed = state.milestones.map((row) => (row.id === id ? { ...row, forecastDate } : row));
  return compute(changed, state.links).flatMap((row) => {
    const earliestBefore = before.get(row.key) ?? row.earliestDate;
    if (earliestBefore === row.earliestDate) return [];
    return [
      {
        key: row.key,
        title: row.title,
        ownerName: row.ownerName,
        targetDate: row.targetDate,
        earliestBefore,
        earliestAfter: row.earliestDate,
        movedDays: daysBetween(earliestBefore, row.earliestDate),
        lateAfter: row.earliestDate > row.targetDate,
      },
    ];
  });
}

function viewUpgrade(upgrade: StoredUpgrade): S['SharedUpgrade'] {
  const windowed = upgrade.consumers.flatMap(({ serviceName, windowStart, windowEnd }) =>
    windowStart && windowEnd ? [{ serviceName, start: windowStart, end: windowEnd }] : [],
  );
  const conflicts = windowed.flatMap((a, index) =>
    windowed
      .slice(index + 1)
      .filter((b) => a.end <= b.start || b.end <= a.start)
      .map((b) => ({
        serviceA: a.serviceName,
        serviceB: b.serviceName,
        detail: 'The maintenance windows of these services do not overlap.',
      })),
  );
  const common = windowed.length > 0 && conflicts.length === 0;
  return {
    ...upgrade,
    commonWindowStart: common ? (windowed.map(({ start }) => start).sort().at(-1) ?? null) : null,
    commonWindowEnd: common ? (windowed.map(({ end }) => end).sort()[0] ?? null) : null,
    conflicts,
    consumersWithoutWindow: upgrade.consumers.filter(({ windowStart }) => !windowStart).map(({ serviceName }) => serviceName),
  };
}

function budget(state: State, params: URLSearchParams): S['Budget'] {
  const [from, to] = [params.get('from') ?? '', params.get('to') ?? '9999-12'];
  const lines = state.lines.filter(
    ({ period, withdrawn }) => period >= from && period <= to && (!withdrawn || params.get('includeWithdrawn') === 'true'),
  );
  const counted = lines.filter(({ withdrawn }) => !withdrawn);
  const sum = (rows: StoredLine[]) => rows.reduce((total, { amount }) => total + amount, 0);
  const totals = (period: string, currency: string, rows: StoredLine[]): S['BudgetPeriod'] => ({
    period,
    currency,
    labour: sum(rows.filter(({ category }) => category === 'labour')),
    purchases: sum(rows.filter(({ category }) => category === 'purchase')),
    total: sum(rows),
    hours: rows.reduce((total, { hours }) => total + (hours ?? 0), 0),
  });
  const by = (key: (row: StoredLine) => string) => [...Map.groupBy(counted, key)].sort(([a], [b]) => a.localeCompare(b));
  const services = [PAYROLL, TIMEKEEPING].flatMap(({ id, name }) =>
    distinct(counted.map(({ currency }) => currency)).flatMap((currency): S['BudgetService'][] => {
      const used = state.upgrades.filter(({ consumers }) => consumers.some(({ serviceId }) => serviceId === id)).map(({ key }) => key);
      const own = counted.filter((row) => row.currency === currency);
      const direct = own.filter(({ serviceId }) => serviceId === id);
      const shared = own.filter(({ upgradeKey }) => upgradeKey !== null && used.includes(upgradeKey));
      return direct.length + shared.length === 0
        ? []
        : [{ serviceId: id, serviceName: name, currency, direct: sum(direct), shared: sum(shared) }];
    }),
  );
  return {
    lines,
    periods: by(({ period, currency }) => `${period} ${currency}`).map(([, rows]) => totals(rows[0]?.period ?? '', rows[0]?.currency ?? '', rows)),
    totals: by(({ currency }) => currency).map(([currency, rows]) => totals('all', currency, rows)),
    services,
  };
}

function planDocument(state: State, site: MockSite): S['PlanDocument'] {
  const computed = schedule(state).milestones;
  return {
    schema: 'cove.plan/1',
    site: site.ref.code,
    generatedAt: PLANNED_AT,
    asOf: PLANNED_AT.slice(0, 10),
    synthetic: true,
    goals: [],
    services: [],
    obligations: [],
    milestones: computed.map(({ key, title, track, targetDate, forecastDate, earliestDate, durationDays, status }) => ({
      ...{ key, title, track, targetDate, forecastDate, earliestDate, durationDays, status },
    })),
    links: state.links,
    upgrades: [],
    budget: [],
    findings: [],
    changeLog: [],
    missingInputs: ['Service Payroll, path step Gateway → backend: customer responsibility not assigned.'],
  };
}

/** What the server makes of the tunnels in the owner's file. */
const JUDGED: Record<string, Pick<S['Tunnel'], 'keyExchangeState' | 'authenticationState' | 'weak'>> = {
  'Branch office east': { keyExchangeState: 'quantumSafe', authenticationState: 'notQuantumSafe', weak: [] },
  'Bank connection': { keyExchangeState: 'notQuantumSafe', authenticationState: 'notQuantumSafe', weak: [] },
  'Backup site': {
    keyExchangeState: 'notQuantumSafe',
    authenticationState: 'sharedKey',
    weak: [
      'This Diffie-Hellman group is smaller than 2048 bits. NIST does not allow it (SP 800-131A).',
      'IKE version 1 is out of date (RFC 9395).',
    ],
  },
};
const names = (text: string | undefined) => text?.split(/[;,]/).map((name) => name.trim()) ?? [];

function tunnels(): S['Tunnel'][] {
  return ofKind('vpnTunnel').map(({ id, subjectType, subjectKey, attributes, evidenceState, observedAt, unresolvedReason }) => {
    const name = attributes.tunnelName ?? subjectKey;
    const uses = attributes.usesPresharedKey;
    return {
      factId: id,
      name,
      subjectType,
      subject: subjectKey,
      systemId: systemId('Payroll'),
      systemName: 'Payroll',
      localGateway: attributes.localGateway ?? null,
      remoteGateway: attributes.remoteGateway ?? null,
      ikeVersion: attributes.ikeVersion ?? null,
      keyExchange: names(attributes.keyExchange),
      additionalKeyExchanges: names(attributes.additionalKeyExchanges),
      keyExchangeState: 'unknown',
      keyExchangeReason: null,
      postQuantumPresharedKey: (attributes.postQuantumPresharedKey as S['Tunnel']['postQuantumPresharedKey']) ?? null,
      usesPresharedKey: uses ? uses === 'yes' : null,
      authentication: attributes.authentication ?? null,
      authenticationState: 'unknown',
      authenticationReason: null,
      encryption: attributes.encryption ?? null,
      integrity: attributes.integrity ?? null,
      lifetimeSeconds: attributes.lifetimeSeconds ? Number(attributes.lifetimeSeconds) : null,
      weak: [],
      evidenceState,
      observedAt,
      source: 'Owner templates',
      unresolvedReason,
      ...JUDGED[name],
    };
  });
}

// --- requests -----------------------------------------------------------------------------------

const READS: Record<string, Permission> = {
  facts: 'detail.read',
  designations: 'detail.read',
  training: 'detail.read',
  lifecycle: 'detail.read',
  exposure: 'plan.read',
  'stored-protection': 'plan.read',
  'threat-date': 'plan.read',
  'installed-software': 'detail.read',
  'build-dependencies': 'detail.read',
  tunnels: 'detail.read',
  responsibilities: 'detail.read',
  obligations: 'plan.read',
  milestones: 'plan.read',
  upgrades: 'plan.read',
  budget: 'plan.read',
  plan: 'plan.read',
  suppliers: 'detail.read',
};

/** Answers gate G3 routes. Undefined means the route belongs to someone else. */
export function createG3(more = false) {
  const states = new Map<string, State>();

  return async function handle(context: G2Context): Promise<Response | undefined> {
    const { request, user, site, segments, params, json, fail } = context;
    const [resource = '', id, child, last] = segments;
    const ofService = resource === 'services' && (child === 'responsibilities' || child === 'constraints' || child === 'agility');
    const read = ofService ? 'detail.read' : READS[resource];
    if (!read) return undefined;

    const state = states.get(site.ref.code) ?? createState(site);
    states.set(site.ref.code, state);
    const write = request.method !== 'GET';
    const now = NOW;
    const me = {
      roles: user.roles,
      entitlements: { evidence: user.evidence, export: user.export ?? false, approval: user.approval ?? false },
    };
    const list = <T>(items: T[]) => json({ items, total: items.length });
    const forbidden = () => fail(403, 'forbidden', 'Forbidden', `This needs the role ${eitherRole(rolesWith(needed))}.`);
    const missing = () => fail(404, 'not_found', 'Not found');
    const invalid = (code: string, detail: string) => fail(422, code, 'Invalid', detail);
    const conflict = (code: string, detail: string) => fail(409, code, 'Conflict', detail);
    const stale = () => conflict('stale_version', 'The record changed after you read it. Read it again and retry.');
    const next = () => ++state.counter;

    const decision = segments.includes('decisions');
    const preview = child === 'slip-preview';
    const needed: Permission =
      !write || preview || decision ? read : resource === 'obligations' && id !== 'scope' ? 'policy.write' : 'plan.write';
    if (!can(me, needed) || (decision && !me.entitlements.approval)) return forbidden();
    const body = write ? ((await request.json().catch(() => ({}))) as Record<string, unknown>) : {};
    const text = (name: string) => (typeof body[name] === 'string' && body[name] ? body[name] : null);
    const service = (wanted: unknown) => site.services.find((candidate) => candidate.id === wanted);
    const west = <T>(items: T[]) => (state.west ? items : []);

    if (ofService) {
      const found = service(id);
      if (!found) return missing();
      if (child === 'agility') return json(agility(found.id, site.ref.code === 'west'));
      return child === 'constraints' ? list(west(constraints(found.id))) : json(segmentResponsibilities(found));
    }

    switch (resource) {
      case 'suppliers': {
        if (id === 'waiting') return json(waiting(state.west, more));
        if (write && child === 'follow-up') {
          const said = STATEMENTS.find((statement) => statement.id === id);
          if (!said || !state.west) return missing();
          const day = text('followUpDate');
          if (day && day < TODAY) return invalid('invalid_date', 'The follow-up date must be today or later.');
          if (said.followUpDate !== text('was')) return stale();
          said.followUpDate = day;
          return json(waiting(state.west, more));
        }
        const wanted = (params.get('search') ?? '').toLowerCase();
        const items = west(STATEMENTS).filter(({ supplier, product }) => `${supplier}\n${product}`.toLowerCase().includes(wanted));
        return json({ items, total: items.length, cut: false });
      }
      case 'facts': {
        if (id === 'kinds') return json(KINDS);
        const kind = params.get('kind');
        if (kind && !KINDS.some((known) => known.kind === kind)) return invalid('unknown_kind', 'This fact kind is not known.');
        return list(
          west(FACTS).filter((fact) => (!kind || fact.kind === kind) && (params.get('unresolved') !== 'true' || fact.unresolvedReason)),
        );
      }
      case 'designations': {
        const is = (name: 'highValue' | 'mission' | 'environment' | 'impact', row: S['Designation']) =>
          !params.has(name) || row[name].value?.toLowerCase() === params.get(name)?.toLowerCase();
        const after = params.get('sensitivityEndsAfter');
        const before = params.get('sensitivityEndsBefore');
        return list(
          west(designations(site)).filter(
            (row) =>
              (['highValue', 'mission', 'environment', 'impact'] as const).every((name) => is(name, row)) &&
              (!after || (row.sensitivityEndDate.value ?? '') > after) &&
              (!before || (row.sensitivityEndDate.value !== null && row.sensitivityEndDate.value < before)),
          ),
        );
      }
      case 'training':
        return json(state.west ? training() : { people: 0, withMissingCourses: 0, items: [], rolesWithoutRequirements: [] });
      case 'lifecycle':
        return list(west(lifecycle()));
      case 'exposure': {
        const knownAt = params.get('knownAt') ?? now;
        const then = state.threatDates.find(({ setAt }) => Date.parse(setAt) <= Date.parse(knownAt));
        const threat = then?.date ? then : null;
        const all = exposures(west(exposure(params.get('asOf') ?? '2026-12-02', threat?.date ?? null)), threat, knownAt);
        const hidden = !can(me, 'detail.read');
        return json({
          ...all,
          detailHidden: hidden,
          items: hidden
            ? all.items.map((row) => ({
                ...row,
                subjectName: row.systemId || row.serviceId ? row.subjectName : 'Not named for your role',
                dataSet: null,
                exposedPath: row.exposedPath === 'none' ? 'none' : null,
              }))
            : all.items,
        } satisfies S['Exposures']);
      }
      case 'stored-protection': {
        const [latest] = state.threatDates;
        const threat = latest?.date ? latest : null;
        const none = !state.west;
        const answer = storedProtection({ service: PAYROLL.id, system: systemId('Payroll') }, threat, none ? 'none' : params.get('serviceId'), can(me, 'detail.read'));
        return json(answer satisfies S['StoredProtection']);
      }
      case 'threat-date': {
        const [latest] = state.threatDates;
        if (write) {
          const date = text('date');
          const yearOnly = date?.length === 4;
          const day = yearOnly ? `${date}-01-01` : date;
          if (day && (Number.isNaN(Date.parse(day)) || day <= now.slice(0, 10) || day > '2100-12-31')) {
            return invalid('invalid_date', 'The threat date must be after today and not after 2100. A year counts from its first day.');
          }
          if (body.version !== state.threatDates.length) return stale();
          if (day !== (latest?.date ?? null) || text('basis') !== (latest?.basis ?? null)) {
            state.threatDates.unshift({ date: day, yearOnly, basis: text('basis'), setBy: user.subject, setAt: now });
          }
        }
        const [current] = state.threatDates;
        return json({
          current: current?.date ? current : null,
          version: state.threatDates.length,
          history: state.threatDates,
        } satisfies S['ThreatDates']);
      }
      case 'installed-software':
        return list(west(installed(site, params.get('serviceId'))));
      case 'tunnels': {
        const items = west(tunnels());
        return json({ items, total: items.length, earlier: 0, cut: false } satisfies S['TunnelList']);
      }
      case 'build-dependencies':
        return list(west(buildDependencies()));

      case 'responsibilities': {
        if (!write) return list(state.assignments.filter((row) => row.subjectId === params.get('subjectId')));
        const responsibility = body.responsibility as S['Responsibility'];
        const ownerName = text('ownerName');
        if (!ownerName) return invalid('owner_required', 'Name the new owner.');
        if (!text('reason')) return invalid('reason_required', 'Record the reason for the reassignment.');
        const effectiveFrom = text('effectiveFrom') ?? now;
        const current = state.assignments.find(
          (row) => row.subjectId === body.subjectId && row.responsibility === responsibility && row.effectiveTo === null,
        );
        if (current) {
          if (Date.parse(effectiveFrom) <= Date.parse(current.effectiveFrom)) {
            return invalid('invalid_effective_date', 'The new assignment must start after the current one started.');
          }
          current.effectiveTo = effectiveFrom;
        }
        const created = assignment(next(), {
          ...{ responsibility, ownerName, effectiveFrom },
          supportGroup: text('supportGroup'),
          escalationContact: text('escalationContact'),
          assignedBy: user.subject,
          reason: text('reason'),
          fromSource: false,
        });
        state.assignments.unshift({ subjectId: String(body.subjectId), ...created });
        return json(created, 201);
      }

      case 'obligations':
        return obligations();
      case 'milestones':
        return milestones();

      case 'upgrades': {
        if (!write) return list(state.upgrades.map(viewUpgrade));
        const upgrade = state.upgrades.find((candidate) => candidate.id === id);
        if (!id) {
          const key = text('key') ?? '';
          if (state.upgrades.some((candidate) => candidate.key === key)) {
            return conflict('already_exists', 'A shared upgrade with this key already exists in this site.');
          }
          const created: StoredUpgrade = {
            id: uuid(next()),
            key,
            title: text('title') ?? '',
            product: text('product'),
            targetRelease: text('targetRelease'),
            ownerName: text('ownerName'),
            status: 'planned',
            warnings: [],
            earliestDate: null,
            consumers: [],
          };
          state.upgrades.push(created);
          return json(viewUpgrade(created), 201);
        }
        const consumer = service(body.serviceId);
        if (!upgrade || !consumer) return missing();
        const [windowStart, windowEnd] = [text('windowStart'), text('windowEnd')];
        if (Boolean(windowStart) !== Boolean(windowEnd)) {
          return invalid('invalid_window', 'State both ends of the maintenance window, or neither.');
        }
        if (windowStart && windowEnd && windowEnd <= windowStart) {
          return invalid('invalid_window', 'The maintenance window ends before it starts.');
        }
        upgrade.consumers = [
          ...upgrade.consumers.filter(({ serviceId }) => serviceId !== consumer.id),
          { serviceId: consumer.id, serviceName: consumer.name, windowStart, windowEnd, ownerName: text('ownerName'), note: text('note') },
        ].sort((a, b) => a.serviceName.localeCompare(b.serviceName));
        return json(viewUpgrade(upgrade));
      }

      case 'budget': {
        if (!write) return json(budget(state, params));
        if (last === 'withdraw') {
          const found = state.lines.find((candidate) => candidate.id === child);
          if (!found) return missing();
          if (found.withdrawn) return conflict('already_withdrawn', 'This line is already withdrawn.');
          if (!text('reason')) return invalid('reason_required', 'Record the reason for withdrawing the line.');
          found.withdrawn = true;
          return json(found);
        }
        if (body.upgradeId && body.serviceId) {
          return invalid('shared_or_service', 'A line of a shared upgrade is counted once for the site. Do not attach it to one service.');
        }
        const labour = body.category === 'labour';
        const [hours, rate] = [Number(body.hours), Number(body.rate)];
        const created = line(next(), text('key') ?? '', {
          period: text('period') ?? '',
          category: labour ? 'labour' : 'purchase',
          description: text('description') ?? '',
          hours: labour ? hours : null,
          rate: labour ? rate : null,
          amount: labour ? hours * rate : Number(body.amount),
          currency: text('currency') ?? '',
          upgradeKey: state.upgrades.find((candidate) => candidate.id === body.upgradeId)?.key ?? null,
          milestoneKey: state.milestones.find((candidate) => candidate.id === body.milestoneId)?.key ?? null,
          serviceId: service(body.serviceId)?.id ?? null,
          serviceName: service(body.serviceId)?.name ?? null,
          basis: text('basis'),
        });
        state.lines.push(created);
        return json(created, 201);
      }

      case 'plan':
        if (id !== 'export') return missing();
        return me.entitlements.export || me.roles.includes('auditor') ? json(planDocument(state, site)) : forbidden();
      default:
        return undefined;
    }

    function obligations(): Response {
      if (id === 'library') {
        if (!write) {
          const items = [...library.items].sort((a, b) => (a.date ?? '9999').localeCompare(b.date ?? '9999') || a.key.localeCompare(b.key));
          return json({ ...library, items } as S['ObligationLibrary']);
        }
        const entry = library.items.find(({ key }) => key === child);
        if (!entry) return missing();
        if (state.obligations.some(({ key }) => key === child))
          return conflict('already_exists', 'This site already has an obligation with this key.');
        const adopted = obligation(1, {
          id: uuid(next()),
          key: entry.key,
          title: entry.title,
          description: [
            ...('notice' in entry ? [entry.notice] : []),
            `${entry.when ? `${entry.when}. ` : ''}${entry.summary}`,
            `Applies to: ${entry.appliesTo}.`,
            `Shown by: ${entry.proof.map(({ text }) => text).join('; ')}.`,
            `Source, read ${entry.readOn}: ${entry.sources.map(({ url }) => url).join(' ')}`,
          ].join('\n'),
          status: 'draft',
          authority: entry.issuer,
          contractBasis: entry.sources.map(({ title }) => title).join('; '),
          effectiveFrom: entry.date,
          fictional: false,
          createdBy: user.subject,
          createdAt: now,
          ...{ approvedBy: null, approvedAt: null, approvalReference: null },
          rowVersion: String(next()),
        });
        state.obligations.unshift(adopted);
        return json(adopted, 201);
      }
      if (!write) {
        const count = (status: string) => state.scope.filter((row) => row.status === status).length;
        return json({
          items: state.obligations,
          scope: state.scope,
          pending: count('pending'),
          confirmed: count('confirmed'),
          notApplicable: count('notApplicable'),
        } satisfies S['Obligations']);
      }
      if (id === 'scope') {
        if (!child) {
          const known = designations(site).find((row) => row.subjectId === body.subjectId && row.subjectKind === body.subjectKind);
          if (!known) return missing();
          const existing = state.scope.find((row) => row.obligationKey === body.obligationKey && row.subjectId === body.subjectId);
          if (existing) return json(existing, 201);
          const created = scopeEntry(next(), {
            obligationKey: String(body.obligationKey),
            subjectKind: known.subjectKind,
            subjectId: known.subjectId,
            subjectName: known.name,
            proposedBy: user.subject,
            proposedAt: now,
          });
          state.scope.push(created);
          return json(created, 201);
        }
        const entry = state.scope.find((row) => row.id === child);
        if (!entry) return missing();
        if (body.version !== entry.version) return stale();
        if (!text('reason')) return invalid('reason_required', 'Record the reason for this decision.');
        if (!state.obligations.some((row) => row.key === entry.obligationKey && row.status === 'approved')) {
          return conflict('obligation_not_approved', 'Approve the obligation before confirming what it covers.');
        }
        Object.assign(entry, {
          status: body.decision,
          reason: body.reason,
          ...(body.decision === 'pending' ? { decidedBy: null, decidedAt: null } : { decidedBy: user.subject, decidedAt: now }),
          version: String(next()),
        });
        return json(entry);
      }
      if (!id) {
        const key = text('key') ?? '';
        const versions = state.obligations.filter((row) => row.key === key);
        const fields = {
          title: text('title') ?? '',
          description: text('description'),
          authority: text('authority'),
          contractBasis: text('contractBasis'),
          effectiveFrom: text('effectiveFrom'),
          effectiveTo: text('effectiveTo'),
          fictional: body.fictional === true,
        };
        if (!/^[\w.-]{1,64}$/.test(key)) return invalid('invalid_key', "A key must be 1-64 letters, digits, '-', '_' or '.'.");
        const open = versions.find(({ status }) => status === 'draft');
        if (open) {
          Object.assign(open, fields, { rowVersion: String(next()) });
          return json(open, 201);
        }
        const created = obligation(Math.max(0, ...versions.map(({ version }) => version)) + 1, {
          ...fields,
          id: uuid(next()),
          key,
          status: 'draft',
          createdBy: user.subject,
          createdAt: now,
          ...{ approvedBy: null, approvedAt: null, approvalReference: null },
          rowVersion: String(next()),
        });
        state.obligations.unshift(created);
        return json(created, 201);
      }
      const found = state.obligations.find((row) => row.id === id);
      if (!found) return missing();
      if (body.version !== found.rowVersion) return stale();
      if (body.action === 'approve') {
        if (found.status !== 'draft') return conflict('invalid_transition', 'Only a draft can be approved.');
        if (found.createdBy === user.subject) return fail(403, 'self_approval', 'Forbidden', 'Someone else has to approve it.');
        if (!found.authority || !found.contractBasis || !found.effectiveFrom) {
          return invalid(
            'incomplete_obligation',
            'An obligation needs its approving authority, its contract or policy basis and its effective date before it can be approved.',
          );
        }
        if (!text('approvalReference')) return invalid('approval_reference_required', 'Give the approval reference.');
        for (const row of state.obligations) if (row.key === found.key && row.status === 'approved') row.status = 'retired';
        Object.assign(found, { status: 'approved', approvedBy: user.subject, approvedAt: now, approvalReference: body.approvalReference });
      } else found.status = 'retired';
      found.rowVersion = String(next());
      return json(found);
    }

    function milestones(): Response {
      if (!write) return json(schedule(state));
      const view = (key: string) => compute(state.milestones, state.links).find((row) => row.key === key);
      if (!id) {
        const key = text('key') ?? '';
        if (state.milestones.some((row) => row.key === key)) {
          return conflict('already_exists', 'A milestone with this key already exists in this site.');
        }
        const owned = service(body.serviceId);
        if (body.track === 'serviceClosure' && !owned) return invalid('service_required', 'A closure milestone belongs to a service.');
        const target = text('targetDate') ?? '';
        state.milestones.push(
          milestone(next(), key, text('title') ?? '', body.track as S['PlanTrack'], target, {
            serviceId: owned?.id ?? null,
            serviceName: owned?.name ?? null,
            ownerName: text('ownerName'),
            durationDays: Number(body.durationDays ?? 0),
          }),
        );
        return json(view(key), 201);
      }
      const found = state.milestones.find((row) => row.id === id);
      if (!found) return missing();
      if (preview) return list(slip(state, found.id, String(body.forecastDate)));
      if (child === 'prerequisites' && request.method === 'DELETE') {
        const other = state.milestones.find((row) => row.id === last);
        const at = state.links.findIndex((row) => row.dependent === found.key && row.prerequisite === other?.key);
        if (at < 0) return missing();
        state.links.splice(at, 1);
        return json(view(found.key));
      }
      if (child === 'prerequisites') {
        const other = state.milestones.find((row) => row.id === body.prerequisiteId);
        if (!other) return missing();
        const waits = (from: string, to: string): boolean =>
          from === to || state.links.some((row) => row.dependent === from && waits(row.prerequisite, to));
        if (waits(other.key, found.key)) {
          return conflict('dependency_cycle', 'This dependency would make the two milestones wait for each other.');
        }
        state.links.push({ prerequisite: other.key, dependent: found.key, lagDays: Number(body.lagDays ?? 0) });
        return json(view(found.key), 201);
      }
      if (body.version !== found.version) return stale();
      const moved = (text('forecastDate') ?? found.forecastDate) !== found.forecastDate || (text('targetDate') ?? found.targetDate) !== found.targetDate;
      if (moved && !text('reason')) return invalid('reason_required', 'Record the reason for the new date.');
      if (body.status === 'done') {
        const open = state.links
          .filter(({ dependent }) => dependent === found.key)
          .map(({ prerequisite }) => prerequisite)
          .filter((key) => state.milestones.some((row) => row.key === key && row.status !== 'done' && row.status !== 'cancelled'));
        if (open.length > 0) return conflict('prerequisite_open', `These prerequisites are not done: ${open.sort().join(', ')}.`);
        const owned = service(found.serviceId);
        const gaps = owned && found.track === 'serviceClosure' ? segmentResponsibilities(owned).segments.filter((row) => !row.complete) : [];
        if (gaps.length > 0) {
          return conflict(
            'responsibility_unassigned',
            `Assign a customer and a provider responsibility to every path step before closing the service. Missing: ${gaps.map(({ name }) => name).join(', ')}.`,
          );
        }
      }
      const affected = text('forecastDate') ? slip(state, found.id, String(body.forecastDate)) : [];
      Object.assign(found, {
        forecastDate: text('forecastDate') ?? found.forecastDate,
        targetDate: text('targetDate') ?? found.targetDate,
        status: text('status') ?? found.status,
        ownerName: body.ownerName === undefined ? found.ownerName : text('ownerName'),
        durationDays: body.durationDays ?? found.durationDays,
        completedOn: body.status === undefined ? found.completedOn : body.status === 'done' ? now.slice(0, 10) : null,
        completion: body.status === undefined ? found.completion : body.status === 'done' ? markedDone(user.subject, now) : null,
        warnings: body.status === undefined ? found.warnings : [],
        version: String(next()),
      });
      return json({ milestone: view(found.key), affected });
    }
  };
}
