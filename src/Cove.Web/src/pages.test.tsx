import { cleanup, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderApp } from './test/render';

const main = () => within(screen.getByRole('main'));

describe('Rules for a role that may not read them', () => {
  it.each([
    ['viewer.west', '/readiness', true],
    ['viewer.west', '/readiness/evaluate', true],
    ['viewer.west', '/readiness/snapshots', true],
    ['admin.both', '/readiness', true],
  ])('%s at %s gets one refusal and the snapshots beneath it', async (user, path, asksForAccess) => {
    const { calls } = renderApp(`${path}?site=west`, { user });
    const table = await screen.findByRole('region', { name: 'Snapshots table' });
    expect(main().getByRole('heading', { level: 1, name: 'Rules' })).toBeVisible();
    const [title, ...others] = main().getAllByText('Not included in your role');
    expect(others).toEqual([]);
    const notice = title?.closest('.notice');
    expect(notice).toHaveTextContent(
      'Your role cannot open the rules. Analysts, service owners and three other roles can.',
    );
    expect(notice?.textContent.includes('An instance administrator can change roles.')).toBe(asksForAccess);
    expect(title?.compareDocumentPosition(table)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(main().queryByRole('navigation', { name: 'Rules views' })).not.toBeInTheDocument();
    expect(calls('/api/v1/policies')).toEqual([]);
    const menu = screen.getByRole('navigation', { name: 'Main' });
    expect(within(menu).getByRole('link', { name: 'Rules', hidden: true })).toHaveAttribute('aria-current', 'page');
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
  it.each(['viewer.west', 'admin.both'])('refuses its findings to %s like every closed part', async (user) => {
    const { calls } = renderApp('/figures?site=west', { user });
    const section = await screen.findByRole('region', { name: 'What needs fixing' });
    const notice = within(section).getByText('Not included in your role').closest('.notice');
    expect(notice).toHaveTextContent(
      'Your role cannot open the findings. Analysts, service owners and three other roles can.',
    );
    // Closed from the start, not a request that failed, so it does not interrupt a screen reader.
    expect(within(section).queryByRole('alert')).not.toBeInTheDocument();
    expect(calls('/api/v1/findings')).toEqual([]);
  });
});
