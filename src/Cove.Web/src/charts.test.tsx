import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { CertificateYears as Years, endingsText } from './components/certificateYears';
import { DailyColumns } from './components/charts';
import { delayOf, lateCause, MilestoneTimeline, planHeadline } from './components/milestoneTimeline';
import { ServerTrend } from './components/serverTrend';
import { endings, keyName, partsApart, quantumState } from './lib/certificates';
import { problemResponse, renderApp, whole } from './test/render';

/** Every chart that asks for its width is told this many px. */
const plotWidth = (width: number) =>
  vi.stubGlobal(
    'ResizeObserver',
    class {
      told: ResizeObserverCallback;
      constructor(told: ResizeObserverCallback) {
        this.told = told;
      }
      observe = () => this.told([{ contentRect: { width } } as ResizeObserverEntry], this as unknown as ResizeObserver);
      unobserve = () => undefined;
      disconnect = () => undefined;
    },
  );
afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe('connections per day', () => {
  it('gives every day a place, says each day in words and scales to the busiest day', () => {
    render(
      <DailyColumns
        days={[
          { day: '2026-12-01', quantumSafe: 30, notQuantumSafe: 10 },
          { day: '2026-12-04', quantumSafe: 0, notQuantumSafe: 20 },
        ]}
      />,
    );
    const days = within(screen.getByRole('list', { name: 'Connections per day' })).getAllByRole('listitem');
    // Two days reported, four days shown: the two between them had nothing, and that is said.
    expect(days).toHaveLength(4);
    expect(days[0]).toHaveTextContent('2026-12-01: 30 of 40 quantum-safe');
    expect(days[1]).toHaveTextContent('2026-12-02: nothing seen');
    expect(days[3]).toHaveTextContent('2026-12-04: 0 of 20 quantum-safe');
    expect(screen.getByText(/The busiest day had 40 connections/)).toBeVisible();
  });
});

