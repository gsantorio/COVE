import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createMock } from '../mock/handler.ts';
import { setAppearance } from './lib/appearance';
import { formatDay, formatWhen, whenHeading } from './lib/format';
import { PAYROLL_PATH, renderApp } from './test/render';

beforeEach(() => {
  // Only the date: a test must not change its meaning on 1 January.
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-24T12:00:00Z') });
});
afterEach(() => {
  setAppearance({ time: 'utc' });
  vi.useRealTimers();
});

describe('an instant in a table', () => {
  it('leaves out the year while it is this one, and never the time', () => {
    expect(formatWhen('2026-12-24T22:15:41.417Z')).toBe('Dec 24 22:15:41');
    expect(formatWhen('2026-03-05T04:00:00Z')).toBe('Mar 5 04:00:00');
    expect(formatWhen('2025-12-24T22:15:41Z')).toBe('Dec 24, 2025 22:15:41');
    expect(formatWhen('2027-01-01T00:00:00Z')).toBe('Jan 1, 2027 00:00:00');
    expect(whenHeading()).toBe('When (UTC)');
  });

  it('follows the reader’s own clock, the year included', () => {
    // The tests run in New York.
    setAppearance({ time: 'local' });
    expect(formatWhen('2026-12-24T22:15:41Z')).toBe('Dec 24 17:15:41');
    expect(formatWhen('2027-01-01T03:00:00Z')).toBe('Dec 31 22:00:00');
    expect(formatWhen('2026-01-01T03:00:00Z')).toBe('Dec 31, 2025 22:00:00');
    expect(whenHeading('Expires')).toBe('Expires (local time)');
  });

  it('leaves out the midnight that starts or ends a period, and no other time', () => {
    expect(formatDay('2026-07-01T00:00:00Z')).toBe('Jul 1');
    expect(formatDay('2026-07-01T00:00:01Z')).toBe('Jul 1 00:00:01');
    expect(formatDay(null)).toBe('—');
  });

  it('shows what is missing or not a time as it is', () => {
    expect(formatWhen(null)).toBe('—');
    expect(formatWhen('soon')).toBe('soon');
  });
});

describe('the list of connections', () => {
  it('names the clock once, in the heading', async () => {
    renderApp('/observations?site=west');
    const table = within(await screen.findByRole('region', { name: 'Connections table' }));
    expect(table.getByRole('columnheader', { name: 'When (UTC)' })).toBeInTheDocument();
    expect(table.getByRole('button', { name: /^Open evidence for ?Dec 1 17:03:55$/ })).toBeVisible();
    expect(table.queryByText(/\d UTC$/)).not.toBeInTheDocument();
  });

  it('is the same table on a phone: a named heading and a cell for every fact', async () => {
    renderApp('/observations?site=west');
    const table = within(await screen.findByRole('region', { name: 'Connections table' })).getByRole('table');
    // The block layout takes a table's own meaning away in some browsers, so the roles have to be written out.
    for (const element of [table, ...table.querySelectorAll('thead, tbody, tr, th, td')])
      expect(element).toHaveAttribute('role');
    const headings = within(table).getAllByRole('columnheader');
    expect(headings.map((heading) => heading.textContent)).toEqual([
      'When (UTC)',
      'From',
      'To',
      'Protection',
      'Reported by',
    ]);
    const row = screen
      .getByRole('button', { name: /^Open evidence for ?Dec 1 14:41:27$/ })
      .closest('tr') as HTMLElement;
    const cells = within(row).getAllByRole('cell');
    expect(cells).toHaveLength(headings.length);
    const [, from, to, protection, by] = cells;
    expect(from).toHaveTextContent('batch-pay-01 java.exe');
    expect(to).toHaveTextContent('payroll.example.test:443');
    expect(protection).toHaveTextContent('Not quantum-safe');
    expect(protection).toHaveTextContent('TLS 1.3 · X25519');
    expect(by).toHaveTextContent('Cipherazzi Publisher');
  });

  it('keeps the rare filters in the side panel and gives the focus back', async () => {
    const { user, url } = renderApp('/observations?site=west');
    const button = await screen.findByRole('button', { name: 'More filters' });
    await user.click(button);
    const panel = screen.getByRole('dialog', { name: 'More filters' });
    await user.type(within(panel).getByLabelText(/^Program/), 'java.exe');
    await user.click(within(panel).getByRole('button', { name: 'Apply' }));
    expect(url().params.get('process')).toBe('java.exe');
    expect(panel).not.toBeInTheDocument();
    expect(button).toHaveFocus();
    expect(screen.getByText('Program: java.exe')).toBeVisible();
    // The page says "server address" and nowhere "endpoint", its filters included.
    await user.click(button);
    const completion = screen.getByLabelText('Completion');
    expect(completion).not.toHaveTextContent(/endpoint/i);
    await user.selectOptions(completion, 'endpointConfirmed');
    await user.click(screen.getByRole('button', { name: 'Apply' }));
    expect(screen.getByText(/^Completion: Confirmed by the computer or server/)).toBeVisible();
  });
});

