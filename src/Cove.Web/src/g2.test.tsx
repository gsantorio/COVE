import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { inDays } from '../mock/data';
import { problemResponse, renderApp, whole } from './test/render';

/** Node refuses to parse a boundary shorter than 27 characters. */
const BOUNDARY = 'cove-test-multipart-boundary-0001';

const nav = () => screen.findByRole('navigation', { name: 'Main' });

describe('overview at gate G2', () => {
  it('keeps coverage, capability, adoption and policy results apart', async () => {
    renderApp('/figures');
    const coverage = await screen.findByRole('region', { name: 'Do we have enough evidence on each system?' });
    expect(await within(coverage).findByText('5 of 9')).toBeVisible();
    expect(coverage).toHaveTextContent('systems with full, current evidence');
    for (const name of ['5 full systems', '2 partial systems', '1 stale system', '1 unseen system', '1 excluded system']) {
      expect(within(coverage).getByRole('link', { name: `${name}, show systems` })).toBeVisible();
    }
    const capability = screen.getByRole('region', { name: 'Can our servers offer quantum-safe key exchange?' });
    expect(await within(capability).findByText('3 of 5')).toBeVisible();
    expect(capability).toHaveTextContent('server addresses can.');
    for (const name of [
      '3 quantum-safe server addresses, show them',
      '1 not quantum-safe server address, show it',
      '1 server address not tested, show it',
    ]) {
      expect(within(capability).getByRole('link', { name })).toBeVisible();
    }
    const adoption = await screen.findByRole('region', { name: 'Are connections using quantum-safe key exchange?' });
    expect(within(adoption).getByText('6 of 10')).toBeVisible();
    const findings = await screen.findByRole('region', { name: 'Prioritized findings table' });
    const fictional = within(findings).getAllByText('Fictional policy');
    expect(fictional).toHaveLength(2);
    // A fact about the row, not a fault: a plain tag.
    expect(fictional[0]).toHaveClass('badge-neutral');
    expect(within(findings).getByText('Overdue')).toBeVisible();
    expect(within(findings).getByRole('link', { name: 'Payroll' })).toBeVisible();
    expect(within(findings).getByRole('link', { name: /^fnd-000001/ })).toBeVisible();
  });

  it('opens exactly the rows behind a coverage number', async () => {
    const { user, url } = renderApp('/figures');
    await user.click(await screen.findByRole('link', { name: '2 partial systems, show systems' }));
    expect(url().path).toBe('/inventory/systems');
    expect(url().params.get('coverage')).toBe('partial');
    expect(await screen.findByText('2 systems in the inventory')).toBeVisible();
    expect(screen.queryByText('HR Portal')).not.toBeInTheDocument();
  });

  it('says there is nothing to measure without a denominator', async () => {
    renderApp('/figures', { user: 'analyst.east' });
    const coverage = await screen.findByRole('region', { name: 'Do we have enough evidence on each system?' });
    expect(await within(coverage).findByText(/^No systems yet\./)).toBeVisible();
    const capability = screen.getByRole('region', { name: 'Can our servers offer quantum-safe key exchange?' });
    expect(await within(capability).findByText(/^No servers tested yet\./)).toBeVisible();
  });

  it('does not ask for findings the role cannot read, and leaves their section out', async () => {
    const { calls } = renderApp('/figures', { user: 'viewer.west' });
    await screen.findByRole('region', { name: 'Services that need attention' });
    expect(screen.queryByRole('region', { name: 'What needs fixing' })).not.toBeInTheDocument();
    expect(calls('/api/v1/findings')).toHaveLength(0);
  });
});

