import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { renderApp } from './test/render';

type Endpoint = Schemas['EndpointCapability'];
type Certificate = Schemas['Certificate'];

const endpoint = (index: number, changes: Partial<Endpoint> = {}): Endpoint => ({
  endpointId: `e${index}`,
  hostname: `srv-${index}.example.test`,
  port: 443,
  protocol: 'TLS',
  assetName: `srv-${index}`,
  serviceName: null,
  systemName: `System ${index}`,
  status: 'offered',
  standard: 'nist',
  offeredGroups: [],
  evidence: [],
  reason: '',
  ...changes,
});
const refuses = { status: 'negative', standard: null } as const;
const untested = { status: 'untested', standard: null } as const;

const seenAt = (hostname: string): Schemas['CertificateUse'] => ({
  ...{ role: 'serverLeaf', chainPosition: 0, observationId: null, port: 443 },
  ...{ evidenceState: 'observed', method: 'scan', hostname, observedAt: '2026-12-01T10:00:00Z' },
});
const certificate = (name: string, changes: Partial<Certificate> = {}) =>
  ({
    ...{ id: name, subjectCommonName: name, subjectAlternativeNames: [], issuerCommonName: 'Example Test CA' },
    ...{ subjectKeyClassification: 'classical', signatureClassification: 'classical', replaced: false, uses: [] },
    ...{ daysToExpiry: 400, notBefore: '2026-01-01T00:00:00Z', notAfter: '2028-01-01T00:00:00Z' },
    ...changes,
  }) as Certificate;
const safe = { subjectKeyClassification: 'postQuantum', signatureClassification: 'postQuantum' } as const;

/** Home of a site where every source reports, with these servers, certificates and alerts. */
function home({
  endpoints,
  certificates,
  firing = [],
  others = {},
  ...options
}: {
  endpoints?: Endpoint[];
  certificates?: Certificate[];
  firing?: Schemas['CertificateAlert']['firing'];
  others?: Record<string, unknown>;
  user?: string;
}) {
  const answers: Record<string, unknown> = {
    'connectors/status': { items: [] },
    ...(endpoints && {
      capability: {
        window: { from: null, to: null, asOf: '2026-12-02T00:00:00Z', timezone: 'UTC' },
        ...{ offered: 0, negative: 0, conflicting: 0, untested: 0, total: endpoints.length },
        ...{
          offeredRate: { numerator: 0, denominator: 0, rate: null },
          endpoints,
          definition: '',
          detailHidden: false,
        },
      } satisfies Schemas['Capability'],
    }),
    ...(certificates && { certificates: { items: certificates, total: certificates.length, cut: false } }),
    ...(firing.length > 0 && {
      'certificate-alerts': { items: [{ id: 'a1', name: 'Early', firing }], sentOut: false },
    }),
    // The sample goals have a test of their own.
    'goals/pressing': { goal: null, total: 0 },
    // So have the sample findings.
    findings: { items: [], total: 0, cut: false },
    ...others,
  };
  return renderApp('/?site=west', {
    ...options,
    override: (_, { pathname }) => {
      const answer = answers[pathname.replace('/api/v1/', '')];
      return answer === undefined ? undefined : Response.json(answer);
    },
  });
}

/** The page's one visible title. While Home loads it is the word "Home". */
const title = () => screen.findByText((_, element) => element?.id === 'answer');
const target = (link: HTMLElement) => new URL(link.getAttribute('href') ?? '', 'http://localhost');
const next = async () => (await screen.findByRole('heading', { name: 'Next step' })).closest('section') as HTMLElement;
const rows = async () => within(await screen.findByRole('list', { name: 'To fix' })).getAllByRole('listitem');

