import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { daysText, pressingText, progressText } from './lib/goals';
import { createMock } from '../mock/handler';
import { renderApp } from './test/render';

const GOALS = '/api/v1/goals';
const LATE = 'Customer-facing systems quantum-safe';
const WHOLE = 'Every server address quantum-safe';
const inDays = (days: number) => new Date(Date.now() + days * 86_400_000).toISOString().slice(0, 10);

const goal = (changes: Partial<Schemas['Goal']> = {}, counts: Partial<Schemas['GoalCount']> = {}): Schemas['Goal'] => ({
  id: '00000000-0000-4000-8000-000000009601',
  name: 'Payment systems quantum-safe',
  measure: 'servers',
  rule: null,
  wholeSite: true,
  systemCount: 0,
  systems: null,
  ownerName: null,
  targetDate: '2027-01-06',
  daysLeft: 12,
  progress: { done: 9, notDone: 3, notKnown: 2, total: 14, known: true, cut: false, ...counts },
  met: false,
  metOn: null,
  leftOut: { removed: 0, excluded: 0, outsideRule: 0, silent: 0 },
  createdBy: 'Ana Reyes',
  createdAt: '2026-12-01T09:00:00Z',
  version: '1',
  ...changes,
});
/** The site's goals are exactly these. */
const only = (...items: Schemas['Goal'][]): Parameters<typeof renderApp>[1] => ({
  override: (request, url) =>
    request.method === 'GET' && url.pathname === GOALS ? Response.json({ items, total: items.length }) : undefined,
});
const goals = async () => within(await screen.findByRole('region', { name: 'Goals' }));
const row = async (name: string) => {
  const item = (await (await goals()).findByRole('heading', { name })).closest('li');
  if (!item) throw new Error(`No goal ${name}`);
  return within(item);
};

describe('the words of a goal', () => {
  const counts = (done: number, total: number, known = true) =>
    progressText({ done, total, known, notDone: total - done, notKnown: 0, cut: false });

  it('counts first, gives a percent only from 100 and never 100% while one is missing', () => {
    expect(counts(9, 14)).toBe('9 of 14');
    expect(counts(99, 99)).toBe('99 of 99');
    expect(counts(50, 200)).toBe('25% (50 of 200)');
    expect(counts(1999, 2000)).toBe('>99% (1,999 of 2,000)');
    expect(counts(3, 14, false)).toBe('Not known');
    expect(counts(0, 0)).toBe('Nothing to count');
  });

  it('says the days left or over, and that it was met, with the day where there is one', () => {
    expect(daysText(goal({ daysLeft: 1 }))).toBe('1 day left');
    expect(daysText(goal({ daysLeft: 0 }))).toBe('Due today');
    expect(daysText(goal({ daysLeft: -12 }))).toBe('12 days over');
    expect(daysText(goal({ daysLeft: -12, met: true }))).toBe('Met');
    expect(daysText(goal({ met: true, metOn: '2026-12-03' }))).toMatch(/^Met on .*2026/);
  });

  it('says when a goal is due and how far it is', () => {
    expect(pressingText(goal())).toBe('is due in 12 days: 9 of 14.');
    expect(pressingText(goal({ daysLeft: 0 }))).toBe('is due today: 9 of 14.');
    expect(pressingText(goal({ daysLeft: -1 }, { known: false }))).toBe('is 1 day past its date: not known.');
  });
});

