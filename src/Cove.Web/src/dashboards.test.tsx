import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { Trend } from './components/charts';
import { Dial, share } from './components/dial';
import { serverChange, ServerTrend } from './components/serverTrend';
import { certificateTally, countByTimeLeft, firingOnce } from './lib/certificates';
import { endText, expiring, stateOf, systemRows, tally } from './lib/systems';
import { renderApp } from './test/render';

type Endpoint = Schemas['EndpointCapability'];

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

/** Replaces what GET /capability returns, whatever the counts the mock sent with it. */
const withEndpoints = (endpoints: Endpoint[]) => ({
  override: (_: Request, { pathname }: URL) =>
    pathname === '/api/v1/capability'
      ? Response.json({
          window: { from: null, to: null, asOf: '2026-12-02T00:00:00Z', timezone: 'UTC' },
          offered: 0,
          negative: 0,
          conflicting: 0,
          untested: 0,
          total: endpoints.length,
          offeredRate: { numerator: 0, denominator: endpoints.length, rate: 0 },
          endpoints,
          definition: '',
          detailHidden: false,
        } satisfies Schemas['Capability'])
      : undefined,
});

/** Traffic on these days, whatever the window. */
const withDays = (days: string[]) => {
  const none = { quantumSafe: 0, notQuantumSafe: 0, unreadable: 0, notEncrypted: 0, none: 0 };
  return {
    override: (_: Request, { pathname }: URL) =>
      pathname === '/api/v1/traffic-groups'
        ? Response.json({
            ...{ own: { ...none, quantumSafe: 6, notQuantumSafe: 3 }, outside: none, unmatched: none, inbound: 0 },
            ...{ destinations: [], moreDestinations: 0, programs: [], morePrograms: 0 },
            byDay: days.map((day) => ({ day, quantumSafe: 2, notQuantumSafe: 1 })),
          } satisfies Schemas['TrafficGroups'])
        : undefined,
  };
};

const answer = () => screen.findByText((_, element) => element?.id === 'answer');

describe('the dial', () => {
  it('shares 100 ticks and never drops a state that exists', () => {
    expect(share([12, 2, 0])).toEqual([86, 14, 0]);
    expect(share([4999, 1, 0])).toEqual([99, 1, 0]);
    expect(share([3120, 810, 470]).reduce((sum, ticks) => sum + ticks)).toBe(100);
    expect(share([0, 0, 0])).toEqual([0, 0, 0]);
  });

  it('draws one block per server up to 40, 100 ticks above that, and empty ticks before anything is checked', () => {
    const states = (container: HTMLElement) =>
      Map.groupBy(container.querySelectorAll<SVGElement>('path, line'), (mark) => mark.dataset.state);
    const marks = (safe: number, unsafe: number, untested: number) => {
      const { container } = render(<Dial {...{ safe, unsafe, untested }} figure="x" children="y" />);
      const drawn = states(container);
      return {
        shape: container.querySelector('path') ? 'blocks' : 'ticks',
        counts: ['safe', 'unsafe', 'untested'].map((state) => drawn.get(state)?.length ?? 0),
        drawn,
      };
    };
    const some = marks(12, 2, 1);
    expect([some.shape, some.counts]).toEqual(['blocks', [12, 2, 1]]);
    // Not tested is an outline, so it differs without color.
    expect(some.drawn.get('untested')?.[0]).toHaveAttribute('fill', 'none');
    expect(some.drawn.get('unsafe')?.[0]).not.toHaveAttribute('fill');
    expect(marks(38, 1, 1).shape).toBe('blocks');
    const many = marks(39, 1, 1);
    expect([many.shape, many.counts.reduce((sum, count) => sum + count)]).toEqual(['ticks', 100]);
    const none = states(render(<Dial safe={0} unsafe={0} untested={0} figure="–" children="nothing" />).container);
    expect(none.get('none')).toHaveLength(100);
  });

  it('says that tests are out of date instead of showing a zero as a result', async () => {
    const old = { status: 'untested', standard: null, lastTestedAt: '2026-11-01T00:00:00Z' } as const;
    renderApp('/', withEndpoints([1, 2, 3].map((index) => endpoint(index, old))));
    expect(await answer()).toHaveTextContent('Not known now: 3 of 3 tests are out of date');
    expect(screen.getAllByText('Not known')).toHaveLength(2);
    expect(screen.getByRole('list', { name: 'Counts' })).toHaveTextContent('ServersNot known');
    expect(screen.getByText(/Old tests do not count\. The last one was on Nov 1/)).toBeVisible();
  });

  it('gives no figure when half of the tests are out of date, even with one good result', async () => {
    const old = { status: 'untested', standard: null, lastTestedAt: '2026-11-01T00:00:00Z' } as const;
    renderApp('/', withEndpoints([endpoint(1), endpoint(2, old)]));
    expect(await answer()).toHaveTextContent('Not known now: 1 of 2 tests is out of date');
    expect(screen.queryByText('1 of 2')).not.toBeInTheDocument();
  });

  it('keeps an old draft out of the good count', () => {
    const draft = endpoint(1, { standard: 'obsolete' });
    expect(stateOf(draft)).toBe('unsafe');
    expect(tally([draft, endpoint(2)])).toMatchObject({ safe: 1, unsafe: 1, obsolete: 1 });
  });
});