describe('the headline of Home', () => {
  const old = { ...untested, lastTestedAt: '2026-11-01T00:00:00Z' };
  const good = [certificate('good', safe)];
  const cases: [string, Endpoint[], Certificate[], string][] = [
    [
      'one of several unsafe',
      [endpoint(1, refuses), endpoint(2)],
      [],
      'Not yet. 1 of 2 server addresses still needs work.',
    ],
    [
      'unsafe and untested together',
      [endpoint(1, refuses), endpoint(2, untested), endpoint(3)],
      [],
      'Not yet. 2 of 3 server addresses still need work.',
    ],
    ['the only one unsafe', [endpoint(1, refuses)], [], 'Not yet. 1 of 1 server address still needs work.'],
    [
      'an old draft',
      [endpoint(1, { standard: 'obsolete' }), endpoint(2)],
      [],
      'Not yet. 1 of 2 server addresses still needs work.',
    ],
    [
      'only untested left',
      [endpoint(1, untested), endpoint(2, untested), endpoint(3)],
      [],
      'Not known yet. 2 of 3 server addresses still need a test.',
    ],
    ['all safe, certificates not', [endpoint(1)], [certificate('a'), ...good], 'Servers: yes. Certificates come next.'],
    [
      'all safe, only a replaced certificate not',
      [endpoint(1)],
      [certificate('a', { replaced: true }), ...good],
      'Servers: yes.',
    ],
    ['all safe', [endpoint(1)], good, 'Servers: yes.'],
    ['old tests', [endpoint(1), endpoint(2, old)], [], 'Not known now: 1 of 2 tests is out of date'],
    ['nothing checked', [], [], 'No servers checked yet'],
  ];
  it.each(cases)('%s', async (_, endpoints, certificates, words) => {
    home({ endpoints, certificates });
    expect((await title()).textContent).toBe(words);
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(document.title).toBe('Home · COVE');
  });

  it('does not speak of certificates to a role that may not see them', async () => {
    home({ endpoints: [endpoint(1)], certificates: [certificate('a')], user: 'viewer.west' });
    expect((await title()).textContent).toBe('Servers: yes.');
  });

  it('explains the risk once, and only while something is open', async () => {
    home({ endpoints: [endpoint(1, refuses), endpoint(2, refuses)] });
    expect(await screen.findByText(/^Until every server is quantum-safe, someone could record traffic today/)).toBeVisible();
    await screen.findByRole('heading', { name: 'Biggest risk' });
    expect(screen.queryByText(/harvest now, decrypt later/)).not.toBeInTheDocument();
    cleanup();
    home({ endpoints: [endpoint(1)] });
    expect(await screen.findByText(/harvest now, decrypt later/)).toBeVisible();
    expect(screen.queryByText(/This is a risk for later/)).not.toBeInTheDocument();
  });

  it('says what the risk is where servers refuse, and where they are only untested', async () => {
    home({ endpoints: [endpoint(1, refuses), endpoint(2)] });
    expect(
      await screen.findByText(/^Until every server is quantum-safe, someone could record traffic today and read it/),
    ).toBeVisible();
    cleanup();
    home({ endpoints: [endpoint(1, untested), endpoint(2)] });
    expect(await screen.findByText(/^Until every server is tested, it is not known whether/)).toBeVisible();
  });
});

