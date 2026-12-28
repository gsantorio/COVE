import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { SHOWN, systemMap, type MapFacts } from './lib/systemMap';
import { PAYROLL_PATH, renderApp } from './test/render';

type S = Schemas;
const PAYROLL = PAYROLL_PATH.split('/').at(-1) ?? '';

const NO_KEYS = { hybrid: 0, postQuantum: 0, classical: 0, unknown: 0, total: 0, pqRate: null } as unknown;

const segment = (index: number, own: Partial<S['Segment']> = {}): S['Segment'] => ({
  id: `segment-${String(index).padStart(2, '0')}`,
  sequence: index,
  name: `Step ${index}`,
  initiator: { kind: 'clientGroup', label: 'clients', assetId: null },
  target: {
    assetId: `a${index}`,
    assetName: `web-${index}`,
    hostname: `web-${index}.example.test`,
    port: 443,
    transport: 'TCP',
  },
  status: 'unobserved',
  keyEstablishment: NO_KEYS as S['KeySelectionCounts'],
  confirmed: NO_KEYS as S['ConfirmedCounts'],
  authentication: { status: 'unknown', reason: '', observed: 0 },
  ...own,
});

const endpoint = (index: number, status: S['EndpointCapability']['status']): S['EndpointCapability'] => ({
  endpointId: `e${index}`,
  hostname: `web-${index}.example.test`,
  port: 443,
  assetName: `web-${index}`,
  serviceName: 'Shop',
  systemName: 'Shop',
  status,
  offeredGroups: [],
  standard: status === 'offered' ? 'nist' : null,
  evidence: [],
  reason: '',
});

const certificate = (id: string, days: number, ...on: number[]) =>
  ({
    id,
    subjectCommonName: `${id}.example.test`,
    subjectAlternativeNames: [],
    notBefore: '2026-01-01T00:00:00Z',
    notAfter: '2028-01-01T00:00:00Z',
    daysToExpiry: days,
    replaced: false,
    subjectKeyClassification: 'classical',
    signatureClassification: 'classical',
    uses: on.map((index) => ({
      role: 'serverLeaf',
      hostname: `web-${index}.example.test`,
      port: 443,
      evidenceState: 'observed',
      observedAt: null,
    })),
  }) as unknown as S['Certificate'];

const group = (name: string, own: Partial<S['TrafficGroup']>): S['TrafficGroup'] => ({
  name,
  serviceId: `id-${name}`,
  systemName: name,
  outside: false,
  connections: 1,
  quantumSafe: 0,
  notQuantumSafe: 0,
  unreadable: 0,
  notEncrypted: 0,
  ...own,
});

const facts = (own: Partial<MapFacts> & { segments?: S['Segment'][] } = {}): MapFacts => ({
  service: { id: 'shop', name: 'Shop', segments: own.segments ?? [] } as unknown as S['ServiceDetail'],
  endpoints: [],
  certificates: [],
  certificatesCut: false,
  responsibilities: [],
  constraints: [],
  installed: [],
  destinations: [],
  moreDestinations: 0,
  statements: [],
  ...own,
});

const drawn = (own: Parameters<typeof facts>[0]) => {
  const map = systemMap(facts(own));
  if (!map) throw new Error('No map');
  return { ...map, of: (id: string) => map.groups.find((candidate) => candidate.id === id) };
};

/** Where a link goes, without the site and the dates that every link carries. */
const unscoped = (link: HTMLElement) => {
  const url = new URL(link.getAttribute('href') ?? '', 'http://cove.test');
  for (const key of ['site', 'from', 'to']) url.searchParams.delete(key);
  return url.pathname + url.search + url.hash;
};

const openMap = async (options?: Parameters<typeof renderApp>[1]) => {
  // The sample with every answer holds what the machines of Payroll connect to.
  const app = renderApp(`/dependencies?service=${PAYROLL}`, { everyAnswer: true, ...options });
  const map = within(await screen.findByRole('region', { name: 'Map of Payroll' }));
  await map.findByRole('list', { name: 'States on the map' });
  return { ...app, map };
};