describe('the trend', () => {
  const day = (date: string, quantumSafe: number, notQuantumSafe: number) => ({
    day: date,
    quantumSafe,
    notQuantumSafe,
  });

  it('needs two days for a line, and breaks it where nothing was seen', () => {
    const { container, rerender } = render(
      <Trend days={[day('2026-12-01', 3, 1)]} from="2026-11-02" to="2026-12-01" />,
    );
    expect(container).toHaveTextContent('3 of 4 connections whose method was read were quantum-safe on Dec 1.');
    expect(container.querySelector('polyline')).toBeNull();
    rerender(
      <Trend
        days={[day('2026-11-28', 1, 1), day('2026-11-29', 2, 1), day('2026-12-01', 3, 1)]}
        from="2026-11-02"
        to="2026-12-01"
      />,
    );
    expect(container.querySelectorAll('polyline')).toHaveLength(2);
    expect(screen.getByRole('slider', { name: 'Traffic by day' })).toHaveAttribute(
      'aria-valuetext',
      '2026-12-01: 3 of 4 quantum-safe',
    );
  });
});

describe('the server figure over time', () => {
  const counts = (offered: number, negative = 0, untested = 0, stale = 0): Schemas['CapabilityCounts'] => ({
    ...{ total: offered + negative + untested, offered, nist: offered, negative, conflicting: 0, untested, stale },
  });
  const day = (date: string, all: Schemas['CapabilityCounts']): Schemas['CapabilityDay'] => ({
    ...{ day: date, recordedAt: `${date}T23:59:00Z`, all, tls: all, ssh: counts(0) },
  });
  const history = (days: Schemas['CapabilityDay'][], recordedSince: string | null = days[0]?.day ?? null) => ({
    window: { from: null, to: null, asOf: '2026-12-24T10:00:00Z', timezone: 'UTC' as const },
    ...{ days, recordedSince, definition: '' },
  });

  it('says the change in one sentence, and never compares counts out of different totals', () => {
    const [old, today] = ['2026-11-24', '2026-12-24'];
    const say = (...days: Schemas['CapabilityDay'][]) => serverChange(history(days));
    expect(say(day(old, counts(9, 6)), day(today, counts(13, 2)))).toBe('13 of 15 today, up from 9 on Nov 24.');
    expect(say(day(old, counts(13, 2)), day(today, counts(9, 6)))).toBe('9 of 15 today, down from 13 on Nov 24.');
    expect(say(day(old, counts(9, 6)), day(today, counts(9, 6)))).toBe('9 of 15 today, the same as on Nov 24.');
    expect(say(day(old, counts(9, 3)), day(today, counts(13, 2)))).toBe(
      '13 of 15 today. It was 9 of 12 on Nov 24, with 3 fewer addresses.',
    );
    expect(say(day(today, counts(13, 2)))).toBe('13 of 15 today, the first day on record.');
    expect(say(day('2026-12-20', counts(13, 2)))).toBe('13 of 15 on Dec 20, the first day on record.');
    // A day without results is not a zero to compare with, and tests that grew too old are not a loss.
    expect(say(day(old, counts(0, 0, 15)), day(today, counts(13, 2)))).toBe(
      '13 of 15 today, the first day with a result in this period.',
    );
    expect(say(day(old, counts(13, 2)), day(today, counts(0, 0, 15, 15)))).toBe(
      'Not known today: too few current tests. It was 13 of 15 on Nov 24.',
    );
    expect(serverChange(history([], '2026-12-24'))).toContain('starts on 2026-12-24');
    expect(serverChange(history([]))).toContain('Earlier days are not guessed');
  });

  it('draws only days on record and reads every day out', () => {
    const { container } = render(
      <ServerTrend
        history={history([day('2026-12-20', counts(9, 6)), day('2026-12-23', counts(12, 2, 1)), day('2026-12-24', counts(13, 2))])}
        from="2026-11-24"
        to="2026-12-24"
      />,
    );
    // Two stretches of days, and nothing drawn across the days between them.
    expect(container.querySelectorAll('[data-line="safe"]')).toHaveLength(2);
    const reader = screen.getByRole('slider', { name: 'Server addresses by day' });
    expect(reader).toHaveAttribute('aria-valuetext', 'Dec 24: 13 of 15 quantum-safe, 13 with ML-KEM. 2 not quantum-safe');
    fireEvent.change(reader, { target: { value: '28' } });
    expect(reader).toHaveAttribute('aria-valuetext', 'Dec 22: no record');
    expect(within(screen.getByRole('list', { name: 'Server addresses per day' })).getAllByRole('listitem')).toHaveLength(3);
  });

  it('stands on Home, and traffic over time on the Traffic page, shown', async () => {
    renderApp('/');
    expect(await screen.findByText(/^3 of 5 on Dec 1, up from 1 on Nov 9\.$/)).toBeVisible();
    expect(screen.queryByText(/over time: what connections used/)).not.toBeInTheDocument();
    cleanup();
    renderApp('/observations', withDays(['2026-11-30', '2026-12-01']));
    const heading = await screen.findByRole('heading', { name: 'Traffic over time' });
    expect(heading.closest('details')).toBeNull();
  });

  it('gives no second share for a single day of traffic', async () => {
    renderApp('/observations', withDays(['2026-12-01']));
    expect(await screen.findByText('The chart of quantum-safe traffic over time starts after 2 days with traffic.')).toBeVisible();
    expect(screen.queryByRole('heading', { name: 'Traffic over time' })).not.toBeInTheDocument();
    expect(screen.queryByText(/of traffic was quantum-safe/)).not.toBeInTheDocument();
  });

  it('asks for the month by the hour, and not for a role that may not see traffic', async () => {
    const months = (calls: ReturnType<typeof renderApp>['calls']) =>
      calls('/api/v1/traffic-groups').flatMap(({ url }) => {
        const [from, to] = ['from', 'to'].map((name) => Date.parse(url.searchParams.get(name) ?? ''));
        return from !== undefined && to !== undefined && to - from === 30 * 86_400_000 ? [{ from, to }] : [];
      });
    const { calls } = renderApp(
      '/observations?site=west&from=2026-11-30T10:20:00Z&to=2026-12-01T10:20:00Z',
      { user: 'analyst.both' },
    );
    await screen.findByText('The chart of quantum-safe traffic over time starts after 2 days with traffic.');
    const asked = months(calls);
    expect(asked).toHaveLength(1);
    // The end is a whole hour, so the live refresh of the page finds the answer it has.
    expect(asked[0]?.to).toBe(Date.parse('2026-12-01T11:00:00Z'));
    cleanup();
    const viewer = renderApp('/observations?site=west', { user: 'viewer.west' });
    // The title and the one refusal, with no filter over a list that is not there.
    expect(await screen.findByText(/^Your role cannot open the traffic\. Analysts, service owners/)).toBeVisible();
    expect(screen.getByRole('heading', { level: 1, name: 'Traffic' })).toBeVisible();
    expect(screen.queryByRole('searchbox')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pause live refresh' })).not.toBeInTheDocument();
    expect(months(viewer.calls)).toEqual([]);
    expect(viewer.calls('/api/v1/observations')).toHaveLength(0);
  });
});

describe('the grid of systems', () => {
  it('puts what is unsafe first and never calls an untested system unsafe', () => {
    const rows = systemRows(
      [
        endpoint(1),
        endpoint(2, { status: 'untested', standard: null }),
        endpoint(3, { status: 'negative', standard: null }),
      ],
      [],
    );
    expect(rows.map(({ name, state }) => [name, state])).toEqual([
      ['System 3', 'unsafe'],
      ['System 2', 'untested'],
      ['System 1', 'safe'],
    ]);
  });

  it('names each square, moves with the arrow keys and opens the system behind it', async () => {
    const { user } = renderApp(
      '/systems',
      withEndpoints([
        endpoint(1, { status: 'negative', standard: null, systemName: 'HR' }),
        endpoint(2, { systemName: 'HR' }),
        endpoint(3, { status: 'untested', standard: null }),
        endpoint(4),
      ]),
    );
    const grid = await screen.findByRole('list', { name: 'Operating system not known' });
    const cells = within(grid).getAllByRole('link');
    expect(cells.map((cell) => cell.getAttribute('aria-label'))).toEqual([
      'HR: 1 of 2 addresses quantum-safe',
      'System 3: not tested',
      'System 4: quantum-safe',
    ]);
    cells[0]?.focus();
    await user.keyboard('{ArrowRight}{ArrowRight}');
    expect(cells[2]).toHaveFocus();
    await user.keyboard('{Enter}');
    const row = await waitFor(() => {
      const summary = document.activeElement;
      expect(summary?.tagName).toBe('SUMMARY');
      return summary?.closest('details');
    });
    expect(row).toHaveTextContent('System 4');
    expect(row).toHaveAttribute('open');
  });

  it('lets one square stand for several above 360 systems', async () => {
    const many = Array.from({ length: 1000 }, (_, index) =>
      endpoint(index, index === 0 ? { status: 'negative', standard: null } : {}),
    );
    renderApp('/systems', withEndpoints(many));
    const grid = await screen.findByRole('list', { name: 'Operating system not known' });
    expect(within(grid).getAllByRole('link')).toHaveLength(360);
    expect(within(grid).getAllByRole('link', { name: 'About 3 systems, not quantum-safe' })).toHaveLength(1);
    expect(screen.getByText('One square is about 3 systems.')).toBeVisible();
  });
});

describe('systems and certificates', () => {
  it('never calls a certificate absent that the role may not see', async () => {
    renderApp('/systems', { user: 'viewer.west' });
    // How the server proves itself is a total this role has; the certificate behind it is not.
    expect((await screen.findAllByText('Not quantum-safe yet')).length).toBeGreaterThan(0);
    expect(screen.queryByText(/No certificate on record|did not read a certificate/)).not.toBeInTheDocument();
  });

  it('says who can have an address scanned, and never sends an owner to themselves', async () => {
    renderApp('/systems', { user: 'owner.west' });
    const ask = 'Ask a platform administrator to add its range to a network scan.';
    const untested = (await screen.findByText('Benefits West', { selector: 'summary *' })).closest('details');
    expect(untested).toHaveTextContent(`Never checked${ask}`);
    const tested = screen.getByText('HR Portal', { selector: 'summary *' }).closest('details') as HTMLElement;
    expect(tested).toHaveTextContent('The scan did not read a certificate.');
    // A scan reaches it already, so nobody is sent to set one up.
    expect(tested).not.toHaveTextContent(ask);
    expect(document.body).not.toHaveTextContent(/ask Dana Whitfield/i);
    expect(within(tested).queryByRole('link', { name: 'Connections', hidden: true })).not.toBeInTheDocument();
  });

  it('leads who may open Connections there, to scan an address', async () => {
    renderApp('/systems', { user: 'admin.both' });
    const row = (await screen.findByText('Benefits West', { selector: 'summary *' })).closest('details') as HTMLElement;
    expect(row).toHaveTextContent('Add its range to a network scan under Connections.');
    expect(within(row).getByRole('link', { name: 'Connections' })).toHaveAttribute(
      'href',
      expect.stringMatching(/^\/integrations/),
    );
  });

  it('counts the connections of a system as Traffic does, names the unread one, and says who does not use it', async () => {
    renderApp('/systems');
    const summary = (await screen.findByText('Payroll', { selector: 'summary *' })).closest('summary') as HTMLElement;
    await within(summary).findByText('3 of 10 connections not quantum-safe, 1 not read');
    expect(summary).toHaveTextContent('Quantum-safe key exchangeServer accepts it, some clients do not use it');
    cleanup();
    renderApp('/observations');
    const all = await screen.findByText(/6 of 10 quantum-safe/);
    expect(all.closest('li')).toHaveTextContent(/Payroll.*1 method not read/);
  });

  it('never leaves an unread connection out where nothing is known to be wrong', async () => {
    const { mock } = renderApp('/services');
    cleanup();
    renderApp('/systems', {
      override: async (request, { pathname }) => {
        if (pathname !== '/api/v1/traffic-groups') return mock.handle(request);
        const body = (await (await mock.handle(request)).json()) as Schemas['TrafficGroups'];
        for (const group of body.destinations) Object.assign(group, { notQuantumSafe: 0, quantumSafe: 9, unreadable: 1 });
        return Response.json(body);
      },
    });
    expect(await screen.findByText('1 of 10 connections not read')).toBeInTheDocument();
    expect(screen.queryByText(/Server accepts it/)).not.toBeInTheDocument();
  });

  it('finds a system by its owner or address and keeps the search in the page address', async () => {
    const { user, url } = renderApp('/systems');
    await user.type(await screen.findByLabelText('Find a name, address or owner'), 'hr-portal{Enter}');
    expect(await screen.findByText(/1 of 4 systems/)).toBeVisible();
    expect(url().params.get('contains')).toBe('hr-portal');
  });

  it('shows five stretches of time and the ones that renew themselves, each leading to its certificates', async () => {
    const { user } = renderApp('/certificates');
    const timeline = await screen.findByRole('list', { name: 'Certificates by time left' });
    const bands = within(timeline).getAllByRole('link');
    expect(bands.map((band) => band.textContent)).toEqual([
      'Expired1 certificate',
      '30 days or less1 certificate',
      '31 to 90 days1 certificate',
      '91 days to 1 year2 certificates',
      'Over 1 year3 certificates',
      'Renew themselves0 certificates',
    ]);
    const [expired] = bands;
    if (expired) await user.click(expired);
    const table = await screen.findByRole('region', { name: 'Certificates' });
    expect(within(table).getAllByRole('row')).toHaveLength(2);
    expect(table).toHaveTextContent('reports.example.test');
    expect(table).toHaveTextContent('Not quantum-safe');
  });

  const seen = (hostname: string, observedAt: string): Schemas['CertificateUse'] => ({
    ...{ role: 'serverLeaf', chainPosition: 0, observationId: null, port: 443 },
    ...{ evidenceState: 'observed', method: 'scan', hostname, observedAt },
  });
  const held = (name: string, changes: Partial<Schemas['Certificate']>) =>
    ({
      ...{ id: name, subjectCommonName: name, subjectAlternativeNames: [], issuerCommonName: 'Example Test CA' },
      ...{ subjectKeyClassification: 'classical', signatureClassification: 'classical', replaced: false, uses: [] },
      ...changes,
    }) as Schemas['Certificate'];
  // A host that issues a new certificate every twelve hours, as an automatic issuer does.
  const halfDay = { notBefore: '2026-12-24T08:00:00Z', notAfter: '2026-12-24T20:00:00Z' };
  const before = held('before.example.test', {
    ...{ notBefore: '2026-12-23T20:00:00Z', notAfter: '2026-12-24T08:00:00Z', daysToExpiry: -1, replaced: true },
    uses: [seen('auto.example.test', '2026-12-24T03:00:00Z')],
  });
  const current = held('current.example.test', {
    ...{ ...halfDay, daysToExpiry: 0 },
    uses: [seen('auto.example.test', '2026-12-24T11:00:00Z')],
  });
  const stuck = held('stuck.example.test', {
    ...{ notBefore: '2026-12-21T00:00:00Z', notAfter: '2026-12-22T00:00:00Z', daysToExpiry: -3 },
    uses: [seen('stuck.example.test', '2026-12-24T11:00:00Z')],
  });
  const yearly = held('yearly.example.test', {
    ...{ notBefore: '2026-01-05T00:00:00Z', notAfter: '2027-01-05T00:00:00Z', daysToExpiry: 12 },
    uses: [seen('yearly.example.test', '2026-12-24T11:00:00Z')],
  });

  it('leaves a replaced certificate out of every count, and does not alarm about one that renews itself', () => {
    const counts = Object.fromEntries(
      countByTimeLeft([before, current, stuck, yearly]).map(({ id, count }) => [id, count]),
    );
    // Seen in use after its end date, a short-lived certificate is expired like any other: its renewal has stopped.
    expect(counts).toEqual({ expired: 1, month: 1, quarter: 0, year: 0, later: 0, renews: 1 });
    expect(certificateTally([before, current, stuck, yearly]).total).toBe(3);
    expect([current, stuck, yearly].map(expiring)).toEqual([false, true, true]);
    expect(endText(current)).toBe('expires today, renews itself');
    expect(endText(stuck)).toBe('expired 3 days ago');
  });

  it('gives an address the certificate it presents now, not one it replaced or one seen there earlier', () => {
    const earlier = held('earlier.example.test', {
      ...{ ...halfDay, daysToExpiry: 0 },
      uses: [seen('auto.example.test', '2026-12-24T09:00:00Z')],
    });
    const at = (hostname: string) => endpoint(1, { hostname, systemName: hostname });
    const [row] = systemRows([at('auto.example.test')], [current, before, earlier]);
    expect(row?.endpoints[0]?.certificate?.id).toBe('current.example.test');
    expect(row?.soonest?.id).toBe('current.example.test');
  });

  it('lists replaced certificates apart, and marks only what a person has to renew', async () => {
    renderApp('/certificates', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/certificates'
          ? Response.json({ items: [before, current, stuck, yearly], total: 4, cut: false })
          : undefined,
    });
    const table = await screen.findByRole('region', { name: 'Certificates' });
    expect(within(table).getAllByRole('row')).toHaveLength(4);
    expect(table).not.toHaveTextContent('before.example.test');
    expect(within(table).getByText('Expires today, renews itself')).toBeVisible();
    expect(within(table).getByText('Expired 3 days ago')).toBeVisible();
    const replaced = screen.getByRole('region', { name: /^Replaced/ });
    expect(replaced).toHaveTextContent('Replaced · 1');
    expect(replaced).toHaveTextContent('before.example.test · was on auto.example.test:443');
  });

  it('counts a certificate as quantum-safe only when key and signature both are, and lists a firing one once', () => {
    const certificate = (key: Schemas['CryptoClass'], signature: Schemas['CryptoClass']) =>
      ({ subjectKeyClassification: key, signatureClassification: signature }) as Schemas['Certificate'];
    expect(
      certificateTally([
        certificate('postQuantum', 'postQuantum'),
        certificate('postQuantum', 'classical'),
        certificate('unknown', 'postQuantum'),
      ]),
    ).toEqual({ total: 3, safe: 1, unknown: 1 });
    const hit = (certificateId: string, daysToExpiry: number) => ({
      certificateId,
      subject: null,
      notAfter: null,
      daysToExpiry,
      addresses: [],
    });
    const alert = (name: string, firing: ReturnType<typeof hit>[]) =>
      ({ name, firing }) as unknown as Schemas['CertificateAlert'];
    const once = firingOnce([alert('a', [hit('1', 9), hit('2', 3)]), alert('b', [hit('1', 9)])]);
    expect(once.map(({ certificateId, alerts }) => [certificateId, alerts])).toEqual([
      ['2', ['a']],
      ['1', ['a', 'b']],
    ]);
  });
});

