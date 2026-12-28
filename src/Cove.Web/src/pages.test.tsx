import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { formatMonth, formatPeriod } from './lib/format';
import { PAYROLL_PATH, renderApp } from './test/render';

const main = () => within(screen.getByRole('main'));

describe('Rules for a role that may not read them', () => {
  it.each([
    ['viewer.west', '/readiness'],
    ['viewer.west', '/readiness/evaluate'],
    ['viewer.west', '/readiness/snapshots'],
    ['admin.both', '/readiness'],
  ])('%s at %s gets the snapshots under their own name, and asks for no rule', async (user, path) => {
    const { calls } = renderApp(`${path}?site=west`, { user });
    expect(await screen.findByRole('region', { name: 'Snapshots table' })).toBeVisible();
    expect(main().getByRole('heading', { level: 1, name: 'Snapshots' })).toBeVisible();
    expect(main().queryByText('Not included in your role')).not.toBeInTheDocument();
    expect(main().queryByRole('navigation', { name: 'Rules views' })).not.toBeInTheDocument();
    expect(calls('/api/v1/policies')).toEqual([]);
    const menu = screen.getByRole('navigation', { name: 'Main' });
    expect(within(menu).getByRole('link', { name: 'Snapshots', hidden: true })).toHaveAttribute('aria-current', 'page');
    expect(within(menu).queryByRole('link', { name: 'Rules', hidden: true })).not.toBeInTheDocument();
  });

  it('keeps the three views and no refusal for who may', async () => {
    renderApp('/readiness/snapshots?site=west');
    const views = await screen.findByRole('navigation', { name: 'Rules views' });
    expect(within(views).getAllByRole('link')).toHaveLength(3);
    expect(screen.queryByText('Not included in your role')).not.toBeInTheDocument();
  });
});

describe('the link from an empty list of findings', () => {
  const nothing = (user: string) => ({
    user,
    override: (_: Request, { pathname }: URL) =>
      ['/api/v1/findings', '/api/v1/policies'].includes(pathname) ? Response.json({ items: [], total: 0 }) : undefined,
  });

  it.each([
    ['/findings', 'steward.west', 'Set a rule'],
    ['/findings', 'analyst.west', 'See the rules'],
    ['/findings', 'auditor.west', 'See the rules'],
    ['/figures', 'steward.west', 'Set a rule'],
    ['/figures', 'analyst.west', 'See the rules'],
  ])('on %s says to %s: %s', async (path, user, text) => {
    renderApp(`${path}?site=west`, nothing(user));
    const link = await screen.findByRole('link', { name: text });
    expect(link.getAttribute('href')).toMatch(/^\/readiness\?/);
    expect(main().getAllByRole('link', { name: /^(Set a rule|See the rules)$/ })).toHaveLength(1);
  });
});

describe('Dependencies', () => {
  it('shows a map and three tables about a service, and says where the other statements are', async () => {
    const { calls } = renderApp('/dependencies?site=west');
    await screen.findByRole('region', { name: 'Installed software table' });
    await screen.findByRole('region', { name: 'Supplier and lead time table' });
    await screen.findByRole('region', { name: 'Path steps table' });
    expect(main().getAllByRole('table')).toHaveLength(3);
    expect(
      main()
        .getAllByRole('heading', { level: 2 })
        .map(({ textContent }) => textContent),
    ).toEqual([
      'Map of Payroll',
      'Path steps and responsibility',
      'What its machines connect to',
      'Supplier promises and lead times',
      'Installed software',
    ]);
    const line = main().getByText(/^lists build dependencies, signing trust, storage protection, module validations/);
    expect(within(line).getByRole('link', { name: 'All statements' }).getAttribute('href')).toMatch(
      /^\/dependencies\/facts\?site=west/,
    );
    expect(calls('/api/v1/facts')).toEqual([]);
  });

  it.each([
    ['supplierResponse', 'No response'],
    ['pilotResult', 'Passed'],
    ['storageProtection', 'AES-256'],
    ['signingTrust', 'Key fused in hardware'],
    ['moduleValidation', 'FICTIONAL-CERT-0001'],
    ['changePath', '270'],
    ['buildDependency', 'No deployed release in this site has this digest.'],
  ])('reads %s in plain words under All statements', async (kind, text) => {
    renderApp(`/dependencies/facts?site=west&kind=${kind}`);
    const table = await screen.findByRole('region', { name: 'Statements table' });
    expect((await within(table).findAllByText(text, { exact: false }))[0]).toBeVisible();
    expect(table).not.toHaveTextContent('noResponse');
    if (kind === 'buildDependency') expect(table).toHaveTextContent('ws-011');
    if (kind === 'storageProtection') expect(screen.getByText(/They contain no key or key material/)).toBeVisible();
    if (kind === 'supplierResponse') expect(screen.getByText(/It is a claim, not a test/)).toBeVisible();
  });
});

