import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { renderApp } from './test/render';

const region = (name: string | RegExp) => screen.findByRole('region', { name });

describe('where something is used', () => {
  it('is asked on All figures, and has an address of its own', async () => {
    const { user, url } = renderApp('/figures?site=west');
    await user.type(await screen.findByRole('combobox', { name: 'Where is it used?' }), 'prime256v1{Enter}');
    await waitFor(() => expect(url().path).toBe('/where'));
    expect(url().params.get('algorithm')).toBe('prime256v1');
    expect(url().params.get('site')).toBe('west');
    expect(await screen.findByRole('heading', { name: /^P-256 is in \d of the \d kinds of record looked at$/ })).toBeVisible();
    expect(screen.getByText(/^Also counts secp256r1, prime256v1/)).toBeVisible();
    expect(screen.getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current');
  });

  it('gives each kind of record its own list, with owners and a link that carries the filter', async () => {
    renderApp('/where?site=west&algorithm=RSA');
    const certificates = await region(/^Certificates ·/);
    expect(within(certificates).getByRole('link', { name: 'Open the filtered list in Certificates' })).toHaveAttribute(
      'href',
      expect.stringMatching(/^\/certificates\?.*uses=RSA/),
    );
    expect(within(certificates).getByText(/Owners?:/)).toBeVisible();
    const code = await region(/^Source code ·/);
    expect(within(code).getAllByRole('link')[0]).toHaveAttribute('href', expect.stringMatching(/^\/code\/.+algorithm=RSA/));
  });

  it('never lets nothing found read as not used', async () => {
    renderApp('/where?site=west&algorithm=brainpoolP512r1');
    expect(await screen.findByRole('heading', { name: 'brainpoolP512r1 was not found in what was looked at' })).toBeVisible();
    expect(screen.getByText('That does not show it is not used. See what was not looked at.')).toBeVisible();
    const skipped = await region('Not looked at');
    expect(within(skipped).getByText('Installed software')).toBeVisible();
    expect(within(skipped).getByText(/things, or parts of them/)).toBeInTheDocument();
    expect(await within(skipped).findByText('Servers without a test')).toBeVisible();
  });

  it('does not call it a zero when no server test tried it', async () => {
    renderApp('/where?site=west&algorithm=brainpoolP512r1');
    const skipped = await region('Not looked at');
    expect(await within(skipped).findByText('No server test tried brainpoolP512r1.')).toBeVisible();
    expect(screen.queryByRole('region', { name: /^Servers ·/ })).toBeNull();
  });

  it('says in one row what the role does not open', async () => {
    renderApp('/where?site=west&algorithm=RSA', { user: 'viewer.west' });
    expect(await screen.findByRole('heading', { name: 'RSA is in the one kind of record looked at' })).toBeVisible();
    const skipped = await region('Not looked at');
    expect(within(skipped).getByText('Not open to your role').nextElementSibling).toHaveTextContent(
      'servers, connections in traffic, certificates, source code, products and suppliers, VPN tunnels, sign-in and domain signatures.',
    );
    expect(within(skipped).queryByText(/Your role does not show/)).toBeNull();
    expect(screen.queryByRole('region', { name: /^Servers/ })).toBeNull();
  });

  it.each([
    ['operator.both', 'RSA', 'Your role opens none of the records that could answer this.'],
    ['viewer.west', 'payroll', 'Your role opens none of the records that could answer this.'],
  ])('does not call it a result when %s asks for %s and nothing was looked at', async (user, asked, why) => {
    renderApp(`/where?site=west&algorithm=${asked}`, { user });
    expect(await screen.findByRole('heading', { name: `${asked}: not known. ${why}` })).toBeVisible();
    expect(document.querySelector('main')).not.toHaveTextContent(/not found|That does not show/);
    expect(screen.getByText('Not open to your role')).toBeVisible();
  });

  it('gives the help desk no answer at all, and no result', async () => {
    renderApp('/where?site=west&algorithm=RSA', { user: 'helpdesk.west' });
    expect((await screen.findAllByText(/not included in your role/i))[0]).toBeVisible();
    expect(document.querySelector('main')).not.toHaveTextContent(/not found|kinds? of record|That does not show/);
  });

  it('tells no records at all apart from records that the role does not open', async () => {
    renderApp('/where?site=east&algorithm=RSA', {
      user: 'analyst.east',
      override: (_, { pathname }) =>
        pathname === '/api/v1/where'
          ? Response.json({
              ...{ asked: 'RSA', subject: { kind: 'algorithm', name: 'RSA', aliases: [] } },
              window: { from: null, to: null, asOf: '2026-12-02T00:00:00Z', timezone: 'UTC' },
              groups: [
                {
                  ...{ key: 'servers', status: 'noSource', reason: 'No server was tested in this site.', count: 0, notStated: 0 },
                  ...{ states: [], places: 0, systems: 0, owners: [], notPlaced: 0, items: [], cut: false, namesHidden: false },
                },
              ],
            } satisfies Schemas['WhereUsed'])
          : undefined,
    });
    expect(await screen.findByRole('heading', { name: 'RSA: not known. No record here can answer this.' })).toBeVisible();
  });

  it('says beside a count how many records could not have shown it', async () => {
    renderApp('/where?site=west&algorithm=P-256');
    const servers = await region(/^Servers ·/);
    expect(within(servers).getByText(/^\d of \d server addresses with a test were not tested for P-256\.$/)).toBeVisible();
  });

  it('opens the lists with the filter on, and takes it off', async () => {
    const { user, url, calls } = renderApp('/certificates?site=west&uses=ML-DSA-65');
    await user.click(await screen.findByRole('link', { name: 'Show every certificate' }));
    expect(calls('/api/v1/certificates').some((call) => call.url.searchParams.get('uses') === 'ML-DSA-65')).toBe(true);
    expect(url().params.get('uses')).toBeNull();
  });
});
