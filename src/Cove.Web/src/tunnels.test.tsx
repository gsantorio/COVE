import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { renderApp } from './test/render';

const region = () => screen.findByRole('region', { name: 'VPN tunnels table' });
const rowOf = async (name: string) => (await within(await region()).findByText(name)).closest('tr') as HTMLElement;

const base: Schemas['Tunnel'] = {
  factId: '1',
  name: 'branch',
  subjectType: 'asset',
  subject: 'gw-1.example.test',
  systemId: null,
  systemName: null,
  localGateway: null,
  remoteGateway: null,
  ikeVersion: '2',
  keyExchange: ['ECP_384'],
  additionalKeyExchanges: [],
  keyExchangeState: 'notQuantumSafe',
  keyExchangeReason: null,
  postQuantumPresharedKey: 'no',
  usesPresharedKey: null,
  authentication: null,
  authenticationState: 'unknown',
  authenticationReason: 'Not stated.',
  encryption: null,
  integrity: null,
  lifetimeSeconds: null,
  weak: [],
  evidenceState: 'observed',
  observedAt: '2026-12-01T18:00:00Z',
  source: 'VPN gateway',
  unresolvedReason: null,
};
const answer = (items: Partial<Schemas['Tunnel']>[], more: Partial<Schemas['TunnelList']> = {}) => (_: Request, url: URL) =>
  url.pathname === '/api/v1/tunnels'
    ? Response.json({
        items: items.map((own, index) => ({ ...base, factId: String(index), ...own })),
        total: items.length,
        earlier: 0,
        cut: false,
        ...more,
      })
    : undefined;

describe('VPN tunnels on the systems page', () => {
  it('lists the worst first and says how each agrees on its key', async () => {
    renderApp('/systems?site=west');
    const names = [...(await region()).querySelectorAll('tbody tr')].map((row) => row.querySelector('.font-semibold')?.textContent);
    expect(names.at(-1)).toBe('Branch office east');
    const safe = await rowOf('Branch office east');
    expect(safe).toHaveTextContent('Quantum-safe');
    expect(safe).toHaveTextContent('group19 + ML-KEM-768');
    expect(safe).toHaveTextContent('RSA');
    expect(await rowOf('Backup site')).toHaveTextContent('Weak today: IKE version 1 is out of date (RFC 9395).');
    expect(await rowOf('Backup site')).toHaveTextContent('group14 or group5');
    expect(screen.getByText('Stated: 2 not quantum-safe, 1 quantum-safe')).toBeVisible();
    expect(screen.getByRole('link', { name: '3 VPN tunnels of Payroll', hidden: true })).toHaveAttribute('href', '#vpn-tunnels');
  });

  it('never lets a post-quantum preshared key pass for a quantum-safe key exchange', async () => {
    renderApp('/systems?site=west', {
      override: answer([
        { name: 'required', postQuantumPresharedKey: 'yes' },
        { name: 'optional', postQuantumPresharedKey: 'optional' },
        { name: 'plain' },
      ]),
    });
    const required = await rowOf('required');
    expect(within(required).getByText('Not quantum-safe')).toBeVisible();
    expect(required).toHaveTextContent('It protects recorded traffic if the key is long, random and secret.');
    expect(required).toHaveTextContent('The key exchange itself does not become quantum-safe.');
    expect(await rowOf('optional')).toHaveTextContent('The tunnel can come up without it.');
    expect(await rowOf('plain')).not.toHaveTextContent('preshared');
  });

  it('counts what is in use, configured and stated apart, and shows unknown as unknown', async () => {
    renderApp('/systems?site=west', {
      override: answer(
        [
          { keyExchangeState: 'quantumSafe' },
          { evidenceState: 'configured', keyExchange: [], keyExchangeState: 'unknown', keyExchangeReason: 'The key exchange is not stated.' },
          { name: 'other', evidenceState: 'declared' },
        ],
        { earlier: 2 },
      ),
    });
    await region();
    expect(screen.getByText('In use: 1 quantum-safe')).toBeVisible();
    expect(screen.getByText('Configured: 1 not known')).toBeVisible();
    expect(screen.getByText('Stated: 1 not quantum-safe')).toBeVisible();
    expect(screen.getByText(/2 more tunnels only in an older list/)).toBeVisible();
    expect(within(await region()).getByText('Not known')).toBeVisible();
  });

  it('shows no empty section', async () => {
    let asked = false;
    renderApp('/systems?site=west', {
      override: (request, url) => {
        asked ||= url.pathname === '/api/v1/tunnels';
        return answer([])(request, url);
      },
    });
    await screen.findByRole('heading', { name: /worst first/ });
    await waitFor(() => expect(asked).toBe(true));
    expect(screen.queryByText('VPN tunnels')).toBeNull();
  });

  it('asks for nothing the role may not read', async () => {
    const asked: string[] = [];
    renderApp('/systems?site=west', {
      user: 'viewer.west',
      override: (_, url) => {
        asked.push(url.pathname);
        return undefined;
      },
    });
    await screen.findByRole('heading', { name: /worst first/ });
    expect(asked).not.toContain('/api/v1/tunnels');
  });
});
