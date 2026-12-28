import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PAYROLL_PATH, problemResponse, renderApp } from './test/render';

/** Passes the browser's own check of a required field, so the console's check is the one tested. */
const BLANK = '  ';

const nav = () => screen.findByRole('navigation', { name: 'Main' });
const table = (name: string) => screen.findByRole('region', { name });
const row = async (name: string, text: string | RegExp) =>
  (await within(await table(name)).findByText(text)).closest('tr') as HTMLElement;
/** Opens a closed form by its summary. */
const open = async (user: ReturnType<typeof renderApp>['user'], title: string | RegExp) =>
  user.click(await screen.findByText(title, { selector: 'summary, button' }));
const lastBody = async (calls: { request: Request }[]) => (await calls.at(-1)?.request.clone().json()) as Record<string, unknown>;

describe('role visibility at gate G3', () => {
  it('shows the plan but not detail to an executive viewer', async () => {
    const { calls } = renderApp('/plan', { user: 'viewer.west' });
    const menu = await nav();
    expect(within(menu).getByRole('link', { name: 'Plan' })).toBeVisible();
    expect(within(menu).queryByRole('link', { name: 'Dependencies' })).not.toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Payroll clients on release 5.0' })).toBeInTheDocument();
    expect(screen.queryByText('Add a milestone')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Download the plan' })).not.toBeInTheDocument();
    expect(calls('/api/v1/designations')).toHaveLength(0);
  });

  it('hides the plan from an operator and still explains a refusal', async () => {
    renderApp('/plan', { user: 'operator.both' });
    expect(within(await nav()).queryByRole('link', { name: 'Plan' })).not.toBeInTheDocument();
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
  });

  it('shows a refused detail view as not authorized', async () => {
    renderApp('/inventory/designations', { user: 'viewer.west' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
  });
});

describe('schedule', () => {
  it('answers in the chart, and keeps every date in one folded table', async () => {
    renderApp('/plan');
    const client = await row('Milestones table', 'Payroll clients on release 5.0');
    // The gateway needs 270 days' notice, so not before 29 August. 7 days of lag and 30 days of work follow.
    expect(client).toHaveTextContent('Oct 5, 2027');
    expect(client).toHaveTextContent('188 days late');
    expect(client).toHaveTextContent('Waits for Gateway accepts hybrid groups, Aug 29, 2027 at the earliest.');
    expect(client.closest('details')).not.toHaveAttribute('open');
    expect(client).toHaveTextContent('Key exchange');
    const next = await row('Milestones table', 'Client updates signed with ML-DSA');
    expect(next).toHaveTextContent('On time');
    expect(await row('Milestones table', 'Hybrid pilot finished')).toHaveTextContent('Marked done, no evidence');
  });

  it('does not call a milestone on time when its dates do not fit together', async () => {
    renderApp('/plan?milestone=client-rollout');
    const panel = await screen.findByRole('dialog');
    expect(within(panel).getByText('Dates that do not fit together').parentElement).toHaveTextContent("takes 120 days' notice");
    const line = await row('Milestones table', 'Payroll clients on release 5.0');
    expect(line).toHaveTextContent('Dates do not fit');
    expect(line).not.toHaveTextContent('On time');
  });

  it('shows a milestone someone marks done as their word, not as evidence', async () => {
    const { user } = renderApp('/plan?milestone=code-signing');
    const panel = await screen.findByRole('dialog');
    await user.click(within(panel).getByRole('button', { name: 'Mark done' }));
    await user.click(within(panel).getByRole('button', { name: /^(Yes|Confirm|Mark done)/ }));
    expect(await within(panel).findByText(/^Marked done by demo\|analyst\.west on .* No evidence supports it\.$/)).toBeVisible();
    expect(within(panel).getByText('Marked done, no evidence')).toBeVisible();
  });

  it('removes something a milestone waits for after asking', async () => {
    const { user, calls } = renderApp('/plan?milestone=client-rollout');
    const panel = await screen.findByRole('dialog');
    await user.click(within(panel).getByText('Change what it waits for'));
    await user.click(within(panel).getByRole('button', { name: 'Remove gw-upgrade' }));
    const sent = () => calls('/api/v1/milestones/00000000-0000-4000-8000-000000004002/prerequisites/00000000-0000-4000-8000-000000004001');
    expect(sent()).toHaveLength(0);
    const asked = within(panel).getByRole('group', { name: 'Stop waiting for gw-upgrade?' });
    await user.click(within(asked).getByRole('button', { name: 'Remove gw-upgrade' }));
    await waitFor(() => expect(within(panel).queryByRole('button', { name: 'Remove gw-upgrade' })).not.toBeInTheDocument());
    expect(sent().map(({ request }) => request.method)).toEqual(['DELETE']);
  });

  it('shows what a forecast moves before it can be saved, and needs a reason', async () => {
    const { user, calls } = renderApp('/plan');
    await user.click(within(await row('Milestones table', 'Payroll clients on release 5.0')).getByRole('button'));
    const panel = await screen.findByRole('dialog');
    const date = within(panel).getByLabelText('New forecast');
    await user.clear(date);
    await user.type(date, '2027-10-15');
    expect(within(panel).queryByRole('button', { name: 'Save forecast' })).not.toBeInTheDocument();
    await user.click(within(panel).getByRole('button', { name: 'Preview the effect' }));
    const effect = await within(panel).findByRole('region', { name: 'Affected milestones table' });
    const moved = within(effect).getByText('Hybrid group preferred everywhere').closest('tr');
    expect(moved).toHaveTextContent('Ines Marchetti');
    expect(moved).toHaveTextContent('10 days later');
    expect(moved).toHaveTextContent('Late');
    const patches = () => calls('/api/v1/milestones/00000000-0000-4000-8000-000000004002').filter(({ request }) => request.method === 'PATCH');
    expect(patches()).toHaveLength(0);

    await user.type(within(panel).getByLabelText('Reason'), BLANK);
    await user.click(within(panel).getByRole('button', { name: 'Save forecast' }));
    expect(within(panel).getByRole('alert')).toHaveTextContent('State the reason');
    expect(patches()).toHaveLength(0);
    await user.type(within(panel).getByLabelText('Reason'), 'Supplier release moved');
    await user.click(within(panel).getByRole('button', { name: 'Save forecast' }));
    expect(await within(panel).findByText('Forecast saved')).toBeVisible();
    expect(await lastBody(patches())).toEqual({ forecastDate: '2027-10-15', reason: 'Supplier release moved', version: '4002' });
  });

  it('withdraws the preview when the date changes again', async () => {
    const { user } = renderApp('/plan?milestone=client-rollout');
    const panel = await screen.findByRole('dialog');
    const date = within(panel).getByLabelText('New forecast');
    await user.clear(date);
    await user.type(date, '2027-04-25');
    await user.click(within(panel).getByRole('button', { name: 'Preview the effect' }));
    expect(await within(panel).findByRole('button', { name: 'Save forecast' })).toBeVisible();
    await user.clear(date);
    expect(within(panel).queryByRole('button', { name: 'Save forecast' })).not.toBeInTheDocument();
  });

  it.each([
    ['payroll-close', 'These prerequisites are not done: hybrid-default.'],
    [
      'closure-review',
      'Assign a customer and a provider responsibility to every path step before closing the service. Missing: Gateway → backend.',
    ],
  ])('shows why %s cannot be marked done in the words of the server', async (key, reason) => {
    const { user } = renderApp(`/plan?milestone=${key}`);
    const panel = await screen.findByRole('dialog');
    await user.click(within(panel).getByRole('button', { name: 'Mark done' }));
    await user.click(within(panel).getByRole('button', { name: /^(Yes|Confirm|Mark done)/ }));
    expect(await within(panel).findByRole('alert')).toHaveTextContent(reason);
  });

  it('says that a milestone key is taken', async () => {
    const { user } = renderApp('/plan');
    await open(user, 'Add a milestone');
    const form = screen.getByRole('form', { name: 'Add a milestone' });
    await user.type(within(form).getByLabelText(/^Key/), 'pilot');
    await user.type(within(form).getByLabelText('Title'), 'Again');
    await user.selectOptions(within(form).getByLabelText('Track'), 'tls');
    await user.type(within(form).getByLabelText('Target date'), '2027-05-01');
    await user.click(within(form).getByRole('button', { name: 'Add milestone' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('This key is already in use');
  });

  it('downloads the plan with the export entitlement', async () => {
    const saved = vi.fn(() => 'blob:plan');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: saved, revokeObjectURL: () => undefined }));
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { user, calls } = renderApp('/plan');
    await user.click(await screen.findByRole('button', { name: 'Download the plan' }));
    await waitFor(() => expect(saved).toHaveBeenCalledOnce());
    expect(calls('/api/v1/plan/export')).toHaveLength(1);
  });

  it('says so when the export is refused', async () => {
    const { user } = renderApp('/plan', {
      override: (_, url) => (url.pathname === '/api/v1/plan/export' ? problemResponse(403, 'forbidden') : undefined),
    });
    await user.click(await screen.findByRole('button', { name: 'Download the plan' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
  });
});

describe('shared upgrades and budget', () => {
  it('shows conflicts and consumers without a window', async () => {
    renderApp('/plan/upgrades');
    const gateway = await screen.findByRole('article', { name: 'New gateway appliances, release 12' });
    expect(gateway).toHaveTextContent('Payroll and Timekeeping: The maintenance windows of these services do not overlap.');
    expect(gateway).toHaveTextContent('None, windows conflict');
    expect(gateway).toHaveTextContent('Payroll: the window on Feb 6, 2027 is too early');
    const library = screen.getByRole('article', { name: 'Shared TLS library 3.5' });
    expect(library).toHaveTextContent('Services without a maintenance window');
    expect(library).toHaveTextContent('Whether these conflict is not known');
  });

  it('refuses half a window', async () => {
    const { user } = renderApp('/plan/upgrades');
    const library = await screen.findByRole('article', { name: 'Shared TLS library 3.5' });
    await user.click(within(library).getByText('Add a service or change its window'));
    const panel = screen.getByRole('dialog', { name: 'Add a service or change its window' });
    await within(panel).findByRole('option', { name: 'Timekeeping' });
    await user.selectOptions(within(panel).getByLabelText('Service'), 'Timekeeping');
    await user.type(within(panel).getByLabelText(/^Window start/), '2027-02-06 20:00');
    await user.click(within(panel).getByRole('button', { name: 'Save service' }));
    expect(await within(panel).findByRole('alert')).toHaveTextContent('State both ends of the maintenance window, or neither.');
  });

  it('counts a shared upgrade once and never adds it to a service', async () => {
    renderApp('/plan/budget');
    const total = await row('Budget by month table', '62,000.00 EUR');
    // 10 200 direct, 48 000 and 3 800 for the shared gateway, once. The withdrawn 9 000 is left out.
    expect(total).toHaveTextContent(/^Total/);
    expect(screen.getByText('A shared upgrade is counted once')).toBeVisible();
    const payroll = await row('Budget by service table', 'Payroll');
    expect(payroll).toHaveTextContent('10,200.00 EUR');
    expect(payroll).toHaveTextContent('51,800.00 EUR');
    expect(await row('Budget by service table', 'Timekeeping')).toHaveTextContent('51,800.00 EUR');
    expect(screen.queryByText('Superseded estimate')).not.toBeInTheDocument();
  });

  it('refuses a line that is both shared and for one service', async () => {
    const { user } = renderApp('/plan/budget');
    await open(user, 'Add a budget line');
    const form = screen.getByRole('form', { name: 'Add a budget line' });
    await within(form).findByRole('option', { name: 'Payroll' });
    await within(form).findByRole('option', { name: /^gateway-12/ });
    for (const [name, value] of [['Key', 'x-1'], ['Description', 'Both'], ['Month', '2027-02'], ['Hours', '1'], ['Rate per hour', '1'], ['Currency code', 'eur']] as const) {
      await user.type(within(form).getByLabelText(name), value);
    }
    await user.selectOptions(within(form).getByLabelText(/^Service/), 'Payroll');
    await user.selectOptions(within(form).getByLabelText(/^Shared upgrade/), within(form).getByRole('option', { name: /^gateway-12/ }));
    await user.click(within(form).getByRole('button', { name: 'Add line' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Do not attach it to one service');
  });

  it('withdraws a line only with a reason', async () => {
    const { user } = renderApp('/plan/budget');
    await user.click(await screen.findByRole('button', { name: 'Withdraw gateway-work' }));
    const panel = await screen.findByRole('dialog', { name: 'Withdraw gateway-work' });
    await user.type(within(panel).getByLabelText('Reason'), BLANK);
    await user.click(within(panel).getByRole('button', { name: 'Withdraw line' }));
    expect(within(panel).getByRole('alert')).toHaveTextContent('State the reason');
    await user.type(within(panel).getByLabelText('Reason'), 'Done by the supplier');
    await user.click(within(panel).getByRole('button', { name: 'Withdraw line' }));
    await waitFor(() => expect(screen.queryByText('Gateway installation')).not.toBeInTheDocument());
  });
});

describe('obligations', () => {
  it('keeps pending scope apart from confirmed scope', async () => {
    renderApp('/plan/obligations');
    const pending = await table('Pending scope of fictional-kx');
    expect(pending).toHaveTextContent('Timekeeping');
    expect(pending).not.toHaveTextContent('Payroll');
    expect(await table('Decided scope of fictional-kx')).toHaveTextContent('Payroll');
    expect(screen.getAllByText('Fictional obligation')).toHaveLength(2);
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  it('refuses to approve an incomplete obligation and says what is missing', async () => {
    const { user } = renderApp('/plan/obligations', { user: 'reviewer.west' });
    const draft = await screen.findByRole('article', { name: 'Version 2' });
    expect(draft).toHaveTextContent('Needed before approval: approving authority, effective date.');
    await user.type(within(draft).getByLabelText('Approval reference'), 'FICTIONAL-APP-2');
    await user.click(within(draft).getByRole('button', { name: 'Approve' }));
    expect(await within(draft).findByRole('alert')).toHaveTextContent('An obligation needs its approving authority');
  });

  it('confirms a scope entry with a reason', async () => {
    const { user } = renderApp('/plan/obligations', { user: 'reviewer.west' });
    await open(user, /^Decide Timekeeping/);
    const form = screen.getByRole('form', { name: 'Decide scope for Timekeeping' });
    await user.selectOptions(within(form).getByLabelText('Decision'), 'confirmed');
    await user.type(within(form).getByLabelText('Reason'), BLANK);
    await user.click(within(form).getByRole('button', { name: 'Record decision' }));
    expect(within(form).getByRole('alert')).toHaveTextContent('state the reason');
    await user.type(within(form).getByLabelText('Reason'), 'Same covered data');
    await user.click(within(form).getByRole('button', { name: 'Record decision' }));
    expect(await screen.findByText('No scope entry is pending.')).toBeVisible();
  });

  it('drafts the next version as a steward', async () => {
    const { user, calls } = renderApp('/plan/obligations', { user: 'steward.west' });
    await open(user, 'Edit draft version 2');
    const form = screen.getByRole('form', { name: 'Draft fictional-kx' });
    await user.type(within(form).getByLabelText(/^Approving authority/), 'Fictional Review Board');
    await user.click(within(form).getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText(/Needed before approval: effective date/)).toBeVisible();
    const sent = calls('/api/v1/obligations').filter(({ request }) => request.method === 'POST');
    expect(await lastBody(sent)).toMatchObject({ key: 'fictional-kx', authority: 'Fictional Review Board', fictional: true });
  });
});

describe('dependencies', () => {
  it('shows what one service relies on, and what is missing', async () => {
    renderApp('/dependencies');
    expect(await row('Path steps table', /Gateway → backend/)).toHaveTextContent('Incomplete');
    expect(await row('Path steps table', /Clients → gateway/)).toHaveTextContent('Payroll Platform');
    expect(screen.getByText('Responsibility is incomplete').parentElement).toHaveTextContent('Gateway → backend');
    const software = await table('Installed software table');
    const installed = within(software).getAllByText('gw-payroll-01')[0]?.closest('tr');
    expect(installed).toHaveTextContent('Installed. Whether it runs is not known.');
    // The payroll client is installed on a member of the client group, not on a device a segment names.
    expect(await row('Installed software table', 'ws-011')).toHaveTextContent('Payroll Client');
    const limits = await table('Supplier and lead time table');
    expect(limits).toHaveTextContent('needs release 5.0.0');
    expect(limits).toHaveTextContent('Installed on ws-011');
    expect(limits).toHaveTextContent('has not answered about Example Gateway Appliance 11.3');
    // The page Suppliers reads the same statements, so the two never disagree about who holds this service up.
    expect(limits).toHaveTextContent('Payroll Backend 7.3.0 needs release 8.0.0. Example Software Ltd (fictional) has given no date.');
  });

  it('switches the service through the address and does not carry facts over', async () => {
    const { user, url } = renderApp('/dependencies');
    await user.selectOptions(await screen.findByLabelText('Service'), 'Timekeeping');
    expect(url().params.get('service')).toBe('00000000-0000-4000-8000-000000000102');
    expect(await row('Path steps table', /Clients → web/)).toHaveTextContent('Not assigned');
    await user.click(screen.getByRole('heading', { name: 'Installed software' }));
    expect(await screen.findByText('No inventory statement covers the machines of this service.')).toBeVisible();
    expect(screen.queryByText('gw-payroll-01')).not.toBeInTheDocument();
  });

  it('lists every statement by kind, and the unresolved ones with the reason', async () => {
    const { user, url } = renderApp('/dependencies/facts');
    expect(await screen.findByText('41 statements')).toBeVisible();
    await user.selectOptions(screen.getByLabelText('Tied to inventory'), 'true');
    expect(url().params.get('unresolved')).toBe('true');
    expect(await screen.findByText('1 statement')).toBeVisible();
    expect(await row('Statements table', 'app-legacy-01')).toHaveTextContent('No asset in this site has this name.');
  });

  it('gives a kind its own columns', async () => {
    renderApp('/dependencies/facts?kind=productLifecycle');
    const appliance = await row('Statements table', 'Example Gateway Appliance');
    expect(appliance).toHaveTextContent('Not stated');
  });
});

describe('inventory statements', () => {
  it('names the source of each designation and what is missing', async () => {
    renderApp('/inventory/designations');
    const portal = await row('Designations table', 'HR Portal');
    expect(portal).toHaveTextContent('Owner statement');
    expect(portal).toHaveTextContent('Not stated');
    expect(portal).toHaveTextContent('Sensitivity end date');
  });

  it('sends each designation filter on its own', async () => {
    const { user, calls } = renderApp('/inventory/designations');
    await row('Designations table', 'HR Portal');
    await user.selectOptions(screen.getByLabelText('High value'), 'true');
    await waitFor(() => expect(screen.queryByText('Training Lab')).not.toBeInTheDocument());
    await user.selectOptions(screen.getByLabelText('Business impact'), 'high');
    await user.type(screen.getByLabelText('Data sensitive beyond'), '2040-01-01');
    await user.tab();
    expect(await screen.findByText('1 system or service')).toBeVisible();
    expect(within(screen.getByLabelText('Business impact')).getAllByRole('option', { name: /^high$/i })).toHaveLength(1);
    const sent = calls('/api/v1/designations').at(-1)?.url.searchParams;
    expect(Object.fromEntries(sent ?? [])).toEqual({ highValue: 'true', impact: 'high', sensitivityEndsAfter: '2040-01-01' });
  });

  it('calls an unstated support commitment unknown', async () => {
    renderApp('/inventory/lifecycle');
    const appliance = await row('Lifecycle table', 'Example Gateway Appliance');
    const cells = within(appliance).getAllByRole('cell');
    expect(cells.at(-1)).toHaveTextContent(/^Unknown$/);
    expect(await row('Lifecycle table', 'Payroll Client')).toHaveTextContent('Security fixes until end of support');
  });

  it('computes no margin when an input is missing', async () => {
    renderApp('/inventory/exposure?replacementStart=2026-12-02');
    const staff = await row('Exposure table', 'Staff records');
    expect(staff).toHaveTextContent('Not stated');
    expect(staff).toHaveTextContent('Could not judge');
    expect(staff).toHaveTextContent('how long the data must stay secret');
  });

  it('shows who is missing which course', async () => {
    renderApp('/inventory/training');
    expect(await row('Training table', 'demo:owner.west')).toHaveTextContent('PQ-201');
    expect(screen.getAllByRole('status').some((node) => node.textContent === '1 of 2 people is missing a required course.')).toBe(true);
  });
});

describe('priority override', () => {
  it('sets, shows and ends an override with reasons', async () => {
    const { user } = renderApp('/findings/fnd-000002');
    await open(user, 'Override the priority');
    const form = screen.getByRole('form', { name: 'Override the priority' });
    await user.selectOptions(within(form).getByLabelText('Placement'), 'first');
    await user.type(within(form).getByLabelText('Reason'), BLANK);
    await user.click(within(form).getByRole('button', { name: 'Set override' }));
    expect(within(form).getByRole('alert')).toHaveTextContent('state the reason');
    await user.type(within(form).getByLabelText('Reason'), 'Audit starts in January');
    await user.type(within(form).getByLabelText(/^Review on/), '2099-01-31');
    await user.click(within(form).getByRole('button', { name: 'Set override' }));
    const notice = (await screen.findByText('Placed first by a person, not by the factors')).parentElement;
    expect(notice).toHaveTextContent('Audit starts in January');
    expect(notice).toHaveTextContent('demo|analyst.west');
    expect(notice).toHaveTextContent('2099');

    await user.click(screen.getByRole('link', { name: 'Back to findings' }));
    const rows = within(await table('Findings table')).getAllByRole('row');
    expect(rows[1]).toHaveTextContent('fnd-000002');
    expect(rows[1]).toHaveTextContent('Override: placed first');

    await user.click(within(rows[1] as HTMLElement).getByRole('link', { name: /^fnd-000002/ }));
    const end = await screen.findByRole('form', { name: 'End the priority override' });
    await user.type(within(end).getByLabelText('Reason for ending it'), BLANK);
    await user.click(within(end).getByRole('button', { name: 'End override' }));
    expect(within(end).getByRole('alert')).toHaveTextContent('State the reason');
    await user.type(within(end).getByLabelText('Reason for ending it'), 'Audit finished');
    await user.click(within(end).getByRole('button', { name: 'End override' }));
    await waitFor(() => expect(screen.queryByText(/by a person, not by the factors/)).not.toBeInTheDocument());
  });

  it('offers no override to a reader', async () => {
    const { user } = renderApp('/findings/fnd-000002', { user: 'auditor.west' });
    await user.click(await screen.findByText('Priority factors'));
    expect(await table('Priority factors table')).toBeVisible();
    expect(screen.queryByText('Override the priority')).not.toBeInTheDocument();
  });

  it('shows a refusal of the server', async () => {
    const { user } = renderApp('/findings/fnd-000002', {
      override: (_, url) => (url.pathname.endsWith('/priority-override') ? problemResponse(403, 'forbidden') : undefined),
    });
    await open(user, 'Override the priority');
    const form = screen.getByRole('form', { name: 'Override the priority' });
    await user.selectOptions(within(form).getByLabelText('Placement'), 'last');
    await user.type(within(form).getByLabelText('Reason'), 'Later');
    await user.click(within(form).getByRole('button', { name: 'Set override' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
  });
});

describe('responsibility', () => {
  it('keeps the history per kind and reassigns with a reason', async () => {
    const { user } = renderApp(PAYROLL_PATH);
    const history = await table('Service owner history');
    expect(within(history).getByText('Ines Marchetti').closest('tr')).toHaveTextContent('Ended');
    await open(user, 'Reassign responsibility');
    const form = screen.getByRole('form', { name: 'Reassign responsibility' });
    await user.selectOptions(within(form).getByLabelText('Responsibility'), 'technical');
    await user.type(within(form).getByLabelText('New owner'), 'Riley Chen');
    await user.type(within(form).getByLabelText(/^In effect from/), '2099-01-01 00:00');
    await user.type(within(form).getByLabelText('Reason'), 'Planned move');
    await user.click(within(form).getByRole('button', { name: 'Reassign' }));
    const next = await row('Technical owner history', 'Riley Chen');
    expect(next).toHaveTextContent('Starts later');
    expect(await row('Technical owner history', 'Sam Ortiz')).toHaveTextContent('Now');
  });

  it('shows why an effective date is refused', async () => {
    const { user } = renderApp(PAYROLL_PATH);
    await open(user, 'Reassign responsibility');
    const form = screen.getByRole('form', { name: 'Reassign responsibility' });
    await user.selectOptions(within(form).getByLabelText('Responsibility'), 'service');
    await user.type(within(form).getByLabelText('New owner'), 'Riley Chen');
    await user.type(within(form).getByLabelText(/^In effect from/), '2020-01-01 00:00');
    await user.type(within(form).getByLabelText('Reason'), 'Too early');
    await user.click(within(form).getByRole('button', { name: 'Reassign' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The new assignment must start after the current one started.');
  });
});

describe('gate G2 routes that had no screen', () => {
  it('drafts a policy and shows what the server found wrong with the rules', async () => {
    const { user } = renderApp('/readiness', { user: 'steward.west' });
    await open(user, 'Draft a policy version');
    const rules = screen.getByLabelText(/^Rules, cove/);
    const save = screen.getByRole('button', { name: 'Save draft' });
    const valid = (rules as HTMLTextAreaElement).value;
    await user.clear(rules);
    await user.click(rules);
    await user.paste('{"schema": ');
    await user.click(save);
    expect(screen.getByRole('alert')).toHaveTextContent('The rules are not valid JSON');
    await user.clear(rules);
    await user.click(rules);
    await user.paste('{"schema":"cove.policy-rules/1","rules":[]}');
    await user.click(save);
    expect(await screen.findByText(/rules must contain between 1 and 200 rules/)).toBeVisible();
    await user.clear(rules);
    await user.click(rules);
    await user.paste(valid);
    await user.click(save);
    expect(await screen.findByRole('article', { name: 'Version 3' })).toHaveTextContent('Draft');
  });

  it('offers no policy draft to an analyst', async () => {
    renderApp('/readiness');
    expect(await screen.findByRole('article', { name: 'Version 1' })).toBeVisible();
    expect(screen.queryByText('Draft a policy version')).not.toBeInTheDocument();
  });

  it('merges two assets, refuses a second merge and reverses the first', async () => {
    const { user } = renderApp('/inventory/merges', { user: 'steward.west' });
    expect(await screen.findByText('No machines are merged')).toBeVisible();
    await open(user, 'Merge two machines');
    const form = await screen.findByRole('form', { name: 'Merge two machines' });
    await user.selectOptions(within(form).getByLabelText('Keep'), 'kiosk-04a (CMDB snapshot)');
    await user.selectOptions(within(form).getByLabelText('Merge into it'), 'kiosk-04a (CMDB snapshot)');
    await user.type(within(form).getByLabelText('Reason'), 'Same machine');
    await user.click(within(form).getByRole('button', { name: 'Merge machines' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('An asset cannot be merged with itself.');
    await user.selectOptions(within(form).getByLabelText('Merge into it'), 'kiosk-04b (CMDB snapshot)');
    await user.click(within(form).getByRole('button', { name: 'Merge machines' }));
    expect(await row('Merged machines table', 'kiosk-04b')).toHaveTextContent('Active');
    await open(user, 'Separate kiosk-04b and kiosk-04a');
    const reverse = screen.getByRole('form', { name: 'Separate kiosk-04b and kiosk-04a' });
    await user.type(within(reverse).getByLabelText('Reason'), 'Two machines after all');
    await user.click(within(reverse).getByRole('button', { name: 'Reverse the merge' }));
    await waitFor(async () => expect(await row('Merged machines table', 'kiosk-04b')).toHaveTextContent('Reversed'));
  });

  it('lets only an administrator register a source, and refuses a stored credential', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await open(user, 'Advanced setup');
    const form = await screen.findByRole('form', { name: 'Register a connection' });
    await user.type(within(form).getByLabelText('Code'), 'facts-2');
    await user.type(within(form).getByLabelText('Name'), 'More templates');
    await user.selectOptions(within(form).getByLabelText('Kind of connection'), 'cove.facts');
    const config = within(form).getByLabelText(/^Connection settings/);
    await user.click(config);
    await user.paste('{"password":"example"}');
    await user.click(within(form).getByRole('button', { name: 'Register connection' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('must not hold a credential');
    await user.clear(config);
    await user.click(within(form).getByRole('button', { name: 'Register connection' }));
    expect(await screen.findByText(/^Registered More templates/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'COVE templates' }));
    const app = await screen.findByRole('dialog', { name: 'COVE templates' });
    expect(within(app).getByRole('button', { name: 'More templates' })).toBeVisible();
  });

  it('lets an operator change the schedule but not the settings, and ask for a full run', async () => {
    const { user, calls } = renderApp('/integrations?site=west&source=relay', { user: 'operator.both' });
    const panel = await screen.findByRole('dialog', { name: 'Cipherazzi relay' });
    expect(screen.queryByRole('button', { name: /^(Connect|Add a connection to) /, hidden: true })).not.toBeInTheDocument();
    await user.click(within(panel).getByText('Change this connection'));
    expect(within(panel).queryByLabelText(/^Connection settings, JSON/)).not.toBeInTheDocument();
    const schedule = within(panel).getByLabelText(/^Run every/);
    await user.clear(schedule);
    await user.type(schedule, '2');
    await user.click(within(panel).getByRole('button', { name: 'Save connection' }));
    expect(await within(panel).findByRole('alert')).toHaveTextContent('A schedule is 5 to 44640 minutes.');
    await user.click(within(panel).getByRole('button', { name: 'Run in full' }));
    await user.click(within(panel).getByRole('button', { name: /^(Yes|Confirm|Run in full)/ }));
    await waitFor(() => expect(calls('/api/v1/connectors/00000000-0000-4000-8000-000000001112/runs')).toHaveLength(1));
    expect(await lastBody(calls('/api/v1/connectors/00000000-0000-4000-8000-000000001112/runs'))).toEqual({ full: true });
  });
});

describe('upload of templates and exports', () => {
  /** What was put into the form. The multipart encoding itself is covered by the G2 upload test. */
  function captureManifest() {
    const manifests: unknown[] = [];
    const append = FormData.prototype.append;
    vi.spyOn(FormData.prototype, 'append').mockImplementation(function (this: FormData, name: string, value: string | Blob) {
      if (name === 'manifest') manifests.push(JSON.parse(value as string));
      return append.call(this, name, value as Blob);
    });
    return manifests;
  }

  const upload = async (user: ReturnType<typeof renderApp>['user'], source: RegExp, file: string) => {
    const select = await screen.findByLabelText('Connection');
    await user.selectOptions(select, within(select).getByRole('option', { name: source }));
    await user.upload(screen.getByLabelText('File'), new File(['x'], file));
  };

  it('asks when a CSV owner template was written, and sends it', async () => {
    const manifests = captureManifest();
    const { user, calls } = renderApp('/boms/upload?site=west', {
      user: 'operator.both',
      override: (_, url) => (url.pathname === '/api/v1/imports/preview' ? problemResponse(422, 'invalid_manifest') : undefined),
    });
    await upload(user, /cove\.facts/, 'designation.csv');
    await user.type(screen.getByLabelText(/^Template written at/), BLANK);
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    expect(screen.getByRole('alert')).toHaveTextContent('State when the file was written');
    expect(calls('/api/v1/imports/preview')).toHaveLength(0);
    await user.type(screen.getByLabelText(/^Template written at/), '2026-12-01 18:00');
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    await waitFor(() => expect(manifests).toHaveLength(1));
    expect(manifests).toEqual([
      { sourceCode: 'west-facts', fileName: 'designation.csv', format: 'csv', options: { generatedAt: '2026-12-01T18:00:00Z' } },
    ]);
  });

  it('asks nothing for a JSON template', async () => {
    const { user } = renderApp('/boms/upload?site=west', { user: 'operator.both' });
    await upload(user, /cove\.facts/, 'facts.json');
    expect(screen.queryByLabelText(/^Template written at/)).not.toBeInTheDocument();
  });

  it.each([
    ['software.csv', 'csv'],
    ['software.json', 'json'],
  ])('asks when %s was exported from Defender, which no form of it says', async (file, format) => {
    const manifests = captureManifest();
    const { user } = renderApp('/boms/upload?site=west', {
      user: 'operator.both',
      override: (_, url) => (url.pathname === '/api/v1/imports/preview' ? problemResponse(422, 'invalid_manifest') : undefined),
    });
    await upload(user, /defender\.vulnerability-export/, file);
    await user.type(screen.getByLabelText(/^Exported at/), '2026-12-01 18:00');
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    await waitFor(() => expect(manifests).toHaveLength(1));
    expect(manifests[0]).toMatchObject({ format, options: { exportedAt: '2026-12-01T18:00:00Z' } });
  });

  it('records the inventory classes that were not collected', async () => {
    const manifests = captureManifest();
    const { user } = renderApp('/boms/upload?site=west', {
      user: 'operator.both',
      override: (_, url) => (url.pathname === '/api/v1/imports/preview' ? problemResponse(422, 'invalid_manifest') : undefined),
    });
    await upload(user, /sccm\.inventory-export/, 'inventory.csv');
    await user.type(screen.getByLabelText(/^Exported at/), '2026-12-01 18:00');
    await user.click(screen.getByLabelText('Installed software'));
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    await waitFor(() => expect(manifests).toHaveLength(1));
    expect(manifests[0]).toMatchObject({
      options: {
        collectedClasses: ['v_GS_INSTALLED_SOFTWARE'],
        unavailableClasses: ['v_GS_OPERATING_SYSTEM', 'v_GS_COVE_CRYPTO_PROVIDER'],
      },
    });
  });
});

describe('applications', () => {
  it('connects an application by its address, asking only what that application needs', async () => {
    const { user, calls } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await user.click(await screen.findByRole('button', { name: 'Connect Tenable' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect Tenable' });
    await user.click(within(panel).getByRole('button', { name: /^Connect to Security Center/ }));
    const form = within(panel).getByRole('form', { name: 'Connect to Security Center' });
    await user.type(within(form).getByLabelText(/^Name for this connection/), 'Head office scans');
    await user.type(within(form).getByLabelText(/^Security Center address/), 'https://sc.example.test');
    await user.type(within(form).getByLabelText(/^Repository numbers/), '1, 4');
    await user.type(within(form).getByLabelText(/^Stored access key/), 'tenable-access');
    await user.type(within(form).getByLabelText(/^Stored secret key/), 'tenable-secret');
    await user.click(within(form).getByRole('button', { name: 'Connect and test' }));
    // The mock has no such server, so the first test fails and the page says so instead of claiming a connection.
    expect(await within(panel).findByRole('alert')).toHaveTextContent('Saved, but the first test did not pass');
    const sent = calls('/api/v1/connectors').find(({ request }) => request.method === 'POST');
    expect(await sent?.request.clone().json()).toEqual({
      code: expect.stringMatching(/^tenable_head-office-scans-[0-9a-f]{4}$/) as string,
      name: 'Head office scans',
      adapterKind: 'tenable.security-center',
      config: {
        baseUrl: 'https://sc.example.test',
        repositoryIds: [1, 4],
        accessKeyRef: 'tenable-access',
        secretKeyRef: 'tenable-secret',
      },
      scheduleMinutes: 360,
    });
    await user.keyboard('{Escape}');
    const connected = await screen.findByRole('list', { name: 'Connected applications' });
    expect(await within(connected).findByRole('button', { name: 'Tenable' })).toBeVisible();
  });

  it('lets an administrator deploy a diver and shows the one-line install command once', async () => {
    const { user, calls } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await user.click(await screen.findByRole('button', { name: 'Add a connection to Cipherazzi' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect Cipherazzi' });
    await user.click(within(panel).getByRole('button', { name: /^Deploy a diver/ }));
    expect(await within(panel).findByText('This is a stand-in')).toBeVisible();
    const form = within(panel).getByRole('form', { name: 'Deploy Cipherazzi' });
    await user.type(within(form).getByLabelText(/^Name/), 'Lab diver');
    await user.type(within(form).getByLabelText(/^Where it will run/), 'lab-host-01, its own connections');
    await user.click(within(form).getByRole('button', { name: 'Create the install command' }));
    const command = await within(panel).findByLabelText('Install command');
    expect(command).toHaveTextContent(
      /^curl -fsSL http:\/\/localhost:3000\/divers\/install\/west\.mock-token-\d+ \| COVE_URL=http:\/\/localhost:3000 sh$/,
    );
    expect(within(panel).getByRole('status')).toHaveTextContent('Waiting for the host to enroll');
    const sent = calls('/api/v1/divers').find(({ request }) => request.method === 'POST');
    expect(await sent?.request.clone().json()).toEqual({
      kind: 'cipherazzi',
      name: 'Lab diver',
      target: 'lab-host-01, its own connections',
    });
    await user.keyboard('{Escape}');
    await user.click(await screen.findByRole('button', { name: 'Cipherazzi' }));
    const app = await screen.findByRole('dialog', { name: 'Cipherazzi' });
    expect(within(app).getByRole('button', { name: 'Lab diver' })).toBeVisible();
    expect(within(app).getByText('Waiting for its host')).toBeVisible();
  });

  it('offers a new install command for a diver that is already reporting, to update or move it', async () => {
    // The mock holds no enrolled diver, so the list is answered as if the one deployed here had enrolled.
    const mockApi: { handle?: (request: Request) => Promise<Response> } = {};
    const { user, mock } = renderApp('/integrations?site=west', {
      user: 'admin.both',
      override: (request, url) => {
        const list = mockApi.handle;
        if (request.method !== 'GET' || url.pathname !== '/api/v1/divers' || !list) return undefined;
        return list(request)
          .then((response) => response.json() as Promise<{ items: Record<string, unknown>[] }>)
          .then((body) =>
            Response.json({
              ...body,
              items: body.items.map((diver) => ({
                ...diver,
                status: 'connected',
                hostname: 'lab-host-01',
                enrolledAt: diver.requestedAt,
                lastSeenAt: diver.requestedAt,
                installExpiresAt: null,
              })),
            }),
          );
      },
    });
    mockApi.handle = (request) => Promise.resolve(mock.handle(request));
    await user.click(await screen.findByRole('button', { name: 'Add a connection to Cipherazzi' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect Cipherazzi' });
    await user.click(within(panel).getByRole('button', { name: /^Deploy a diver/ }));
    const form = await within(panel).findByRole('form', { name: 'Deploy Cipherazzi' });
    await user.type(within(form).getByLabelText(/^Name/), 'Lab diver');
    await user.type(within(form).getByLabelText(/^Where it will run/), 'lab-host-01, its own connections');
    await user.click(within(form).getByRole('button', { name: 'Create the install command' }));
    await within(panel).findByLabelText('Install command');
    await user.keyboard('{Escape}');
    await user.click(await screen.findByRole('button', { name: 'Cipherazzi' }));
    const app = await screen.findByRole('dialog', { name: 'Cipherazzi' });
    await user.click(await within(app).findByRole('button', { name: 'Lab diver' }));
    const detail = await screen.findByRole('dialog', { name: 'Lab diver' });
    expect(await within(detail).findByRole('heading', { name: 'Update or move this diver' })).toBeVisible();
    expect(within(detail).getByText(/it keeps its key and its history/)).toBeVisible();
    await user.click(within(detail).getByRole('button', { name: 'New install command' }));
    expect(await within(detail).findByLabelText('Install command')).toHaveTextContent(
      /divers\/install\/west\.mock-token-/,
    );
  });

  it('says how to connect under the form, and keeps two applications with the same kind of file apart', async () => {
    const { user, calls } = renderApp('/integrations?site=west', { user: 'admin.both' });
    // Applications that are not connected are grouped by what they cover.
    const certificates = await screen.findByRole('list', { name: 'Not connected: Certificates and keys' });
    expect(within(certificates).getByText('Azure Key Vault')).toBeVisible();
    await user.click(within(certificates).getByRole('button', { name: 'Connect AWS Certificate Manager' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect AWS Certificate Manager' });
    const how = within(panel).getByRole('region', { name: 'How to connect' });
    expect(how).toHaveTextContent('--includes keyTypes=RSA_1024,RSA_2048,RSA_3072,RSA_4096,EC_prime256v1');
    expect(how).toHaveTextContent('A file that holds a private key is refused whole');
    // Said at the top of the panel, and not again under the steps.
    expect(within(panel).getAllByText(/sample files only/)).toHaveLength(1);
    const form = within(panel).getByRole('form', { name: 'Send its certificates' });
    await user.type(within(form).getByLabelText(/^Name for this connection/), 'Production account');
    await user.click(within(form).getByRole('button', { name: 'Connect' }));
    expect(await within(panel).findByText('Production account is ready')).toBeVisible();
    const sent = calls('/api/v1/connectors').find(({ request }) => request.method === 'POST');
    expect(await sent?.request.clone().json()).toMatchObject({
      code: expect.stringMatching(/^aws-acm_production-account-[0-9a-f]{4}$/) as string,
      adapterKind: 'x509.certificate-bundle',
    });
    await user.keyboard('{Escape}');
    const connected = await screen.findByRole('list', { name: 'Connected applications' });
    expect(await within(connected).findByRole('button', { name: 'AWS Certificate Manager' })).toBeVisible();
    // Azure hands in the same kind of file, and is still not connected.
    expect(within(connected).queryByText('Azure Key Vault')).not.toBeInTheDocument();
    expect(within(screen.getByRole('list', { name: 'Not connected: Certificates and keys' })).getByText('Azure Key Vault')).toBeVisible();
  });

  it('says which ways were tried against real systems', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    await user.click(await screen.findByRole('button', { name: 'Connect Network scan' }));
    const panel = await screen.findByRole('dialog', { name: 'Connect Network scan' });
    const how = within(panel).getByRole('region', { name: 'How to connect' });
    expect(within(panel).getAllByText(/^Tried (in a lab|against real systems)/)).toHaveLength(1);
    expect(how).toHaveTextContent('The diver never logs in, tries a password or sends data.');
  });

  it('lets an operator send a file from the connection itself', async () => {
    renderApp('/integrations?site=west&source=west-facts', { user: 'operator.both' });
    const panel = await screen.findByRole('dialog', { name: 'Owner templates' });
    expect(within(panel).getByRole('heading', { name: 'Send a file' })).toBeVisible();
    expect(within(panel).getByRole('button', { name: 'Check this file' })).toBeVisible();
    // One connection is open, so there is nothing to choose.
    expect(within(panel).getByLabelText('Connection')).not.toBeVisible();
  });

  it('sets up COVE AI from Connections and offers it in the menu', async () => {
    const { user } = renderApp('/integrations?site=west', { user: 'admin.both' });
    // Few visits need this form, so it opens in the side panel.
    await user.click(await screen.findByText('Set up COVE AI'));
    expect(await screen.findByRole('region', { name: 'COVE AI' })).toBeVisible();
    const provider = await screen.findByLabelText('Provider');
    expect(provider).toHaveTextContent('Open WebUI');
    expect(provider).toHaveTextContent('LiteLLM');
    // The link keeps the site, and the time window once one is chosen.
    expect((await screen.findByRole('link', { name: 'COVE AI' })).getAttribute('href')).toMatch(
      /^\/chat\?site=west/,
    );
  });

  it('shows applications to an operator without the means to connect one', async () => {
    renderApp('/integrations?site=west', { user: 'operator.both' });
    expect(await screen.findByRole('list', { name: 'Connected applications' })).toBeVisible();
    expect(screen.queryByRole('button', { name: /^(Connect|Add a connection to) / })).not.toBeInTheDocument();
    expect(screen.getByText('A platform administrator adds connections.')).toBeVisible();
    expect(screen.queryByText(/Connect one to review/)).not.toBeInTheDocument();
  });
});

describe('the obligation library', () => {
  it('adds a published obligation as a draft with its source and shows the coming date', async () => {
    const { user } = renderApp('/plan/obligations', { user: 'steward.west' });
    await open(user, 'Add from the library');
    const panel = await screen.findByRole('dialog', { name: 'Add from the library' });
    expect(within(panel).getByText(/not legal advice/)).toBeVisible();
    const entry = (await within(panel).findByText('Support TLS 1.3')).closest('li') as HTMLElement;
    expect(entry).toHaveTextContent('Jan 2, 2030, U.S. Office of Management and Budget');
    expect(entry).toHaveTextContent('Read on Dec 27.');
    expect(within(entry).getByRole('link', { name: 'OMB Memorandum M-26-15', hidden: true })).toHaveAttribute('href', expect.stringMatching(/^https:\/\/www\.whitehouse\.gov\//));
    // A timeline its publisher will replace says so without being opened, and nothing else does.
    expect(within(panel).getAllByText(/^NIST announced on December 3, 2026 that it will soon release a revised deprecation timeline/)).toHaveLength(2);
    await user.click(within(entry).getByRole('button', { name: 'Add Support TLS 1.3' }));
    await waitFor(() => expect(within(entry).getByRole('status')).toHaveTextContent('Added'));
    // The draft is in the list behind the panel, before the obligation that already counts.
    const headings = screen.getAllByRole('heading', { level: 2, hidden: true }).map((heading) => heading.textContent);
    const added = headings.findIndex((text) => text?.includes('us-m-26-15-tls13: Support TLS 1.3 (Jan 2, 2030)'));
    expect(added).toBeGreaterThanOrEqual(0);
    expect(added).toBeLessThan(headings.findIndex((text) => text?.includes('fictional-kx')));
  });

  it('finds by authority, country or word, and keeps those without a day apart', async () => {
    const { user } = renderApp('/plan/obligations', { user: 'steward.west' });
    await open(user, 'Add from the library');
    const panel = within(await screen.findByRole('dialog', { name: 'Add from the library' }));
    const field = await panel.findByRole('searchbox', { name: 'Find a title, authority or country' });
    const shown = () => panel.queryAllByRole('listitem').length;
    const all = shown();
    expect(panel.getByRole('heading', { name: 'The source names no day' })).toBeVisible();
    for (const word of ['Germany', 'US', 'TLS 1.3']) {
      await user.clear(field);
      await user.type(field, word);
      expect(shown()).toBeGreaterThan(0);
      expect(shown()).toBeLessThan(all);
    }
    await user.clear(field);
    await user.type(field, 'nothing like it');
    expect(panel.getByText('No entry matches')).toBeVisible();
    expect(panel.queryByRole('heading', { name: 'The source names no day' })).not.toBeInTheDocument();
  });

  it('is not offered to people who cannot write obligations', async () => {
    renderApp('/plan/obligations');
    await table('Pending scope of fictional-kx');
    expect(screen.queryByRole('button', { name: 'Add from the library' })).not.toBeInTheDocument();
  });
});