describe('traffic', () => {
  const none = { quantumSafe: 0, notQuantumSafe: 0, unreadable: 0, notEncrypted: 0, none: 0 };
  const group = (name: string, changes: Partial<Schemas['TrafficGroup']>): Schemas['TrafficGroup'] => ({
    ...{ name, serviceId: null, systemName: null, outside: false },
    ...{ connections: 0, quantumSafe: 0, notQuantumSafe: 0, unreadable: 0, notEncrypted: 0 },
    ...changes,
  });

  it('counts unencrypted connections in the headline, links each part to its rows and ranks by what needs fixing', async () => {
    renderApp('/observations', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/traffic-groups'
          ? Response.json({
              own: { ...none, quantumSafe: 1008, notQuantumSafe: 1004, unreadable: 3 },
              outside: { ...none, notEncrypted: 140 },
              unmatched: { ...none, notQuantumSafe: 4, none: 1770 },
              inbound: 26,
              byDay: [],
              destinations: [
                group('router.example.test', { connections: 1770 }),
                group('good.example.test', { connections: 8, quantumSafe: 8 }),
                group('plain.example.test', { connections: 140, notEncrypted: 140 }),
              ],
              moreDestinations: 0,
              programs: [],
              morePrograms: 0,
            } satisfies Schemas['TrafficGroups'])
          : undefined,
    });
    // The whole is every connection COVE could judge: 1,008 + 1,004 + 3 encrypted, and 140 with no encryption.
    expect(await screen.findByText('1,008 of 2,155')).toBeVisible();
    expect(screen.getByText('connections were quantum-safe. 140 had no encryption at all.')).toBeVisible();
    // One drawing for one meaning: hatched is a connection that counts and whose method was not read.
    expect(screen.getByText(/^The method of 3 was not read/)).toHaveTextContent('(the hatched end of the bar)');
    expect(document.querySelector('.strip .fill-unknown')).toHaveStyle({ flexGrow: 3 });
    expect(document.querySelector('.strip .fill-none')).toBeNull();
    expect(screen.getByText(/^The method of 3 was not read/)).toHaveTextContent(
      '4 more not matched to a system, and all of them were not quantum-safe, are not in the bar.',
    );
    const parts = within(screen.getByRole('list', { name: 'Connections by protection' })).getAllByRole('link');
    const filters = parts.map((link) => {
      const { searchParams: at } = new URL(link.getAttribute('href') ?? '', 'http://localhost');
      return [link.textContent, at.get('protection'), at.get('match'), at.get('direction')];
    });
    // Those with no encryption count whether they were matched or not; the others only when matched.
    expect(filters).toEqual([
      ['1,008 Quantum-safe', 'quantumSafe', 'matched', 'outbound'],
      ['1,004 Not quantum-safe', 'notQuantumSafe', 'matched', 'outbound'],
      ['140 Not encrypted (plain HTTP)', 'notEncrypted', null, 'outbound'],
    ]);
    const list = screen.getByRole('list', { name: 'Connections by destination' });
    const rows = within(list).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent('plain.example.test140 not encrypted');
    const nothing = screen.getByRole('link', { name: '1,770 connections' });
    expect(nothing.closest('p')).toHaveTextContent(
      '1,770 connections had nothing to judge, such as name lookups. 26 connections came in to your computers.',
    );
    expect(new URL(nothing.getAttribute('href') ?? '', 'http://localhost').searchParams.get('protection')).toBe('none');
  });
});

