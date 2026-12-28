import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { PAYROLL_PATH, problemResponse, renderApp } from './test/render';

const TITLE = 'Fell back from quantum-safe';
const DAY = 'site=west&from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z';

const none: Schemas['FellBack'] = {
  window: { from: null, to: null, asOf: '2026-12-02T00:00:00Z', timezone: 'UTC' },
  ...{ testsFrom: '2025-12-02T00:00:00Z', connectionsFrom: '2026-09-03T00:00:00Z' },
  ...{ servers: 0, serverList: [], clients: 0, clientList: [], mixed: 0, notTested: 0, notTestedList: [], detailHidden: false },
};
const server = (over: Partial<Schemas['FellBackServer']> = {}): Schemas['FellBackServer'] => ({
  ...{ endpointId: 'e1', hostname: 'orders.example.test', port: 443, systemName: 'Orders', now: 'notQuantumSafe' },
  ...{ lastQuantumSafeAt: '2026-11-12T04:00:00Z', offered: ['X25519MLKEM768'], since: '2026-11-20T04:00:00Z' },
  ...{ lastTestedAt: '2026-12-01T04:00:00Z', offers: ['X25519'] },
  ...over,
});
const withAnswer = (path: string, answer: Partial<Schemas['FellBack']>) =>
  renderApp(path, { override: (_, url) => (url.pathname.endsWith('/fell-back') ? Response.json({ ...none, ...answer }) : undefined) });

describe('what fell back', () => {
  it('is one line on Home that opens the list, with the days and no cause claimed', async () => {
    renderApp(`/?${DAY}`);
    const line = await screen.findByRole('region', { name: TITLE });
    await userEvent.click(within(line).getByRole('button', { name: '1 server address and 1 client' }));
    const panel = await screen.findByRole('dialog', { name: TITLE });
    expect(panel).toHaveTextContent('hr-portal.example.test:443');
    expect(panel).toHaveTextContent(/Was quantum-safe on Oct 27(, 2026)?, classical since Nov 3/);
    expect(panel).toHaveTextContent(/batch-pay-02 with java\.exe to payroll\.example\.test:443/);
    expect(panel).toHaveTextContent('OpenJDK 21.0.5 before, OpenJDK 17.0.9 now.');
    expect(panel).toHaveTextContent('Usual causes:');
    expect(within(panel).getByRole('link', { name: 'Open Payroll' }).getAttribute('href')).toContain(PAYROLL_PATH);
  });

  it('is not on Home when nothing fell back, also when some clients are mixed', async () => {
    const { requests } = withAnswer(`/?${DAY}`, { mixed: 4, notTested: 1, notTestedList: [server({ now: 'notTested', since: null })] });
    await screen.findByRole('region', { name: /since yesterday/i });
    await waitFor(() => expect(requests.some(({ url }) => url.includes('/fell-back'))).toBe(true));
    expect(screen.queryByRole('heading', { name: TITLE })).not.toBeInTheDocument();
  });

  it('says on Home that it could not be read, because no line means that nothing fell back', async () => {
    renderApp(`/?${DAY}`, { override: (_, url) => (url.pathname.endsWith('/fell-back') ? problemResponse(500, 'internal') : undefined) });
    expect(await screen.findByText(/what fell back/i)).toBeVisible();
  });

  it('is on the page of the service it concerns, without names for a role without details', async () => {
    renderApp(`${PAYROLL_PATH}?${DAY}`, { user: 'viewer.west' });
    const section = await screen.findByRole('region', { name: TITLE });
    expect(section).toHaveTextContent('A client to payroll.example.test:443');
    expect(section).not.toHaveTextContent(/batch-pay|java\.exe|hr-portal/);
  });

  it('leads from a server to what its system needs, and says nothing where the system is not known', async () => {
    withAnswer(`${PAYROLL_PATH}?${DAY}`, { servers: 2, serverList: [server(), server({ endpointId: 'e2', hostname: 'lost.example.test', systemName: null })] });
    const section = await screen.findByRole('region', { name: TITLE });
    const links = within(section).getAllByRole('link', { name: /^See what .* needs$/ });
    expect(links.map((link) => link.getAttribute('href'))).toEqual([expect.stringMatching(/^\/systems\?.*system=Orders/)]);
  });

  it('keeps a weaker method, a server without a usable test and mixed clients apart from classical', async () => {
    withAnswer(`${PAYROLL_PATH}?${DAY}`, {
      servers: 1,
      serverList: [server({ now: 'weaker', offers: ['sntrup761x25519-sha512'] })],
      mixed: 2,
      notTested: 1,
      notTestedList: [server({ endpointId: 'e2', hostname: 'quiet.example.test', now: 'notTested', since: null })],
    });
    const section = await screen.findByRole('region', { name: TITLE });
    expect(section).toHaveTextContent(/Offered ML-KEM on Nov 12(, 2026)?, a quantum-safe method without it since Nov 20/);
    expect(section).toHaveTextContent('1 server address was quantum-safe, with no usable test since');
    expect(section).toHaveTextContent(/quiet\.example\.test:443Was quantum-safe on Nov 12(, 2026)?, not tested since\./);
    expect(section).toHaveTextContent('2 clients used both kinds in the same period and are not listed.');
    expect(section).not.toHaveTextContent('classical since');
  });
});