describe('goals in the plan', () => {
  it('lists each with its count first, the parts, the date and the owner', async () => {
    renderApp('/plan', { user: 'auditor.west' });
    const late = await row(LATE);
    expect(late.getByText('2 of 4')).toBeVisible();
    expect(late.getByText('12 days over')).toBeVisible();
    expect(late.getByText('Owner: Dana Whitfield')).toBeVisible();
    expect(late.getByText('Payroll, HR Portal, Benefits West')).toBeVisible();
    expect(within(late.getByRole('list', { name: `Counts of ${LATE}` })).getAllByRole('listitem')).toHaveLength(3);
    const whole = await row(WHOLE);
    expect(whole.getByText('3 of 5')).toBeVisible();
    expect(whole.getByText('200 days left')).toBeVisible();
    // An auditor reads and does not change.
    expect(screen.queryByRole('button', { name: 'Add a goal' })).not.toBeInTheDocument();
    expect(whole.queryByRole('button')).not.toBeInTheDocument();
  });

  it('says what it could not count', async () => {
    const rule = { profileId: 'p', key: 'k', title: 'TLS 1.3 only', active: false };
    renderApp(
      '/plan',
      only(
        goal(
          { measure: 'rule', rule, leftOut: { removed: 1, excluded: 2, outsideRule: 3, silent: 0 } },
          { done: 0, notDone: 0, notKnown: 14, known: false },
        ),
      ),
    );
    const item = await row('Payment systems quantum-safe');
    expect(item.getByText('Not known: the rule is no longer active.')).toBeVisible();
    expect(item.queryByText('systems without an open finding')).not.toBeInTheDocument();
    expect(item.getByText('14 not checked')).toBeVisible();
    expect(item.getByText(/^1 chosen system no longer in the inventory/)).toBeVisible();
    expect(item.getByText(/^2 systems left out by an approved exclusion/)).toBeVisible();
    expect(item.getByText(/^3 systems not covered by this rule/)).toBeVisible();
  });

  it.each([
    ['servers', 'No server address to count yet.', 'server addresses quantum-safe'],
    ['certificates', 'No certificate to count yet.', 'certificates quantum-safe'],
    ['rule', 'No system to count yet.', 'systems without an open finding'],
  ] as const)('says in one sentence that there is nothing to count: %s', async (measure, sentence, unit) => {
    const nothing = { done: 0, notDone: 0, notKnown: 0, total: 0, known: false };
    renderApp('/plan', only(goal({ measure }, nothing)));
    const item = await row('Payment systems quantum-safe');
    expect(item.getByText(sentence)).toBeVisible();
    expect(item.queryByText(unit)).not.toBeInTheDocument();
  });

  it('says why a goal has things to count and no figure', async () => {
    renderApp('/plan', only(goal({}, { done: 0, notDone: 0, notKnown: 14, known: false })));
    const item = await row('Payment systems quantum-safe');
    expect(item.getByText('Not known: too few server addresses have a test that is up to date.')).toBeVisible();
    expect(item.queryByText('server addresses quantum-safe')).not.toBeInTheDocument();
  });

  it.each([
    ['servers', '1 chosen system has no known server address.'],
    ['certificates', '1 chosen system has no known certificate.'],
  ] as const)('says that a chosen system gave nothing to count: %s', async (measure, note) => {
    const leftOut = { removed: 0, excluded: 0, outsideRule: 0, silent: 1 };
    renderApp('/plan', only(goal({ measure, leftOut }, { done: 1, notDone: 0, notKnown: 1, total: 2 })));
    const item = await row('Payment systems quantum-safe');
    expect(item.getByText(note)).toBeVisible();
    expect(item.getByText('1 of 2')).toBeVisible();
    expect(item.getByText('1 not known')).toBeVisible();
  });

  it('gives an executive viewer the counts, a way on it may open, and no names', async () => {
    renderApp('/plan', { user: 'viewer.west' });
    const late = await row(LATE);
    expect(late.getByText('2 of 4')).toBeVisible();
    expect(late.getByText('3 chosen systems')).toBeVisible();
    expect(late.queryByText(/HR Portal/)).not.toBeInTheDocument();
    // Which systems were chosen is hidden, so the link says that it shows every server, not those of the goal.
    const links = late.getAllByRole('link');
    expect(links).toHaveLength(1);
    expect(links[0]).toHaveTextContent('See every server that is not quantum-safe');
    expect(links[0]).toHaveAttribute('href', expect.stringMatching(/^\/systems\?.*state=unsafe/));
  });

  it('says what a goal is when there is none, and who can add one', async () => {
    renderApp('/plan', { user: 'auditor.west', ...only() });
    expect(await (await goals()).findByText(/Analysts, service owners and data stewards can add one\./)).toBeVisible();
  });

  it('opens the systems, findings or certificates that are left', async () => {
    const { user, url } = renderApp('/plan');
    await user.click((await row(LATE)).getAllByRole('link')[0] as HTMLElement);
    expect(url().path).toBe('/systems');
    expect(await screen.findByText(/^What is left of the goal/)).toBeVisible();
    expect(url().params.get('state')).toBe('unsafe');
    expect(screen.getByRole('heading', { name: /^1 of 4 systems/ })).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Show every system' }));
    expect(url().params.has('goal')).toBe(false);
    expect(await screen.findByRole('heading', { name: /^4 systems/ })).toBeVisible();
  });

  /** What the server says is left. The sample lists answer the rest. */
  const leftIs = (left: Partial<Schemas['GoalLeft']>) => (url: URL) =>
    url.pathname === `${GOALS}/g1/left`
      ? Response.json({
          id: 'g1',
          name: 'One goal',
          measure: 'servers',
          items: [],
          notChecked: [],
          systems: [],
          ...left,
        })
      : undefined;
  /** One real row of a list, and the answer of a server that is asked for this goal only. */
  const oneOf = async (route: 'findings' | 'certificates' | 'capability') => {
    const answer = await createMock({ user: 'analyst.west' }).handle(
      new Request(`http://localhost/api/v1/${route}`, { headers: { 'X-Cove-Site': 'west' } }),
    );
    return (await answer.json()) as { items: { id: string }[]; endpoints: Schemas['EndpointCapability'][] };
  };

  it.each([
    ['rule', 'findings', 'Show every finding', 'Findings table'],
    ['certificates', 'certificates', 'Show every certificate', 'Certificates'],
  ] as const)(
    'limits the page of the measure %s to exactly what is left',
    async (measure, route, everything, table) => {
      const [, wanted] = (await oneOf(route)).items;
      const left = leftIs({ measure, items: [wanted?.id ?? '', 'x'], notChecked: ['HR Portal'] });
      const { user, calls } = renderApp(`/${route}?goal=g1`, {
        override: (_, url) =>
          left(url) ??
          (url.pathname === `/api/v1/${route}` && url.searchParams.get('goal') === 'g1'
            ? Response.json({ items: [wanted], total: 1, cut: false })
            : undefined),
      });
      expect(await screen.findByRole('link', { name: 'One goal' })).toBeVisible();
      const count = async () =>
        within(await screen.findByRole('region', { name: table })).getAllByRole('row').length - 1;
      expect(await count()).toBe(1);
      // The server picks the rows, so a long list is not cut before they are found. It may still hold fewer.
      expect(calls(`/api/v1/${route}`).some(({ url }) => url.searchParams.get('goal') === 'g1')).toBe(true);
      expect(screen.getByText('This list shows 1 of the 2 that are left.')).toBeVisible();
      expect(screen.getByText(/^(Not checked yet|No certificate known for).*HR Portal\.$/)).toBeVisible();
      await user.click(screen.getByRole('button', { name: everything }));
      await waitFor(async () => expect(await count()).toBeGreaterThan(1));
    },
  );

  it('goes from a certificate goal to its certificates, through the lists themselves', async () => {
    const { user } = renderApp('/plan');
    await user.click(await screen.findByRole('button', { name: 'Add a goal' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Add a goal' }));
    await user.type(panel.getByLabelText('Name'), 'Two systems');
    await user.type(panel.getByLabelText('Target date (UTC)'), inDays(60));
    await user.click(panel.getByRole('radio', { name: 'Every certificate in use is quantum-safe' }));
    await user.click(panel.getByRole('radio', { name: 'Systems I choose' }));
    await user.click(await panel.findByRole('checkbox', { name: 'Payroll' }));
    await user.click(panel.getByRole('checkbox', { name: 'HR Portal' }));
    await user.click(panel.getByRole('button', { name: 'Add the goal' }));
    const added = await row('Two systems');
    expect(added.getByText('0 of 2')).toBeVisible();
    await user.click(added.getAllByRole('link')[0] as HTMLElement);
    expect(await screen.findByRole('heading', { name: 'All certificates · 1 of 7 certificates' })).toBeVisible();
    expect(screen.getByText('No certificate known for HR Portal.')).toBeVisible();
    expect(screen.queryByText('Request failed')).not.toBeInTheDocument();
  });

  it('shows an address that two systems share under the system the goal chose, and no other address', async () => {
    const { endpoints } = await oneOf('capability');
    const shared = endpoints.find(({ systemName }) => systemName === 'Payroll');
    const id = shared?.endpointId ?? '';
    const left = leftIs({ items: [id], systems: [{ name: 'HR Portal', items: [id] }] });
    renderApp('/systems?goal=g1', { override: (_, url) => left(url) });
    expect(await screen.findByRole('heading', { name: /^1 of 4 systems/ })).toBeVisible();
    const list = screen.getByRole('region', { name: /^1 of 4 systems/ });
    expect(within(list).getAllByText('Certificate and test details')).toHaveLength(1);
    expect(within(list).getAllByText(/^Last checked/)).toHaveLength(1);
    expect(list).toHaveTextContent('HR Portal');
    expect(list).toHaveTextContent(shared?.hostname ?? 'no name');
    expect(list).not.toHaveTextContent('Service page of Payroll');
  });

  it.each([
    ['rule', '/findings', 'The rule has not checked 2 systems yet'],
    ['servers', '/systems', 'No server address known for 2 chosen systems'],
    ['certificates', '/certificates', 'No certificate known for 2 chosen systems'],
  ] as const)('says once why there is nothing to open, with the names: %s', async (measure, path, title) => {
    const left = leftIs({ measure, notChecked: ['HR Portal', 'Payroll'] });
    // A filter is set as well, but clearing it would bring nothing back.
    renderApp(`${path}?goal=g1&contains=pay&status=open`, {
      override: (_, url) =>
        left(url) ?? (url.searchParams.has('goal') ? Response.json({ items: [], total: 0, cut: false }) : undefined),
    });
    expect(await screen.findByText(title)).toBeVisible();
    expect(screen.getAllByText(/HR Portal, Payroll/)).toHaveLength(1);
    expect(screen.queryByText(/^(Not checked yet|No (server address|certificate) known for HR)/)).toBeNull();
    expect(screen.queryByText(/Clear or change a filter|Change or clear the search/)).toBeNull();
    expect(screen.queryAllByRole('link', { name: 'See the rules' })).toHaveLength(measure === 'rule' ? 1 : 0);
  });

  it('does not lay the goal of today over a look at the past', async () => {
    const { calls } = renderApp('/systems?goal=g1&asOf=2026-12-01T00:00:00Z');
    expect(await screen.findByText(/this look at the past shows everything/)).toBeVisible();
    expect(screen.queryByText(/^What is left of the goal/)).not.toBeInTheDocument();
    expect(calls(`${GOALS}/g1/left`)).toHaveLength(0);
  });

  it('shows everything when the goal is gone', async () => {
    renderApp('/systems?goal=00000000-0000-4000-8000-000000000999');
    expect(await screen.findByText('This goal no longer exists')).toBeVisible();
    expect(screen.getByRole('heading', { name: /^4 systems/ })).toBeVisible();
  });
});

describe('the form', () => {
  const open = async (options?: Parameters<typeof renderApp>[1]) => {
    const app = renderApp('/plan', options);
    await app.user.click(await screen.findByRole('button', { name: 'Add a goal' }));
    return { ...app, panel: within(await screen.findByRole('dialog', { name: 'Add a goal' })) };
  };
  const posted = async (calls: ReturnType<typeof renderApp>['calls']) =>
    (await calls(GOALS)
      .find(({ request }) => request.method === 'POST')
      ?.request.json()) as Schemas['GoalDraft'];

  it('offers two scopes and three measures, and adds a goal for chosen systems', async () => {
    const { user, panel, calls } = await open();
    expect(panel.getAllByRole('radio')).toHaveLength(5);
    await user.click(panel.getByRole('radio', { name: 'Systems I choose' }));
    await user.type(panel.getByLabelText('Name'), 'Payroll first');
    await user.type(panel.getByLabelText('Target date (UTC)'), inDays(60));
    await user.click(panel.getByRole('button', { name: 'Add the goal' }));
    expect(panel.getByRole('alert')).toHaveTextContent('Choose at least one system');
    await user.click(await panel.findByRole('checkbox', { name: 'Payroll' }));
    await user.click(panel.getByRole('radio', { name: 'Every certificate in use is quantum-safe' }));
    await user.click(panel.getByRole('button', { name: 'Add the goal' }));
    const added = await row('Payroll first');
    expect(added.getByText('60 days left')).toBeVisible();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    const body = await posted(calls);
    expect(body).toMatchObject({ measure: 'certificates', wholeSite: false, profileId: null });
    expect(body.systemIds).toHaveLength(1);
  });

  it('measures by one active rule', async () => {
    const { user, panel, calls } = await open();
    await user.type(panel.getByLabelText('Name'), 'Clients meet the rule');
    await user.type(panel.getByLabelText('Target date (UTC)'), inDays(60));
    await user.click(panel.getByRole('radio', { name: 'No system has an open finding of one rule' }));
    await user.selectOptions(await panel.findByLabelText('Rule'), 'Payroll clients must use quantum-safe key exchange');
    await user.click(panel.getByRole('button', { name: 'Add the goal' }));
    expect((await row('Clients meet the rule')).getByText('0 of 1')).toBeVisible();
    expect(await posted(calls)).toMatchObject({ measure: 'rule', ruleKey: 'kx-clients', systemIds: null });
  });

  it('says so when no rule is active', async () => {
    const { user, panel } = await open({
      override: (_, url) => (url.pathname === '/api/v1/policies' ? Response.json({ items: [], total: 0 }) : undefined),
    });
    await user.click(panel.getByRole('radio', { name: 'No system has an open finding of one rule' }));
    expect(await panel.findByText('No rule is active')).toBeVisible();
    expect(panel.getByRole('link', { name: 'See the rules' })).toBeVisible();
  });

  it('asks why when the date moves, and deletes only after a second press', async () => {
    const { user } = renderApp('/plan');
    await user.click((await row(LATE)).getByRole('button', { name: `Change ${LATE}` }));
    const panel = within(await screen.findByRole('dialog', { name: 'Change the goal' }));
    const date = panel.getByLabelText('Target date (UTC)');
    await user.clear(date);
    await user.type(date, inDays(40));
    await user.click(panel.getByRole('button', { name: 'Save the goal' }));
    expect(panel.getByText('State the reason for moving the date')).toBeVisible();
    await user.type(panel.getByLabelText(/^Why, if you move the date/), 'The supplier is late.');
    await user.click(panel.getByRole('button', { name: 'Save the goal' }));
    expect(await (await row(LATE)).findByText('40 days left')).toBeVisible();
    await user.click((await row(LATE)).getByRole('button', { name: `Change ${LATE}` }));
    const again = within(await screen.findByRole('dialog', { name: 'Change the goal' }));
    await user.click(again.getByRole('button', { name: 'Delete the goal' }));
    expect(screen.getByText(LATE, { selector: 'h3' })).toBeInTheDocument();
    await user.click(again.getByRole('button', { name: 'Delete the goal' }));
    await waitFor(() => expect(screen.queryByText(LATE)).not.toBeInTheDocument());
  });
});

describe('Home', () => {
  const next = async () => within(await screen.findByRole('region', { name: 'Next step' }));

  it('has one line about the goal that is past its date', async () => {
    renderApp('/');
    const step = await next();
    expect(await step.findByRole('link', { name: `“${LATE}”` })).toHaveAttribute(
      'href',
      expect.stringContaining('/plan'),
    );
    expect(step.getByText(/is 12 days past its date: 2 of 4\./)).toBeVisible();
    expect(step.queryByText(new RegExp(WHOLE))).not.toBeInTheDocument();
  });

  const pressing = (answer: Schemas['PressingGoal']): Parameters<typeof renderApp>[1] => ({
    override: (_, url) => {
      if (url.pathname === `${GOALS}/pressing`) return Response.json(answer);
      if (url.pathname !== '/api/v1/milestones') return undefined;
      return Response.json({ milestones: [], tracks: [], conflicts: [], generatedAt: '2026-12-01T00:00:00Z' });
    },
  });

  it('does not say that there is no plan while there is a goal', async () => {
    renderApp('/', pressing({ goal: goal(), total: 1 }));
    const step = await next();
    expect(await step.findByText(/is due in 12 days/)).toBeVisible();
    expect(step.queryByText(/No plan yet/)).not.toBeInTheDocument();
  });

  it('offers the first milestone when there is neither a milestone nor a goal', async () => {
    renderApp('/', pressing({ goal: null, total: 0 }));
    expect(await (await next()).findByText(/No plan yet/)).toBeVisible();
  });

  it('says nothing of a goal when it looks at the past', async () => {
    const { calls } = renderApp('/?asOf=2026-12-01T00:00:00Z', pressing({ goal: goal(), total: 1 }));
    await next();
    await waitFor(() => expect(calls(`${GOALS}/pressing`)).toHaveLength(1));
    expect(screen.queryByText(/is due in 12 days/)).not.toBeInTheDocument();
  });

  it('asks nothing about goals for a role that does not read the plan', async () => {
    const { calls } = renderApp('/', { user: 'helpdesk.west' });
    await screen.findByRole('heading', { level: 1 });
    expect(calls(`${GOALS}/pressing`)).toHaveLength(0);
  });
});

describe('the plan as a file', () => {
  it('has the goals in the words of the page', async () => {
    const plan = async (user: string) => {
      const request = new Request('http://localhost/api/v1/plan/export', { headers: { 'X-Cove-Site': 'west' } });
      return (await (await createMock({ user }).handle(request)).json()) as Schemas['PlanDocument'];
    };
    const [late] = (await plan('analyst.west')).goals;
    expect(late).toMatchObject({
      name: LATE,
      scope: 'Payroll, HR Portal, Benefits West',
      progress: '2 of 4 server addresses quantum-safe',
      due: '12 days over',
      met: false,
    });
  });
});
