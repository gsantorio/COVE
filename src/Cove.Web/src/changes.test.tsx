import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { describe, expect, it, vi } from 'vitest';
import { createMock } from '../mock/handler.ts';
import type { Schemas } from './api/client';
import { createQueryClient } from './App';
import { SinceYesterday } from './components/changes';
import { DEMO_WINDOW, ScopeProvider } from './lib/scope';
import { problemResponse, renderApp } from './test/render';

const changes = (groups: Partial<Schemas['Changes']> = {}): Schemas['Changes'] => ({
  since: '2026-12-01T00:00:00Z',
  until: '2026-12-02T00:00:00Z',
  groups: [],
  notShown: [],
  ...groups,
});

async function card(answer?: Schemas['Changes']) {
  const mock = createMock({ user: 'analyst.west' });
  vi.stubGlobal('fetch', async (request: Request) =>
    answer && request.url.includes('/changes') ? Response.json(answer) : mock.handle(request),
  );
  const me = (await (await mock.handle(new Request('http://localhost/api/v1/me'))).json()) as Schemas['Me'];
  render(
    <QueryClientProvider client={createQueryClient({ retry: false })}>
      <MemoryRouter initialEntries={[`/?site=west&from=${DEMO_WINDOW.from}&to=${DEMO_WINDOW.to}`]}>
        <ScopeProvider me={me} site="west">
          <SinceYesterday />
        </ScopeProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return screen.findByRole('region', { name: /since yesterday/i });
}

describe('since yesterday', () => {
  it('says what changed in one line, worst first, and opens each list in the side panel', async () => {
    const at = '2026-12-01T12:00:00Z';
    const region = await card(
      changes({
        groups: [
          { kind: 'systems', total: 0, items: [] },
          { kind: 'programs', total: 23, items: [{ id: null, name: 'tool.exe', detail: null, at }] },
          { kind: 'outsideDestinations', total: 1, items: [{ id: null, name: 'new.example.test', detail: 'Not matched to a system', at }] },
          { kind: 'worseServers', total: 1, items: [{ id: 'e1', name: 'orders.example.test:443', detail: 'The newest test found none.', at }] },
        ],
      }),
    );
    const names = await within(region).findAllByRole('button');
    expect(names.map((name) => name.textContent)).toEqual([
      '1 server address got worse',
      '+1 outside destination',
      '+23 programs in traffic',
    ]);
    // The exact period is only in the panel.
    expect(region).not.toHaveTextContent('UTC');
    const user = userEvent.setup();
    await user.click(within(region).getByRole('button', { name: '+23 programs in traffic' }));
    const panel = await screen.findByRole('dialog', { name: 'New programs in traffic' });
    expect(panel).toHaveTextContent(/First seen since Dec 1(, 2026)? 00:00 \(UTC\)/);
    expect(panel).toHaveTextContent(/tool\.exeDec 1(, 2026)? 12:00And 22 more/);
    expect(within(panel).getByRole('link', { name: 'tool.exe' }).getAttribute('href')).toMatch(/^\/observations\?.*process=tool\.exe/);
    expect(within(panel).getByText('And 22 more.', { exact: false })).toBeVisible();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(within(region).getByRole('button', { name: '+23 programs in traffic' })).toHaveFocus();
  });

  it('says plainly that nothing changed, and what the role may not see', async () => {
    const region = await card(changes({ notShown: ['programs', 'certificates'] }));
    expect(await within(region).findByText('Nothing new since yesterday.')).toBeVisible();
    expect(within(region).getByText('Not counted for your role: programs in traffic, certificates.')).toBeVisible();
  });

  it('leaves the line out for a role that may not read it', async () => {
    const mock = createMock({ user: 'analyst.west' });
    const asked = vi.fn(() => problemResponse(403, 'forbidden'));
    vi.stubGlobal('fetch', async (request: Request) =>
      request.url.includes('/changes') ? asked() : mock.handle(request),
    );
    const me = (await (await mock.handle(new Request('http://localhost/api/v1/me'))).json()) as Schemas['Me'];
    const { container } = render(
      <QueryClientProvider client={createQueryClient({ retry: false })}>
        <MemoryRouter initialEntries={['/?site=west']}>
          <ScopeProvider me={me} site="west">
            <SinceYesterday />
          </ScopeProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );
    await waitFor(() => expect(container).toBeEmptyDOMElement());
    expect(asked).toHaveBeenCalled();
  });

  it('reads the contract the mock answers with', async () => {
    const region = await card();
    expect(await within(region).findByRole('button', { name: /^\+\d+ programs? in traffic$/ })).toBeVisible();
  });
});

describe('the list of connections', () => {
  it('searches with one box, keeps it in the address and downloads the same selection', async () => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => undefined }));
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { user, url, calls } = renderApp('/observations', { user: 'auditor.west' });
    await screen.findByRole('region', { name: 'Connections table' });
    const all = screen.getAllByRole('button', { name: /^Open evidence for/ }).length;
    await user.type(screen.getByRole('searchbox', { name: 'Contains' }), 'JAVA');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => expect(url().params.get('contains')).toBe('JAVA'));
    await waitFor(() =>
      expect(screen.getAllByRole('button', { name: /^Open evidence for/ }).length).toBeLessThan(all),
    );
    await user.click(await screen.findByRole('button', { name: 'Export this list (CSV)' }));
    await waitFor(() => expect(click).toHaveBeenCalled());
    const [list, file] = ['/api/v1/observations', '/api/v1/observations/export'].map((path) => calls(path).at(-1)?.url.searchParams);
    expect(file?.toString()).toBe(list?.toString());
    expect(file?.get('contains')).toBe('JAVA');
    click.mockRestore();
  });

  it('offers no download to a role without the export right', async () => {
    renderApp('/observations', { user: 'steward.west' });
    await screen.findByRole('region', { name: 'Connections table' });
    expect(screen.queryByRole('button', { name: /Export this list/ })).not.toBeInTheDocument();
  });
});

