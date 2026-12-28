import { render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { DailyColumns, Trend } from './components/charts';
import { renderApp } from './test/render';

const counts = (hybrid: number, classical: number, unknown = 0, postQuantum = 0): Schemas['KeySelectionCounts'] => {
  const total = hybrid + postQuantum + classical + unknown;
  const numerator = hybrid + postQuantum;
  return {
    ...{ hybrid, postQuantum, classical, unknown, total },
    pqRate: { numerator, denominator: total, rate: total === 0 ? null : numerator / total },
  };
};

const service = (changes: Partial<Schemas['ServiceSummary']>): Schemas['ServiceSummary'] => ({
  ...{ id: 's1', name: 'Payroll', owner: null, businessImpact: null, environment: null },
  ...{ segmentCount: 2, unobservedSegments: 0, keySelection: counts(0, 0), lastObservedAt: null, reasons: [] },
  ...changes,
});

const endpoint = (index: number, changes: Partial<Schemas['EndpointCapability']>): Schemas['EndpointCapability'] => ({
  ...{ endpointId: `e${index}`, hostname: `srv-${index}.example.test`, port: 443, protocol: 'TLS' },
  ...{ assetName: `srv-${index}`, serviceName: null, systemName: null, status: 'offered', standard: 'nist' },
  ...{ offeredGroups: [], evidence: [], reason: '' },
  ...changes,
});

const window = { from: null, to: null, asOf: '2026-12-02T00:00:00Z', timezone: 'UTC' as const };

/** All figures with more than a hundred of everything it counts. */
const many = (services: Schemas['ServiceSummary'][] = []) => ({
  override: (_: Request, { pathname }: URL) => {
    if (pathname === '/api/v1/readiness')
      return Response.json({
        ...{ window, freshness: { latestObservationAt: null, latestIngestAt: null, sources: [] } },
        observedPqKeySelection: counts(789, 1290, 4),
        confirmedPqKeyEstablishment: { ...counts(1999, 1), unconfirmed: 1200, failed: 0 },
        ...{ servicesNeedingAction: services, unresolvedObservations: 0 },
      } satisfies Schemas['Readiness']);
    if (pathname === '/api/v1/capability') {
      const endpoints = Array.from({ length: 120 }, (_item, index) =>
        endpoint(index, index < 90 ? {} : { status: 'negative', standard: null }),
      );
      return Response.json({
        ...{ window, offered: 90, negative: 30, conflicting: 0, untested: 0, total: 120, endpoints },
        ...{ offeredRate: { numerator: 90, denominator: 120, rate: 0.75 }, definition: '', detailHidden: false },
      } satisfies Schemas['Capability']);
    }
    return undefined;
  },
});

const region = (name: string) => screen.findByRole('region', { name });
const TRAFFIC = 'Are connections using quantum-safe key exchange?';
const CONFIRMED = 'How many confirmed connections were quantum-safe?';
const SERVERS = 'Can our servers offer quantum-safe key exchange?';

describe('count first on All figures', () => {
  it('says a share of fewer than 100 things as a count, and never as a percent', async () => {
    renderApp('/figures?site=west');
    expect(await within(await region(TRAFFIC)).findByText('6 of 10')).toBeVisible();
    expect(within(await region(CONFIRMED)).getByText('5 of 7')).toBeVisible();
    expect(await within(await region(SERVERS)).findByText('3 of 5')).toBeVisible();
    expect(await within(await region('Do we have enough evidence on each system?')).findByText('5 of 9')).toBeVisible();
    await region('TLS, SSH and certificates');
    expect(document.querySelector('main')?.textContent).not.toContain('%');
  });

  it('says a whole percent from 100 things, always with its counts right after it', async () => {
    renderApp('/figures?site=west', many());
    const traffic = await region(TRAFFIC);
    expect(within(traffic).getByText('38%')).toBeVisible();
    expect(traffic).toHaveTextContent('38%789 of 2,083 encrypted connections, 4 method not read');
    expect(within(traffic).getByRole('link', { name: '1,290 not quantum-safe, show connections' })).toBeVisible();
    // One of 2,000 is missing, so it is not all of them.
    expect(await region(CONFIRMED)).toHaveTextContent('>99%1,999 of 2,000 confirmed connections');
    const servers = await region(SERVERS);
    expect(await within(servers).findByText('75%')).toBeVisible();
    expect(servers).toHaveTextContent('75%90 of 120 server addresses can.');
    expect(await region('TLS, SSH and certificates')).toHaveTextContent('75% (90 of 120)');
    for (const [percent, after] of document.querySelector('main')?.textContent?.matchAll(/\d+%(.{0,16})/g) ?? [])
      expect(after, percent).toMatch(/^ ?\(?[\d,]+ of [\d,]+/);
  });

  it('shows the share of a service with its counts', async () => {
    renderApp('/services?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/services'
          ? Response.json({
              items: [
                service({ keySelection: counts(789, 1290, 4) }),
                service({ id: 's2', name: 'Timekeeping', keySelection: counts(6, 3, 1) }),
              ],
              nextCursor: null,
            })
          : undefined,
    });
    expect(await screen.findByRole('cell', { name: '38% (789 of 2,083)' })).toBeVisible();
    expect(screen.getByRole('cell', { name: '6 of 10' })).toBeVisible();
    expect(screen.getByText('6 quantum-safe, 3 not quantum-safe, 1 method not read')).toBeVisible();
  });

  it('reads every chart the same way: a count, or a percent with its counts', () => {
    const days = [
      { day: '2026-12-01', quantumSafe: 3, notQuantumSafe: 1 },
      { day: '2026-12-02', quantumSafe: 789, notQuantumSafe: 1294 },
    ];
    const spoken = ['2026-12-01: 3 of 4 quantum-safe', '2026-12-02: 38% (789 of 2,083) quantum-safe'];
    const { unmount } = render(<DailyColumns days={days} />);
    const texts = () => screen.getAllByRole('listitem').map((item) => item.textContent);
    expect(texts()).toEqual(spoken);
    unmount();
    const { container } = render(<Trend days={days} from="2026-12-01" to="2026-12-02" />);
    expect(texts()).toEqual(spoken);
    expect(container).toHaveTextContent('38%789 of 2,083');
  });
});

describe('the breakdown', () => {
  it('appears once, with each kind of server, its method and the certificates', async () => {
    renderApp('/figures?site=west');
    const breakdown = await region('TLS, SSH and certificates');
    const row = (term: string) => within(breakdown).getByText(term).closest('dl > div');
    expect(row('TLS servers that accept quantum-safe')).toHaveTextContent(
      '2 of 42 with ML-KEM (a NIST standard). 1 of them with a certificate that is not quantum-safe',
    );
    expect(row('SSH logins that offer quantum-safe')).toHaveTextContent(
      '1 of 11 with another hybrid (not a NIST standard)',
    );
    await within(breakdown).findByText('1 of 8');
    expect(row('Quantum-safe certificates')).toHaveTextContent('1 of 8');
    expect(document.querySelector('main')?.textContent?.match(/ML-KEM/g)).toHaveLength(1);
  });

  it('says that certificates are hidden for a role that may not read them, not that there are none', async () => {
    const { calls } = renderApp('/figures?site=west', { user: 'admin.both' });
    const breakdown = await region('TLS, SSH and certificates');
    expect(breakdown).toHaveTextContent('Quantum-safe certificatesNot in your role');
    expect(within(breakdown).queryByRole('link')).not.toBeInTheDocument();
    expect(calls('/api/v1/certificates')).toHaveLength(0);
  });

  it('says when the certificates could not be loaded', async () => {
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/certificates' ? new Response(null, { status: 400 }) : undefined,
    });
    expect(await within(await region('TLS, SSH and certificates')).findByText('Could not be loaded')).toBeVisible();
  });

  it('counts an old draft once, beside the servers, and says why it does not count', async () => {
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/capability'
          ? Response.json({
              ...{ window, offered: 2, negative: 0, conflicting: 0, untested: 0, total: 2 },
              endpoints: [endpoint(1, {}), endpoint(2, { standard: 'obsolete' })],
              ...{ offeredRate: { numerator: 2, denominator: 2, rate: 1 }, definition: '', detailHidden: false },
            } satisfies Schemas['Capability'])
          : undefined,
    });
    expect(await within(await region(SERVERS)).findByText('1 of 2')).toBeVisible();
    expect(await region(SERVERS)).toHaveTextContent('The old draft was withdrawn, so it does not count.');
    expect(screen.getAllByText(/old draft/i)).toHaveLength(2);
    expect(await region('TLS, SSH and certificates')).not.toHaveTextContent(/draft/);
  });
});

