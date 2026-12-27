import type { Schemas } from '../api/client';
import { nameOf, addressesOf, quantumState, renewsItself } from './certificates';
import { formatCount, plural } from './format';
import {
  addressOf,
  endText,
  expiring,
  expiryTone,
  isSsh,
  exchangeText,
  keyExchangeText,
  presentedAt,
  proofText,
  standalone,
  stateOf,
} from './systems';

type S = Schemas;

/** The four states of the console, by the tone of their badge. */
export type MapTone = 'good' | 'warn' | 'bad' | 'unknown';

/** Where a node leads: a page with the scope of the reader, or a table further down the same page. */
export type MapTarget = {
  path?: string;
  search?: Record<string, string>;
  hash?: string;
};

export type MapNode = {
  id: string;
  title: string;
  /** A host name or address, set in the typeface for those. */
  mono?: boolean;
  tone: MapTone;
  /** The state in words: the color only repeats it. */
  state: string;
  /** What else is known, one sentence a line. The relation a line of the drawing shows is always here as well. */
  lines: string[];
  /** A last line with a link of its own, for a fact that the page behind `to` does not show. */
  also?: { text: string; to: MapTarget };
  to: MapTarget;
};

export type GroupId = 'addresses' | 'certificates' | 'products' | 'steps' | 'destinations';

export type MapGroup = {
  id: GroupId;
  title: string;
  nodes: MapNode[];
  /** How many were left out of the drawing, and the list to look in. `where` names a list that holds more than these. */
  more: { count: number; to: MapTarget; where?: string } | undefined;
  /** What the group does not draw, and why. */
  note: string | undefined;
};

/** A line of the drawing, between two node ids. */
export type MapEdge = { from: string; to: string };

export type SystemMap = {
  center: MapNode;
  /** Only the kinds COVE has a fact for. */
  groups: MapGroup[];
  edges: MapEdge[];
  /** How many of the drawn nodes are in each state, worst first, for the legend. */
  counts: { tone: MapTone; count: number }[];
};

export type MapFacts = {
  service: S['ServiceDetail'];
  endpoints: readonly S['EndpointCapability'][];
  certificates: readonly S['Certificate'][];
  /** The list of certificates reached its limit, so one that is missing may only have been left out of it. */
  certificatesCut: boolean;
  responsibilities: readonly S['SegmentResponsibility'][];
  constraints: readonly S['ServiceConstraint'][];
  installed: readonly S['InstalledSoftware'][];
  /** What the machines of this service connected to in the window, and how many less busy ones the server left out. */
  destinations: readonly S['TrafficGroup'][];
  moreDestinations: number;
  /** What the Suppliers page lists, so that a link there never opens an empty search. */
  statements: readonly S['SupplierStatement'][];
};

export const CENTER = 'center';
export const moreId = (group: GroupId) => `more:${group}`;

/** Above this many nodes of one kind, the drawing shows the worst and counts the rest. One column has room for fewer. */
export const SHOWN = { wide: 8, narrow: 3 } as const;

const TONES = ['bad', 'warn', 'unknown', 'good'] as const satisfies readonly MapTone[];
const NOT_KNOWN_IF = 'Not known if quantum-safe';

/** "Step 5" comes before "Step 11", in every browser language alike. */
const byName = (a: string, b: string) => a.localeCompare(b, 'en', { numeric: true });

/** Worst first, then by name, so the same facts always give the same picture. */
const worstFirst = (a: MapNode, b: MapNode) =>
  TONES.indexOf(a.tone) - TONES.indexOf(b.tone) || byName(a.title, b.title) || a.id.localeCompare(b.id);

const listed = (names: readonly string[], most = 2) =>
  names.length > most
    ? `${names.slice(0, most).join(', ')} and ${formatCount(names.length - most)} more`
    : names.join(' and ');

function group(
  id: GroupId,
  title: string,
  nodes: MapNode[],
  shown: number,
  table: MapTarget,
  { leftOut = 0, note, where }: { leftOut?: number; note?: string; where?: string } = {},
): MapGroup {
  const count = Math.max(0, nodes.length - shown) + leftOut;
  const more = count > 0 ? { count, to: table, ...(where && { where }) } : undefined;
  return { id, title, nodes: nodes.slice(0, shown), more, note };
}

type Endpoint = S['EndpointCapability'];
type Verdict = { tone: MapTone; state: string };

/** What Systems says about one address. The map has no rule of its own for this. */
const verdictOf = (endpoint: Endpoint): Verdict => ({
  tone: ({ safe: 'good', unsafe: 'warn', untested: 'unknown' } as const)[stateOf(endpoint)],
  state: exchangeText(endpoint),
});