describe('the map of a service on Dependencies', () => {
  it('names every node, with its state in words', async () => {
    const { map } = await openMap();
    const rows = (name: string) =>
      within(map.getByRole('list', { name }))
        .getAllByRole('listitem')
        .map((row) => row.textContent);
    expect(rows('Server addresses')).toEqual([
      'app-payroll-01.west.example.test:8443Not knownOn app-payroll-01Systems lists no test of it.',
      'payroll.example.test:443Quantum-safe key exchangeOn gw-payroll-01Certificate: not quantum-safe yet',
    ]);
    expect(rows('Certificates')[0]).toMatch(
      /^payroll\.example\.test.*Not quantum-safe.*On payroll\.example\.test:443$/,
    );
    expect(rows('How connections reach it')).toEqual([
      expect.stringMatching(
        /^1\. Clients → gateway3 of 10 connections not quantum-safe.*Customer: Payroll Platform\. Provider: Example Hosting\.$/,
      ),
      expect.stringMatching(
        /^2\. Gateway → backendNo traffic seen.*Customer: not assigned\. Provider: not assigned\.$/,
      ),
    ]);
    expect(rows('What its machines connect to')).toEqual([
      expect.stringContaining('1 of 1 connection not encrypted'),
      expect.stringMatching(/3 of 3 connections not quantum-safe.*Outside service/),
      expect.stringMatching(/^Timekeeping.*System of this site\. 4 of 4 connections quantum-safe\./),
    ]);
    for (const product of rows('Software and suppliers').filter((text) => !text.startsWith('and '))) expect(product).toContain('Not known if quantum-safe');
    expect(map.getByText(/2 more connections had nothing to judge/)).toBeVisible();
  });

  it('says that the tables hold the same facts', async () => {
    await openMap();
    expect(screen.getByRole('region', { name: 'Map of Payroll' })).toHaveAccessibleDescription(
      /same facts are in the tables below/,
    );
    for (const name of [
      'Path steps and responsibility',
      'What its machines connect to',
      'Supplier promises and lead times',
      'Installed software',
    ])
      expect(screen.getByRole('heading', { level: 2, name })).toBeVisible();
  });

  it('leads each kind of node to its own page', async () => {
    const { map } = await openMap();
    const to = (name: string) => {
      return unscoped(map.getByRole('link', { name }));
    };
    expect(to('Payroll')).toBe(PAYROLL_PATH);
    expect(to('payroll.example.test:443')).toBe('/systems?system=Payroll');
    expect(to('payroll.example.test')).toMatch(/^\/certificates#certificate-/);
    expect(to('1. Clients → gateway')).toMatch(/^\/services\/.*segment=.*#observations$/);
    expect(to('Timekeeping')).toMatch(/^\/dependencies\?service=/);
    expect(to('Payroll Client 4.2.0')).toBe('/boms/suppliers?search=Payroll+Client');
  });

  it('opens Suppliers for a product that page has a statement about', () => {
    const map = drawn({
      installed: [{ product: 'Backend', release: '7', device: 'web-1' } as S['InstalledSoftware']],
      statements: [{ product: 'backend' } as S['SupplierStatement']],
    });
    expect(map.of('products')?.nodes[0]?.to).toEqual({ path: '/boms/suppliers', search: { search: 'Backend' } });
  });

  it('moves the focus to a table of the page', async () => {
    const { user, map } = await openMap();
    await user.click(map.getByRole('link', { name: /^and 2 more, software and suppliers/ }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Installed software' })).toHaveFocus());
    expect(screen.getByLabelText('Service')).toHaveValue(PAYROLL);
  });

  it('opens the map of another system', async () => {
    const { user, map } = await openMap();
    await user.click(map.getByRole('link', { name: 'Timekeeping' }));
    expect(await screen.findByRole('region', { name: 'Map of Timekeeping' })).toBeVisible();
  });

  it('is one sentence for a service nothing is known about', async () => {
    const { map } = await (async () => {
      renderApp(`/dependencies?service=${PAYROLL}`, {
        override: (_, url) => {
          if (url.pathname.endsWith(`/services/${PAYROLL}`))
            return Response.json({ id: PAYROLL, name: 'Payroll', segments: [] });
          if (url.pathname.endsWith('/responsibilities')) return Response.json({ complete: false, segments: [] });
          if (/constraints|installed-software/.test(url.pathname)) return Response.json({ items: [] });
          if (url.searchParams.has('fromServiceId')) return Response.json({ destinations: [], moreDestinations: 0 });
          return undefined;
        },
      });
      return { map: await screen.findByRole('region', { name: 'Map of Payroll' }) };
    })();
    await waitFor(() =>
      expect(map).toHaveTextContent(
        /No server address, supplier or connection of Payroll is known yet\. Ask a platform administrator to connect/,
      ),
    );
    expect(within(map).queryByRole('list')).not.toBeInTheDocument();
  });

  it('draws nothing when a part could not be loaded', async () => {
    renderApp(`/dependencies?service=${PAYROLL}`, {
      override: (_, url) =>
        url.pathname.endsWith('/capability')
          ? Response.json({ title: 'Failed', status: 500 }, { status: 500 })
          : undefined,
    });
    const map = within(await screen.findByRole('region', { name: 'Map of Payroll' }));
    expect(await map.findByRole('alert')).toBeVisible();
    expect(map.queryByRole('list')).not.toBeInTheDocument();
  });

  it('is refused, with the tables, to a role that may not see single machines', async () => {
    const { calls } = renderApp(`/dependencies?service=${PAYROLL}`, { user: 'viewer.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.queryByRole('heading', { name: /^Map of/ })).not.toBeInTheDocument();
    expect(calls('/api/v1/traffic-groups')).toHaveLength(0);
  });

  it('is linked from the service page, for who may open it', async () => {
    renderApp(PAYROLL_PATH);
    expect(unscoped(await screen.findByRole('link', { name: 'Map of what Payroll depends on' }))).toBe(
      `/dependencies?service=${PAYROLL}`,
    );
  });

  it('is not linked for a role that may not', async () => {
    renderApp(PAYROLL_PATH, { user: 'viewer.west' });
    await screen.findByRole('heading', { level: 1, name: 'Payroll' });
    expect(screen.queryByRole('link', { name: /^Map of/ })).not.toBeInTheDocument();
  });
});

describe('a long map', () => {
  afterEach(() => vi.restoreAllMocks());
  const names = Array.from({ length: 12 }, (_, index) => index + 1);
  const long: Parameters<typeof renderApp>[1] = {
    override: (_, url) => {
      if (url.pathname.endsWith(`/services/${PAYROLL}`))
        return Response.json({ id: PAYROLL, name: 'Payroll', segments: names.map((index) => segment(index)) });
      if (url.pathname.endsWith('/certificates'))
        return Response.json({ items: names.map((index) => certificate(`c${index}`, 200, index)), cut: false });
      if (url.searchParams.has('fromServiceId'))
        return Response.json({
          destinations: names.map((index) => group(`to-${index}`, { outside: true, notQuantumSafe: 1 })),
          moreDestinations: 6,
        });
      return undefined;
    },
  };

  it.each([
    ['3', 'narrow', 390],
    ['8', 'wide', 1400],
  ] as const)('shows the worst %s of a kind when the page is %s', async (word, layout, width) => {
    vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(width);
    const { map } = await openMap(long);
    const shown = SHOWN[layout];
    const items = (name: string) => within(map.getByRole('list', { name })).getAllByRole('listitem');
    expect(items('Server addresses')).toHaveLength(shown + 1);
    expect(map.getByText(new RegExp(`shows its worst ${word}, and the counts cover only what is drawn`))).toBeVisible();
    // The counts are of the boxes on the page, without the ones that say "and more".
    const boxes = [...document.querySelectorAll('[data-node]')].filter(
      (node) => !node.getAttribute('data-node')?.startsWith('more:'),
    );
    const counted = items('States on the map').reduce((sum, item) => sum + parseInt(item.textContent), 0);
    expect(counted).toBe(boxes.length);
    expect(items('Certificates').at(-1)).toHaveTextContent(
      `and ${names.length - shown} more, on Certificates for the whole site`,
    );
    expect(items('What its machines connect to').at(-1)).toHaveTextContent(`and ${names.length - shown + 6} more`);
    expect(map.getByText('Only the 12 busiest destinations were compared.')).toBeVisible();
  });

  it('links to the other addresses that Systems lists', async () => {
    const { map } = await openMap({
      override: (_, url) =>
        url.pathname.endsWith('/capability')
          ? Response.json({ endpoints: [{ ...endpoint(9, 'negative'), systemName: 'Payroll' }] })
          : undefined,
    });
    expect(unscoped(map.getByRole('link', { name: 'Payroll has 1 more address on Systems (not quantum-safe)' }))).toBe(
      '/systems?system=Payroll',
    );
  });
});

describe('what the map draws', () => {
  const segments = Array.from({ length: 22 }, (_, index) => segment(index + 1));

  it('shows the worst eight of a long list and counts the rest', () => {
    const map = drawn({ segments, endpoints: [endpoint(20, 'negative'), endpoint(3, 'offered')] });
    const addresses = map.of('addresses');
    expect(addresses?.nodes).toHaveLength(8);
    expect(addresses?.nodes[0]).toMatchObject({ title: 'web-20.example.test:443', tone: 'warn' });
    expect(addresses?.nodes.some(({ tone }) => tone === 'good')).toBe(false);
    expect(addresses?.more).toEqual({ count: 14, to: { path: '/services/shop' } });
    expect(map.of('steps')?.more).toEqual({ count: 14, to: { hash: 'segments' } });
  });

  it('lists step 5 before step 11 when both are as bad', () => {
    expect(
      drawn({ segments })
        .of('steps')
        ?.nodes.map(({ title }) => title),
    ).toEqual(Array.from({ length: 8 }, (_, index) => `${index + 1}. Step ${index + 1}`));
  });

  it('ties a certificate to the rest when its address is not drawn', () => {
    const map = drawn({ segments, endpoints: [endpoint(3, 'offered')], certificates: [certificate('one', 200, 3)] });
    expect(map.edges).toContainEqual({ from: 'certificate:one', to: 'more:addresses' });
  });

  it('counts what the server left out, and says what it does not draw', () => {
    const map = drawn({
      endpoints: [{ ...endpoint(1, 'offered'), systemName: 'Safe' }],
      destinations: [
        group('Safe', { quantumSafe: 2 }),
        group('Shop', { serviceId: 'shop', quantumSafe: 9 }),
        group('Lookup', { serviceId: null, connections: 7 }),
        group('Plain', { outside: true, notEncrypted: 1, quantumSafe: 4 }),
      ],
      moreDestinations: 3,
    });
    const to = map.of('destinations');
    expect(to?.nodes.map(({ title, tone }) => [title, tone])).toEqual([
      ['Plain', 'bad'],
      ['Safe', 'good'],
    ]);
    expect(to?.more?.count).toBe(3);
    expect(to?.note).toMatch(/^Only the 4 busiest destinations were compared\. 7 more connections/);
  });

  it('asks to act on a certificate about to end, and once for two addresses', () => {
    const map = drawn({
      segments: segments.slice(0, 2),
      certificates: [certificate('later', 300, 9), certificate('soon', 12, 1, 2)],
    });
    expect(map.of('certificates')?.nodes).toEqual([
      expect.objectContaining({
        tone: 'bad',
        state: 'Expires in 12 days',
        lines: ['Not quantum-safe', 'On web-1.example.test:443 and web-2.example.test:443'],
      }),
    ]);
    expect(map.edges.filter(({ from }) => from === 'certificate:soon')).toHaveLength(2);
  });

  it('never calls the whole quantum-safe while one address is not known', () => {
    const two = segments.slice(0, 2);
    expect(drawn({ segments: two, endpoints: [endpoint(1, 'offered')] }).center).toMatchObject({
      tone: 'unknown',
      state: '1 of 2 addresses not known',
    });
    expect(drawn({ segments: two, endpoints: [endpoint(1, 'offered'), endpoint(2, 'offered')] }).center).toMatchObject({
      tone: 'good',
      state: 'Quantum-safe key exchange',
    });
  });

  it('gives a product no verdict from what its supplier says', () => {
    const said = {
      product: 'Gateway',
      release: null,
      devices: [],
      response: 'supported',
      summary: 'It supports this.',
      holdsUp: false,
    };
    const map = drawn({ constraints: [said as unknown as S['ServiceConstraint']] });
    expect(map.of('products')?.nodes[0]).toMatchObject({ tone: 'unknown', state: 'Not known if quantum-safe' });
  });

  it('takes the state of a system of this site from its tests, not from traffic that went well', () => {
    const to = (endpoints: S['EndpointCapability'][], own: Partial<S['TrafficGroup']> = { quantumSafe: 24 }) =>
      drawn({ endpoints, destinations: [group('Timekeeping', own)] }).of('destinations')?.nodes[0];
    const at = (index: number, own: Partial<S['EndpointCapability']>) => ({
      ...endpoint(index, 'offered'),
      systemName: 'Timekeeping',
      ...own,
    });
    const line = 'System of this site. 24 of 24 connections quantum-safe.';
    expect(to([])).toMatchObject({ tone: 'unknown', lines: [line, 'Systems lists no test of it.'] });
    expect(to([at(1, { status: 'untested' })])).toMatchObject({ tone: 'unknown', state: 'Not tested', lines: [line] });
    expect(to([at(1, { status: 'untested', lastTestedAt: '2026-01-01T00:00:00Z' })])).toMatchObject({
      tone: 'unknown',
      state: 'Test out of date',
    });
    expect(to([at(1, { standard: 'obsolete' })])).toMatchObject({ tone: 'warn', state: 'Old draft only' });
    expect(to([at(1, {}), at(2, { status: 'negative' })])).toMatchObject({
      tone: 'warn',
      state: '1 of 2 addresses not quantum-safe',
    });
    expect(to([at(1, {})])).toMatchObject({ tone: 'good', state: 'Quantum-safe key exchange', lines: [line] });
  });

  it('shows a connection that went badly, even to a system whose tests went well', () => {
    const tested = { ...endpoint(1, 'offered'), systemName: 'Timekeeping' };
    const to = (own: Partial<S['TrafficGroup']>) =>
      drawn({ endpoints: [tested], destinations: [group('Timekeeping', own)] }).of('destinations')?.nodes[0];
    expect(to({ quantumSafe: 21, notEncrypted: 3 })).toMatchObject({
      tone: 'bad',
      state: '3 of 24 connections not encrypted',
      lines: ['System of this site. On Systems: Quantum-safe key exchange.'],
    });
    expect(to({ quantumSafe: 20, notQuantumSafe: 4 })).toMatchObject({
      tone: 'warn',
      state: '4 of 24 connections not quantum-safe',
    });
    // A method that was not read is no reason to doubt a test that went well.
    expect(to({ quantumSafe: 20, unreadable: 4 })).toMatchObject({ tone: 'good', state: 'Quantum-safe key exchange' });
  });

  it('says how many connections a good state is about', () => {
    const observed = segment(1, {
      status: 'observed',
      keyEstablishment: { ...(NO_KEYS as S['KeySelectionCounts']), hybrid: 24, total: 24 },
    });
    const map = drawn({
      segments: [observed],
      destinations: [group('Bank', { outside: true, quantumSafe: 24 })],
    });
    const good = { tone: 'good', state: '24 of 24 connections quantum-safe' };
    expect(map.of('steps')?.nodes[0]).toMatchObject(good);
    expect(map.of('destinations')?.nodes[0]).toMatchObject(good);
  });

  it('shows the worst of two tests of one address, in either order', () => {
    const two = [endpoint(1, 'negative'), { ...endpoint(1, 'offered'), endpointId: 'e1-udp' }];
    const own = { segments: segments.slice(0, 1) };
    const map = drawn({ ...own, endpoints: two });
    expect(map.of('addresses')?.nodes[0]).toMatchObject({
      tone: 'warn',
      state: 'Not quantum-safe',
      lines: ['On web-1', '2 tests of this address disagree. The worst is shown.'],
    });
    expect(map.center.tone).toBe('warn');
    expect(systemMap(facts({ ...own, endpoints: [...two].reverse() }))).toEqual(
      systemMap(facts({ ...own, endpoints: two })),
    );
    // Never tested is worse than safe as well.
    const untested = [endpoint(1, 'untested'), { ...endpoint(1, 'offered'), endpointId: 'e1-udp' }];
    for (const endpoints of [untested, [...untested].reverse()])
      expect(drawn({ ...own, endpoints }).of('addresses')?.nodes[0]).toMatchObject({
        tone: 'unknown',
        state: 'Not tested',
      });
  });

  it('is not safer than Systems, which lists another address under the same name', () => {
    const own = { segments: segments.slice(0, 1) };
    const other = { to: { path: '/systems', search: { system: 'Shop' } } };
    expect(drawn({ ...own, endpoints: [endpoint(1, 'offered'), endpoint(2, 'negative')] }).center).toMatchObject({
      tone: 'warn',
      state: '1 of 2 addresses not quantum-safe',
      also: { ...other, text: 'Shop has 1 more address on Systems (not quantum-safe)' },
    });
    expect(drawn({ ...own, endpoints: [endpoint(1, 'offered'), endpoint(2, 'offered')] }).center).toMatchObject({
      tone: 'good',
      also: { ...other, text: 'Shop has 1 more address on Systems (quantum-safe key exchange)' },
    });
    expect(
      drawn({ ...own, endpoints: [endpoint(1, 'offered'), { ...endpoint(2, 'negative'), systemName: 'Other' }] })
        .center,
    ).not.toHaveProperty('also');
  });

  it('leads a name nobody has placed to the table that counts the same connections', () => {
    const map = drawn({ destinations: [group('old.example.test', { serviceId: null, notEncrypted: 3 })] });
    expect(map.of('destinations')?.nodes[0]?.to).toEqual({ hash: 'destinations' });
  });

  it('is the same whatever order the facts come in', () => {
    const own = {
      segments,
      endpoints: [endpoint(1, 'offered'), endpoint(2, 'negative'), endpoint(4, 'negative')],
      certificates: [certificate('b', 40, 1), certificate('a', 40, 2), certificate('c', 5, 4)],
      installed: ['Beta', 'Alpha'].map(
        (product) => ({ product, release: '1', device: 'web-1' }) as S['InstalledSoftware'],
      ),
      destinations: [group('B', { quantumSafe: 1 }), group('A', { quantumSafe: 1 })],
    };
    const turned = Object.fromEntries(Object.entries(own).map(([key, rows]) => [key, [...rows].reverse()]));
    expect(systemMap(facts(turned))).toEqual({ ...systemMap(facts(own)) });
  });

  it('is nothing at all without a fact', () => {
    expect(systemMap(facts())).toBeUndefined();
  });
});