describe('the three counts of Home', () => {
  it('gives counts below 100 things, and a percent with its counts from 100', async () => {
    home({ endpoints: [endpoint(1, refuses), endpoint(2)], certificates: [certificate('a'), certificate('b', safe)] });
    await title();
    const counts = screen.getByRole('list', { name: 'Counts' });
    expect(counts).toHaveTextContent('Servers1 of 2');
    expect(counts).toHaveTextContent('Certificates1 of 2');
    expect(
      within(counts)
        .getAllByRole('link')
        .map((link) => target(link).pathname),
    ).toEqual(['/systems', '/observations', '/certificates']);
    cleanup();
    const many = Array.from({ length: 1000 }, (_, index) => endpoint(index, index === 0 ? refuses : {}));
    home({ endpoints: many, certificates: Array.from({ length: 100 }, (_, index) => certificate(`c${index}`)) });
    await title();
    expect(screen.getByRole('list', { name: 'Counts' })).toHaveTextContent('Servers>99% (999 of 1,000)');
    expect(screen.getByText('>99%')).toBeVisible();
    expect(screen.getByRole('link', { name: '999 of 1,000 server addresses are quantum-safe' })).toBeVisible();
    expect(screen.getByText('0% (0 of 100)', { selector: 'strong' })).toBeVisible();
  });

  it('draws one block per certificate in use, and one bar above 40', async () => {
    const strip = () => document.querySelector('[data-strip]')?.children.length;
    const some = (count: number) => Array.from({ length: count }, (_, index) => certificate(`c${index}`));
    home({
      endpoints: [endpoint(1)],
      certificates: [...some(6), certificate('good', safe), certificate('old', { replaced: true })],
    });
    await title();
    expect(strip()).toBe(7);
    expect(screen.getByText('1 of 7', { selector: 'strong' })).toBeVisible();
    cleanup();
    home({ endpoints: [endpoint(1)], certificates: [...some(40), certificate('good', safe)] });
    await title();
    expect(strip()).toBe(2);
  });

  it.each(['analyst.west', 'viewer.west'])('counts for %s every judged connection, with those that had no encryption', async (user) => {
    const none = { quantumSafe: 0, notQuantumSafe: 0, unreadable: 0, notEncrypted: 0, none: 0 };
    home({
      user,
      others: {
        'traffic-groups': {
          own: { ...none, quantumSafe: 789, notQuantumSafe: 840, unreadable: 4 },
          outside: { ...none, notEncrypted: 450 },
          unmatched: { ...none, notQuantumSafe: 1 },
          ...{ inbound: 0, byDay: [], destinations: [], moreDestinations: 0, programs: [], morePrograms: 0 },
        } satisfies Schemas['TrafficGroups'],
      },
    });
    const traffic = (await screen.findByRole('heading', { name: 'Traffic' })).closest('section');
    await waitFor(() =>
      expect(traffic).toHaveTextContent('789 of 2,083 connections were quantum-safe. 450 had no encryption at all.'),
    );
    expect(traffic).toHaveTextContent('The method of 4 was not read');
    expect(traffic).toHaveTextContent('1 more is not in the bar, because its system is not known.');
  });

  it.each(['viewer.west', 'admin.both'])('gives %s the traffic total of All figures, and no refusal', async (user) => {
    const { requests } = home({ user });
    expect(await title()).toHaveTextContent('Not yet. 2 of 5 server addresses still need work.');
    const traffic = screen.getByRole('heading', { name: 'Traffic' }).closest('section') as HTMLElement;
    await waitFor(() => expect(traffic).toHaveTextContent(/6 of 10 connections were quantum-safe\./));
    expect(traffic).toHaveTextContent(/The method of 1 was not read.* It counts in the total, not as quantum-safe\./);
    expect(within(traffic).queryByRole('link')).not.toBeInTheDocument();
    const counts = screen.getByRole('list', { name: 'Counts' });
    expect(counts).toHaveTextContent('Traffic6 of 10');
    expect(counts).not.toHaveTextContent('Certificates');
    expect(screen.queryByRole('heading', { name: 'Certificates' })).not.toBeInTheDocument();
    expect(screen.getByRole('main')).not.toHaveTextContent(/hidden for your role|not (included )?in your role/i);
    expect(await rows()).toHaveLength(2);
    const asked = requests.map((request) => new URL(request.url).pathname);
    expect(asked.filter((path) => /certificates|matches/.test(path))).toEqual([]);
    // Only a reader of the plan sees the biggest risk.
    expect(asked.includes('/api/v1/exposure')).toBe(user === 'viewer.west');
  });

  it('gives an executive viewer the biggest risk an analyst sees, with its system, date and earliest fix', async () => {
    const risk = async (user: string) => {
      home({ user });
      const card = (await screen.findByRole('heading', { name: 'Biggest risk' })).closest('section') as HTMLElement;
      // The link differs: only some may set the threat date.
      const text = card.textContent?.replace(within(card).getByRole('link').textContent ?? '', '');
      cleanup();
      return text;
    };
    const seen = await risk('viewer.west');
    expect(seen).toMatch(/Payroll/);
    expect(seen).toBe(await risk('analyst.west'));
  });

  it('shows the help desk certificates, which it may read, and not traffic', async () => {
    const { requests } = home({ user: 'helpdesk.west' });
    await title();
    expect(screen.getByText('1 of 8', { selector: 'strong' })).toBeVisible();
    await rows();
    expect(screen.queryByRole('heading', { name: 'Traffic' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /since yesterday/i })).not.toBeInTheDocument();
    expect(screen.getByRole('main')).not.toHaveTextContent('Not included in your role');
    // Nothing is asked for that the server would refuse.
    const asked = requests.map((request) => new URL(request.url).pathname);
    expect(asked.filter((path) => /changes|coverage|connectors|traffic-groups|exposure/.test(path))).toEqual([]);
  });

  it('says what the certificates were counted from when the list reached its limit', async () => {
    home({
      endpoints: [endpoint(1)],
      others: { certificates: { items: [certificate('a'), certificate('b', safe)], total: 2, cut: true } },
    });
    await title();
    expect(screen.getByRole('heading', { name: 'Certificates' }).closest('section')).toHaveTextContent(
      '1 of 2 is quantum-safe.Only the 2 closest to their end date are counted. More certificates are on record.',
    );
  });

  it('leaves the squares, the traffic history and the breakdown to their own pages', async () => {
    const { calls } = home({});
    await title();
    await screen.findByRole('region', { name: 'Since yesterday' });
    for (const gone of [
      /worst first/,
      /TLS servers that accept it/,
      /over time: what/,
      /Certificate alerts/,
      /[Mm]atching/,
      /Readiness/,
    ])
      expect(screen.getByRole('main')).not.toHaveTextContent(gone);
    expect(calls('/api/v1/traffic-groups')).toHaveLength(1);
    // An analyst does not read the connections, so Home asks for none of it.
    for (const path of ['connectors/status', 'connectors', 'divers']) expect(calls(`/api/v1/${path}`)).toHaveLength(0);
    const folds = screen.getByRole('main').querySelectorAll('details');
    expect([...folds].map((fold) => [fold.querySelector('summary')?.textContent, fold.open])).toEqual([
      ['What does this mean?', false],
    ]);
    expect(folds[0]?.parentElement?.lastElementChild).toBe(folds[0]);
  });
});