const NOT_LISTED: Verdict = { tone: 'unknown', state: 'Not known' };

/** Several addresses as one: the state of the worst, because one is enough to need work, and how many share it. */
function together(addresses: readonly Verdict[]): Verdict {
  const all = addresses.length;
  const tone = TONES.find((candidate) => addresses.some((address) => address.tone === candidate));
  if (!tone) return NOT_LISTED;
  const worst = addresses.filter((address) => address.tone === tone);
  const states = new Set(worst.map(({ state }) => state));
  const [only] = states;
  // "Not tested" when that is true of each of them, and the wider words when they differ.
  if (only && worst.length === all && states.size === 1) return { tone, state: only };
  const words = {
    bad: 'to act on now',
    warn: 'not quantum-safe',
    unknown: 'not known',
    good: 'quantum-safe',
  }[tone];
  return {
    tone,
    state: `${formatCount(worst.length)} of ${formatCount(all)} addresses ${words}`,
  };
}

/** The tests by address, the worst first. Systems keeps one per transport, so one host and port can have two. */
function testsByAddress(endpoints: readonly Endpoint[]) {
  const tests = new Map<string, [Endpoint, ...Endpoint[]]>();
  const rank = (endpoint: Endpoint) => TONES.indexOf(verdictOf(endpoint).tone);
  const inOrder = [...endpoints].sort(
    (a, b) =>
      rank(a) - rank(b) ||
      keyExchangeText(a).localeCompare(keyExchangeText(b)) ||
      a.endpointId.localeCompare(b.endpointId),
  );
  for (const endpoint of inOrder) {
    const key = addressOf(endpoint).toLowerCase();
    const known = tests.get(key);
    if (known) known.push(endpoint);
    else tests.set(key, [endpoint]);
  }
  return tests;
}

/** The addresses Systems lists under one name, by the name it uses. */
const listedAs = (name: string, endpoints: readonly Endpoint[]) =>
  testsByAddress(
    endpoints.filter((endpoint) => (endpoint.systemName ?? endpoint.assetName).toLowerCase() === name.toLowerCase()),
  );

/** Each server address a path step leads to, once, with the tests Systems lists for it. */
function addressesOnPath({ service, endpoints }: MapFacts) {
  const tested = testsByAddress(endpoints);
  const found = new Map<string, { address: string; machine: string; tests: readonly Endpoint[] }>();
  for (const { target } of service.segments) {
    const address = `${target.hostname ?? target.assetName}:${target.port}`;
    const key = address.toLowerCase();
    if (!found.has(key))
      found.set(key, {
        address,
        machine: target.assetName,
        tests: tested.get(key) ?? [],
      });
  }
  return [...found].map(([key, row]) => ({
    id: `address:${key}`,
    key,
    ...row,
  }));
}

function addressNode(
  { id, address, machine, tests }: ReturnType<typeof addressesOnPath>[number],
  serviceId: string,
): MapNode {
  const on = address.startsWith(`${machine}:`) ? [] : [`On ${machine}`];
  const [endpoint] = tests;
  if (!endpoint)
    return {
      id,
      title: address,
      mono: true,
      ...NOT_LISTED,
      lines: [...on, 'Systems lists no test of it.'],
      to: { path: `/services/${serviceId}` },
    };
  return {
    id,
    title: address,
    mono: true,
    ...verdictOf(endpoint),
    lines: [
      ...on,
      ...(isSsh(endpoint) ? ['SSH login'] : []),
      ...(proofText(endpoint) ? [`${isSsh(endpoint) ? 'Host keys' : 'Certificate'}: ${proofText(endpoint)?.toLowerCase()}`] : []),
      ...(tests.length > 1
        ? [
            new Set(tests.map(stateOf)).size > 1
              ? `${formatCount(tests.length)} tests of this address disagree. The worst is shown.`
              : `Systems lists ${formatCount(tests.length)} tests of this address.`,
          ]
        : []),
    ],
    to: {
      path: '/systems',
      search: { system: endpoint.systemName ?? endpoint.assetName },
    },
  };
}