describe('servers over time', () => {
  const counts = (offered: number, negative: number, untested = 0): Schemas['CapabilityCounts'] => ({
    ...{ total: offered + negative + untested, offered, nist: offered, negative, conflicting: 0, untested, stale: 0 },
  });
  const show = (...days: [string, Schemas['CapabilityCounts']][]) =>
    render(
      <ServerTrend
        history={{
          window: { from: null, to: null, asOf: '2026-12-24T10:00:00Z', timezone: 'UTC' },
          recordedSince: days[0]?.[0] ?? null,
          definition: '',
          days: days.map(([day, all]) => ({
            ...{ day, recordedAt: `${day}T23:59:00Z`, all, tls: all, ssh: counts(0, 0) },
          })),
        }}
        from="2026-12-15"
        to="2026-12-24"
      />,
    );
  const lines = (container: HTMLElement, kind: string) =>
    [...container.querySelectorAll(`[data-line="${kind}"]`)].map((line) => line.getAttribute('d'));

  it('names both lines at their right end and breaks them over a day without a record', () => {
    const { container } = show(
      ['2026-12-15', counts(1, 4)],
      ['2026-12-16', counts(1, 4)],
      ['2026-12-18', counts(3, 2)],
      ['2026-12-19', counts(3, 2)],
      ['2026-12-20', counts(3, 2)],
      ['2026-12-21', counts(3, 2)],
      ['2026-12-22', counts(3, 2)],
      ['2026-12-23', counts(3, 2)],
      ['2026-12-24', counts(3, 2)],
    );
    expect(screen.getByRole('heading', { name: 'Server addresses over time' })).toBeVisible();
    expect(screen.getByText('5 server addresses')).toBeInTheDocument();
    expect(screen.getByText('3 quantum-safe')).toBeInTheDocument();
    expect(screen.getByText('no record')).toBeInTheDocument();
    // Ten days, so 17 December is the stretch from 20 to 30, and no line touches it.
    for (const kind of ['safe', 'all'])
      expect(
        lines(container, kind).map((path) => [path?.match(/^M([\d.]+)/)?.[1], path?.match(/H([\d.]+)$/)?.[1]]),
      ).toEqual([
        ['0.00', '20.00'],
        ['30.00', '100.00'],
      ]);
  });

  it('never draws a day without results as zero safe servers', () => {
    const { container } = show(['2026-12-15', counts(2, 3)], ['2026-12-24', counts(0, 0, 5)]);
    expect(lines(container, 'safe')).toHaveLength(1);
    expect(lines(container, 'all')).toHaveLength(2);
    expect(screen.queryByText('0 quantum-safe')).not.toBeInTheDocument();
    expect(screen.getAllByText('not known').length).toBeGreaterThan(0);
  });

  it('writes in a gap only where the words fit, and else says once under the chart what the gap is', () => {
    const missingOneDay = () =>
      show(
        ['2026-12-15', counts(1, 4)],
        ...['17', '18', '19', '21', '22', '23', '24'].map((day): [string, Schemas['CapabilityCounts']] => [
          `2026-12-${day}`,
          counts(3, 2),
        ]),
      );
    plotWidth(90);
    const { unmount } = missingOneDay();
    expect(screen.queryByText('no record')).not.toBeInTheDocument();
    expect(screen.getAllByText('Empty: no record of that day.')).toHaveLength(1);
    unmount();
    plotWidth(300);
    missingOneDay();
    expect(screen.getAllByText('no record')).toHaveLength(2);
    expect(screen.queryByText(/^Empty/)).not.toBeInTheDocument();
  });

  it('shows the chosen day, and Escape puts only the readout away', async () => {
    const user = userEvent.setup();
    const { container } = show(
      ['2026-12-15', counts(1, 4)],
      ['2026-12-23', counts(2, 3)],
      ['2026-12-24', counts(3, 2)],
    );
    const readout = () => container.querySelector('.sheet');
    const slider = screen.getByRole('slider', { name: 'Server addresses by day' });
    expect(readout()).toBeNull();
    await user.tab();
    expect(slider).toHaveFocus();
    expect(readout()).toHaveTextContent('Dec 24: 3 of 5 quantum-safe');
    // jsdom does not move a range input by arrow keys, so the change it would send is sent here.
    fireEvent.change(slider, { target: { value: '8' } });
    expect(readout()).toHaveTextContent('Dec 23: 2 of 5 quantum-safe');
    await user.keyboard('{Escape}');
    expect(readout()).toBeNull();
    expect(slider).toHaveFocus();
    expect(slider).toHaveAttribute('aria-valuetext', expect.stringContaining('Dec 23: 2 of 5'));
    fireEvent.change(slider, { target: { value: '7' } });
    expect(readout()).toHaveTextContent('Dec 22: no record');
  });
});

const certificate = (name: string, end: string | null, changes: Partial<Schemas['Certificate']> = {}) =>
  ({
    ...{ id: name, subjectCommonName: name, subjectAlternativeNames: [], uses: [], replaced: false },
    ...{ subjectKeyClassification: 'classical', signatureClassification: 'classical' },
    ...{ notBefore: '2026-01-01T00:00:00Z', notAfter: end && `${end}T00:00:00Z` },
    ...changes,
  }) as Schemas['Certificate'];
const SAFE = { subjectKeyClassification: 'postQuantum', signatureClassification: 'postQuantum' } as const;

