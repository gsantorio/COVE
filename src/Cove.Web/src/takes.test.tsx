import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { neededBy, takesOf } from './lib/takes';
import { renderApp } from './test/render';

const endpoint = (changes: Partial<Schemas['EndpointCapability']>) =>
  ({ status: 'negative', offeredGroups: [], evidence: [], ...changes }) as Schemas['EndpointCapability'];
const takes = (verdict: Schemas['WhatItTakes']['verdict']) => ({ verdict, step: null, basis: [] });
const system = async (name: string) =>
  (await screen.findAllByText(name)).map((found) => found.closest('details')).find(Boolean) as HTMLElement;

describe('what a server takes', () => {
  it('is asked only of a server that a test found not quantum-safe, and is not known without an answer', () => {
    expect(neededBy(endpoint({ takes: takes('upgrade') }))).toBe('upgrade');
    expect(neededBy(endpoint({ status: 'conflicting', takes: takes('replace') }))).toBe('replace');
    expect(neededBy(endpoint({}))).toBe('notKnown');
    expect(neededBy(endpoint({ status: 'untested' }))).toBeNull();
    expect(neededBy(endpoint({ status: 'offered', standard: 'nist', takes: takes('quantumSafeNow') }))).toBeNull();
  });

  it('comes to four counts that add up to the servers that are not quantum-safe', () => {
    const all = [endpoint({}), endpoint({ takes: takes('settingOnly') }), endpoint({ status: 'untested' })];
    expect(takesOf(all).map(({ value, count }) => [value, count])).toEqual([
      ['settingOnly', 1],
      ['upgrade', 0],
      ['replace', 0],
      ['notKnown', 1],
    ]);
  });
});

describe('Systems', () => {
  it('says what each server takes, the step, and on request what that rests on', async () => {
    const { user } = renderApp('/systems', { everyAnswer: true });
    const intranet = await system('Intranet');
    expect(intranet).toHaveTextContent('What it takes: An upgradeUpgrade to Red Hat Enterprise Linux 9.7 or later.');
    await user.click(within(intranet).getByText('Certificate and test details'));
    expect(intranet).toHaveTextContent('Red Hat Enterprise Linux 9.4Operating system, from West CMDB');
    expect(intranet).toHaveTextContent('Supported from 9.7 or 10.1, on by default from 10.1.');
    const source = within(intranet).getByRole('link', { name: /^Red Hat Enterprise Linux: source, read Dec 27(, 2026)?$/ });
    expect(source).toHaveAttribute('href', 'https://access.redhat.com/security/pqc/rhel');
    expect(await system('Service Desk')).toHaveTextContent('What it takes: Not knownNo software on record');
    expect(await system('Payroll')).not.toHaveTextContent('What it takes');
    expect(await system('Benefits West')).not.toHaveTextContent('What it takes');
  });

  it('says how a server proves itself also where its certificate is on no list', async () => {
    const own = endpoint({
      ...{ endpointId: 'e1', hostname: 'a.example.test', port: 443, protocol: 'TLS', assetName: 'a', systemName: 'Box' },
      authentication: { state: 'notQuantumSafe', signature: 'rsa_pss_rsae_sha256', keyAlgorithm: 'RSA', keyBits: 3072 },
    });
    renderApp('/systems', {
      override: (_, { pathname }) =>
        pathname.endsWith('/capability')
          ? Response.json({ endpoints: [own], total: 1, negative: 1 })
          : undefined,
    });
    const box = await system('Box');
    await waitFor(() => expect(box).toHaveTextContent('RSA, 3072-bit, signs with rsa_pss_rsae_sha256'));
    expect(box).toHaveTextContent('Not quantum-safe yet');
    expect(box).toHaveTextContent('No certificate on record.');
  });

  it('does not repeat the advice of the scan beside it', async () => {
    const own = endpoint({
      ...{ endpointId: 'e1', hostname: 'a.example.test', port: 22, protocol: 'SSH', assetName: 'a', systemName: 'Box' },
      takes: { verdict: 'upgrade', step: 'Upgrade to a release with OpenSSH 9.9.', basis: [] },
    });
    const notes = ['advice: check whether a newer version does', 'weak: ssh-rsa'];
    const evidence = [{ id: 'x', notes, hostKeys: ['ssh-rsa'], ciphers: ['aes128-cbc'], macs: ['hmac-md5'] }];
    renderApp('/systems', {
      override: (_, { pathname }) =>
        pathname.endsWith('/capability')
          ? Response.json({ endpoints: [{ ...own, evidence }], total: 1, negative: 1 })
          : undefined,
    });
    const box = await system('Box');
    expect(box).toHaveTextContent('Weak today: Ssh-rsa.');
    expect(box).toHaveTextContent('Ciphersaes128-cbcMACshmac-md5');
    expect(box).toHaveTextContent('Upgrade to a release with OpenSSH 9.9.');
    expect(box).not.toHaveTextContent('What to do');
  });

  it('filters by it, and keeps the choice in the page address', async () => {
    const { user, url } = renderApp('/systems', { everyAnswer: true });
    await user.selectOptions(await screen.findByLabelText('What it takes'), 'A replacement');
    expect(await screen.findByRole('heading', { name: '1 of 7 systems with a server address, worst first' })).toBeVisible();
    expect(url().params.get('takes')).toBe('replace');
    expect(await system('Document Archive')).toHaveTextContent('Move to Windows Server 2025.');
  });

  it('gives a role without details the verdict alone', async () => {
    renderApp('/systems', { everyAnswer: true, user: 'viewer.west' });
    const intranet = await system('Intranet');
    expect(intranet).toHaveTextContent('What it takes: An upgrade');
    expect(intranet).not.toHaveTextContent('Upgrade to Red Hat');
    expect(intranet).not.toHaveTextContent('What this rests on');
  });
});

describe('Home', () => {
  it('splits the servers that are not quantum-safe, and each count opens them', async () => {
    renderApp('/', { everyAnswer: true });
    const counts = within(await screen.findByRole('list', { name: 'What it takes' })).getAllByRole('link');
    expect(counts.map((link) => link.textContent)).toEqual([
      '1 only a setting',
      '1 an upgrade',
      '1 a replacement',
      '1 not known',
    ]);
    expect(new URL((counts[2] as HTMLAnchorElement).href).searchParams.get('takes')).toBe('replace');
    const list = within(screen.getByRole('list', { name: 'To fix' })).getAllByRole('listitem');
    expect(list.find((row) => row.textContent.includes('Document Archive'))).toHaveTextContent('Replace it');
  });
});
