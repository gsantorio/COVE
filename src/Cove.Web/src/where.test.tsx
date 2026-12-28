import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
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
    expect(within(skipped).getByText(/things no connection can see/)).toBeInTheDocument();
    expect(await within(skipped).findByText('Servers without a test')).toBeVisible();
  });

  it('does not call it a zero when no server test tried it', async () => {
    renderApp('/where?site=west&algorithm=brainpoolP512r1');
    const skipped = await region('Not looked at');
    expect(await within(skipped).findByText('No server test tried brainpoolP512r1.')).toBeVisible();
    expect(screen.queryByRole('region', { name: /^Servers ·/ })).toBeNull();
  });

  it('says for each kind of record that the role may not see it', async () => {
    renderApp('/where?site=west&algorithm=RSA', { user: 'viewer.west' });
    const skipped = await region('Not looked at');
    expect(within(skipped).getByText('Your role does not show a server test.')).toBeVisible();
    expect(screen.queryByRole('region', { name: /^Servers/ })).toBeNull();
  });

  it('opens the lists with the filter on, and takes it off', async () => {
    const { user, url, calls } = renderApp('/certificates?site=west&uses=ML-DSA-65');
    await user.click(await screen.findByRole('link', { name: 'Show every certificate' }));
    expect(calls('/api/v1/certificates').some((call) => call.url.searchParams.get('uses') === 'ML-DSA-65')).toBe(true);
    expect(url().params.get('uses')).toBeNull();
  });
});