function certificateNode(certificate: S['Certificate'], on: readonly string[]): MapNode {
  const quantum = {
    safe: 'Quantum-safe',
    classical: 'Not quantum-safe',
    unknown: NOT_KNOWN_IF,
  }[quantumState(certificate)];
  const days = certificate.daysToExpiry;
  // A close end needs someone sooner than a method does, so it is the state and the method is the line under it.
  const urgent = days != null && expiring(certificate) && expiryTone(days) === 'bad';
  const end = days == null ? 'End date not known' : standalone(endText(certificate));
  return {
    id: `certificate:${certificate.id}`,
    title: nameOf(certificate.subjectCommonName, certificate.subjectAlternativeNames, addressesOf(certificate)),
    tone: urgent
      ? 'bad'
      : ({ safe: 'good', classical: 'warn', unknown: 'unknown' } as const)[quantumState(certificate)],
    state: urgent ? end : quantum,
    lines: [urgent ? quantum : end, `On ${listed(on)}`],
    to: { path: '/certificates', hash: `certificate-${certificate.id}` },
  };
}

function stepNode(
  segment: S['Segment'],
  service: S['ServiceDetail'],
  responsibility: S['SegmentResponsibility'] | undefined,
): MapNode {
  const { classical, unknown, total } = segment.keyEstablishment;
  const seen = segment.status === 'observed' && total > 0;
  const [tone, state]: [MapTone, string] = !seen
    ? ['unknown', 'No traffic seen']
    : classical > 0
      ? ['warn', `${formatCount(classical)} of ${plural(total, 'connection')} not quantum-safe`]
      : unknown > 0
        ? ['unknown', `Method of ${formatCount(unknown)} of ${plural(total, 'connection')} not read`]
        : ['good', `${formatCount(total)} of ${plural(total, 'connection')} quantum-safe`];
  const party = (name: string, facts: readonly S['EvidenceFact'][] = []) => {
    const names = [...new Set(facts.map((fact) => fact.attributes['organization'] ?? 'Not stated'))];
    return `${name}: ${names.length > 0 ? listed(names) : 'not assigned'}`;
  };
  const { target } = segment;
  return {
    id: `step:${segment.id}`,
    title: service.discovered ? segment.name : `${segment.sequence}. ${segment.name}`,
    tone,
    state,
    lines: [
      `${segment.initiator.label} to ${target.hostname ?? target.assetName}:${target.port}`,
      `${party('Customer', responsibility?.customer)}. ${party('Provider', responsibility?.provider)}.`,
    ],
    // A count leads to the connections it counts; without any, the table says who is responsible.
    to: seen
      ? {
          path: `/services/${service.id}`,
          search: { segment: segment.id },
          hash: 'observations',
        }
      : { hash: 'segments' },
  };
}

function productNodes({ constraints, installed, statements }: MapFacts) {
  type Product = {
    title: string;
    product: string;
    devices: Set<string>;
    said: Set<string>;
    holdsUp: boolean;
  };
  const products = new Map<string, Product>();
  const at = (product: string, release: string | null) => {
    const title = [product, release].filter(Boolean).join(' ');
    const row = products.get(title.toLowerCase()) ?? {
      title,
      product,
      devices: new Set(),
      said: new Set(),
      holdsUp: false,
    };
    products.set(title.toLowerCase(), row);
    return row;
  };
  for (const row of installed) if (row.product) at(row.product, row.release).devices.add(row.device);
  for (const row of constraints) {
    const product = at(row.product, row.release);
    row.devices.forEach((device) => product.devices.add(device));
    product.said.add(row.summary);
    product.holdsUp ||= row.holdsUp;
  }
  const known = new Set(statements.map(({ product }) => product.toLowerCase()));
  return [...products]
    .sort(([, a], [, b]) => Number(b.holdsUp) - Number(a.holdsUp) || byName(a.title, b.title))
    .map(([key, { title, product, devices, said }]) => ({
      installed: devices.size > 0,
      node: {
        id: `product:${key}`,
        title,
        // What a supplier says is a claim and an inventory shows no use, so neither ever gives a product a verdict.
        tone: 'unknown',
        state: NOT_KNOWN_IF,
        lines: [
          devices.size > 0
            ? `Installed on ${listed([...devices].sort())}`
            : 'A shared upgrade in the plan names it. Inventory does not list it.',
          ...(said.size > 0 ? [...said].slice(0, 2) : ['Nothing is stated about it.']),
          ...(said.size > 2 ? [`${plural(said.size - 2, 'more statement')} in the table.`] : []),
        ],
        to: known.has(product.toLowerCase())
          ? { path: '/boms/suppliers', search: { search: product } }
          : { hash: said.size > 0 ? 'constraints' : 'installed' },
      } satisfies MapNode,
    }));
}

