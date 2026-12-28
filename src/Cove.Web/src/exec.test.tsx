import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { createMock } from '../mock/handler';
import { renderApp } from './test/render';

afterEach(() => vi.unstubAllGlobals());

/** What the mock answers when the console is not asked first. The real server's rules are tested in ReportTests.cs. */
const ask = (user: string, path: string, init?: RequestInit) =>
  createMock({ user }).handle(
    new Request(`http://localhost/api/v1${path}`, { ...init, headers: { 'X-Cove-Site': 'west', 'Content-Type': 'application/json' } }),
  );

describe('reports for an executive viewer', () => {
  it('lists the finished reports for leaders, with a download and nothing to request', async () => {
    const saved = vi.fn(() => 'blob:report');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: saved, revokeObjectURL: () => undefined }));
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { user } = renderApp('/reports', { user: 'viewer.west' });
    const list = await screen.findByRole('region', { name: 'Finished reports table' });
    expect(list).toHaveTextContent('Executive readiness');
    await user.click(within(list).getByRole('button', { name: 'Download rpt-000001' }));
    await waitFor(() => expect(saved).toHaveBeenCalledOnce());
    expect(screen.queryByRole('button', { name: /Request/ })).not.toBeInTheDocument();
    expect(screen.queryByText(/cannot request or download/)).not.toBeInTheDocument();
  });

  it.each([
    [['auditor', 'analyst'], /Ask an? .* in this site who has the right to create reports\./],
    [[], /^Nobody in this site has the right to create reports yet\./],
  ])('says who can make one when none is finished: %j', async (makers, text) => {
    renderApp('/reports', {
      user: 'viewer.west',
      override: (_, { pathname }) =>
        pathname === '/api/v1/reports' ? Response.json({ items: [], total: 0, makers }) : undefined,
    });
    expect(await screen.findByText(text)).toBeVisible();
    expect(screen.getByText('No finished report yet')).toBeVisible();
  });

  it('is refused a request in the mock as on the server, and another role a download', async () => {
    const body = JSON.stringify({ kind: 'executiveReadiness', format: 'pdf' });
    expect((await ask('viewer.west', '/reports', { method: 'POST', body })).status).toBe(403);
    expect((await ask('viewer.west', '/reports/rpt-000001/download')).status).toBe(200);
    expect((await ask('reviewer.west', '/reports/rpt-000001/download')).status).toBe(403);
  });
});

describe('where the exposure is', () => {
  const table = async () => within(await screen.findByRole('region', { name: 'Systems by impact and quantum status' }));

  it('counts every system once, worst impact first, with "not known" apart from safe', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'viewer.west' });
    const grid = await table();
    expect(grid.getAllByRole('columnheader').map((cell) => cell.textContent)).toEqual([
      'Business impact',
      'Not quantum-safe',
      'Not known',
      'Accepts quantum-safe',
    ]);
    const heads = grid.getAllByRole('rowheader').map((cell) => cell.textContent);
    expect(heads[0]).toBe('High');
    expect(heads.at(-1)).toBe('Impact not known');
    const { systems } = (await (await ask('viewer.west', '/coverage')).json()) as Schemas['Coverage'];
    const counts = grid.getAllByRole('cell').map((cell) => Number(cell.textContent));
    // An excluded system is said apart, as in every other count.
    const included = systems.filter(({ excluded }) => !excluded).length;
    expect(included).toBeLessThan(systems.length);
    expect(counts.reduce((sum, count) => sum + count, 0)).toBe(included);
    expect(screen.getByText(new RegExp(`^${included} systems, and ${systems.length - included} more excluded from scope\\.`))).toBeVisible();
  });

  it('opens exactly the systems behind each count', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'viewer.west' });
    const cells = (await table()).getAllByRole('link').map((link) => ({
      count: Number(link.textContent),
      href: link.getAttribute('href') as string,
    }));
    expect(cells.length).toBeGreaterThan(1);
    for (const { count, href } of cells) {
      cleanup();
      renderApp(href, { user: 'viewer.west' });
      const list = await screen.findByRole('region', { name: 'Systems table' });
      await waitFor(() => expect(within(list).getAllByRole('row')).toHaveLength(count + 1));
    }
  });
});

describe('exposure for an executive viewer', () => {
  it('shows the level with its inputs, and neither data sets nor paths', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'viewer.west' });
    const list = await screen.findByRole('region', { name: 'Exposure table' });
    await waitFor(() => expect(list).toHaveTextContent('Risk level, EU roadmap'));
    expect(list).toHaveTextContent(/High3 of 10 connections not quantum-safe, secret for 10 years or more, fix within 2 years\./);
    expect(list).not.toHaveTextContent(/Payroll ledger|Exposed path/);
    // The other statements stay closed, and are not offered.
    expect(screen.queryByRole('option', { name: 'Designations' })).not.toBeInTheDocument();
  });

  it('stays closed to a role that may not read the plan', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'operator.both' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Not included in your role');
  });
});