describe('to fix', () => {
  const soon = (id: string, host: string, days = 0) => certificate(id, { daysToExpiry: days, uses: [seenAt(host)] });

  it('groups equal problems of a system, worst first, and links each row to its system', async () => {
    const box = (index: number, changes: Partial<Endpoint> = {}) => endpoint(index, { systemName: 'Box', ...changes });
    home({
      endpoints: [box(1), box(2), box(3), endpoint(4, { ...refuses, takes: { verdict: 'upgrade', step: null, basis: [] } }), endpoint(5, untested), box(6, refuses)],
      certificates: [soon('a', 'srv-1.example.test'), soon('b', 'srv-2.example.test'), soon('c', 'srv-3.example.test')],
    });
    const list = await rows();
    await waitFor(() => expect(list[0]).toHaveTextContent('No owner on record'));
    expect(list.map((row) => row.textContent)).toEqual([
      'BoxCertificate expires today, on 3 of 4 addressesRenew itNo owner on record',
      'System 4Not quantum-safeUpgrade itNo owner on record',
      'BoxNot quantum-safe, on 1 of 4 addressesFind out what it runsNo owner on record',
      'System 5Not testedHave it scannedNo owner on record',
    ]);
    const link = target(within(list[1] as HTMLElement).getByRole('link', { name: 'System 4' }));
    expect([link.pathname, link.searchParams.get('system')]).toEqual(['/systems', 'System 4']);
    // The bright button is about the first row.
    expect(await next()).toHaveTextContent('Renew the certificates on 3 addresses of Box');
  });

  it('shows eight rows and says how many there are', async () => {
    home({ endpoints: Array.from({ length: 12 }, (_, index) => endpoint(index, refuses)), certificates: [] });
    expect(await rows()).toHaveLength(8);
    expect(screen.getByRole('link', { name: 'See all 12 problems in Systems' })).toBeVisible();
  });

  it('counts the certificates below the eighth row, which no system lists', async () => {
    home({
      endpoints: [endpoint(1, refuses)],
      certificates: Array.from({ length: 10 }, (_, index) => certificate(`c${index}`, { daysToExpiry: index })),
    });
    expect(await rows()).toHaveLength(8);
    const more = screen.getByRole('link', { name: '3 more certificates' });
    expect(target(more).pathname).toBe('/certificates');
  });

  it('shows a firing alert as a row, once', async () => {
    const hit = (certificateId: string, daysToExpiry: number, addresses: string[]) => ({
      ...{ certificateId, subject: certificateId, notAfter: null, daysToExpiry, addresses },
    });
    home({
      endpoints: [endpoint(1), endpoint(2)],
      certificates: [soon('due', 'srv-1.example.test', 9), soon('early', 'srv-2.example.test', 60)],
      firing: [
        hit('due', 9, ['srv-1.example.test:443']),
        hit('early', 60, ['srv-2.example.test:443']),
        hit('elsewhere.example.test', 50, []),
      ],
    });
    await waitFor(async () =>
      expect((await rows()).map((row) => row.textContent)).toEqual([
        'System 1Certificate expires in 9 daysRenew itNo owner on record',
        'System 2Certificate expires in 60 daysRenew itNo owner on record',
        'elsewhere.example.testCertificate expires in 50 days, not seen in useRenew or retire itNo owner on record',
      ]),
    );
    expect(target(screen.getByRole('link', { name: 'elsewhere.example.test' })).pathname).toBe('/certificates');
  });

  it('has a row for an expired certificate that no checked address presents', async () => {
    home({ endpoints: [endpoint(1)], certificates: [soon('mail.example.test', 'mail.example.test', -4)] });
    expect((await rows()).map((row) => row.textContent)).toEqual([
      'mail.example.testCertificate expired 4 days agoRenew itNo owner on record',
    ]);
    expect(await next()).toHaveTextContent('Renew the certificate mail.example.test');
  });

  it('puts what is in use before an expired certificate nobody uses, and asks to renew or retire that one', async () => {
    const idle = certificate('old.example.test', { daysToExpiry: -13 });
    home({ endpoints: [endpoint(1, refuses)], certificates: [idle], firing: [
      { certificateId: idle.id, subject: idle.id, notAfter: null, daysToExpiry: -13, addresses: [] },
    ] });
    await waitFor(async () => expect((await rows())[1]).toHaveTextContent('Certificate expired 13 days ago, not seen in use'));
    expect((await rows())[0]).toHaveTextContent('System 1Not quantum-safe');
    expect(await next()).not.toHaveTextContent('old.example.test');
    cleanup();
    home({ endpoints: [endpoint(1)], certificates: [idle], firing: [
      { certificateId: idle.id, subject: idle.id, notAfter: null, daysToExpiry: -13, addresses: [] },
    ] });
    expect(await next()).toHaveTextContent('Renew or retire the certificate old.example.test');
    expect(await next()).not.toHaveTextContent('Clients may refuse');
  });

  it('says who owns the system of a certificate, and that nobody owns one without a system', async () => {
    home({
      endpoints: [endpoint(1, { systemName: 'Payroll' })],
      certificates: [soon('due', 'srv-1.example.test', 9), soon('Payroll', 'mail.example.test', 5)],
    });
    // The second one is only named like the system, so it does not take that system's owner.
    await waitFor(async () =>
      expect((await rows()).map((row) => row.textContent)).toEqual([
        'PayrollCertificate expires in 5 daysRenew itNo owner on record',
        'PayrollCertificate expires in 9 daysRenew itDana Whitfield',
      ]),
    );
  });

  it.each([
    [30, '30 days or less1 certificate', true],
    [31, '31 to 90 days1 certificate', false],
    [90, '31 to 90 days1 certificate', false],
    [91, '91 days to 1 year1 certificate', false],
  ])('and the chart beside it agree on a certificate with %i days left', async (days, stretch, urgent) => {
    home({ endpoints: [endpoint(1)], certificates: [soon('due', 'srv-1.example.test', days)] });
    const bands = within(await screen.findByRole('list', { name: 'Certificates by time left' })).getAllByRole('link');
    expect(bands.map((band) => band.textContent)).toContain(stretch);
    expect(bands.filter((band) => band.querySelector('.text-bad'))).toHaveLength(urgent ? 1 : 0);
    if (urgent) expect((await rows())[0]?.querySelector('.badge')).toHaveClass('badge-bad');
    else expect(screen.getByText('Nothing to fix right now.')).toBeVisible();
  });

  it('says in one line that there is nothing, and not more than the role can know', async () => {
    home({ endpoints: [endpoint(1)], certificates: [] });
    expect(await screen.findByText('Nothing to fix right now.')).toBeVisible();
    cleanup();
    home({ endpoints: [endpoint(1)], user: 'viewer.west' });
    expect(await screen.findByText('Nothing to fix right now. Your role does not include certificates, so none are listed here.')).toBeVisible();
  });
});