/** What the connections to one place came to. It says how many were judged, because it is not a test of the server. */
function trafficTo(to: S['TrafficGroup']): Verdict {
  const judged = to.quantumSafe + to.notQuantumSafe + to.unreadable + to.notEncrypted;
  const of = (some: number, words: string) => `${formatCount(some)} of ${plural(judged, 'connection')} ${words}`;
  if (to.notEncrypted > 0) return { tone: 'bad', state: of(to.notEncrypted, 'not encrypted') };
  if (to.notQuantumSafe > 0) return { tone: 'warn', state: of(to.notQuantumSafe, 'not quantum-safe') };
  if (to.unreadable > 0)
    return {
      tone: 'unknown',
      state: `Method of ${of(to.unreadable, 'not read')}`,
    };
  return { tone: 'good', state: of(to.quantumSafe, 'quantum-safe') };
}

function destinationNode(to: S['TrafficGroup'], endpoints: readonly Endpoint[]): MapNode {
  const id = `destination:${to.serviceId ?? to.name}`;
  const traffic = trafficTo(to);
  // Its own traffic page would count the whole site, so one without a map leads to the table that counts the same.
  if (!to.serviceId)
    return {
      id,
      title: to.name,
      ...traffic,
      lines: ['Its system is not known.'],
      to: { hash: 'destinations' },
    };
  const target = { path: '/dependencies', search: { service: to.serviceId } };
  if (to.outside)
    return {
      id,
      title: to.name,
      ...traffic,
      lines: ['Outside service'],
      to: target,
    };
  // A system of this site has tests. They decide, as on Systems, and a connection that went well does not replace one.
  const tests = [...listedAs(to.systemName ?? to.name, endpoints).values()];
  const tested = together(tests.map(([worst]) => verdictOf(worst)));
  const untested = tests.length > 0 ? [] : ['Systems lists no test of it.'];
  // A connection that went badly is a fact about this line of the map, so it shows even where the tests went well.
  if (traffic.tone !== 'good' && traffic.tone !== 'unknown' && TONES.indexOf(traffic.tone) < TONES.indexOf(tested.tone))
    return {
      id,
      title: to.name,
      ...traffic,
      lines: [`System of this site. On Systems: ${tested.state}.`, ...untested],
      to: target,
    };
  return {
    id,
    title: to.name,
    ...tested,
    lines: [`System of this site. ${traffic.state}.`, ...untested],
    to: target,
  };
}

/** Traffic with nothing to judge, such as name lookups, or with no destination that has a name. Neither is a node. */
const isDrawn = (to: S['TrafficGroup']) =>
  to.quantumSafe + to.notQuantumSafe + to.unreadable + to.notEncrypted > 0 &&
  (to.serviceId !== null || !to.name.includes(' '));

/**
 * The state of the whole. Systems may list more addresses under the same name than the path steps lead to. They count
 * here as well, so the map never says more than Systems does.
 */
function centreNode({ service, endpoints }: MapFacts, addresses: ReturnType<typeof addressesOnPath>): MapNode {
  const onPath = new Set(addresses.map(({ key }) => key));
  const others = [...listedAs(service.name, endpoints)]
    .filter(([key]) => !onPath.has(key))
    .map(([, [worst]]) => verdictOf(worst));
  const own = addresses.map(({ tests: [worst] }) => (worst ? verdictOf(worst) : NOT_LISTED));
  const { state } = together(others);
  return {
    id: CENTER,
    title: service.name,
    ...together([...own, ...others]),
    lines: [
      ...(own.length + others.length > 0 ? [] : ['No server address on record']),
      ...(service.system && service.system.name !== service.name ? [`Part of ${service.system.name}`] : []),
    ],
    ...(others.length > 0 && {
      also: {
        text: `${service.name} has ${plural(others.length, 'more address', 'more addresses')} on Systems (${state.charAt(0).toLowerCase()}${state.slice(1)})`,
        to: { path: '/systems', search: { system: service.name } },
      },
    }),
    to: { path: `/services/${service.id}` },
  };
}

/**
 * One service with what it stands on and what it talks to, made only of facts COVE holds. Undefined when there is no
 * fact to draw. The order never depends on the order the facts came in. `shown` is how many of one kind are drawn.
 */
