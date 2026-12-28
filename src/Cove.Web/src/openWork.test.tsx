import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { covered, keyExchangeWork, workOf } from './components/openWork';
import { renderApp } from './test/render';

type Finding = Schemas['FindingDetail'];
const FINDING = '/api/v1/findings/fnd-000001';
const PAYROLL = '/services/00000000-0000-4000-8000-000000000101';

/** The sample finding, changed, as the page then reads it. */
async function openWith(change: (finding: Finding) => void, user?: string) {
  const { mock } = renderApp('/services');
  const finding = (await (await mock.handle(new Request(`http://localhost${FINDING}`))).json()) as Finding;
  cleanup();
  change(finding);
  return renderApp('/findings/fnd-000001', {
    user,
    override: (_, { pathname }) => (pathname === FINDING ? Response.json(finding) : undefined),
  });
}

/** What an element stands in. */
function around(element: Element, selector: string): HTMLElement {
  const found = element.closest<HTMLElement>(selector);
  if (!found) throw new Error(`Not inside ${selector}`);
  return found;
}

const next = async () => around(await screen.findByRole('heading', { name: 'Next action' }), 'section');

/** A check of what was seen after the recorded change. */
const after = (finding: Finding, result: Schemas['AssessmentResult']) =>
  finding.assessments.push({
    ...(finding.assessments[0] as Schemas['Assessment']),
    ...{ id: 'after', result, windowFrom: finding.evidenceFloor ?? '', windowTo: '2026-12-05T00:00:00Z' },
    ...{ sampleCount: 2, reason: `After the change: ${result}` },
  });

describe('work on the key exchange of a server', () => {
  const finding = (id: string, purpose: string) =>
    ({ id, publicId: id, purpose, systemName: 'HR Portal' }) as unknown as Schemas['FindingSummary'];
  const item = (publicId: string, ...findings: string[]) =>
    ({ publicId, systemName: findings.length > 0 ? null : 'HR Portal', findings: findings.map((id) => ({ id })) }) as unknown as Schemas['WorkItem'];
  const of = (findings: Schemas['FindingSummary'][], items: Schemas['WorkItem'][]) => workOf({ findings, items }, 'HR Portal', new Set());
  const renewal = finding('certificate', 'certificateSubjectKey');
  const exchange = finding('exchange', 'keyEstablishment');

  it('is not work on its certificate', () => {
    const work = of([renewal], [item('wk-7', 'certificate')]);
    expect(work.items).toHaveLength(1);
    expect(covered(work)).toBe(false);
    expect(keyExchangeWork(work)).toEqual({ item: undefined, finding: undefined });
  });

  it('is work started from the system, or for a finding about key exchange, whatever else is open', () => {
    const others = [item('wk-7', 'certificate')];
    expect(keyExchangeWork(of([renewal], [...others, item('wk-8')])).item?.publicId).toBe('wk-8');
    expect(keyExchangeWork(of([renewal, exchange], [...others, item('wk-9', 'exchange')])).item?.publicId).toBe('wk-9');
    const waiting = of([renewal, exchange], others);
    expect(keyExchangeWork(waiting)).toEqual({ item: undefined, finding: exchange });
    expect(covered(waiting)).toBe(true);
  });
});