describe('Inventory', () => {
  it('holds Exclusions and Merged machines beside All systems', async () => {
    renderApp('/inventory/exclusions?site=west');
    const tabs = await screen.findByRole('navigation', { name: 'Inventory views' });
    expect(
      within(tabs)
        .getAllByRole('link')
        .map(({ textContent }) => textContent),
    ).toEqual(['All systems', 'Services', 'Server addresses', 'Machines', 'Exclusions', 'Merged machines']);
    expect(within(tabs).getByRole('link', { name: 'Exclusions' })).toHaveAttribute('aria-current', 'page');
    expect(await screen.findByRole('region', { name: 'Exclusions table' })).toHaveTextContent('Training Lab');
  });

  it.each([
    ['/matching/exclusions', '/inventory/exclusions'],
    ['/matching/merges', '/inventory/merges'],
  ])('answers the old address %s and keeps what came with it', async (from, to) => {
    const { url } = renderApp(`${from}?site=west&asOf=2026-12-01T20:00:00Z&extra=1`);
    await screen.findByRole('navigation', { name: 'Inventory views' });
    expect(url().path).toBe(to);
    expect(Object.fromEntries(url().params)).toMatchObject({ site: 'west', asOf: '2026-12-01T20:00:00Z', extra: '1' });
  });

  it('keeps both from a role that may not read records', async () => {
    for (const [path, what, api] of [
      ['/inventory/exclusions', 'the exclusions', '/api/v1/scope/exclusions'],
      ['/inventory/merges', 'the merged machines', '/api/v1/asset-merges'],
    ] as const) {
      const { calls } = renderApp(`${path}?site=west`, { user: 'viewer.west' });
      expect(await screen.findByRole('alert')).toHaveTextContent(`Your role cannot open ${what}.`);
      expect(screen.queryByRole('link', { name: 'Exclusions' })).not.toBeInTheDocument();
      expect(calls(api)).toEqual([]);
      cleanup();
    }
  });

  it('leaves Unplaced traffic one page without tabs', async () => {
    renderApp('/matching?site=west');
    expect(await screen.findByRole('heading', { level: 1, name: 'Unplaced traffic' })).toBeVisible();
    expect(main().queryByRole('navigation')).not.toBeInTheDocument();
    expect(main().queryByRole('link', { name: /Exclusions|Merged machines/ })).not.toBeInTheDocument();
  });
});

describe('the sample data', () => {
  it('has only ordinary program names', async () => {
    const { mock } = renderApp('/about');
    const answer = await mock.handle(new Request('http://localhost/api/v1/observations?match=unresolved&limit=200'));
    const text = await answer.text();
    expect(text).toContain('labtool.exe');
    expect(text).not.toMatch(/[<>]/);
  });
});

describe('All figures', () => {
  it.each(['viewer.west', 'admin.both'])('leaves out for %s the findings the role cannot read', async (user) => {
    const { calls } = renderApp('/figures?site=west', { user });
    await screen.findByRole('region', { name: 'Services that need attention' });
    expect(screen.queryByRole('region', { name: 'What needs fixing' })).not.toBeInTheDocument();
    expect(calls('/api/v1/findings')).toEqual([]);
  });

  it('shows a closed page without the color of a warning', async () => {
    renderApp('/dependencies?site=west', { user: 'viewer.west' });
    const notice = (await screen.findByText('Not included in your role')).closest('.notice');
    expect(notice?.className).not.toMatch(/warn|bad/);
  });
});