describe('authorization', () => {
  it('shows a refusal as not authorized, not as an empty list', async () => {
    renderApp('/findings', { user: 'viewer.west' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
    expect(screen.queryByText('No findings in this site')).not.toBeInTheDocument();
  });

  it('separates an empty list from a refusal', async () => {
    renderApp('/findings', { user: 'analyst.east' });
    expect(await screen.findByText('No findings in this site')).toBeVisible();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('leaves out areas the role cannot use', async () => {
    renderApp('/', { user: 'viewer.west' });
    const menu = await nav();
    expect(within(menu).queryByRole('link', { name: 'Findings and work' })).not.toBeInTheDocument();
    expect(within(menu).queryByRole('link', { name: 'Unplaced traffic' })).not.toBeInTheDocument();
    expect(within(menu).getByRole('link', { name: 'Reports' })).toBeInTheDocument();
  });

  it('offers policy approval only with the approval entitlement', async () => {
    renderApp('/readiness');
    expect(await screen.findByRole('heading', { name: 'Version 1' })).toBeVisible();
    expect(screen.getAllByText('Fictional policy').length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retire' })).not.toBeInTheDocument();
  });

  it('approves a draft after confirmation, sending its version', async () => {
    const { user, calls } = renderApp('/readiness', { user: 'reviewer.west' });
    const draft = await screen.findByRole('article', { name: 'Version 2' });
    await user.click(within(draft).getByRole('button', { name: 'Approve' }));
    const path = '/api/v1/policies/00000000-0000-4000-8000-000000000602/approve';
    expect(calls(path)).toHaveLength(0);
    await user.click(within(draft).getByRole('button', { name: 'Approve' }));
    expect(await within(draft).findByRole('button', { name: 'Activate' })).toBeVisible();
    expect(await calls(path)[0]?.request.json()).toEqual({ version: '702' });
  });

  it('retires the active policy only with a reason and a second person', async () => {
    const { user, calls, mock } = renderApp('/readiness', { user: 'reviewer.west' });
    const active = await screen.findByRole('article', { name: 'Version 1' });
    await user.type(within(active).getByLabelText('Why it should be retired'), 'Fictional reason');
    await user.click(within(active).getByRole('button', { name: 'Ask to retire' }));
    expect(await within(active).findByText(/Fictional reason The version stays in force/)).toBeVisible();
    expect(within(active).queryByRole('button', { name: 'Retire' })).not.toBeInTheDocument();
    const path = '/api/v1/policies/00000000-0000-4000-8000-000000000601/retire';
    expect(await calls(path)[0]?.request.json()).toEqual({ version: '701', reason: 'Fictional reason' });
    expect(mock.user).toBe('reviewer.west');
    await user.click(within(active).getByRole('button', { name: 'Keep this version' }));
    expect(await within(active).findByRole('button', { name: 'Ask to retire' })).toBeVisible();
  });

  it('hides verification from people who cannot verify', async () => {
    renderApp('/work/wk-000001', { user: 'owner.west' });
    expect(await screen.findByText('Your roles in this site cannot verify changes.')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Verify and close' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Return to in progress' })).toBeVisible();
  });

  it('hides report controls without the export entitlement', async () => {
    renderApp('/reports', { user: 'reviewer.west' });
    expect(await screen.findByText(/Your account cannot request or download reports\. An instance administrator can give your account this right/)).toBeVisible();
    expect(await screen.findByText('Ready')).toBeVisible();
    expect(screen.queryByRole('button', { name: /Request report|Download/ })).not.toBeInTheDocument();
  });

  it('opens Connections to integration operators and platform administrators only', async () => {
    for (const user of ['analyst.west', 'auditor.west', 'viewer.west']) {
      const closed = renderApp('/integrations?source=relay', { user });
      expect(await screen.findByText('Not included in your role')).toBeVisible();
      expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Connections');
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
      expect(within(await nav()).queryByRole('link', { name: 'Connections' })).not.toBeInTheDocument();
      // Closed in the console already: nothing is asked for that the server would only refuse.
      for (const path of ['connectors', 'connectors/status', 'divers', 'divers/kinds'])
        expect(closed.calls(`/api/v1/${path}`)).toHaveLength(0);
      cleanup();
    }
    renderApp('/integrations?source=relay', { user: 'operator.both' });
    const dialog = await screen.findByRole('dialog', { name: 'Cipherazzi relay' });
    expect(dialog).toHaveTextContent('The source sequence went backwards');
    expect(within(dialog).getByRole('button', { name: 'Run now' })).toBeVisible();
  });
});

describe('findings and work', () => {
  it('shows missing priority inputs, the next action and the evidence', async () => {
    const path = '/api/v1/findings/fnd-000001';
    const { user, url, mock } = renderApp('/findings/fnd-000001', {
      // The owners of the sample state how long their data must stay secret, so the gap is made here.
      override: async (request, { pathname }) => {
        if (pathname !== path) return mock.handle(request);
        const found = (await (await mock.handle(request)).json()) as Schemas['FindingDetail'];
        const { priority } = found.summary;
        priority.factors = priority.factors.map((row) =>
          row.factor === 'longLivedSensitivity' ? { ...row, value: null, missing: true } : row,
        );
        return Response.json(found);
      },
    });
    await user.click(await screen.findByText('Priority factors'));
    const factors = await screen.findByRole('region', { name: 'Priority factors table' });
    expect(within(factors).getAllByText('Missing input')).toHaveLength(1);
    await user.click(screen.getByText('How to check it, and how to undo it'));
    expect(screen.getByText('OpenJDK 21.0.5')).toBeVisible();
    await user.click(screen.getByText('Assessments and evidence (1)'));
    await user.click(screen.getByRole('button', { name: /^Open evidence 1 of 2/ }));
    expect(url().params.get('observation')).toBe('00000000-0000-4000-8000-000000001007');
    expect(await screen.findByRole('dialog', { name: 'Evidence' })).toBeVisible();
  });

  it('marks late evidence and a regression in the history', async () => {
    const event = { at: '2026-12-03T00:00:00Z', actor: 'system', toStatus: null, note: null, knownAsOf: null, details: null };
    const { mock } = renderApp('/services');
    const detail = await mock.handle(new Request('http://localhost/api/v1/findings/fnd-000001'));
    const body = (await detail.json()) as { history: unknown[] };
    body.history.push({ ...event, kind: 'lateEvidence', fromStatus: null }, { ...event, kind: 'reopened', fromStatus: null });
    document.body.innerHTML = '';
    const { user } = renderApp('/findings/fnd-000001', {
      override: (_, { pathname }) => (pathname === '/api/v1/findings/fnd-000001' ? Response.json(body) : undefined),
    });
    await user.click(await screen.findByText('History (3)'));
    expect(await screen.findByText('Late evidence, did not reopen')).toBeVisible();
    expect(screen.getByText('Regression, reopened')).toBeVisible();
  });

  it('shows supplier promises and dates that do not fit on the work item', async () => {
    const { mock } = renderApp('/work/wk-000001', {
      // The change of the sample is on record, so its own dates raise nothing. This is the server's sentence before that.
      override: async (request, { pathname }) => {
        if (pathname !== '/api/v1/work-items/wk-000001') return mock.handle(request);
        const item = (await (await mock.handle(request)).json()) as Schemas['WorkItem'];
        return Response.json({ ...item, dateWarnings: ['Only 22 days are left, but this kind of change needs 30 days.'] });
      },
    });
    expect(await screen.findByText('Dates that do not fit together')).toBeVisible();
    expect(await screen.findByRole('region', { name: 'Supplier and lead time table' })).toHaveTextContent('needs release 5.0.0');
    expect(screen.getByRole('link', { name: '1 supplier or lead time limit below' })).toBeVisible();
  });

  it('sends the version when verifying and explains stale evidence', async () => {
    const { user, calls } = renderApp('/work/wk-000001', { user: 'reviewer.west' });
    await user.click(await screen.findByRole('button', { name: 'Verify and close' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Not verified: not enough fresh evidence after the change');
    expect(alert).toHaveTextContent('0 of 3 required samples');
    expect(alert).toHaveTextContent('stale_evidence');
    const [sent] = calls('/api/v1/work-items/wk-000001/transitions');
    expect(await sent?.request.json()).toEqual({ to: 'verifiedClosed', version: '901' });
    expect(sent?.request.headers.get('X-CSRF-Token')).toBe('mock-csrf-token');
    // The item and its finding both keep their status.
    expect(screen.getAllByText('Awaiting verification')).toHaveLength(2);
  });

  it('creates and assigns a work item, then uses the new version', async () => {
    const { user, calls } = renderApp('/findings/fnd-000002');
    await user.click(await screen.findByRole('button', { name: 'Create work item' }));
    await user.click(screen.getByRole('button', { name: 'Create' }));
    await user.click(await screen.findByRole('link', { name: 'Open work item wk-000002' }));
    await user.click(await screen.findByRole('button', { name: 'Use my account' }));
    await user.type(screen.getByLabelText('Due date'), '2099-01-31');
    await user.click(screen.getByRole('button', { name: 'Assign' }));
    await user.click(await screen.findByRole('button', { name: 'Start work' }));
    expect(await screen.findByRole('button', { name: 'Record change' })).toBeVisible();
    const bodies = await Promise.all(
      calls('/api/v1/work-items/wk-000002/transitions').map(({ request }) => request.json() as Promise<{ version: string }>),
    );
    expect(bodies[0]).toMatchObject({ to: 'assigned', assignee: 'demo|analyst.west', dueDate: '2099-01-31', version: '902' });
    expect(bodies[1]).toMatchObject({ to: 'inProgress' });
    expect(bodies[1]?.version).not.toBe('902');
  });

  it('no longer calls the assignee wrong once "Use my account" has filled it in', async () => {
    const { user } = renderApp('/findings/fnd-000002');
    await user.click(await screen.findByRole('button', { name: 'Create work item' }));
    await user.click(screen.getByRole('button', { name: 'Create' }));
    await user.click(await screen.findByRole('link', { name: 'Open work item wk-000002' }));
    await user.click(await screen.findByRole('button', { name: 'Assign' }));
    const assignee = screen.getByLabelText('Assignee account ID');
    expect(assignee).toHaveAccessibleDescription('Fill this in.');
    await user.click(screen.getByRole('button', { name: 'Use my account' }));
    expect(assignee).toHaveValue('demo|analyst.west');
    expect(assignee).not.toHaveAttribute('aria-invalid');
    expect(screen.queryByText('Fill this in.')).not.toBeInTheDocument();
  });

  it('offers the current version after a concurrent change', async () => {
    let refuse = true;
    const { user, calls } = renderApp('/work/wk-000001', {
      user: 'reviewer.west',
      override: (_, { pathname }) =>
        refuse && pathname.endsWith('/transitions') ? problemResponse(409, 'stale_version') : undefined,
    });
    await user.click(await screen.findByRole('button', { name: 'Return to in progress' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Someone else changed this record first');
    refuse = false;
    const reads = calls('/api/v1/work-items/wk-000001').length;
    await user.click(screen.getByRole('button', { name: 'Load the current version' }));
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
    expect(calls('/api/v1/work-items/wk-000001').length).toBe(reads + 1);
  });

  it('requests an exception that its requester cannot decide', async () => {
    const { user, mock } = renderApp('/findings/fnd-000001');
    await user.click(await screen.findByRole('button', { name: 'Request an exception' }));
    await user.type(await screen.findByLabelText('Justification'), 'Fictional reason');
    // One year is the most, and both answers are asked for, not optional.
    const measures = screen.getByLabelText('Compensating measures: what limits the risk meanwhile');
    const exposure = screen.getByLabelText('Residual exposure: what stays exposed meanwhile');
    expect(measures).toBeRequired();
    expect(exposure).toBeRequired();
    await user.type(measures, 'Fictional measure');
    await user.type(exposure, 'Fictional exposure');
    await user.type(screen.getByLabelText('Expires at the start of (UTC)'), '2099-01-31');
    await user.click(screen.getByRole('button', { name: 'Request exception' }));
    expect(await screen.findByText(/expires within 366 days/)).toBeVisible();
    await user.clear(screen.getByLabelText('Expires at the start of (UTC)'));
    await user.type(
      screen.getByLabelText('Expires at the start of (UTC)'),
      inDays(90),
    );
    await user.click(screen.getByRole('button', { name: 'Request exception' }));
    expect(await screen.findByText('exc-000001')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Record decision' })).not.toBeInTheDocument();
    expect(mock.user).toBe('analyst.west');
  });
});

describe('rules', () => {
  it('counts each result separately and never folds missing evidence into a pass', async () => {
    const { user, calls } = renderApp('/readiness/evaluate');
    await user.click(await screen.findByRole('button', { name: 'Evaluate' }));
    expect(await screen.findByText('Evaluation finished')).toBeVisible();
    const authentication = screen.getByRole('list', { name: 'Counts for auth-server' });
    expect(authentication).toHaveTextContent('0 pass');
    expect(authentication).toHaveTextContent('2 insufficient evidence');
    expect(screen.getByRole('list', { name: 'Counts for kx-clients' })).toHaveTextContent('1 fail');
    const [sent] = calls('/api/v1/policies/00000000-0000-4000-8000-000000000601/evaluate');
    expect(await sent?.request.json()).toEqual({
      from: '2026-12-01T00:00:00Z',
      to: '2026-12-02T00:00:00Z',
      simulate: false,
    });
  });

  it('explains that a simulation needs a snapshot', async () => {
    const { user } = renderApp('/readiness/evaluate');
    await user.click(await screen.findByRole('checkbox', { name: /Simulate/ }));
    await user.click(screen.getByRole('button', { name: 'Evaluate' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose a snapshot for a simulation');
  });

  it('creates a snapshot of the window and compares two', async () => {
    const { user } = renderApp('/readiness/snapshots?site=west&from=2026-11-01T00:00:00Z&to=2026-11-02T00:00:00Z');
    await user.type(await screen.findByLabelText('Name'), 'Earlier day');
    await user.click(screen.getByRole('button', { name: 'Create snapshot' }));
    expect(await screen.findByText('Created snp-000002.')).toBeVisible();
    await user.selectOptions(await screen.findByLabelText('Baseline'), 'snp-000001');
    await user.selectOptions(screen.getByLabelText('Compare with'), 'snp-000002');
    expect(await screen.findByText('Different samples')).toBeVisible();
    expect(await screen.findByText('Payroll / Clients → gateway')).toBeVisible();
  });
});

describe('unplaced traffic', () => {
  it('requires a reason and sends the chosen asset', async () => {
    const { user, calls } = renderApp('/matching', { user: 'steward.west' });
    const candidate = await screen.findByRole('article', { name: 'Machine: KIOSK-04 to files.example.test' });
    const card = within(candidate);
    await user.selectOptions(card.getByLabelText('Decision'), 'confirm');
    await user.type(card.getByLabelText('Reason'), 'Label checked');
    await user.click(card.getByRole('button', { name: 'Record decision' }));
    expect(card.getByRole('alert')).toHaveTextContent('Choose what to confirm');
    await user.selectOptions(card.getByLabelText(/^Match to confirm/), 'kiosk-04a');
    await user.click(card.getByRole('button', { name: 'Record decision' }));
    await waitFor(() => expect(candidate).not.toBeInTheDocument());
    const [sent] = calls('/api/v1/matches/00000000-0000-4000-8000-000000000951/decisions');
    expect(await sent?.request.json()).toEqual({
      decision: 'confirm',
      reason: 'Label checked',
      assetId: '00000000-0000-4000-8000-000000000311',
    });
  });

  it('only reads for an analyst', async () => {
    renderApp('/matching');
    await screen.findByRole('article', { name: /KIOSK-04/ });
    expect(screen.queryByRole('button', { name: 'Record decision' })).not.toBeInTheDocument();
  });
});

describe('inventory, bills and sources', () => {
  it('names certificates without an observed binding and filters by expiry', async () => {
    const { user, calls } = renderApp('/inventory/certificates');
    const table = await screen.findByRole('region', { name: 'Certificates table' });
    expect(within(table).getAllByText('No observed binding')).toHaveLength(3);
    // An export that names a server is no sight of it.
    expect(table).toHaveTextContent('payroll.example.test:443, server certificate, declared, not seen in use');
    await user.selectOptions(screen.getByLabelText('Expiry'), '30');
    expect(await screen.findByText('2 certificates')).toBeVisible();
    expect(calls('/api/v1/certificates').at(-1)?.url.searchParams.get('expiringWithinDays')).toBe('30');
  });

  it('sends an inventory search to the API', async () => {
    const { user, calls } = renderApp('/inventory/assets');
    await user.type(await screen.findByLabelText('Name, alias or client group'), 'kiosk{Enter}');
    expect(await screen.findByText('2 machines')).toBeVisible();
    expect(calls('/api/v1/assets').at(-1)?.url.searchParams.get('search')).toBe('kiosk');
  });

  it('publishes an upload only after its preview is committed', async () => {
    // Vitest cannot read a jsdom file, so the parts are recorded here and passed on written out. A browser encodes them itself.
    const append = vi.fn();
    const native = FormData;
    vi.stubGlobal(
      'FormData',
      class {
        append = append;
      },
    );
    const part = (name: string, body: string) => `--${BOUNDARY}\r\nContent-Disposition: form-data; name="${name}"\r\n\r\n${body}\r\n`;
    const { user, requests, mock } = renderApp('/boms/upload', {
      user: 'operator.both',
      override: (request, { pathname }) => {
        if (pathname !== '/api/v1/imports/preview') return undefined;
        vi.stubGlobal('FormData', native);
        return mock.handle(
          new Request(request.url, {
            method: 'POST',
            headers: { ...Object.fromEntries(request.headers), 'content-type': `multipart/form-data; boundary=${BOUNDARY}` },
            body: `${part('manifest', String(append.mock.calls[0]?.[1]))}${part('file', '{}')}--${BOUNDARY}--\r\n`,
          }),
        );
      },
    });
    const file = new File(['{}'], 'payroll.cdx.json', { type: 'application/json' });
    await user.upload(await screen.findByLabelText('File'), file);
    await user.click(screen.getByRole('button', { name: 'Check this file' }));
    const commit = await screen.findByRole('button', { name: 'Save what was checked' }, { timeout: 5000 });
    const posts = () => requests.filter(({ method }) => method === 'POST').map(({ url }) => new URL(url).pathname);
    expect(posts()).toEqual(['/api/v1/imports/preview']);
    expect(JSON.parse(String(append.mock.calls[0]?.[1]))).toEqual({ sourceCode: 'cbom', fileName: 'payroll.cdx.json' });
    expect(append.mock.calls[1]).toEqual(['file', file]);
    await user.click(commit);
    await waitFor(() => expect(posts()).toHaveLength(2));
    expect(posts()[1]).toMatch(/^\/api\/v1\/imports\/imp-\d+\/commit$/);
  }, 10_000);

  it('reports a failed connection test as failed', async () => {
    const { user } = renderApp('/integrations?source=relay', { user: 'operator.both' });
    await user.click(await screen.findByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('The connection test did not pass')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Run now' }));
    expect(await screen.findByText('The source stopped and needs reconciliation')).toBeVisible();
    await user.click(screen.getByText('Technical details'));
    expect(screen.getByText('relay.example.test')).toBeVisible();
  });
});

describe('reports', () => {
  it('requests the selected window and lists the finished job', async () => {
    const { user, calls } = renderApp('/reports');
    await user.selectOptions(await screen.findByLabelText('Format'), 'json');
    await user.click(screen.getByRole('button', { name: 'Request report' }));
    expect(await screen.findByRole('button', { name: 'Download rpt-000002' })).toBeVisible();
    const sent = calls('/api/v1/reports').find(({ request }) => request.method === 'POST');
    expect(await sent?.request.json()).toMatchObject({ kind: 'executiveReadiness', format: 'json', from: '2026-12-01T00:00:00Z' });
  });

  it('downloads findings and changes as JSON lines, every page of them, from the start of the window', async () => {
    let file: Blob | undefined;
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: (blob: Blob) => ((file = blob), 'blob:x'), revokeObjectURL: () => undefined }));
    const { user, calls } = renderApp('/reports');
    await user.click(await screen.findByRole('button', { name: 'Download JSON lines' }));
    expect(await screen.findByText('Saved 2 lines as cove-events-west.jsonl.')).toBeVisible();
    expect(calls('/api/v1/events').map(({ url }) => url.search)).toEqual(['?since=2026-12-01T00%3A00%3A00Z', '?after=page-2']);
    expect(file?.size).toBeGreaterThan(100);
  });

  it('offers the JSON lines to nobody who would be refused', async () => {
    renderApp('/reports', { user: 'reviewer.west' });
    await screen.findByText(/Your account cannot request or download reports/);
    expect(screen.queryByRole('button', { name: 'Download JSON lines' })).not.toBeInTheDocument();
  });
});

describe('home and systems', () => {
  it('gives one answer and one next step, and keeps the menu to four pages', async () => {
    renderApp('/?site=west');
    expect(await screen.findByText('Not yet. 2 of 5 server addresses still need work.')).toBeVisible();
    expect(screen.getByText('Next step')).toBeVisible();
    const menu = await nav();
    const more = within(menu).getByText(/^More/).closest('details') as HTMLElement;
    const main = within(menu)
      .getAllByRole('link')
      .filter((link) => !more.contains(link));
    expect(main.map((link) => link.textContent)).toEqual(['Home', 'Systems', 'Certificates', 'Traffic']);
    expect(more).not.toHaveAttribute('open');
  });

  it('keeps Connections under Admin, for who may open it', async () => {
    for (const [user, pages] of [
      ['admin.both', ['Connections', 'Compare sites', 'People and roles', 'Audit trail']],
      ['operator.both', ['Connections', 'Compare sites', 'People and roles']],
    ] as const) {
      renderApp('/?site=west', { user });
      const admin = within(await nav()).getByRole('group', { name: 'Admin' });
      expect(within(admin).getAllByRole('link').map((link) => link.textContent)).toEqual(pages);
      cleanup();
    }
  });

  it('gives an administrator Code among the records, and no other page of single records', async () => {
    renderApp('/?site=west', { user: 'admin.both' });
    const records = within(await nav()).getByRole('group', { name: 'Records' });
    expect(within(records).getAllByRole('link').map((link) => link.textContent)).toEqual([
      'Inventory',
      'Code',
      'CBOMs',
    ]);
  });

  it('folds everything else under More in three named groups, with nothing listed twice', async () => {
    const { user } = renderApp('/?site=west', { user: 'analyst.both' });
    const menu = await nav();
    await user.click(within(menu).getByText(/^More/));
    const group = (name: string) =>
      within(within(menu).getByRole('group', { name }))
        .getAllByRole('link')
        .map((link) => link.textContent);
    expect(group('Work')).toEqual(['Findings and work', 'Rules', 'Plan', 'Reports']);
    expect(group('Records')).toEqual(['Inventory', 'Dependencies', 'Suppliers', 'Code', 'CBOMs', 'Unplaced traffic']);
    // An analyst does not read the audit trail, so it is not offered.
    expect(group('Admin')).toEqual(['Compare sites', 'People and roles']);
    // Services is a tab of Inventory and the figures are one link away from Home, so neither is a menu entry.
    expect(within(menu).queryByRole('link', { name: 'Services' })).not.toBeInTheDocument();
    expect(within(menu).queryByRole('link', { name: 'All figures' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All figures' }).getAttribute('href')).toMatch(/^\/figures\?site=west/);
  });

  it('keeps Inventory to six tabs and one list for the rest', async () => {
    const { user, url } = renderApp('/inventory/systems?site=west');
    const views = await screen.findByRole('navigation', { name: 'Inventory views' });
    expect(within(views).getAllByRole('link').map((link) => link.textContent)).toEqual([
      'All systems',
      'Services',
      'Server addresses',
      'Machines',
      'Exclusions',
      'Merged machines',
    ]);
    const more = within(views).getByRole('combobox', { name: 'More inventory views' });
    expect(within(more).getAllByRole('option')).toHaveLength(8);
    await user.selectOptions(more, 'Exposure');
    await waitFor(() => expect(url().path).toBe('/inventory/exposure'));
    // The list shows the view you are on, as a tab would.
    expect(within(screen.getByRole('navigation', { name: 'Inventory views' })).getByRole('combobox')).toHaveValue(
      '/inventory/exposure',
    );
  });

  it('lists each system with its addresses and says which are not quantum-safe', async () => {
    renderApp('/systems?site=west');
    expect(await screen.findByRole('heading', { name: 'Systems' })).toBeVisible();
    expect((await screen.findAllByText(/quantum-safe/i)).length).toBeGreaterThan(1);
    // A machine that answers SSH says what it runs, and its SSH address is told apart from a web one.
    expect(screen.getByText(/· Linux \(Ubuntu\)$/)).toBeVisible();
    const ssh = screen.getByText(whole('hr-portal.example.test:22'), { selector: 'li *' }).closest('li');
    expect(ssh).toHaveTextContent('SSH login');
    expect(ssh).toHaveTextContent('Quantum-safe key exchange');
    expect(ssh).toHaveTextContent('Weak today: Cipher aes128-cbc; MAC hmac-md5. Switch them off.');
    // What the verdict and the advice rest on is folded, below who is working on it.
    const portal = ssh?.closest('details') as HTMLElement;
    const facts = within(portal).getByText('Certificate and test details').closest('details');
    expect(facts).not.toHaveAttribute('open');
    expect(facts).toHaveTextContent('sntrup761x25519-sha512@openssh.com');
    expect(facts).toHaveTextContent('not a NIST standard');
    expect(facts).toHaveTextContent('Host keysNot quantum-safe yet');
    expect(facts).toHaveTextContent('CBC mode is unsafe in SSH.');
    expect(facts).toHaveTextContent('MACshmac-sha2-256-etm@openssh.com, hmac-sha2-256, hmac-md5');
    // The certificate is a fact of its own beside the key exchange.
    expect(screen.getByText(whole('payroll.example.test:443')).closest('li')).toHaveTextContent(
      'Not quantum-safe yet: RSA, 3072-bit, signs with rsa_pss_rsae_sha256',
    );
    const why = screen.getByText(/^1 of 2 TLS servers with quantum-safe key exchange/).closest('details');
    expect(why).toHaveTextContent('Why key exchange comes first');
    expect(why).not.toHaveAttribute('open');
  });

  it('lists the authorities that outlive the threat date, and none without one', async () => {
    const title = 'Authorities that outlive the threat date';
    const { mock } = renderApp('/certificates?site=west');
    await screen.findByRole('heading', { name: 'All certificates' });
    expect(screen.queryByRole('heading', { name: title })).not.toBeInTheDocument();
    cleanup();
    renderApp('/certificates?site=west', {
      override: async (request, { pathname }) => {
        if (pathname !== '/api/v1/certificates') return mock.handle(request);
        const held = (await (await mock.handle(request)).json()) as { items: { subjectCommonName: string | null }[] };
        const items = held.items.filter(({ subjectCommonName }) => subjectCommonName === 'Example Test Root CA');
        return Response.json({
          ...held,
          outlivingAuthorities: { threatDate: '2035-01-01', yearOnly: true, total: 1, items },
        });
      },
    });
    const card = (await screen.findByRole('heading', { name: title })).closest('section');
    expect(card).toHaveTextContent('1 certificate authority is still valid when the threat date (2035) comes');
    expect(card).toHaveTextContent('Expires Jan 1, 2046');
    expect(card).toHaveTextContent('There is nothing to re-key today.');
    expect(screen.getAllByText(/^Still valid after the threat date/)).toHaveLength(1);
  });

  it('shows certificates by time left and lets an alert be added and fire', async () => {
    const { user, calls } = renderApp('/certificates?site=west', { user: 'steward.west' });
    expect(await screen.findByRole('list', { name: 'Certificates by time left' })).toBeVisible();
    expect(
      screen.getByText(/A certificate that expired more than 30 days ago counts only if it was seen on a server, or an export puts it on one\./),
    ).toBeVisible();
    const form = await screen.findByRole('form', { name: 'Add an alert' });
    await user.type(within(form).getByLabelText(/^Name/), 'Everything');
    await user.clear(within(form).getByLabelText(/^Days before expiry/));
    await user.type(within(form).getByLabelText(/^Days before expiry/), '3650');
    await user.click(within(form).getByRole('button', { name: 'Add alert' }));
    expect(await screen.findByText(/\d+ firing/)).toBeVisible();
    const post = calls('/api/v1/certificate-alerts').find((call) => call.request.method === 'POST');
    expect(post).toBeDefined();
  });
});
