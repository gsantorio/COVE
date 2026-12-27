import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { createMock } from '../mock/handler.ts';
import type { Schemas } from './api/client';
import { peopleWith, rolesWith } from './lib/access';
import { renderApp, whole } from './test/render';

const refusal = async () => (await screen.findAllByRole('alert'))[0];

describe('the four names', () => {
  it.each([
    ['Rules', '/readiness'],
    ['Unplaced traffic', '/matching'],
    ['Suppliers', '/boms'],
    ['Compare sites', '/sites'],
  ])('calls the page %s in the menu, at the address it always had', async (name, path) => {
    renderApp('/?site=west', { user: 'analyst.both' });
    const menu = await screen.findByRole('navigation', { name: 'Main' });
    const link = within(menu).getByRole('link', { name, hidden: true });
    expect(link.getAttribute('href')).toMatch(new RegExp(`^${path}\\?`));
  });

  it.each([
    ['Rules', '/readiness'],
    ['Rules', '/readiness/evaluate'],
    ['Rules', '/readiness/snapshots'],
    ['Unplaced traffic', '/matching'],
    ['Inventory', '/inventory/exclusions'],
    ['Inventory', '/inventory/merges'],
    ['Suppliers', '/boms'],
    ['Suppliers', '/boms/suppliers'],
    ['Suppliers', '/boms/upload'],
  ])('puts %s at the top of %s', async (name, path) => {
    renderApp(`${path}?site=west`);
    expect(await screen.findByRole('heading', { level: 1, name })).toBeVisible();
    await waitFor(() => expect(document.title).toBe(`${name} · COVE`));
  });
});

describe('the menu', () => {
  it('gives every entry an icon of its own', async () => {
    // Between them these three see every entry there is.
    const icons = new Map<string, string>();
    for (const user of ['analyst.both', 'auditor.west', 'admin.both']) {
      renderApp('/?site=west', { user });
      const menu = await screen.findByRole('navigation', { name: 'Main' });
      for (const link of within(menu).getAllByRole('link', { hidden: true }))
        icons.set(link.textContent, link.querySelector('svg')?.innerHTML ?? '');
      cleanup();
    }
    expect([...icons.keys()]).toEqual(expect.arrayContaining(['Audit trail', 'Dependencies', 'Unplaced traffic']));
    // The page of the rules by its other name, for a role that sees only its snapshots.
    expect(icons.get('Snapshots')).toBe(icons.get('Rules'));
    icons.delete('Snapshots');
    expect(icons.size).toBe(18);
    expect(new Set(icons.values()).size).toBe(icons.size);
    expect([...icons.values()]).not.toContain('');
  });
});