describe('when certificates end', () => {
  const CertificateYears = (props: Omit<Parameters<typeof Years>[0], 'to'>) => (
    <MemoryRouter>
      <Years {...props} to={({ id }) => `/certificates#certificate-${id}`} />
    </MemoryRouter>
  );
  const held = [
    certificate('soon', '2027-06-01'),
    certificate('late-1', '2044-01-01'),
    certificate('late-2', '2046-01-01'),
    certificate('late-safe', '2046-01-01', SAFE),
    certificate('old', '2047-01-01', { replaced: true }),
    certificate('auto', '2026-01-05'),
  ];

  it('says which outlive the threat date, marks only those, and leaves out what renews itself or was replaced', () => {
    const { container } = render(
      <CertificateYears certificates={held} threat={{ date: '2035-01-01', yearOnly: true }} />,
    );
    expect(
      screen.getByRole('group', { name: '2 end after the threat date and are not quantum-safe.' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/^Threat date/)).toHaveTextContent('Threat date 2035');
    expect(screen.getByText('1 renews itself and is not drawn.')).toBeVisible();
    expect(container.querySelectorAll('[data-dot]')).toHaveLength(4);
    expect(container.querySelectorAll('[data-dot="outlives"]')).toHaveLength(2);
  });

  it.each([
    ['Jun 15, 2036', 'marginLeft', '49.78%'],
    ['Jun 15, 2038', 'marginRight', '40.7%'],
  ])('keeps a full threat date of %s inside a narrow plot', (date, side, share) => {
    vi.useFakeTimers({ now: Date.parse('2026-12-24T10:00:00Z'), toFake: ['Date'] });
    plotWidth(288);
    render(<CertificateYears certificates={held} threat={{ date: new Date(`${date} UTC`).toISOString().slice(0, 10), yearOnly: false }} />);
    // It takes the wider side of the line, and the date goes to its own line, whole, where the words do not fit.
    const name = screen.getByText(/^Threat date/);
    expect(name.style[side as 'marginLeft']).toBe(share);
    expect(name).not.toHaveClass('whitespace-nowrap');
    expect(within(name).getByText(date)).toHaveClass('whitespace-nowrap');
  });

  it('draws no line and marks none without a threat date', () => {
    const { container } = render(<CertificateYears certificates={held} threat={null} />);
    expect(screen.getByText('4 certificates end between 2027 and 2046.')).toBeVisible();
    expect(screen.queryByText(/Threat date/)).not.toBeInTheDocument();
    expect(container.querySelectorAll('[data-dot="outlives"]')).toHaveLength(0);
  });

  it('says so when nothing outlives it, when all that do are safe, and when COVE does not know', () => {
    const say = (...certificates: Schemas['Certificate'][]) => endingsText(endings(certificates).drawn, '2035-01-01');
    const unknown = certificate('x', '2040-01-01', { subjectKeyClassification: 'unknown' });
    expect(say(certificate('a', '2030-01-01'))).toBe('None ends after the threat date.');
    expect(say(certificate('a', '2040-01-01', SAFE))).toBe('The one that ends after the threat date is quantum-safe.');
    expect(say({ ...unknown, signatureClassification: 'postQuantum' })).toBe(
      '1 ends after the threat date, and its method is not known.',
    );
    expect(say(certificate('a', '2040-01-01'), { ...unknown, signatureClassification: 'hybrid' })).toBe(
      '1 ends after the threat date and is not quantum-safe. 1 more ends after it, and its method is not known.',
    );
  });

  it('shares the room between two neighbouring dots, so that each can be pressed', () => {
    plotWidth(532);
    const { container } = render(
      <CertificateYears certificates={held} threat={{ date: '2035-01-01', yearOnly: true }} />,
    );
    const room = [...container.querySelectorAll<HTMLElement>('[data-dot]')].map((dot) => [
      dot.style.getPropertyValue('--left'),
      dot.style.getPropertyValue('--right'),
    ]);
    for (const [index, [, right]] of room.entries()) {
      expect(parseFloat(right ?? '')).toBeGreaterThanOrEqual(7);
      if (room[index + 1]) expect(room[index + 1]?.[0]).toBe(right);
    }
    // Two that end on one day stand on top of each other, and keep the width of a dot.
    expect(room[2]?.[1]).toBe('7px');
  });

  it('gives every dot a name and a way to its row, for the keyboard too', async () => {
    const user = userEvent.setup();
    const { container } = render(
      <CertificateYears certificates={held} threat={{ date: '2035-01-01', yearOnly: true }} />,
    );
    await user.tab();
    const first = screen.getByRole('link', { name: 'soon ends Jun 1, 2027, not quantum-safe' });
    expect(first).toHaveFocus();
    expect(first).toHaveAttribute('href', '/certificates#certificate-soon');
    expect(container.querySelector('.sheet')).toHaveTextContent('soonends Jun 1, 2027, not quantum-safe');
    await user.keyboard('{Escape}');
    expect(container.querySelector('.sheet')).toBeNull();
    expect(screen.getAllByRole('link')).toHaveLength(4);
  });

  it('takes the reader from a dot to the row of its certificate', async () => {
    const { user } = renderApp('/certificates?left=expired');
    await user.click(await screen.findByRole('link', { name: /^future-payroll\.example\.test ends / }));
    const row = within(await screen.findByRole('region', { name: 'Certificates' }))
      .getByText(whole('future-payroll.example.test'))
      .closest('tr');
    expect(row).toHaveFocus();
  });

  it('never says none or all of a list that reached its limit', () => {
    const cut = [certificate('a', '2030-01-01'), certificate('b', '2031-01-01')];
    render(<CertificateYears certificates={cut} cut threat={{ date: '2035-01-01', yearOnly: true }} />);
    expect(
      screen.getByText('Of the 2 certificates closest to their end date: none ends after the threat date.'),
    ).toBeVisible();
  });

  it('counts per year above 40 certificates, and keeps a date that means never on the page', () => {
    const many = Array.from({ length: 41 }, (_, index) =>
      certificate(`c${index}`, index === 0 ? '9999-12-31' : index < 11 ? '2030-05-01' : '2031-05-01'),
    );
    const { container } = render(<CertificateYears certificates={many} threat={null} />);
    expect(container.querySelectorAll('[data-dot]')).toHaveLength(0);
    expect(container.querySelector('[data-year="2030"]')).toHaveTextContent('10');
    expect(container.querySelector('[data-year="2031"]')).toHaveTextContent('30');
    expect(container.querySelectorAll('[data-year]').length).toBeLessThan(60);
    expect(
      screen.getByRole('img', { name: /^40 certificates end between 2030 and 2031, and 1 after 20\d\d\.$/ }),
    ).toBeInTheDocument();
    expect(screen.queryByText(/9999/)).not.toBeInTheDocument();
    expect(screen.getByText(/^Any that ends after 20\d\d is drawn at the right edge\.$/)).toBeVisible();
  });

  it('makes the picture a stop for the Tab key only when it scrolls', () => {
    const many = Array.from({ length: 41 }, (_, index) => certificate(`c${index}`, `${2027 + (index % 20)}-05-01`));
    const region = () => screen.queryByRole('region', { name: 'Certificates per year' });
    vi.useFakeTimers({ now: Date.parse('2026-12-24T10:00:00Z'), toFake: ['Date'] });
    plotWidth(1106);
    const { unmount } = render(<CertificateYears certificates={many} threat={null} />);
    expect(region()).not.toBeInTheDocument();
    // A year is named under the middle of its column: 2026 is the first of 21.
    expect(screen.getByText('2026')).toHaveStyle({ left: '2.38%' });
    unmount();
    plotWidth(288);
    render(<CertificateYears certificates={many} threat={null} />);
    expect(region()).toHaveAttribute('tabindex', '0');
  });

  it('offers the link to someone who may set the date, and tells the others where they stand', async () => {
    renderApp('/certificates');
    expect(await screen.findByRole('link', { name: 'Set a threat date' })).toHaveAttribute(
      'href',
      expect.stringContaining('/inventory/exposure'),
    );
  });

  it.each([
    ['auditor.west', /^Your site has not set a threat date, the day from which it assumes/],
    ['helpdesk.west', /^Your role cannot see the threat date\.$/],
  ])('gives %s words instead of the link', async (user, words) => {
    renderApp('/certificates', { user });
    expect(await screen.findByText(words)).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Set a threat date' })).not.toBeInTheDocument();
  });

  it('does not take a threat date that failed to load for one that is not set', async () => {
    renderApp('/certificates', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/exposure' ? problemResponse(503, 'unavailable') : undefined,
    });
    expect(await screen.findByText(/The threat date could not be loaded/)).toBeVisible();
    expect(screen.queryByText(/Set a threat date|not set a threat date/)).not.toBeInTheDocument();
  });

  it('names keys in plain words and says which part is not quantum-safe', async () => {
    const key = (
      subjectKeyAlgorithm: string | null,
      subjectKeyBits: number | null = null,
      subjectKeyClassification: Schemas['CryptoClass'] = 'classical',
    ) => keyName({ subjectKeyAlgorithm, subjectKeyBits, subjectKeyClassification });
    expect(key('id-ecPublicKey', 256)).toBe('Elliptic curve, 256-bit');
    expect(key('ECDSA', 384)).toBe('Elliptic curve, 384-bit');
    expect(key('rsaEncryption', 2048)).toBe('RSA, 2048-bit');
    expect(key('ML-DSA-65', null, 'postQuantum')).toBe('ML-DSA-65');
    expect(key('Ed25519')).toBe('Ed25519');
    expect(key('1.2.3.4', null, 'unknown')).toBe('1.2.3.4');
    expect(key(null)).toBe('Unknown');
    expect(partsApart(certificate('a', null))).toBeUndefined();
    expect(partsApart(certificate('a', null, { signatureClassification: 'hybrid' }))).toBe(
      'The issuer’s signature is quantum-safe; the key is not',
    );
    // A withdrawn draft counts as not quantum-safe, as on the server.
    const draft = certificate('a', null, { ...SAFE, subjectKeyWeaknessReason: 'This is a withdrawn draft.' });
    expect([quantumState(certificate('a', null, SAFE)), quantumState(draft)]).toEqual(['safe', 'classical']);
    expect(partsApart(draft)).toBe('The issuer’s signature is quantum-safe; the key is not');
    renderApp('/certificates');
    const table = await screen.findByRole('region', { name: 'Certificates' });
    const row = within(table).getByText(whole('future-payroll.example.test')).closest('tr');
    expect(row).toHaveTextContent('ML-DSA-65Key is quantum-safe; the issuer’s signature is not');
  });
});