describe('the order of Home', () => {
  /** A window this wide, for the two questions the console asks about it. */
  const wide = (width: number) =>
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query.includes('width < 711px') ? width < 711 : width >= 1024,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }));
  /** What the first section holds, in the order Tab takes. */
  const order = async () => {
    await screen.findByRole('heading', { name: 'Biggest risk' });
    const top = (await title()).closest('section') as HTMLElement;
    return within(top)
      .getAllByRole('heading')
      .slice(1)
      .map((heading) => heading.textContent);
  };

  it('is the order on the screen: the next step last on a wide screen, and first on a phone', async () => {
    wide(1440);
    home({});
    expect(await order()).toEqual(['Traffic', 'Certificates', 'Biggest risk', 'Next step']);
    cleanup();
    wide(390);
    home({});
    expect(await order()).toEqual(['Next step', 'Traffic', 'Certificates', 'Biggest risk']);
  });

  it('shows a phone what the role may read, and nothing about the rest', async () => {
    wide(390);
    home({ user: 'viewer.west' });
    await title();
    await waitFor(() => expect(screen.getByRole('list', { name: 'Counts' })).toHaveTextContent(/^Servers3 of 5Traffic6 of 10$/));
    expect(screen.getByRole('heading', { name: 'Traffic' })).toBeVisible();
    expect(screen.queryByRole('heading', { name: 'Certificates' })).not.toBeInTheDocument();
  });
});