describe('Inventory', () => {
  it('says that an unknown address has no page, and does not show the systems instead', async () => {
    renderApp('/inventory/no-such-tab');
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeVisible();
    expect(screen.queryByRole('region', { name: /^Systems/ })).not.toBeInTheDocument();
  });

  it('names what the number of systems counts, and how many are excluded', async () => {
    renderApp('/inventory/systems');
    expect(await screen.findByText('10 systems in the inventory, 1 excluded')).toBeVisible();
  });
});

describe('People and roles', () => {
  it('folds the roles for somebody who cannot change them, and leaves out the accounts', async () => {
    renderApp('/people', { user: 'viewer.west' });
    const roles = await screen.findByText('What each role can do');
    expect(roles.closest('details')).not.toHaveAttribute('open');
    expect(screen.queryByText('Not included in your role')).not.toBeInTheDocument();
  });
});

describe('Reports', () => {
  it('puts the finished files first and folds their checksum', async () => {
    renderApp('/reports', { user: 'auditor.west' });
    const ready = await screen.findByText('Ready');
    const kinds = await screen.findByRole('heading', { name: 'Available reports' });
    expect(ready.compareDocumentPosition(kinds) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getByText('Size and checksum').closest('details')).not.toHaveAttribute('open');
  });
});

describe('the version in force', () => {
  it.each([
    ['/plan/obligations', 'version 2 (draft)'],
    ['/readiness', 'version 2 (draft)'],
  ])('comes first and open on %s, and the draft is folded', async (path, draft) => {
    renderApp(path, { user: 'auditor.west' });
    const others = (await screen.findByText(/^Other versions/)).closest('details');
    expect(others).not.toHaveAttribute('open');
    expect(others?.querySelector('summary')).toHaveTextContent(`Other versions · ${draft}`);
    const first = screen.getAllByText('Version 1')[0] as HTMLElement;
    expect(first.closest('details')).toBeNull();
    expect(first.compareDocumentPosition(others as HTMLElement) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('keeps a draft open for somebody who can approve it', async () => {
    renderApp('/plan/obligations', { user: 'reviewer.west' });
    expect((await screen.findByText(/^Other versions/)).closest('details')).toHaveAttribute('open');
  });

  it('leads from a decided scope entry to its evidence, and does not call it met', async () => {
    renderApp('/plan/obligations', { user: 'auditor.west' });
    expect(await screen.findByText(/In\s+scope does not mean met/)).toBeVisible();
    expect(await screen.findByRole('link', { name: 'Payroll' })).toHaveAttribute(
      'href',
      expect.stringContaining(PAYROLL_PATH),
    );
  });
});

describe('Dependencies', () => {
  it('folds what the map already says, and opens the table a node leads to', async () => {
    renderApp('/dependencies#destinations');
    const box = async (name: string) => (await screen.findByRole('heading', { name, hidden: true })).closest('details');
    expect(await box('What its machines connect to')).toHaveAttribute('open');
    expect(await box('Installed software')).not.toHaveAttribute('open');
  });

  // The site is written into an address without one, and the part of the page asked for stays in it.
  it.each(['/systems#vpn-tunnels', '/dependencies?site=west#destinations', '/services#x'])('keeps the part of the page that %s names', async (path) => {
    const { url } = renderApp(path);
    await screen.findByRole('heading', { level: 1 });
    await waitFor(() => expect(url().params.get('site')).toBe('west'));
    expect(url().hash).toBe(path.slice(path.indexOf('#')));
  });
});

describe('dates in words', () => {
  it('names a month and shows one whole day as that day', () => {
    expect(formatMonth('2027-02')).toBe('Feb 2027');
    expect(formatMonth('all')).toBe('all');
    expect(formatPeriod('2026-12-01T00:00:00Z', '2026-12-02T00:00:00Z')).toBe('Dec 1');
    expect(formatPeriod('2026-12-01T00:00:00Z', '2026-12-04T00:00:00Z')).toBe('Dec 1 to Dec 4');
  });
});
