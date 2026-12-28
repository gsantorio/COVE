import { readFileSync } from 'node:fs';
import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { USERS } from '../mock/data.ts';
import { can, PERMISSIONS } from './lib/access';
import { GATED_PAGES } from './lib/areas';
import { actionText } from './lib/audit';
import { problemResponse, renderApp } from './test/render';

const menu = () => screen.findByRole('navigation', { name: 'Main' });
const EVENTS = '/api/v1/audit-events';

describe('audit trail', () => {
  it('says when, who, what and to what, newest first', async () => {
    renderApp('/audit', { user: 'auditor.west' });
    const table = await screen.findByRole('region', { name: 'Audit trail table' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(6);
    expect(rows[0]).toHaveTextContent('Dec 2 10:00:00');
    expect(rows[0]).toHaveTextContent('Pat Lindqvist');
    expect(rows[0]).toHaveTextContent('Created a connection');
    expect(rows[0]).toHaveTextContent('Connection Weekly TLS scan');
    expect(rows[2]).toHaveTextContent('By itself (worker:import)');
    expect(rows[2]).toHaveTextContent('Accepted: 12, Rejected: 1');
    expect(rows[3]).toHaveTextContent('Exception exc-000001 for fnd-000003');
    // An exception that simply ran out is an event of its own, and COVE did it.
    expect(rows[4]).toHaveTextContent('An exception ran out');
    expect(rows[4]).toHaveTextContent('Exception exc-000002 for fnd-000004');
    expect(rows[5]).toHaveTextContent('Asked to retire the active policy version');
    expect(rows[5]).toHaveTextContent('Policy version Example policy, version 1');
  });

  it('filters by person, kind and whole days', async () => {
    const { user, calls } = renderApp('/audit?since=2026-12-01&until=2026-12-01', { user: 'auditor.west' });
    expect(await screen.findByText('imp-000042', { exact: false })).toBeVisible();
    expect(screen.queryByText('Created a connection')).not.toBeInTheDocument();
    const sent = calls(EVENTS).at(-1)?.url.searchParams;
    expect(sent?.get('from')).toBe('2026-12-01T00:00:00.000Z');
    expect(sent?.get('to')).toBe('2026-12-02T00:00:00.000Z');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Kind of action' }), 'Findings, policies and matching');
    await waitFor(() => expect(screen.queryByText('imp-000042', { exact: false })).not.toBeInTheDocument());
    expect(await screen.findByText('Approved an exception')).toBeVisible();
    await user.type(screen.getByRole('searchbox', { name: 'Who' }), 'nobody');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('No events match these filters')).toBeVisible();
  });

  it('loads the next page', async () => {
    const { user } = renderApp('/audit', { user: 'auditor.west', pageSize: 3 });
    expect(await screen.findByText('Created a connection')).toBeVisible();
    expect(screen.queryByText('Approved an exception')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await screen.findByText('Approved an exception')).toBeVisible();
  });

  it('is not asked for by a role that may not read it, and says who may', async () => {
    const { calls } = renderApp('/audit', { user: 'viewer.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.getByText(/needs the role platform administrator or auditor/)).toBeVisible();
    expect(calls(EVENTS)).toHaveLength(0);
    expect(within(await menu()).queryByRole('link', { name: 'Audit trail' })).not.toBeInTheDocument();
  });

  it('shows an action nobody has worded yet instead of dropping it', () => {
    expect(actionText('something.newlyAdded')).toBe('Newly added something');
  });
});

describe('people and roles', () => {
  it('lists accounts, what COVE does not know, and what each role can do', async () => {
    renderApp('/people', { user: 'admin.both' });
    const accounts = await screen.findByRole('region', { name: 'Accounts table' });
    const row = within(accounts).getByRole('row', { name: /Avery Lindqvist/ });
    expect(row).toHaveTextContent('Analyst');
    expect(row).toHaveTextContent('Open source records, Create and download reports');
    expect(row).toHaveTextContent(/Dec 2(, 2026)? 09:00:00/);
    expect(within(accounts).getByRole('row', { name: /Casey Ito/ })).toHaveTextContent('Not recorded');
    expect(within(accounts).queryByText('Tomas Adeyemi')).not.toBeInTheDocument();
    expect(screen.getByText(/A group shows only its name/)).toBeVisible();
    expect(screen.getByText('idp|group-member')).toBeVisible();
    const rules = await screen.findByRole('region', { name: 'Roles table' });
    expect(within(rules).getAllByText('Yes').length).toBeGreaterThan(0);
  });

  it('gives a role without the list the rules, folded, and does not ask for the list', async () => {
    const { user, calls } = renderApp('/people', { user: 'viewer.west' });
    await user.click(await screen.findByText('What each role can do'));
    expect(await screen.findByText(/With several roles, you can do what any one of them allows/)).toBeVisible();
    expect(screen.queryByText('Not included in your role')).not.toBeInTheDocument();
    expect(calls('/api/v1/access/people')).toHaveLength(0);
  });

  it.each(['/people', '/reports'])('refuses %s once to a role that may not open it', async (path) => {
    renderApp(path, { user: 'helpdesk.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.getAllByText(/An instance administrator can change roles/)).toHaveLength(1);
    expect(screen.queryByRole('heading', { level: 2 })).not.toBeInTheDocument();
  });

  it('gives pages that the same roles open one line', async () => {
    renderApp('/people', { user: 'viewer.west' });
    const hidden = await screen.findByRole('region', { name: 'Pages you do not see' });
    expect(hidden).toHaveTextContent(
      'Unplaced traffic are for the roles analyst, service owner, data steward, reviewer or auditor.',
    );
    expect(within(hidden).getAllByText(/service owner, data steward, reviewer or auditor/)).toHaveLength(1);
  });

  it('shows the sentences the server writes for every permission', async () => {
    const server = readFileSync('../Cove.Api/Auth/Access.cs', 'utf8');
    const written = [...server.matchAll(/^\s+\(\w+, "([^"]+)"\),$/gm)].map(([, text]) => text);
    expect(written).toHaveLength(PERMISSIONS.length);
    renderApp('/people', { user: 'admin.both' });
    const rules = await screen.findByRole('region', { name: 'Roles table' });
    const shown = within(rules).getAllByRole('rowheader').map((cell) => cell.textContent);
    expect(shown).toEqual(written);
  });

  // The help desk cannot open this page; words.test.tsx checks its menu.
  const readers = USERS.filter((account) => can(account, 'aggregates.read')).map(({ user }) => user);
  it.each(readers)('names exactly the pages missing from the menu of %s', async (user) => {
    renderApp('/people', { user });
    await screen.findByRole('region', { name: 'Roles table' });
    // The section is only there when a page is missing: nothing to say to someone who sees every page.
    const hidden = screen.queryByRole('region', { name: 'Pages you do not see' });
    const nav = await menu();
    let missing = 0;
    for (const { name } of GATED_PAGES) {
      const inMenu = within(nav).queryByRole('link', { name }) !== null;
      if (!inMenu) missing += 1;
      expect(hidden !== null && within(hidden).queryByText(name) !== null, name).toBe(!inMenu);
    }
    expect(hidden !== null).toBe(missing > 0);
  });
});

describe('hidden is not nothing', () => {
  it('says that gaps are hidden for an executive, and shows them to an analyst', async () => {
    renderApp('/inventory/systems', { user: 'viewer.west' });
    const table = await screen.findByRole('region', { name: 'Systems table' });
    expect(within(table).queryByText('Nothing')).not.toBeInTheDocument();
    expect(within(table).queryByRole('columnheader', { name: /Evidence|What is missing/ })).not.toBeInTheDocument();
    expect(screen.getAllByText('Not included in your role')).toHaveLength(1);
    expect(screen.getByText(/^This list leaves out the evidence on each system and what is missing\./)).toBeVisible();
  });

  it('keeps "Nothing" for a reader who sees the real gaps', async () => {
    renderApp('/inventory/systems');
    const table = await screen.findByRole('region', { name: 'Systems table' });
    expect(within(table).getAllByText('Nothing').length).toBeGreaterThan(0);
    expect(screen.queryByText('Not included in your role')).not.toBeInTheDocument();
  });

  it('says that scanner results are left out', async () => {
    renderApp('/inventory/endpoints', { user: 'viewer.west' });
    expect(await screen.findByText(/^This list leaves out the machines and the single scan results\. Analysts, .* can see that\./)).toBeVisible();
  });
});

describe('certificate alerts', () => {
  it('tells an analyst who can add one instead of asking for one', async () => {
    renderApp('/certificates');
    expect(await screen.findByText(/No alerts set\. .* A data steward can add one\./)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Add alert' })).not.toBeInTheDocument();
  });

  it('still offers the form to a data steward', async () => {
    renderApp('/certificates', { user: 'steward.west' });
    expect(await screen.findByRole('button', { name: 'Add alert' })).toBeVisible();
    expect(screen.queryByText(/needs the role/)).not.toBeInTheDocument();
  });
});

describe('compare sites', () => {
  it('asks each site for its own figures and adds nothing up', async () => {
    const { calls } = renderApp('/sites', { user: 'analyst.both' });
    const table = await screen.findByRole('table', { name: 'All your sites' });
    await waitFor(() => expect(within(table).queryByText('Loading…')).not.toBeInTheDocument());
    const [, west, east, ...rest] = within(table).getAllByRole('row');
    expect(rest).toHaveLength(0);
    expect(west).toHaveTextContent('3 of 5');
    expect(east).toHaveTextContent('Not known');
    for (const path of ['/api/v1/capability', '/api/v1/readiness'])
      expect(calls(path).map(({ request }) => request.headers.get('X-Cove-Site'))).toEqual(['west', 'east']);
    expect(west).toHaveTextContent('6 of 10');
    expect(screen.getByText(/Nothing is added across sites/)).toBeInTheDocument();
    expect(within(await menu()).getByRole('link', { name: 'Compare sites' })).toBeInTheDocument();
  });

  it('keeps a failed figure apart from an empty one', async () => {
    renderApp('/sites', {
      user: 'analyst.both',
      override: (request, { pathname }) =>
        pathname === '/api/v1/readiness' && request.headers.get('X-Cove-Site') === 'east'
          ? problemResponse(503, 'unavailable')
          : undefined,
    });
    expect((await screen.findAllByText(/Could not be loaded/))[0]).toBeVisible();
    expect(await screen.findByText('6 of 10')).toBeVisible();
  });

  it('is not in the menu of someone with one site', async () => {
    renderApp('/');
    expect(within(await menu()).queryByRole('link', { name: 'Compare sites' })).not.toBeInTheDocument();
  });
});