describe('all figures without a policy', () => {
  it('says that nothing was judged, and how many servers fail without a policy', async () => {
    renderApp('/figures', {
      override: (_, { pathname }) =>
        ['/api/v1/policies', '/api/v1/findings'].includes(pathname)
          ? Response.json({ items: [], total: 0 })
          : undefined,
    });
    expect(await screen.findByText('No rules are active, so nothing is checked against a deadline')).toBeVisible();
    expect(await screen.findByText(/1 server address is not quantum-safe and no rule covers it/)).toBeVisible();
    expect(screen.queryByText('Nothing is open')).not.toBeInTheDocument();
  });
});

describe('the plan at a glance', () => {
  it('names every milestone on the timeline and opens it', async () => {
    const { user, url } = renderApp('/plan');
    const lanes = await screen.findByRole('list', { name: 'Milestones by due date' });
    await user.click(
      within(lanes).getByRole('button', { name: /^Gateway accepts hybrid groups, TLS: due Feb 15, 2027.*late/ }),
    );
    expect(url().params.get('milestone')).toBe('gw-upgrade');
  });

  it('shows one empty message without milestones', async () => {
    renderApp('/plan', { user: 'analyst.east' });
    expect(await screen.findByText('No plan yet')).toBeVisible();
    expect(screen.queryByText(/No milestone of this kind/)).not.toBeInTheDocument();
  });

  it('gives each month of the budget its cost in words', async () => {
    renderApp('/plan/budget');
    const months = await screen.findByRole('list', { name: 'Cost by month in EUR' });
    expect(within(months).getByRole('button', { name: /^Feb 2027: 58,200\.00 EUR/ })).toBeVisible();
  });

  it('says what the cost leaves out, and which lines come before their upgrade can', async () => {
    renderApp('/plan/budget', { user: 'viewer.west' });
    expect(await screen.findByText(/^Covers only what has a budget line\. 1 system to fix has none\.$/)).toBeVisible();
    const lines = within(await screen.findByRole('region', { name: 'Budget lines table' }));
    const row = (name: string) => lines.getByRole('row', { name: new RegExp(name) });
    expect(row('Gateway release 12 license')).toHaveTextContent('Feb 2027Too early: the upgrade fits from Aug 29, 2027');
    expect(row('Client rollout work')).not.toHaveTextContent('Too early');
  });
});