describe('comparing sites', () => {
  it('gives no share where half of the tests are out of date', async () => {
    const { mock } = renderApp('/sites?site=west', {
      user: 'analyst.west',
      override: async (request, { pathname }) => {
        const answer = await mock.handle(request);
        if (pathname !== '/api/v1/capability') return answer;
        const body = (await answer.json()) as Schemas['Capability'];
        const [some] = body.endpoints;
        const old = { status: 'untested', standard: null, lastTestedAt: '2026-09-01T00:00:00Z' };
        const endpoints = [{ status: 'offered', standard: 'nist' }, { status: 'negative' }, old, old].map(
          (changes, index) => ({ ...some, endpointId: `${index}`, ...changes }),
        );
        return Response.json({ ...body, endpoints });
      },
    });
    const table = await screen.findByRole('table', { name: 'All your sites' });
    expect(await within(table).findByText('2 of 4 tests are out of date')).toBeVisible();
    expect(table).toHaveTextContent('Not known 2 of 4 tests are out of date');
    expect(table).not.toHaveTextContent('1 of 4');
  });

  it('puts the lowest share first and a site where nothing is known last', async () => {
    const names = ['Harbour', 'Quiet', 'Northfield'];
    const servers: Record<string, string[]> = {
      harbour: ['offered', 'offered', 'negative'],
      quiet: ['untested', 'untested'],
      northfield: ['offered', 'negative', 'untested'],
    };
    const { mock } = renderApp('/sites', {
      user: 'analyst.both',
      override: async (request, { pathname }) => {
        const answer = async () =>
          (await mock.handle(new Request(request.url, { headers: { 'X-Cove-Site': 'west' } }))).json();
        if (['/api/v1/me', '/auth/session'].includes(pathname))
          return Response.json({
            ...(await answer()),
            sites: names.map((name) => ({ code: name.toLowerCase(), name })),
            activeSite: { code: 'harbour', name: 'Harbour' },
          });
        const own = servers[request.headers.get('X-Cove-Site') ?? ''];
        if (!own || !['/api/v1/capability', '/api/v1/readiness'].includes(pathname)) return mock.handle(request);
        const body = await answer();
        if (pathname === '/api/v1/readiness') {
          const pqRate = { numerator: 789, denominator: 2083, rate: 789 / 2083 };
          const observedPqKeySelection = {
            hybrid: 789,
            postQuantum: 0,
            classical: 1291,
            unknown: 3,
            total: 2083,
            pqRate,
          };
          return Response.json({ ...body, observedPqKeySelection });
        }
        const endpoints = own.map((status, index) => ({
          ...body.endpoints[0],
          endpointId: `${index}`,
          status,
          standard: null,
          // Never tested, which is another thing than a test that is out of date.
          ...(status === 'untested' ? { lastTestedAt: null } : {}),
        }));
        return Response.json({ ...body, endpoints });
      },
    });
    const table = await screen.findByRole('table', { name: 'All your sites' });
    expect(await screen.findByRole('heading', { name: 'Compare sites' })).toBeVisible();
    await within(table).findByText('Not known');
    const rows = within(table).getAllByRole('row');
    expect(rows.map((row) => within(row).queryByRole('link')?.textContent)).toEqual([
      undefined,
      'Northfield',
      'Harbour',
      'Quiet',
    ]);
    expect(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => cell.textContent),
    ).toEqual(['Site', 'Quantum-safe servers', 'Quantum-safe share of encrypted traffic', 'Last delivery']);
    expect(rows[1]).toHaveTextContent('1 of 3');
    expect(await within(rows[1] as HTMLElement).findByText('38% (789 of 2,083)')).toBeVisible();
    expect(rows[3]).toHaveTextContent('Not known 2 server addresses, none tested');
    // Outlined is a server nobody tested, hatched a connection whose method was not read.
    const [tested, seen] = [...(rows[1] as HTMLElement).querySelectorAll('.strip')];
    expect(tested?.querySelector('.fill-unknown')).toBeNull();
    expect(seen?.querySelector('.fill-unknown')).not.toBeNull();
    expect(seen?.querySelector('.fill-none')).toBeNull();
  });
});

