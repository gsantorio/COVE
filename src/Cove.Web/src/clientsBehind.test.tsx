import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { PAYROLL_PATH, renderApp } from './test/render';

const TITLE = 'Clients that do not use quantum-safe key exchange';
const section = async () => (await screen.findByRole('heading', { name: TITLE })).closest('section') as HTMLElement;

const machine = (n: number): Schemas['ClientMachine'] => ({
  assetId: null,
  name: n === 0 ? null : `pc-${n}`,
  address: `198.51.100.${n}`,
  notQuantumSafe: 1,
  lastSeenAt: '2026-12-01T09:00:00Z',
  alsoQuantumSafe: n === 1,
});
const program = (over: Partial<Schemas['ClientProgram']> = {}): Schemas['ClientProgram'] => ({
  ...{ program: null, release: null, notQuantumSafe: 9, lastSeenAt: null, keyExchanges: ['X25519'] },
  ...{ step: 'Find out which program connects.', machines: 9, seen: Array.from({ length: 9 }, (_, n) => machine(n)) },
  ...over,
});
/** Payroll's page with this answer for its clients. */
function withServers(servers: Partial<Schemas['ServerClients']>[], path = PAYROLL_PATH) {
  const { mock } = renderApp('/profile');
  document.body.replaceChildren();
  return renderApp(`${path}`, {
    override: async (request, { pathname }) => {
      if (!pathname.endsWith('/clients')) return mock.handle(request);
      const body = (await (await mock.handle(request)).json()) as Schemas['ServiceClients'];
      return Response.json({ ...body, servers: servers.map((server) => ({ ...body.servers[0], ...server })) });
    },
  });
}

describe('the clients that do not use what their server accepts', () => {
  it('are reached from the count on Systems, by program version, with the machines and the next step', async () => {
    const { url } = renderApp('/systems?site=west');
    await userEvent.click(await screen.findByRole('link', { name: /^3 of 10 connections not quantum-safe/ }));
    expect(url().path).toBe(PAYROLL_PATH);
    const clients = await section();
    await waitFor(() => expect(within(clients).getByRole('heading', { name: TITLE })).toHaveFocus());
    expect(clients).toHaveTextContent('payroll.example.test:443');
    expect(clients).toHaveTextContent('3 of 10 connections without it, 1 not read.');
    expect(clients).toHaveTextContent('OpenJDK 17.0.9 in java.exe on 2 machines, 3 connections with X25519');
    expect(clients).toHaveTextContent('Next step: Upgrade to Java');
    expect(within(clients).getAllByText(/^batch-pay-0[12]$/i)).toHaveLength(2);
    expect(within(clients).getByRole('link', { name: /^Show connections.*OpenJDK 17\.0\.9$/ })).toHaveAttribute(
      'href',
      expect.stringMatching(/protection=notQuantumSafe.*clientRelease=OpenJDK%7C17\.0\.9#observations$/),
    );
  });

  it('are counted for a role without details, and not named', async () => {
    renderApp(`${PAYROLL_PATH}?site=west`, { user: 'viewer.west' });
    const clients = await section();
    expect(clients).toHaveTextContent('OpenJDK 17.0.9 on 2 machines, 3 connections');
    expect(clients).not.toHaveTextContent(/batch-pay|java\.exe/i);
    expect(within(clients).queryByRole('link')).not.toBeInTheDocument();
  });

  it('are given by address where inventory names no machine, and a long list folds', async () => {
    withServers([{ programs: [program()], acceptedBy: 'test', connections: null, notQuantumSafe: 9 }]);
    const clients = await section();
    expect(clients).toHaveTextContent('Accepts it, shown by a test. 9 connections without it, 1 not read.');
    expect(clients).toHaveTextContent('Program not known on 9 machines');
    expect(within(clients).getByText('198.51.100.0')).toBeVisible();
    expect(clients).toHaveTextContent(/pc-1 198\.51\.100\.1, last seen .*, quantum-safe since/);
    expect(within(clients).getByText('3 more').closest('details')).not.toHaveAttribute('open');
  });

  it('take no room where there are none, unless a link asked for them', async () => {
    withServers([]);
    await screen.findByRole('heading', { name: 'Client release' });
    expect(screen.queryByRole('heading', { name: TITLE })).not.toBeInTheDocument();
    document.body.replaceChildren();
    withServers([], `${PAYROLL_PATH}#clients`);
    expect(await section()).toHaveTextContent('No such client seen in this time window');
  });
});