describe('the next step', () => {
  const step = async (options: Parameters<typeof home>[0]) => {
    home(options);
    const section = await next();
    const [first] = within(section).queryAllByRole('link');
    const link = first && target(first);
    const words = section.textContent;
    const bright = screen.getByRole('main').querySelectorAll('.btn-primary').length;
    cleanup();
    return { words, path: link?.pathname, find: link?.searchParams ?? new URLSearchParams(), bright };
  };

  it('goes from silent sources to certificates, servers, tests and unplaced traffic', async () => {
    const due = certificate('a', { daysToExpiry: 5, uses: [seenAt('srv-3.example.test')] });
    const all = [endpoint(1, refuses), endpoint(2, untested), endpoint(3)];
    const quiet = {
      'connectors/status': { items: [{ code: 'relay', name: 'Sample relay', status: 'stopped' }] },
    };
    // Only who may open Connections hears of a connection that went quiet, and is sent there.
    const silent = await step({ endpoints: all, certificates: [due], others: quiet, user: 'operator.both' });
    expect([silent.words, silent.path]).toEqual([
      expect.stringContaining('Check a connection that stopped delivering'),
      '/integrations',
    ]);
    const unseen = await step({ endpoints: all, certificates: [due], others: quiet });
    expect(unseen.words).not.toContain('stopped delivering');
    const renew = await step({ endpoints: all, certificates: [due] });
    expect(renew.words).toContain('Renew the certificate on srv-3.example.test:443');
    expect([renew.path, renew.find.get('contains')]).toEqual(['/certificates', 'srv-3.example.test:443']);
    const one = await step({ endpoints: all, certificates: [] });
    // No answer on what it takes is "not known" on Systems, and here.
    expect(one.words).toContain('Find out what runs srv-1.example.test:443');
    expect(one.find.get('system')).toBe('System 1');
    const two = await step({ endpoints: [endpoint(1, refuses), endpoint(2, refuses)], certificates: [] });
    expect(two.words).toContain('Fix 2 server addresses');
    expect(two.find.get('state')).toBe('unsafe');
    const tested = [endpoint(1), endpoint(2, untested)];
    const scan = await step({ endpoints: tested, certificates: [], user: 'operator.both' });
    expect([scan.words, scan.path]).toEqual([expect.stringContaining('Scan srv-2.example.test:443'), '/integrations']);
    const place = await step({ endpoints: [endpoint(1)], certificates: [] });
    expect([place.words, place.path]).toEqual([
      expect.stringMatching(/Answer 2 open questions.*Open Unplaced traffic/),
      '/matching',
    ]);
    for (const { bright } of [silent, renew, one, two, scan, place]) expect(bright).toBe(1);
    const done = await step({
      endpoints: [endpoint(1)],
      certificates: [],
      others: { matches: { items: [], total: 0, cut: false } },
    });
    expect(done.words).toContain('Nothing needs doing');
  });

  it('says of one server what Systems says it takes, in the same words', async () => {
    const takes = (verdict: 'settingOnly' | 'upgrade' | 'replace' | 'notKnown', step: string | null = null) =>
      step1([endpoint(1, { ...refuses, takes: { verdict, step, basis: [] } })]);
    const step1 = async (endpoints: ReturnType<typeof endpoint>[]) => (await step({ endpoints, certificates: [] })).words;
    const unknown = await takes('notKnown', 'No software on record says what this server runs. Import its installed software.');
    expect(unknown).toContain('Find out what runs srv-1.example.test:443');
    expect(unknown).toContain('Import its installed software.');
    expect(unknown).not.toMatch(/upgrade|scan again/i);
    const upgrade = await takes('upgrade', 'Upgrade to OpenSSH 9.9 or later.');
    expect(upgrade).toContain('Upgrade srv-1.example.test:443');
    expect(upgrade).toContain('Upgrade to OpenSSH 9.9 or later. Then scan again.');
    // Without the right to details there is no step, and the verdict still decides the words.
    expect(await takes('settingOnly')).toContain('Change a setting on srv-1.example.test:443');
    expect(await takes('replace')).toContain('Replace srv-1.example.test:443');
    const disagree = await step1([endpoint(1, { status: 'conflicting', standard: null })]);
    expect(disagree).toContain('Check srv-1.example.test:443');
  });

  it('is an overdue finding before a server to upgrade and after a certificate about to end', async () => {
    const late = (index: number, deadline: string) => ({
      ...{ id: `f${index}`, publicId: `fnd-00000${index}`, title: 'Use a safe method', status: 'open', purpose: 'keyEstablishment' },
      ...{ systemName: 'System 1', serviceName: null, workItem: null, exceptionStatus: null, overdue: true, deadline },
    });
    const all = { endpoints: [endpoint(1, refuses)], certificates: [] };
    const found = (...items: ReturnType<typeof late>[]) => ({ findings: { items, total: items.length, cut: false } });
    const one = await step({ ...all, others: found(late(1, '2026-11-30')) });
    expect(one.words).toContain('Finish overdue work on System 1');
    expect([one.path, one.bright]).toEqual(['/findings/fnd-000001', 1]);
    // Several of one system are one row, and the page that lists them.
    const two = await step({ ...all, others: found(late(1, '2026-11-30'), late(2, '2026-10-31')) });
    expect(two.words).toContain('2 findings are overdue, the oldest since Oct 31');
    expect([two.path, two.find.get('overdue')]).toEqual(['/findings', 'true']);
    const due = certificate('a', { daysToExpiry: 5, uses: [seenAt('srv-1.example.test')] });
    const renew = await step({ ...all, certificates: [due], others: found(late(1, '2026-11-30')) });
    expect(renew.words).toContain('Renew the certificate');
  });

  it('tells a reader who cannot open Connections who starts a scan, and gives no button to it', async () => {
    const who = 'An integration operator or platform administrator';
    const one = await step({ endpoints: [endpoint(1), endpoint(2, untested)], certificates: [] });
    expect(one.words).toContain('srv-2.example.test:443 needs a scan');
    expect(one.words).toContain(`${who} can start one.`);
    const two = await step({ endpoints: [endpoint(1, untested), endpoint(2, untested)], certificates: [] });
    expect(two.words).toContain('2 server addresses need a scan');
    const done = await step({
      endpoints: [endpoint(1)],
      certificates: [],
      others: { matches: { items: [], total: 0, cut: false } },
    });
    expect(done.words).toContain(`Nothing needs doing${who} can scan again to keep this current.`);
    for (const { path, bright, words } of [one, two, done]) {
      expect([path, bright]).toEqual([undefined, 0]);
      expect(words).not.toContain('Connections');
    }
  });
});