describe('the plan in words', () => {
  const milestone = (title: string, targetDate: string, slipDays = 0, changes: Partial<Schemas['Milestone']> = {}) =>
    ({
      ...{ id: title, key: title, title, targetDate, slipDays, status: 'planned', warnings: [], completedOn: null },
      earliestDate: new Date(Date.parse(targetDate) + slipDays * 86_400_000).toISOString().slice(0, 10),
      late: slipDays > 0,
      ...changes,
    }) as Schemas['Milestone'];
  const today = '2026-12-24';
  const late = milestone('Clients', '2027-04-15', 158);
  const fine = milestone('Gateway', '2027-03-01');
  const unclear = milestone('Signing', '2027-05-01', 0, { warnings: ['Needs 300 days of work.'] });
  const done = milestone('Pilot', '2026-11-20', -1, { status: 'done', completedOn: '2026-11-19' });
  const overdue = milestone('Review', '2026-12-14', 0, { warnings: ['The target date passed 10 days ago.'] });

  it('answers in the headline and says what it cannot answer', () => {
    const say = (...rows: Schemas['Milestone'][]) => planHeadline(rows, today);
    expect(say(late, fine, late, fine).title).toBe('2 of 4 will be late');
    expect(say(fine, fine, fine, fine)).toEqual({ title: 'All 4 are on time', rest: '' });
    expect(say(fine, unclear)).toEqual({
      title: 'Not known for 1 of 2',
      rest: 'For it the dates do not fit together, so the outcome is not known. The other one is on time.',
    });
    expect(say(late, unclear, done)).toEqual({
      title: '1 of 2 will be late',
      rest: 'For 1 more the dates do not fit together, so the outcome is not known. 1 more is marked done.',
    });
    expect(say(done).title).toBe('The one milestone is marked done');
    expect(planHeadline([late, late], today, true).title).toBe('2 of 2 shown will be late');
    // Late for a policy deadline is late, though it meets its own due date.
    expect(say(milestone('Policy', '2027-04-15', 0, { late: true }), fine).title).toBe('1 of 2 will be late');
  });

  it('names the milestone that most late ones wait for, and what sets its date', () => {
    const notice = "A change to Example 1 takes 270 days' notice.";
    const gateway = milestone('Gateway', '2027-02-15', 195, { lateBecause: notice });
    const waits = (title: string, drivenBy: string) =>
      milestone(title, '2027-04-15', 158, { drivenBy, lateBecause: `Waits for ${drivenBy}.` });
    expect(lateCause([gateway, waits('Clients', 'Gateway'), waits('Closure', 'Clients'), fine])).toBe(
      `2 of them wait for Gateway. ${notice}`,
    );
    expect(lateCause([gateway, fine])).toBe(notice);
    expect(lateCause([fine, unclear])).toBeUndefined();
  });

  it('calls work past its due date late, whatever its forecast says', () => {
    expect(delayOf(overdue, today)).toEqual({ days: 10, counting: true });
    expect(delayOf(late, today)).toEqual({ days: 158, counting: false });
    expect(delayOf(done, today).days).toBe(0);
    expect(planHeadline([overdue, fine], today).title).toBe('1 of 2 will be late');
  });

  it('says in the table too that open work past its due date is late so far', async () => {
    const past = new Date(Date.now() - 10 * 86_400_000).toISOString().slice(0, 10);
    const { mock } = renderApp('/plan', {
      override: async (request, { pathname }) => {
        if (pathname !== '/api/v1/milestones') return mock.handle(request);
        const body = await (await mock.handle(request)).json();
        const [first] = body.milestones;
        const open = { ...first, title: 'Review', targetDate: past, earliestDate: past, completedOn: null };
        return Response.json({
          ...body,
          milestones: [{ ...open, status: 'planned', slipDays: 0, late: false, warnings: [], completion: null }],
        });
      },
    });
    const row = (await screen.findByRole('button', { name: 'Review' })).closest('tr');
    expect(row).toHaveTextContent('10 days late so far');
  });

  it('writes the delay beside each milestone, with the kind of work under its name', () => {
    render(
      <MilestoneTimeline
        lanes={[
          { title: 'Key exchange schedule', rows: [late] },
          { title: 'TLS schedule', rows: [fine, overdue] },
        ]}
        today={today}
        onOpen={() => undefined}
      />,
    );
    const rows = within(screen.getByRole('list', { name: 'Milestones by due date' })).getAllByRole('listitem');
    expect(rows.map((row) => row.textContent)).toEqual([
      'ReviewTLS10 days late so far',
      'GatewayTLSon time',
      'ClientsKey exchange158 days late',
    ]);
    expect(
      within(rows[2] as HTMLElement).getByRole('button', {
        name: 'Clients, Key exchange: due Apr 15, 2027, earliest Sep 20, 2027, 158 days late',
      }),
    ).toBeInTheDocument();
  });
});
