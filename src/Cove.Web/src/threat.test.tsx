import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { actionText } from './lib/audit';
import { missingText, spanText, threatText } from './lib/threat';
import { renderApp } from './test/render';

const PAGE = '/inventory/exposure?replacementStart=2026-12-02';
const cells = async (text: string) => {
  const table = await screen.findByRole('region', { name: 'Exposure table' });
  return (await within(table).findByText(text)).closest('tr') as HTMLElement;
};

async function save(user: ReturnType<typeof renderApp>['user'], date: string, basis?: string) {
  // A refused date leaves the panel open.
  if (!screen.queryByRole('form', { name: 'Threat date' }))
    await user.click(await screen.findByText(/^(Set|Change) the threat date$/, { selector: 'button' }));
  const form = screen.getByRole('form', { name: 'Threat date' });
  await user.clear(within(form).getByLabelText('Year or date'));
  await user.type(within(form).getByLabelText('Year or date'), date);
  if (basis) await user.type(within(form).getByLabelText(/^Reason for this date/), basis);
  await user.click(within(form).getByRole('button', { name: 'Save the threat date' }));
}

describe('threat date', () => {
  it('writes spans and dates the way people say them', () => {
    expect([spanText(83, 2555), spanText(12, 365), spanText(1, 31), spanText(0, 1)]).toEqual([
      '6 years and 11 months',
      '1 year',
      '1 month',
      '1 day',
    ]);
    expect(threatText({ date: '2035-01-01', yearOnly: true })).toBe('2035');
    expect(threatText({ date: '2035-01-01', yearOnly: false })).toBe('Jan 1, 2035');
    expect(missingText(['threatDate', 'fixDate'])).toBe('a threat date, how long the fix takes');
    expect(actionText('threatDate.set')).toBe('Set the threat date');
  });

  it('says that none is set, then who is exposed and for how long once it is', async () => {
    const { user, calls } = renderApp(PAGE);
    expect(await screen.findByText('No threat date is set')).toBeVisible();
    expect(await cells('Payroll ledger')).toHaveTextContent('Cannot sayMissing: a threat date.');

    await save(user, 'soon');
    expect(within(screen.getByRole('form', { name: 'Threat date' })).getByRole('alert')).toHaveTextContent(
      'Give a year, like 2035',
    );
    await save(user, '2035', 'Board decision of January 12');
    expect(await screen.findByText('Assumed threat date: 2035')).toBeVisible();
    expect(screen.getByText(/Reason: Board decision of January 12/)).toBeVisible();
    expect(screen.getByText(/harvest now, decrypt later/)).toBeVisible();
    const payroll = await cells('Payroll ledger');
    expect(payroll).toHaveTextContent('Exposed for 6 years and 11 months');
    expect(payroll).toHaveTextContent('From Jan 1, 2035 to Dec 31, 2041');
    // Nobody stated how long HR's data must stay secret: that is not safe, and the page names what is missing.
    expect(await cells('Staff records')).toHaveTextContent('Missing: the date until which the data must stay secret.');
    expect(screen.getByText('1 of 2 systems is exposed')).toBeVisible();
    const sent = calls('/api/v1/threat-date').filter(({ request }) => request.method === 'PUT');
    expect(await sent[0]?.request.clone().json()).toEqual({
      date: '2035',
      basis: 'Board decision of January 12',
      version: 0,
    });
  });

  it('calls data safe that is no longer secret by then, and keeps the earlier dates', async () => {
    const { user } = renderApp(PAGE);
    await save(user, '2035');
    await screen.findByText('Assumed threat date: 2035');
    await save(user, '2042-01-01');
    expect(await screen.findByText('Assumed threat date: Jan 1, 2042')).toBeVisible();
    expect(await cells('Payroll ledger')).toHaveTextContent('Safe before the threat date');
    expect(screen.getByRole('heading', { name: 'Earlier threat dates' })).toBeVisible();
    expect(screen.getAllByRole('listitem').some((item) => item.textContent?.startsWith('2035, by '))).toBe(true);

    await user.click(screen.getByText('Change the threat date', { selector: 'button' }));
    await user.click(screen.getByRole('button', { name: 'Remove the threat date' }));
    const asked = screen.getByRole('group', { name: /^Remove it\?/ });
    await user.click(within(asked).getByRole('button', { name: 'Remove the threat date' }));
    expect(await screen.findByText('No threat date is set')).toBeVisible();
  });

  it('tells a reader who may not set it whom to ask', async () => {
    renderApp(PAGE, { user: 'auditor.west' });
    expect(await screen.findByText(/^To set the threat date, ask someone with the role/)).toBeVisible();
    expect(screen.queryByRole('form', { name: 'Threat date' })).not.toBeInTheDocument();
  });

  it('shows the date that applied on an earlier day, and does not offer to change it there', async () => {
    const { calls } = renderApp(`${PAGE}&asOf=2026-12-01T00:00:00Z`);
    expect(await screen.findByText('No threat date was set on Dec 1, 00:00 UTC')).toBeVisible();
    expect(screen.getByText(/^Only the threat date is as it was then/)).toBeVisible();
    expect(screen.queryByText('Set the threat date', { selector: 'button' })).not.toBeInTheDocument();
    expect(calls('/api/v1/exposure').at(-1)?.url.searchParams.get('knownAt')).toBe('2026-12-01T00:00:00Z');
  });
});

describe('biggest risk on Home', () => {
  const card = async () =>
    (await screen.findByRole('heading', { name: 'Biggest risk' })).closest('section') as HTMLElement;

  it('says that no threat date is set and where to set it', async () => {
    renderApp('/');
    const risk = await card();
    expect(risk).toHaveTextContent('Payroll: data must stay secret until Dec 31, 2041');
    // Why it is a risk, and what to do about it.
    expect(risk).toHaveTextContent(/\d+ of \d+ connections were not quantum-safe\. Start now: the fix takes \d+ days, until /);
    expect(risk).toHaveTextContent('so it is not known whether this is in time.');
    expect(within(risk).getByRole('link', { name: 'Set a threat date' })).toHaveAttribute(
      'href',
      expect.stringContaining('/inventory/exposure'),
    );
  });

  it('shows the largest exposure and what it assumed', async () => {
    const { user } = renderApp(PAGE);
    await save(user, '2035');
    await screen.findByText('Assumed threat date: 2035');
    await user.click(within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Home' }));
    const risk = await card();
    await waitFor(() => expect(risk).toHaveTextContent('Payroll: exposed for 6 years and 11 months'));
    expect(risk).toHaveTextContent('Assumes a quantum computer can read recorded traffic from 2035.');
    expect(risk).toHaveTextContent('1 system cannot be judged');
  });
});