describe('the next step for a certificate alert', () => {
  const firing = [
    {
      ...{ certificateId: 'early', subject: 'early.example.test', notAfter: null, daysToExpiry: 45 },
      addresses: ['srv-1.example.test:443'],
    },
  ];
  const certificates = [certificate('early', { daysToExpiry: 45, uses: [seenAt('srv-1.example.test')] })];

  it('is about the first row of the list, also when only the alert is left', async () => {
    home({ endpoints: [endpoint(1)], certificates, firing, others: { matches: { items: [], total: 0, cut: false } } });
    await waitFor(async () =>
      expect(await next()).toHaveTextContent(
        'Renew the certificate on srv-1.example.test:443Its certificate expires in 45 days.',
      ),
    );
    expect(await next()).not.toHaveTextContent('Nothing needs doing');
    expect(
      target(within(await next()).getByRole('link', { name: 'See what to renew' })).searchParams.get('contains'),
    ).toBe('srv-1.example.test:443');
    // The row itself, so that what to renew is open there, also when the search finds more.
    expect(target(within(await next()).getByRole('link', { name: 'See what to renew' })).hash).toBe(`#certificate-${firing[0]?.certificateId}`);
    expect((await rows())[0]).toHaveTextContent('System 1Certificate expires in 45 days');
  });

  it('comes after a server to upgrade and before one to test', async () => {
    home({ endpoints: [endpoint(1), endpoint(2, refuses), endpoint(3, untested)], certificates, firing });
    await waitFor(async () => expect(await rows()).toHaveLength(3));
    expect(await next()).toHaveTextContent('Find out what runs srv-2.example.test:443');
    cleanup();
    home({ endpoints: [endpoint(1), endpoint(3, untested)], certificates, firing });
    await waitFor(async () => expect(await rows()).toHaveLength(2));
    expect(await next()).toHaveTextContent('Renew the certificate on srv-1.example.test:443');
  });
});