describe('a page the role may not open', () => {
  it('names the page and the roles that can, and sends no administrator to an administrator', async () => {
    renderApp('/plan', { user: 'admin.both' });
    const alert = await refusal();
    expect(alert).toHaveTextContent('Not included in your role');
    expect(alert).toHaveTextContent(
      'Your role cannot open the plan. Executive viewers, analysts and four other roles can.',
    );
    expect(alert).not.toHaveTextContent(/platform administrator/i);
  });

  it('tells everyone else who can change that', async () => {
    renderApp('/findings', { user: 'viewer.west' });
    expect(await refusal()).toHaveTextContent(
      'Your role cannot open the findings. Analysts, service owners and three other roles can. An instance administrator can change roles.',
    );
  });

  it('speaks of the site, not of the page, when the site is what is closed', async () => {
    renderApp('/plan?site=east', { user: 'viewer.west' });
    const alert = await refusal();
    expect(alert).toHaveTextContent('Your role cannot open site "east".');
    expect(alert).not.toHaveTextContent('the plan');
  });

  it('lets an operator upload what the operator may not read', async () => {
    renderApp('/boms?site=west', { user: 'operator.both' });
    expect(await refusal()).toHaveTextContent('Your role cannot open the suppliers.');
    cleanup();
    renderApp('/boms/upload?site=west', { user: 'operator.both' });
    await waitFor(() => expect(document.querySelector('input[type="file"]')).toBeInTheDocument());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('speaks of roles when the person has more than one', async () => {
    const mock = createMock({ user: 'viewer.west' });
    const me = (await (await mock.handle(new Request('http://localhost/api/v1/me'))).json()) as Schemas['Me'];
    renderApp('/findings?site=west', {
      user: 'viewer.west',
      override: (_, { pathname }) =>
        ['/api/v1/me', '/auth/session'].includes(pathname)
          ? Response.json({ ...me, roles: ['executiveViewer', 'helpDesk'] })
          : undefined,
    });
    expect(await refusal()).toHaveTextContent('Your roles cannot open the findings.');
  });

  it('names up to three kinds of people and counts the rest', () => {
    expect(peopleWith(['auditor'])).toBe('Auditors');
    expect(peopleWith(rolesWith('audit.read'))).toBe('Platform administrators and auditors');
    expect(peopleWith(['analyst', 'reviewer', 'helpDesk'])).toBe('Analysts, reviewers and help desk staff');
    expect(peopleWith(rolesWith('findings.read'))).toBe('Analysts, service owners and three other roles');
  });
});

describe('a closed page', () => {
  it.each([
    ['/services', 'helpdesk.west'],
    ['/inventory/systems', 'helpdesk.west'],
    ['/findings', 'viewer.west'],
    ['/work', 'viewer.west'],
    ['/exceptions', 'viewer.west'],
    ['/dependencies', 'viewer.west'],
    ['/dependencies/facts', 'admin.both'],
    ['/matching', 'viewer.west'],
    ['/boms', 'viewer.west'],
  ])('%s is its title and one refusal for %s, and asks for nothing', async (path, user) => {
    const { requests } = renderApp(`${path}?site=west`, { user });
    expect(await refusal()).toHaveTextContent('Not included in your role');
    const main = within(screen.getByRole('main'));
    expect(main.getAllByRole('alert')).toHaveLength(1);
    expect(main.getAllByRole('heading')).toHaveLength(1);
    for (const role of ['combobox', 'searchbox', 'button', 'navigation'])
      expect(main.queryByRole(role)).not.toBeInTheDocument();
    expect(main.queryByRole('status')).not.toBeInTheDocument();
    expect(requests.map(({ url }) => new URL(url).pathname)).not.toContain(`/api/v1${path}`);
  });

  it('keeps the filters of the list of connections away from who may not read it', async () => {
    const { calls } = renderApp('/observations?site=west', { user: 'viewer.west' });
    expect(await refusal()).toHaveTextContent('Your role cannot open the traffic.');
    expect(screen.queryByLabelText('Protection')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pause live refresh' })).not.toBeInTheDocument();
    expect(calls('/api/v1/observations')).toEqual([]);
  });

  it('refuses one view of Inventory and leaves the others within reach', async () => {
    renderApp('/inventory/assets?site=west', { user: 'viewer.west' });
    expect(await refusal()).toHaveTextContent('Your role cannot open the machines. Analysts, service owners and three');
    expect(screen.getByRole('link', { name: 'Server addresses' })).toBeVisible();
    expect(screen.queryByRole('searchbox')).not.toBeInTheDocument();
  });
});

describe('Systems for a role that sees less', () => {
  it('shows the help desk its certificates and test times, asks for no coverage, and claims no missing owner', async () => {
    const { calls } = renderApp('/systems?site=west', { user: 'helpdesk.west' });
    const cell = (await screen.findByText(whole('hr-portal.example.test:443'), { selector: 'li *' })).closest('li');
    expect(cell).toHaveTextContent(/Last checked \(UTC\) Dec 1(, 20\d\d)? 04:12:30/);
    expect(document.body).not.toHaveTextContent(/No owner on record|Not in your role|Other machines/);
    expect(calls('/api/v1/coverage')).toEqual([]);
    expect(calls('/api/v1/certificates').length).toBeGreaterThan(0);
  });

  it('says when an address was checked in short, and Never where it was not', async () => {
    renderApp('/systems?site=west');
    expect((await screen.findAllByText(/Last checked \(UTC\) Dec 1(, 20\d\d)? 04:12:30$/)).length).toBeGreaterThan(0);
    expect(screen.getByText(whole('benefits-west.example.test:443')).closest('li')).toHaveTextContent(
      /^benefits-west\.example\.test:443Never checked/,
    );
    expect(screen.getByText('1 not tested')).toBeVisible();
  });
});

describe('the evidence of a connection', () => {
  it('speaks the words of the row it was opened from', async () => {
    const { user } = renderApp('/observations?site=west');
    const [row] = (await screen.findAllByText('Encrypted, method not read', { selector: 'td *' })).map((element) =>
      element.closest('tr'),
    );
    await user.click(within(row as HTMLElement).getByRole('button'));
    const panel = await screen.findByRole('dialog', { name: 'Evidence' });
    await within(panel).findByText('Encrypted, method not read');
    expect(panel.querySelector('.badge')?.parentElement).not.toHaveTextContent(/Unknown/);
    for (const term of ['Reported by', 'Seen', 'Received', 'Program', 'Path step', 'Machine', 'Server address'])
      expect(within(panel).getByText(term, { selector: 'dt' })).toBeVisible();
    expect(panel).not.toHaveTextContent(/Import source|Collected|ingested|Client process|Rationale|Raw ID|endpoint/i);
  });
});

describe('one word for one thing', () => {
  it('calls the records of Inventory server addresses and machines', async () => {
    renderApp('/inventory/endpoints?site=west');
    const table = await screen.findByRole('region', { name: 'Server addresses table' });
    expect(within(table).getAllByRole('columnheader').map(({ textContent }) => textContent)).toEqual([
      ...['Server address', 'Quantum-safe key exchange', 'Methods offered', 'Service', 'Machine', 'Why'],
      'Scan results (UTC)',
    ]);
    expect(screen.getByText('5 server addresses')).toBeVisible();
    expect(screen.getByRole('main')).not.toHaveTextContent(/endpoint|asset|post-quantum/i);
  });

  it('sends an empty inventory to a platform administrator, with no link to a closed page', async () => {
    renderApp('/inventory/assets?site=west', {
      override: (_, { pathname }) => (pathname === '/api/v1/assets' ? Response.json({ items: [], total: 0 }) : undefined),
    });
    const notice = (await screen.findByText('No machines yet')).closest('.notice') as HTMLElement;
    expect(notice).toHaveTextContent(
      'Ask a platform administrator to connect ServiceNow CMDB or upload a COVE template.',
    );
    expect(within(notice).queryByRole('link')).not.toBeInTheDocument();
  });

  it('says on a Systems row that the key exchange is quantum-safe, and how that was found inside the row', async () => {
    renderApp('/systems?site=west');
    const name = await screen.findByText('Payroll', { selector: 'summary *' });
    const row = name.closest('details') as HTMLDetailsElement;
    const badge = row.querySelector('summary .badge-good');
    // The certificate of the same server is not, so the badge names what it speaks of.
    expect(badge?.textContent).toBe('Quantum-safe key exchange');
    expect(row).toHaveTextContent('Accepted a test connection with X25519MLKEM768');
    const address = screen.getByText(whole('hr-portal.example.test:22'), { selector: 'li *' });
    const ssh = address.closest('details');
    // A long address may wrap after a dot or before its port, and copies without added characters.
    expect(address.innerHTML).toContain('hr-portal.</span><wbr>example.<wbr>test<wbr>:22');
    expect(ssh).toHaveTextContent('Offers sntrup761x25519-sha512@openssh.com');
    expect(ssh).toHaveTextContent('The test only read the server’s list.');
    expect(document.body).not.toHaveTextContent(/Accepts quantum-safe|Offers quantum-safe/);
    expect(screen.queryByText(/What “accepts”/)).not.toBeInTheDocument();
  });

  it('asks to place traffic in one sentence', async () => {
    renderApp('/matching?site=west');
    expect(
      await screen.findByText('The system this traffic belongs to is not known. Choose it here.'),
    ).toBeVisible();
  });

  it('counts connections that ask the same thing as one group', async () => {
    const { items } = (await (
      await createMock({ user: 'analyst.west' }).handle(new Request('http://localhost/api/v1/matches'))
    ).json()) as { items: Schemas['MatchCandidate'][] };
    const [first, second] = items;
    if (!first || !second) throw new Error('the sample has two questions');
    renderApp('/matching?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/matches'
          ? Response.json({ items: [first, { ...first, id: crypto.randomUUID() }, second], total: 3 })
          : undefined,
    });
    expect(
      await screen.findByText('Shown as 2 groups: one answer covers all connections that ask the same thing.'),
    ).toBeVisible();
    expect(screen.getByText('2 connections ask this')).toBeVisible();
    expect(screen.getAllByRole('article')).toHaveLength(2);
  });

  it('says that nothing is checked when no rule is active, and where to go', async () => {
    renderApp('/findings?site=east', { user: 'analyst.east' });
    expect(await screen.findByText('No rules are active, so nothing is checked against a deadline.')).toBeVisible();
    expect(screen.getByRole('link', { name: 'See what is not quantum-safe' }).getAttribute('href')).toMatch(
      // The page's dates may or may not be in the address yet.
      /^\/systems\?site=east&(from=[^&]+&to=[^&]+&)?state=unsafe$/,
    );
    expect(screen.getByRole('link', { name: 'See the rules' }).getAttribute('href')).toMatch(/^\/readiness\?/);
  });

  it('does not say so when a rule is active and simply met', async () => {
    renderApp('/findings?site=west', {
      override: (_, { pathname }) =>
        pathname === '/api/v1/findings' ? Response.json({ items: [], total: 0 }) : undefined,
    });
    expect(await screen.findByText(/A finding opens when a check shows that an active rule/)).toBeVisible();
    expect(screen.queryByText(/No rules are active/)).not.toBeInTheDocument();
  });

  it('shows the title of a finding as the thing that must be true', async () => {
    renderApp('/findings?site=west');
    expect(await screen.findByText(/Payroll clients must use quantum-safe key exchange/)).toBeVisible();
  });

  it('does not list the order of the priority factors by their code names', async () => {
    renderApp('/findings/fnd-000001?site=west');
    await screen.findByText('Priority factors');
    expect(document.body).not.toHaveTextContent(/Considered in this order|highValue/);
  });

  it('explains a missing priority input only where one is missing', async () => {
    const path = '/api/v1/findings/fnd-000001';
    const body = (await (
      await createMock({ user: 'analyst.west' }).handle(new Request(`http://localhost${path}`))
    ).json()) as Schemas['FindingDetail'];
    const { priority } = body.summary;
    const show = async (missing: boolean) => {
      const factors = priority.factors.map((factor) => ({ ...factor, value: missing ? null : 'yes', missing }));
      const answer = { ...body, summary: { ...body.summary, priority: { ...priority, factors } } };
      const { user } = renderApp('/findings/fnd-000001?site=west', {
        override: (_, { pathname }) => (pathname === path ? Response.json(answer) : undefined),
      });
      await user.click(await screen.findByText('Priority factors'));
    };
    await show(true);
    expect(screen.getByText('A missing input counts last and is never guessed.')).toBeVisible();
    cleanup();
    await show(false);
    expect(screen.queryByText(/missing input/i)).not.toBeInTheDocument();
  });

  it('says where the clock setting is', async () => {
    renderApp('/about#glossary');
    // The text is in the page a moment before it can be seen.
    await waitFor(() => expect(screen.getByText(/under your name, at the top right/)).toBeVisible());
  });
});

describe('the sign-in page', () => {
  it('says what COVE is for, and folds nothing away', async () => {
    const account = { roles: ['analyst'], sites: ['west'] };
    const users = [
      { ...account, user: 'demo:all', displayName: 'Full access (demo)' },
      { ...account, user: 'analyst.west', displayName: 'Avery Lindqvist' },
    ];
    renderApp('/', {
      user: null,
      override: (_, { pathname }) =>
        pathname === '/auth/demo/users' ? Response.json({ synthetic: true, users }) : undefined,
    });
    expect(
      await screen.findByText('See which systems are ready for quantum computers, and what to fix first.'),
    ).toBeVisible();
    expect(await screen.findByRole('button', { name: 'Sign in as Full access (demo)' })).toBeVisible();
    const list = screen.getByRole('region', { name: /^Or sign in as one role/ });
    expect(within(list).getByRole('button', { name: 'Sign in as Avery Lindqvist' })).toBeVisible();
    expect(document.querySelector('details')).toBeNull();
  });
});