it('lists only the connections that need attention, and the way to the others for who may see them', async () => {
  const fresh = {
    code: 'west-flow',
    name: 'Delivers well',
    status: 'fresh',
    lastSuccessfulRunAt: '2026-12-02T08:00:00Z',
    verification: 'live',
  };
  const sources = [fresh, { ...fresh, code: 'west-dns', name: 'Name server log', status: 'failed' }];
  // The page of a service. Every reader is answered with the first reader's page: the test is about the link.
  let page: { freshness: object } | undefined;
  const show = async (user: string) => {
    const { mock } = renderApp(PAYROLL_PATH, {
      user,
      override: async (request, url) => {
        if (url.pathname !== `/api/v1${PAYROLL_PATH}`) return mock.handle(request);
        page ??= (await (await mock.handle(request)).json()) as { freshness: object };
        return Response.json({ ...page, freshness: { ...page.freshness, sources } });
      },
    });
    return within(await screen.findByRole('region', { name: 'Evidence freshness' }));
  };

  const banner = await show('operator.both');
  expect(banner.getByText('1 of 2 connections needs attention')).toBeVisible();
  const items = within(banner.getByRole('list', { name: 'Connections that need attention' })).getAllByRole('listitem');
  expect(items).toHaveLength(1);
  expect(items[0]).toHaveTextContent('Failing');
  expect(items[0]).toHaveTextContent('Name server log');
  expect(banner.queryByText('Delivers well')).not.toBeInTheDocument();
  expect(banner.getByRole('link', { name: 'See every connection' })).toHaveAttribute(
    'href',
    expect.stringMatching(/^\/integrations/),
  );

  cleanup();
  const without = await show('analyst.both');
  expect(without.getByText('Name server log')).toBeVisible();
  expect(without.queryByRole('link', { name: 'See every connection' })).not.toBeInTheDocument();
});

it('shows the guidance on the page while there is no policy, and ends the page with its sources', async () => {
  const { user } = renderApp('/readiness?site=west', {
    user: 'steward.west',
    override: (request, url) =>
      request.method === 'GET' && url.pathname === '/api/v1/policies' ? Response.json({ items: [] }) : undefined,
  });
  const guidance = within(await screen.findByRole('region', { name: 'Start from published guidance' }));
  expect(screen.queryByRole('button', { name: 'Start from published guidance' })).not.toBeInTheDocument();
  const sources = (await guidance.findByText('Sources and what they say')).closest('details') as HTMLElement;
  expect(guidance.getAllByRole('button', { name: 'Save as a draft' }).length).toBeGreaterThan(0);
  expect(screen.getByRole('button', { name: 'Draft a policy version' })).toBeVisible();
  // The fold-out only explains: nothing to read or press comes after it.
  const after = [...screen.getByRole('main').querySelectorAll('button, a, input, h2, h3, p')].filter(
    (element) =>
      !sources.contains(element) && sources.compareDocumentPosition(element) & Node.DOCUMENT_POSITION_FOLLOWING,
  );
  expect(after).toEqual([]);
  await user.click(screen.getByRole('button', { name: 'Draft a policy version' }));
  expect(screen.getByRole('dialog', { name: 'Draft a policy version' })).toBeVisible();
});

it('shows the first ten scanned servers that inventory does not hold, and all of them on request', async () => {
  const items = Array.from({ length: 12 }, (_, index) => ({
    address: `192.0.2.${index + 1}`,
    hostname: null,
    ports: [443],
    lastTestedAt: '2026-12-02T08:00:00Z',
  }));
  // The notice names single servers inside a page for operators, so it takes an account that is analyst and operator.
  // No sample account is both: the analyst is given the second role, and an operator's answers about connections.
  const operator = createMock({ user: 'operator.both' });
  const { mock, user } = renderApp('/integrations?site=west&source=relay', {
    user: 'analyst.both',
    override: async (request, url) => {
      if (url.pathname === '/api/v1/scan-results/not-in-inventory')
        return Response.json({ total: items.length, items });
      if (url.pathname === '/api/v1/me' || url.pathname === '/auth/session') {
        const me = (await (await mock.handle(request)).json()) as { roles: string[] };
        return Response.json({ ...me, roles: [...me.roles, 'integrationOperator'] });
      }
      if (!/^\/api\/v1\/(connectors|divers|imports)(\/|$)/.test(url.pathname)) return mock.handle(request);
      const answer = await operator.handle(request);
      if (request.method !== 'GET' || !/^\/api\/v1\/connectors(\/relay)?$/.test(url.pathname)) return answer;
      return Response.json(JSON.parse((await answer.text()).replaceAll('"adapterKind":"', '"adapterKind":"tenable.')));
    },
  });
  const panel = within(await screen.findByRole('dialog'));
  expect(await panel.findByText('12 scanned servers not in inventory')).toBeVisible();
  expect(panel.getAllByText(/^192\.0\.2\./)).toHaveLength(10);
  await user.click(panel.getByRole('button', { name: 'Show all 12' }));
  expect(panel.getAllByText(/^192\.0\.2\./)).toHaveLength(12);
  expect(panel.queryByRole('button', { name: 'Show all 12' })).not.toBeInTheDocument();
});