describe('the first run', () => {
  const STEPS = ['1Scan your network', '2See what is not quantum-safe', '3Fix it, then scan again'];

  it('shows the way through and starts a scan for the role that sets up connections', async () => {
    const { user, url } = renderApp('/?site=east', { user: 'admin.both' });
    expect(await title()).toHaveTextContent('No servers checked yet');
    const list = screen.getByText('Scan your network').closest('ol');
    expect([...(list?.children ?? [])].map((item) => item.textContent)).toEqual(STEPS);
    for (const gone of ['Next step', 'To fix', /since yesterday/i, /over time/])
      expect(screen.queryByRole('heading', { name: gone })).not.toBeInTheDocument();
    expect(screen.getByRole('main').querySelectorAll('.btn-primary')).toHaveLength(1);
    await user.click(screen.getByRole('link', { name: 'Start a scan' }));
    expect(await screen.findByRole('dialog', { name: 'Connect Network scan' })).toBeVisible();
    expect(url().params.get('site')).toBe('east');
  });

  it('says who can start it to a role that may not', async () => {
    renderApp('/?site=east', { user: 'analyst.both' });
    expect(await screen.findByText('Ask a platform administrator to start the scan.')).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Start a scan' })).not.toBeInTheDocument();
    expect(screen.getByRole('main').querySelector('.btn-primary')).toBeNull();
  });
});
