import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { PAYROLL } from '../mock/data';
import { alsoFrom } from './pages/cboms/words';
import { renderApp } from './test/render';

const TABLE = { name: 'Stored data and signing table' };
const COUNTS = { name: 'Stored data, signing and keys by result' };

describe('stored data, signing and keys', () => {
  it('judges the cipher apart from its key, and keeps what is not known apart from safe', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'analyst.west' });
    const table = await screen.findByRole('region', TABLE);
    const row = (text: string) =>
      within(table).getAllByRole('row').find((one) => one.textContent?.includes(text)) ?? expect.fail(text);
    expect(row('RSA-OAEP-3072')).toHaveTextContent(/Data: AES-256-XTS Not at risk.*Its key: RSA-OAEP-3072 Not quantum-safe/);
    expect(row('Report archive')).toHaveTextContent('Data: not stated Not known');
    expect(row('Report archive')).not.toHaveTextContent('Quantum-safe');
    expect(row('Example Gateway Vendor')).toHaveTextContent('Anchor cannot be updated');
    expect(row('alias/payroll-ledger')).toHaveTextContent(/AWS KMS.*Not placed.*Rotates every 365 days/);
    expect(row('only-listed')).toHaveTextContent('Type: not stated Not known');
  });

  it('gives an executive viewer the numbers and no name', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'viewer.west' });
    const counts = await screen.findByRole('region', COUNTS);
    expect(within(counts).getByRole('row', { name: /^Stored data/ })).toHaveTextContent('Stored data1101');
    expect(screen.queryByRole('region', TABLE)).not.toBeInTheDocument();
    expect(screen.queryByText(/payroll-ledger/)).not.toBeInTheDocument();
  });

  it('says in All figures that an earlier date shows today’s statements', async () => {
    renderApp('/figures?site=west&asOf=2026-12-01T00:00:00Z', { user: 'analyst.west' });
    const section = (await screen.findByRole('region', COUNTS)).closest('section') ?? expect.fail('no section');
    expect(section).toHaveTextContent('These are today’s statements.');
  });

  it('counts them in All figures and leads to the rows', async () => {
    renderApp('/figures?site=west', { user: 'analyst.west' });
    const section = (await screen.findByRole('region', COUNTS)).closest('section') ?? expect.fail('no section');
    expect(section).toHaveTextContent('3 keys not tied to a system.');
    expect(section).toHaveTextContent('5 systems without a statement about stored data: not known.');
    expect(within(section).getByRole('link', { name: 'See them in Exposure' }).getAttribute('href')).toMatch(/^\/inventory\/exposure\?site=west.*#stored$/);
  });

  it('lands on the section a link promises, once all of the page is there', async () => {
    renderApp('/inventory/exposure?site=west#stored', { user: 'analyst.west' });
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Stored data, signing and keys' })).toHaveFocus());
  });

  it('leads from a name to its system, and says how a key gets one', async () => {
    renderApp('/inventory/exposure?site=west', { user: 'analyst.west' });
    const table = await screen.findByRole('region', TABLE);
    const links = await within(table).findAllByRole('link', { name: 'Payroll' });
    expect(links[0]?.getAttribute('href')).toMatch(/^\/(services\/|systems\?)/);
    expect(within(table).queryByRole('link', { name: 'Not placed' })).not.toBeInTheDocument();
    expect(screen.getByText(/3 keys not tied to a system\. To tie one, name it as keyReference/)).toBeVisible();
  });

  it('shows on the page of a system only what belongs to it', async () => {
    const { user } = renderApp(`/services/${PAYROLL.id}?site=west`, { user: 'analyst.west' });
    // Closed, with its worst in view.
    const title = await screen.findByRole('heading', { name: 'Stored data and signing' });
    await waitFor(() => expect(title.closest('summary')).toHaveTextContent(/not quantum-safe/));
    await user.click(title);
    const table = await screen.findByRole('region', TABLE);
    expect(table).toHaveTextContent('payroll-backup');
    expect(table).not.toHaveTextContent('Example Gateway Vendor');
    expect(table).not.toHaveTextContent('Not placed');
  });

  it('says that nothing is known where nobody stated anything', async () => {
    const none = { total: 0, notQuantumSafe: 0, weakToday: 0, notKnown: 0, quantumSafe: 0, notAtRisk: 0 };
    const summary = { storage: none, signing: none, keys: none, secretAfterThreat: 0, anchorsFixed: 0, keysNotPlaced: 0, systemsNotStated: 2 };
    renderApp('/inventory/exposure?site=west', {
      user: 'analyst.west',
      override: (_, { pathname }) =>
        pathname === '/api/v1/stored-protection'
          ? Response.json({ items: [], total: 0, cut: false, threatDate: null, summary, detailHidden: false })
          : undefined,
    });
    expect(await screen.findByText(/^Nobody stated how data is stored/)).toBeVisible();
    expect(screen.queryByRole('region', COUNTS)).not.toBeInTheDocument();
  });

  it('names what owners state as a source of its own in a cryptography list', () => {
    expect(alsoFrom(['observed', 'stated'])).toBe('And what its owners state');
    expect(alsoFrom(['stated'])).toBe('Nothing seen in this time window, only what its owners state');
    expect(alsoFrom(['observed', 'code', 'supplier', 'stated'])).toBe('And what its code and its suppliers declare and what its owners state');
    expect(alsoFrom(['observed'])).toBeUndefined();
  });
});