describe('a system that is not quantum-safe and has no finding', () => {
  it('starts a work item from its row and opens it, with the type that fits', async () => {
    const { user, url, calls } = renderApp('/systems?site=west');
    await user.click(await screen.findByRole('button', { name: 'Start work on HR Portal' }));
    expect(screen.getByLabelText('Type')).toHaveValue('configurationChange');
    await user.click(screen.getByRole('button', { name: 'Create work item' }));
    expect(await screen.findByRole('heading', { name: 'wk-000002: Make HR Portal quantum-safe' })).toBeVisible();
    expect(url().path).toBe('/work/wk-000002');
    expect(screen.getByText(/started from a scan, not from a finding/)).toBeVisible();
    // The advice of Systems, and a ticket about the same.
    const about = around(screen.getByRole('heading', { name: 'System this change addresses' }), 'section');
    expect(about).toHaveTextContent('hr-portal.example.test:443');
    const advice = 'OpenSSL 3.5.4 supports quantum-safe key exchange.';
    expect(await within(about).findByText(/What it takes:/)).toHaveTextContent(`Only a setting${advice}`);
    await user.click(within(about).getByRole('button', { name: 'Draft a ticket' }));
    const panel = within(await screen.findByRole('dialog', { name: 'Draft a ticket' }));
    expect(panel.getByText(/^Written from this work item\./)).toBeVisible();
    const text = panel.getByRole<HTMLTextAreaElement>('textbox', { name: 'Ticket' }).value;
    expect(text).toContain(`What it takes: only a setting. ${advice}`);
    expect(text).toContain('Machine: web-hr-01');
    // The old methods on its SSH address go along, although the key exchange there is quantum-safe.
    expect(within(about).getByText(/^Weak today:/)).toHaveTextContent('Cipher aes128-cbc; MAC hmac-md5. Switch them off.');
    expect(text).toContain('Weak today on hr-portal.example.test:22: cipher aes128-cbc; MAC hmac-md5. Switch them off.');
    expect(about).toHaveTextContent('Scans run on their schedule. For one sooner, ask an');
    await user.keyboard('{Escape}');
    const sent = calls('/api/v1/work-items').find(({ request }) => request.method === 'POST');
    expect(await sent?.request.json()).toMatchObject({ type: 'configurationChange' });

    // Its row on Systems now holds the work item, and offers no second start.
    await user.click(screen.getByRole('link', { name: 'HR Portal' }));
    expect(await screen.findByRole('link', { name: 'wk-000002: Make HR Portal quantum-safe' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Start work on HR Portal' })).not.toBeInTheDocument();
  });

  it('offers nothing to a role that may not start work, and says that nobody has', async () => {
    renderApp('/systems?site=west', { user: 'auditor.west' });
    expect(await screen.findByText('Nobody has started work on this yet.')).toBeVisible();
    expect(screen.queryByRole('button', { name: /^Start work/ })).not.toBeInTheDocument();
  });

  it('says nothing about work to the help desk', async () => {
    const { calls } = renderApp('/systems?site=west', { user: 'helpdesk.west' });
    await screen.findByRole('heading', { name: /worst first/ });
    expect(screen.queryByText(/started work|open finding/)).not.toBeInTheDocument();
    expect(calls('/api/v1/findings')).toHaveLength(0);
    expect(calls('/api/v1/work-items')).toHaveLength(0);
  });

  it('shows an open finding on the row of its system', async () => {
    renderApp('/systems?site=west');
    expect(await screen.findByText(/1 open finding, overdue/)).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: /^fnd-000002: Timekeeping/, hidden: true })).toBeInTheDocument();
    expect(await screen.findByText(/No work requested yet, due Nov 30(, 2026)?$/)).toBeInTheDocument();
  });
});

describe('To fix on Home', () => {
  it('lists an overdue finding and opens it', async () => {
    const { user, url } = renderApp('/?site=west');
    const list = await screen.findByRole('list', { name: 'To fix' });
    const row = around(await within(list).findByText('Finding overdue, was due Nov 30'), 'li');
    expect(row).toHaveTextContent('Nobody has started work on it');
    await user.click(within(row).getByRole('link', { name: 'Timekeeping' }));
    expect(url().path).toBe('/findings/fnd-000002');
  });

  it('leaves out a finding that an approved exception covers', async () => {
    const { mock } = renderApp('/services');
    const read = await mock.handle(new Request('http://localhost/api/v1/findings?status=active'));
    const body = (await read.json()) as { items: Schemas['FindingSummary'][] };
    cleanup();
    for (const item of body.items) item.exceptionStatus = 'approved';
    const { calls } = renderApp('/?site=west', {
      override: (_, { pathname }) => (pathname === '/api/v1/findings' ? Response.json(body) : undefined),
    });
    await screen.findByRole('list', { name: 'To fix' });
    await waitFor(() => expect(calls('/api/v1/findings')).toHaveLength(1));
    expect(screen.queryByText(/Finding overdue/)).not.toBeInTheDocument();
  });
});

