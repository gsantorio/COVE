import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { renderApp } from './test/render';

const TABLE = 'Suppliers that hold up work table';
const table = () => screen.findByRole('region', { name: TABLE });
const rowOf = async (supplier: string) => (await within(await table()).findByText(supplier)).closest('tr') as HTMLElement;

const waiting = (own: Partial<Schemas['SuppliersWaiting']>) => (_: Request, url: URL) =>
  url.pathname === '/api/v1/suppliers/waiting'
    ? Response.json({ asOf: '2026-12-02', items: [], total: 0, withoutService: 0, purchaseClause: '', ...own })
    : undefined;

describe('the suppliers that hold up work', () => {
  it.each(['/boms?site=west', '/boms/suppliers?site=west'])('stands above the lists of %s', async (path) => {
    renderApp(path);
    const names = [...(await table()).querySelectorAll('tbody tr')].map((row) => row.querySelector('td')?.textContent);
    // The latest promised date first, then who gave none, the longest silence before the others.
    expect(names).toEqual(['Example Payroll Software', 'Example Gateway Vendor', 'Example Software Ltd (fictional)']);
    const tabs = screen.getByRole('navigation', { name: 'Supplier views' });
    expect((await table()).compareDocumentPosition(tabs) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('says what each promised, since when an answer is missing, what waits and when to ask again', async () => {
    renderApp('/boms?site=west');
    const dated = await rowOf('Example Payroll Software');
    expect(dated).toHaveTextContent('Payroll Client 4.2.0');
    expect(dated).toHaveTextContent('Release 5.0.0 promised for Mar 31, 2027');
    expect(dated).toHaveTextContent('Jan 15, 2027');
    expect(within(dated).getByRole('link', { name: 'Payroll' }).getAttribute('href')).toMatch(
      /^\/services\/00000000-0000-4000-8000-000000000101\?site=west/,
    );
    const silent = await rowOf('Example Gateway Vendor');
    expect(silent).toHaveTextContent('No answer for 86 days since Sep 7');
    // 270 days is the notice a change takes. It is not how long the supplier has been silent.
    expect(silent).toHaveTextContent('The change itself takes 270 days’ notice.');
    expect(within(silent).getAllByRole('link').map((link) => link.textContent)).toEqual(['Payroll', 'Timekeeping']);
    expect(await rowOf('Example Software Ltd (fictional)')).toHaveTextContent('Release 8.0.0, no date given');
  });

  it('marks a promise that has passed and a follow-up that is due', async () => {
    const product: Schemas['WaitedProduct'] = {
      id: '1',
      product: 'Appliance',
      release: '1',
      function: null,
      response: 'plannedUpgrade',
      targetRelease: '2',
      promisedDate: '2026-11-01',
      noAnswerSince: null,
      noAnswerDays: null,
      followUpDate: '2026-11-15',
      noticeDays: null,
      reference: null,
      evidenceState: 'claimed',
      services: [{ id: 's', name: 'Shop' }],
      bomId: null,
      notQuantumSafe: null,
    };
    renderApp('/boms?site=west', {
      override: waiting({
        items: [{ supplier: 'Late Ltd', latestDate: '2026-11-01', products: [product, { ...product, id: '2', product: 'Other', response: 'notSupported' }], request: '' }],
        withoutService: 2,
      }),
    });
    const row = await rowOf('Late Ltd');
    expect(row).toHaveTextContent('Date has passed');
    expect(row).toHaveTextContent('Will not support it');
    expect(row).toHaveTextContent('Was due Nov 15');
    expect(screen.getByText('Overdue for an answer: Late Ltd.')).toBeVisible();
    // One service, however many of its products wait for this supplier.
    expect(within(row).getAllByRole('link', { name: 'Shop' })).toHaveLength(1);
    expect(screen.getByText('2 more statements name a product that no service on record uses.')).toBeVisible();
  });

  it('names who is overdue for an answer, and lets the plan set the day to ask again', async () => {
    const { user, requests } = renderApp('/boms?site=west');
    const row = await rowOf('Example Gateway Vendor');
    expect(screen.queryByText(/^Overdue for an answer/)).not.toBeInTheDocument();
    await user.click(within(row).getByRole('button', { name: 'Set when to ask Example Gateway Vendor again' }));
    const panel = await screen.findByRole('dialog');
    const day = within(panel).getByLabelText(/^Ask about .* again on/);
    await user.clear(day);
    await user.type(day, '2026-11-30');
    await user.click(within(panel).getByRole('button', { name: 'Save' }));
    expect(await within(panel).findByText('Choose today or a later day')).toBeVisible();
    await user.clear(day);
    await user.type(day, '2027-04-02');
    await user.click(within(panel).getByRole('button', { name: 'Save' }));
    expect(await within(panel).findByText('Saved: Apr 2, 2027.')).toBeVisible();
    expect(requests.filter(({ url }) => url.endsWith('/follow-up'))).toHaveLength(1);
    expect(await rowOf('Example Gateway Vendor')).toHaveTextContent('Apr 2, 2027');
  });

  it('gives a reader without the right to the plan no button to it', async () => {
    renderApp('/boms?site=west', { user: 'reviewer.west' });
    await rowOf('Example Gateway Vendor');
    expect(screen.queryByRole('button', { name: /^Set when to ask/ })).not.toBeInTheDocument();
  });

  it('claims nothing where nothing is on record', async () => {
    renderApp('/boms?site=west', { override: waiting({}) });
    expect(await screen.findByText('No statement on record says that a supplier holds up a service.')).toBeVisible();
  });

  it('lists an answer from the owner template with the other statements', async () => {
    const { user } = renderApp('/boms/suppliers?site=west');
    await user.click(await screen.findByText(/^All statements/));
    expect(screen.getByRole('region', { name: 'Supplier statements table' })).toHaveTextContent('Example Gateway Vendor');
  });

  it('is not asked for by a role that only uploads', async () => {
    const { calls } = renderApp('/boms/upload?site=west', { user: 'operator.both' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Suppliers' })).toBeVisible();
    await waitFor(() => expect(calls('/api/v1/connectors').length).toBeGreaterThan(0));
    expect(calls('/api/v1/suppliers/waiting')).toHaveLength(0);
  });
});

describe('a request to a supplier', () => {
  it('is written from what is on record, can be corrected and is only copied', async () => {
    const { user, calls } = renderApp('/boms?site=west');
    await rowOf('Example Payroll Software');
    const copied = vi.spyOn(navigator.clipboard, 'writeText');
    await user.click(screen.getByRole('button', { name: 'Write a request to Example Software Ltd (fictional)' }));
    const panel = await screen.findByRole('dialog', { name: 'Write a request to Example Software Ltd (fictional)' });
    const text = within(panel).getByRole<HTMLTextAreaElement>('textbox', { name: 'Request' });
    expect(text.value).toContain('Subject: Post-quantum support in Payroll Backend 7.3.0');
    expect(text.value).toContain('Not quantum-safe, by your bill of materials: RSA-2048, X25519.');
    expect(text.value).toContain('Waiting for it: Payroll.');
    await user.type(text, ' Dana');
    await user.click(within(panel).getByRole('button', { name: 'Copy the request' }));
    expect(copied.mock.calls[0]?.[0]).toMatch(/Thank you\. Dana$/);
    await user.click(within(panel).getByText('Purchase clause'));
    expect(within(panel).getByText(/A starting point, not legal advice/)).toBeVisible();
    await user.click(within(panel).getByRole('button', { name: 'Copy the clause' }));
    expect(copied.mock.calls[1]?.[0]).toMatch(/^Products bought after \[date\] must support ML-KEM/);
    expect(calls('/api/v1/suppliers/waiting').every(({ request }) => request.method === 'GET')).toBe(true);
  });
});