describe('links on All figures', () => {
  it.each(['viewer.west', 'operator.both'])('open nothing that refuses %s', async (user) => {
    renderApp('/figures?site=west', { user, everyAnswer: true });
    const traffic = await region(TRAFFIC);
    const confirmed = await region(CONFIRMED);
    expect(within(traffic).getByText('10')).toBeVisible();
    expect(within(confirmed).getByText('9')).toBeVisible();
    expect(within(traffic).queryByRole('link')).toBeNull();
    expect(within(confirmed).queryByRole('link')).toBeNull();
    await within(await region('Do we have enough evidence on each system?')).findAllByRole('link');
    const paths = [...document.querySelectorAll('main a')].map((link) => (link.getAttribute('href') ?? '').split('?')[0]);
    // Lists that open for these roles and say what they leave out.
    for (const path of paths) expect(path).toMatch(/^\/(inventory\/(systems|endpoints|exposure)|services\/[^/]+|integrations)$/);
  });
});

describe('the words of All figures', () => {
  it('says why a service is listed in the words of Home and Systems', async () => {
    renderApp(
      '/figures?site=west',
      many([
        service({
          ...{ keySelection: counts(12, 570, 1), unobservedSegments: 1 },
        }),
        service({ id: 's2', name: 'Timekeeping', segmentCount: 0 }),
        service({ id: 's3', name: 'Intranet', reasons: ['Something newer than this console'] }),
        service({
          ...{ id: 's4', name: 'Archive', keySelection: counts(0, 2) },
          reasons: ['Something else COVE learned to say'],
        }),
      ]),
    );
    const table = await region('Services that need attention table');
    expect(table).toHaveTextContent(
      '570 connections not quantum-safe; 1 method not read; no traffic seen on 1 of 2 path steps',
    );
    expect(table).toHaveTextContent('No service path on record');
    expect(table).toHaveTextContent('Something newer than this console');
    // A reason this console has no words for is never lost behind the ones it has.
    // Each count is said once.
    expect(table.textContent?.match(/570/g)).toHaveLength(1);
    expect(table).toHaveTextContent('2 connections not quantum-safe; Something else COVE learned to say');
    expect(table).not.toHaveTextContent(/classical|key.establishment|segment/i);
  });

  it.each([
    [1, '1 server address where scans disagree, show it', '1 server address not tested, show it'],
    [2, '2 server addresses where scans disagree, show them', '2 server addresses not tested, show them'],
  ])('names the scans that disagree and the tests that are too old: %i of each', async (each, disagree, old) => {
    const endpoints = Array.from({ length: each }, (_item, index) => [
      endpoint(index, { status: 'conflicting', standard: null }),
      endpoint(index + 10, { status: 'untested', standard: null, lastTestedAt: '2026-09-01T00:00:00Z' }),
    ]).flat();
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/capability'
          ? Response.json({
              ...{ window, offered: 0, negative: 0, conflicting: each, untested: each, total: 2 * each, endpoints },
              ...{ offeredRate: { numerator: 0, denominator: 2 * each, rate: 0 }, definition: '', detailHidden: false },
            } satisfies Schemas['Capability'])
          : undefined,
    });
    const servers = await region(SERVERS);
    expect(await within(servers).findByRole('link', { name: disagree })).toBeVisible();
    expect(within(servers).getByRole('link', { name: old })).toBeVisible();
    expect(servers).toHaveTextContent(`Scans disagree ${each}Not tested ${each}`);
  });

  it('counts the two kinds of quantum-safe as one, and tells them apart in the fold-out', async () => {
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/readiness'
          ? Response.json({
              ...{ window, freshness: { latestObservationAt: null, latestIngestAt: null, sources: [] } },
              observedPqKeySelection: counts(4, 1, 0, 2),
              confirmedPqKeyEstablishment: { ...counts(4, 1), unconfirmed: 0, failed: 0 },
              ...{ servicesNeedingAction: [], unresolvedObservations: 0 },
            } satisfies Schemas['Readiness'])
          : undefined,
    });
    const traffic = await region(TRAFFIC);
    expect(traffic).toHaveTextContent(/Quantum-safe6Not quantum-safe1$/);
    const safe = within(traffic).getByRole('link', { name: '6 quantum-safe, show connections' });
    expect(new URL(safe.getAttribute('href') ?? '', 'http://localhost').searchParams.get('protection')).toBe(
      'quantumSafe',
    );
    expect(document.querySelector('main details')).toHaveTextContent(
      'Of the 6 quantum-safe, 4 used a hybrid method and 2 a post-quantum method alone.',
    );
    expect(await region(CONFIRMED)).toHaveTextContent(/Quantum-safe4Not quantum-safe1$/);
  });

  type Status = Schemas['SourceStatus']['status'];
  it.each<[string, Status[], string]>([
    ['nothing connected', [], 'No source reports for this site yet'],
    ['one source', ['fresh'], '1 source, all delivering'],
    ['every source delivering', ['fresh', 'fresh', 'fresh'], '3 sources, all delivering'],
    [
      'one that never delivered',
      ['fresh', 'neverRun'],
      '1 of 2 sources needs attention: Source 2 has never delivered',
    ],
    [
      'four that are off',
      ['failed', 'stale', 'neverRun', 'paused'],
      '4 of 4 sources need attention: Source 1 failed, Source 2 is out of date, and 2 more',
    ],
    ['a paused one', ['paused'], '1 of 1 source needs attention: Source 1 is paused'],
  ])('says in words whether evidence is arriving: %s', async (_name, statuses, sentence) => {
    const sources = statuses.map((status, index) => {
      const number = index + 1;
      return { code: `s${number}`, name: `Source ${number}`, adapterKind: 'sample', adapterVersion: '1', status };
    });
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/readiness'
          ? Response.json({
              ...{ window, freshness: { latestObservationAt: null, latestIngestAt: null, sources } },
              observedPqKeySelection: counts(4, 1),
              confirmedPqKeyEstablishment: { ...counts(4, 1), unconfirmed: 0, failed: 0 },
              ...{ servicesNeedingAction: [], unresolvedObservations: 0 },
            } satisfies Schemas['Readiness'])
          : undefined,
    });
    expect(within(await region('Evidence freshness')).getByText(sentence)).toBeVisible();
  });

  it('gives no share when half of the tests are out of date, as Home and Compare sites do', async () => {
    const old = { status: 'untested', standard: null, lastTestedAt: '2026-09-01T00:00:00Z' } as const;
    renderApp('/figures?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/capability'
          ? Response.json({
              ...{ window, offered: 1, negative: 1, conflicting: 0, untested: 2, total: 4 },
              endpoints: [
                endpoint(1, {}),
                endpoint(2, { status: 'negative', standard: null }),
                ...[endpoint(3, old), endpoint(4, old)],
              ],
              ...{ offeredRate: { numerator: 1, denominator: 4, rate: 0.25 }, definition: '', detailHidden: false },
            } satisfies Schemas['Capability'])
          : undefined,
    });
    const servers = await region(SERVERS);
    expect(await within(servers).findByText('Not known')).toBeVisible();
    expect(servers).toHaveTextContent('2 of 4 tests are out of date.');
    expect(await region('TLS, SSH and certificates')).toHaveTextContent('TLS servers that accept quantum-safeNot known');
    expect(document.querySelector('main')).not.toHaveTextContent('1 of 4');
  });

  it('says what to do on a site with nothing to measure, once and without a zero', async () => {
    renderApp('/figures?site=east', { user: 'admin.both' });
    const servers = await region(SERVERS);
    expect(await within(servers).findByText(/^No servers tested yet\. Scan your network under/)).toBeVisible();
    const systems = await region('Do we have enough evidence on each system?');
    expect(await within(systems).findByText(/^No systems yet\. Connect an inventory under/)).toBeVisible();
    for (const part of [servers, systems]) {
      const link = within(part).getByRole('link', { name: 'Connections' });
      expect(link.getAttribute('href')).toMatch(/^\/integrations\?/);
      expect(part).not.toHaveTextContent(/0/);
    }
  });

  it('tells a reader who cannot open Connections whom to ask, with no link to it', async () => {
    renderApp('/figures?site=east', { user: 'analyst.both' });
    const servers = await region(SERVERS);
    expect(
      await within(servers).findByText('No servers tested yet. Ask a platform administrator to scan your network.'),
    ).toBeVisible();
    const systems = await region('Do we have enough evidence on each system?');
    expect(
      await within(systems).findByText('No systems yet. Ask a platform administrator to connect an inventory.'),
    ).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Connections' })).not.toBeInTheDocument();
  });

  it('is closed as a whole to the help desk, with one refusal and no request', async () => {
    const { calls } = renderApp('/figures', { user: 'helpdesk.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.getByText(/^Your role cannot open All figures\. Executive viewers, analysts/)).toBeVisible();
    expect(screen.getAllByRole('heading').map((heading) => heading.textContent)).toContain('All figures');
    expect(calls('/api/v1/coverage')).toHaveLength(0);
  });

  it('says what the certificates were counted from when the list reached its limit', async () => {
    const { mock } = renderApp('/figures?site=west', {
      override: async (request, { pathname }) => {
        const answer = await mock.handle(request);
        return pathname === '/api/v1/certificates' ? Response.json({ ...(await answer.json()), cut: true }) : answer;
      },
    });
    const breakdown = await region('TLS, SSH and certificates');
    await waitFor(() =>
      expect(breakdown).toHaveTextContent(
        '1 of 8Only the 8 closest to their end date are counted. More certificates are on record.',
      ),
    );
  });

  it('ends with two fold-outs: where the figures come from, and what no figure covers', async () => {
    renderApp('/figures?site=west');
    await region('Services that need attention table');
    const folds = document.querySelectorAll('main details');
    expect(folds).toHaveLength(2);
    expect(folds[0]).toHaveTextContent(/^Where these figures come from/);
    expect(folds[1]).toHaveTextContent(/^Not covered yet/);
    expect(folds[1]?.parentElement?.lastElementChild).toBe(folds[1]);
  });
});