describe('the finding page', () => {
  it('names the machines to change under the next action', async () => {
    const { user, url } = await openWith((finding) => {
      finding.summary.status = 'open';
      finding.summary.workItem = null;
      finding.evidenceFloor = null;
      const [one] = finding.machines as [Schemas['FindingMachine']];
      finding.machines = Array.from({ length: 7 }, (_, index) => ({ ...one, name: `batch-${index + 1}` }));
      finding.machineCount = 60;
    });
    const panel = await next();
    expect(within(panel).getByRole('heading', { name: 'Machines to change (60)' })).toBeVisible();
    expect(within(panel).getByText('Show 2 more')).toBeVisible();
    expect(within(panel).getByText('The first 7 of 60, most connections first.')).toBeVisible();
    await user.click(within(panel).getByRole('button', { name: 'Open the newest connection of batch-1' }));
    expect(url().params.get('observation')).toBe('00000000-0000-4000-8000-000000001008');
  });

  it('says what everyone waits for after a change, and who closes it', async () => {
    renderApp('/findings/fnd-000001');
    const panel = await next();
    expect(panel).toHaveTextContent('Wait for new connections to confirm it.');
    expect(panel).toHaveTextContent('A reviewer who did not do the work closes it on wk-000001 after that.');
    // Nobody has to do the change again, so there is no ticket to write.
    expect(panel).not.toHaveTextContent('Upgrade the TLS stack');
    expect(screen.queryByRole('button', { name: 'Draft a ticket' })).not.toBeInTheDocument();
  });

  it('says that a change did not help, and what to do then', async () => {
    await openWith((finding) => after(finding, 'fail'));
    const panel = await next();
    expect(panel).toHaveTextContent('did not solve it: connections seen after it still fail');
    expect(panel).toHaveTextContent('Upgrade the TLS stack');
    expect(screen.getByText('After the change: fail', { selector: 'p' })).toBeVisible();
  });

  it('counts what was seen so far, and tells a reviewer to close it once it is confirmed', async () => {
    await openWith((finding) => after(finding, 'insufficientEvidence'));
    expect(await next()).toHaveTextContent('2 connections counted so far.');
    cleanup();
    await openWith((finding) => after(finding, 'pass'), 'reviewer.west');
    expect(await next()).toHaveTextContent(
      'Connections seen after the change meet the rule. If you did not do the work, close it on wk-000001.',
    );
  });

  it('offers no work and no exception to a role that may do neither', async () => {
    renderApp('/findings/fnd-000002', { user: 'auditor.west' });
    expect(await next()).toHaveTextContent('Nobody has started work on this yet.');
    expect(screen.queryByRole('button', { name: 'Create work item' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Request an exception' })).not.toBeInTheDocument();
  });
});

it('puts findings, work and the certificate at the top of a service', async () => {
  renderApp(`${PAYROLL}?site=west`);
  const open = around(await screen.findByRole('heading', { name: 'Open work' }), 'section');
  expect(within(open).getByRole('link', { name: /^fnd-000001/ })).toBeVisible();
  expect(within(open).getByRole('link', { name: 'wk-000001' })).toBeVisible();
  expect(await within(open).findByRole('link', { name: 'payroll.example.test' })).toBeVisible();
  // Its other certificate lasts more than a year: nothing to do yet.
  expect(within(open).queryByRole('link', { name: 'future-payroll.example.test' })).not.toBeInTheDocument();
  expect(screen.getByText('Responsibility and its history').closest('details')).not.toHaveAttribute('open');
});