describe('a finding checked more than once', () => {
  it('keeps the two evidence periods apart and folds checks with the same answer', async () => {
    const mock = createMock({ user: 'analyst.west' });
    const path = '/api/v1/findings/fnd-000001';
    const finding = (await (await mock.handle(new Request(`http://localhost${path}`))).json()) as Schemas['FindingDetail'];
    const base = finding.assessments[0];
    if (!base) throw new Error('the mock finding has an assessment');
    const make = (id: string, createdAt: string, windowTo: string, failingCount: number) => ({ ...base, id, createdAt, windowTo, failingCount, deadlineNotProven: failingCount === 0 });
    const [change, checked] = ['2026-12-01T10:00:00Z', '2026-12-01T12:00:00Z'];
    renderApp('/findings/fnd-000001', {
      override: (_, url) =>
        url.pathname === path
          ? Response.json({
              ...finding,
              evidenceFloor: change,
              summary: { ...finding.summary, lastAssessedAt: checked },
              assessments: [
                make('a', checked, '2026-12-01T12:00:00Z', 0),
                make('b', '2026-12-01T13:00:00Z', '2026-12-01T09:00:00Z', 3),
                make('c', '2026-12-01T14:00:00Z', '2026-12-01T09:30:00Z', 3),
                make('d', '2026-12-01T15:00:00Z', '2026-12-01T10:00:00Z', 3),
                make('e', '2026-12-01T16:00:00Z', '2026-12-01T10:00:00Z', 4),
              ],
            } satisfies Schemas['FindingDetail'])
          : undefined,
    });
    const after = await screen.findByRole('region', { name: 'Assessments after the change' });
    expect(within(after).getAllByRole('row')).toHaveLength(2);
    expect(after).toHaveTextContent(/Dec 1(, 2026)? 12:00:00/);
    expect(after).toHaveTextContent('Deadline passed, not proven');
    const before = screen.getByRole('region', { name: 'Assessments before the change' });
    expect(within(before).getAllByRole('row')).toHaveLength(3);
    expect(before).toHaveTextContent(/Same answer 3 times since Dec 1(, 2026)? 13:00:00/);
    expect(screen.getByText(/there are two evidence periods/)).toHaveTextContent('is the last check of that period');
  });
});

it('lets the auditor download the plan without the export right', async () => {
  const mock = createMock({ user: 'auditor.west' });
  const me = (await (await mock.handle(new Request('http://localhost/api/v1/me'))).json()) as Schemas['Me'];
  renderApp('/plan', {
    user: 'auditor.west',
    override: (_, url) =>
      url.pathname === '/api/v1/me' ? Response.json({ ...me, entitlements: { ...me.entitlements, export: false } }) : undefined,
  });
  expect(await screen.findByRole('button', { name: 'Download the plan' })).toBeVisible();
});