describe('a form that opens in the side panel', () => {
  it('marks what is missing, sends the form, and gives the focus back', async () => {
    const { user, calls } = renderApp('/integrations?site=west', { user: 'admin.both' });
    const button = await screen.findByRole('button', { name: 'Advanced setup' });
    expect(screen.queryByRole('form', { name: 'Register a connection' })).not.toBeInTheDocument();
    await user.click(button);
    const panel = screen.getByRole('dialog', { name: 'Advanced setup' });
    const form = within(await within(panel).findByRole('form', { name: 'Register a connection' }));
    const submit = form.getByRole('button', { name: 'Register connection' });
    expect([...panel.querySelectorAll('.btn-primary')]).toEqual([submit]);

    await user.click(submit);
    const code = form.getByLabelText('Code');
    expect(code).toHaveAttribute('aria-invalid', 'true');
    expect(code).toHaveFocus();
    expect(code).toHaveAccessibleDescription('Fill this in.');

    await user.type(code, 'facts-3');
    await user.type(form.getByLabelText('Name'), 'More templates');
    await user.selectOptions(form.getByLabelText('Kind of connection'), 'cove.facts');
    await user.click(submit);
    expect(await within(panel).findByText(/^Registered More templates/)).toBeVisible();
    const sent = calls('/api/v1/connectors').filter(({ request }) => request.method === 'POST');
    expect(await sent[0]?.request.clone().json()).toMatchObject({ code: 'facts-3', adapterKind: 'cove.facts' });

    await user.keyboard('{Escape}');
    expect(panel).not.toBeInTheDocument();
    expect(button).toHaveFocus();
    // What was said about the last one is gone when the form is opened for the next.
    await user.click(button);
    expect(screen.queryByText(/^Registered More templates/)).not.toBeInTheDocument();
  });

  it('closes by itself when the page behind it shows the result', async () => {
    const { user } = renderApp('/inventory/exposure?site=west', { user: 'steward.west' });
    await user.click(await screen.findByRole('button', { name: 'Set the threat date' }));
    const form = within(screen.getByRole('form', { name: 'Threat date' }));
    await user.type(form.getByLabelText('Year or date'), '2035');
    await user.click(form.getByRole('button', { name: 'Save the threat date' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByText('Assumed threat date: 2035')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Change the threat date' })).toHaveFocus();
  });

  it('takes the place of its button inside a panel that is already open', async () => {
    const { user } = renderApp('/integrations?site=west&source=relay', { user: 'operator.both' });
    const panel = within(await screen.findByRole('dialog'));
    await user.click(panel.getByRole('button', { name: 'Change this connection' }));
    expect(panel.getByRole('heading', { name: 'Change this connection' })).toHaveFocus();
    expect(screen.getAllByRole('dialog')).toHaveLength(1);
    await user.click(panel.getByRole('button', { name: 'Close: Change this connection' }));
    expect(panel.getByRole('button', { name: 'Change this connection' })).toHaveFocus();

    // Escape closes the innermost thing first: the form, and only then the panel around it.
    await user.click(panel.getByRole('button', { name: 'Change this connection' }));
    await user.click(panel.getByRole('textbox', { name: /^Evidence limit/ }));
    await user.keyboard('{Escape}');
    expect(panel.queryByRole('form', { name: 'Change this connection' })).not.toBeInTheDocument();
    expect(panel.getByRole('button', { name: 'Change this connection' })).toHaveFocus();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

it('shows the newest five deliveries and every one on request', async () => {
  const items = Array.from({ length: 7 }, (_, index) => ({
    id: `imp-00090${index}`,
    mode: 'commit',
    status: 'succeeded',
    source: { code: 'west-facts', name: 'Owner templates' },
    adapterKind: 'cove.facts',
    adapterVersion: '1.0.0',
    counts: { total: 1, accepted: 1, rejected: 0, duplicate: 0, unresolved: 0 },
    createdAt: '2025-12-02T08:00:00Z',
  }));
  const { user } = renderApp('/integrations?site=west', {
    user: 'operator.both',
    override: (request, url) =>
      request.method === 'GET' && url.pathname === '/api/v1/imports'
        ? Response.json({ items, nextCursor: null })
        : undefined,
  });
  const table = await screen.findByRole('region', { name: 'Deliveries table' });
  expect(within(table).getAllByRole('row')).toHaveLength(6);
  expect(screen.getByText('The newest 5 deliveries')).toBeVisible();
  expect(within(table).getAllByText('Dec 2, 2025 08:00:00')).toHaveLength(5);
  await user.click(screen.getByRole('button', { name: 'Show every delivery' }));
  expect(within(table).getAllByRole('row')).toHaveLength(8);
});