export function systemMap(facts: MapFacts, shown: number = SHOWN.wide): SystemMap | undefined {
  const { service } = facts;
  const addresses = addressesOnPath(facts);
  const addressNodes = addresses.map((row) => addressNode(row, service.id)).sort(worstFirst);

  const presented = presentedAt([...facts.certificates].sort((a, b) => a.id.localeCompare(b.id)));
  const held = new Map<string, { certificate: S['Certificate']; on: typeof addresses }>();
  for (const row of [...addresses].sort((a, b) => a.address.localeCompare(b.address))) {
    const certificate = presented.get(row.key);
    if (!certificate) continue;
    const known = held.get(certificate.id);
    if (known) known.on.push(row);
    else held.set(certificate.id, { certificate, on: [row] });
  }
  const days = (certificate: S['Certificate']) =>
    renewsItself(certificate) === undefined ? (certificate.daysToExpiry ?? Infinity) : Infinity;
  const certificates = [...held.values()]
    .map(({ certificate, on }) => ({
      certificate,
      on,
      node: certificateNode(
        certificate,
        on.map(({ address }) => address),
      ),
    }))
    .sort(
      (a, b) =>
        TONES.indexOf(a.node.tone) - TONES.indexOf(b.node.tone) ||
        // Two that never end, or whose end is not known, are equal here: Infinity minus itself is no number.
        days(a.certificate) - days(b.certificate) ||
        0 ||
        worstFirst(a.node, b.node),
    );
  // SSH has no web certificate, so an address that only answers SSH misses none.
  const bare = addresses.filter(({ key, tests: [test] }) => !presented.has(key) && !(test && isSsh(test))).length;

  const steps = [...service.segments]
    .sort((a, b) => a.sequence - b.sequence || a.id.localeCompare(b.id))
    .map((segment) =>
      stepNode(
        segment,
        service,
        facts.responsibilities.find(({ segmentId }) => segmentId === segment.id),
      ),
    );
  const products = productNodes(facts);
  const hiddenProducts = products.slice(shown);

  const others = facts.destinations.filter(({ serviceId }) => serviceId !== service.id);
  const drawn = others.filter(isDrawn);
  const undrawn = others.filter((to) => !isDrawn(to)).reduce((sum, { connections }) => sum + connections, 0);

  if (steps.length + products.length + drawn.length === 0) return undefined;

  const groups = [
    group(
      'certificates',
      'Certificates',
      certificates.map(({ node }) => node),
      shown,
      { path: '/certificates' },
      {
        note:
          bare > 0
            ? `${facts.certificatesCut ? 'None among those listed' : 'None seen'} on ${plural(bare, 'address', 'addresses')}.`
            : undefined,
        // Certificates has no filter for the addresses of one service.
        where: 'on Certificates for the whole site',
      },
    ),
    group('addresses', 'Server addresses', addressNodes, shown, {
      path: `/services/${service.id}`,
    }),
    group(
      'products',
      'Software and suppliers',
      products.map(({ node }) => node),
      shown,
      {
        hash: hiddenProducts.every(({ installed }) => installed) ? 'installed' : 'constraints',
      },
    ),
    group(
      'steps',
      service.discovered ? 'Where computers reach it' : 'How connections reach it',
      // A path is read in its own order. Only when it is cut do the worst steps come first, and each keeps its number.
      steps.length > shown ? [...steps].sort(worstFirst) : steps,
      shown,
      { hash: 'segments' },
    ),
    group(
      'destinations',
      'What its machines connect to',
      drawn.map((to) => destinationNode(to, facts.endpoints)).sort(worstFirst),
      shown,
      { hash: 'destinations' },
      {
        leftOut: facts.moreDestinations,
        note:
          [
            // The server keeps the busiest, so a worse one can be among those it left out.
            ...(facts.moreDestinations > 0
              ? [`Only the ${formatCount(facts.destinations.length)} busiest destinations were compared.`]
              : []),
            ...(undrawn > 0
              ? [`${plural(undrawn, 'more connection')} had nothing to judge or no named destination.`]
              : []),
          ].join(' ') || undefined,
      },
    ),
  ].filter(({ nodes, more, note, id }) => nodes.length > 0 || more || (note && id === 'destinations'));

  const center = centreNode(facts, addresses);
  const visible = new Set(groups.flatMap(({ nodes }) => nodes.map(({ id }) => id)));
  const edges = groups.flatMap(({ id, nodes, more }): MapEdge[] => {
    if (id !== 'certificates')
      return [...nodes.map((node) => node.id), ...(more ? [moreId(id)] : [])].map((from) => ({ from, to: CENTER }));
    // A certificate hangs on the addresses that present it, or on the node that stands for the ones not drawn.
    return certificates
      .filter(({ node }) => visible.has(node.id))
      .flatMap(({ node, on }) =>
        [...new Set(on.map((row) => (visible.has(row.id) ? row.id : moreId('addresses'))))].map((to) => ({
          from: node.id,
          to,
        })),
      );
  });
  const all = [center, ...groups.flatMap(({ nodes }) => nodes)];
  return {
    center,
    groups,
    edges,
    counts: TONES.map((tone) => ({
      tone,
      count: all.filter((node) => node.tone === tone).length,
    })).filter(({ count }) => count > 0),
  };
}
