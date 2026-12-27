import { act, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { BILL_ID } from '../mock/cboms.ts';
import { CODE_SCAN_ID } from '../mock/code.ts';
import { PAYROLL } from '../mock/data.ts';
import { datesUsedOn } from './lib/scope';
import { PAYROLL_PATH, renderApp } from './test/render';

const DATES = ['from', 'to', 'asOf'];
const AS_OF = '?site=west&from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z&asOf=2026-12-01T20:00:00Z';

/** The dates a page sent to the server, after it has loaded. */
async function datesAsked(path: string, user = 'analyst.both') {
  const { requests } = renderApp(path + AS_OF, { user });
  await screen.findByLabelText('Site');
  await waitFor(() => expect(document.querySelector('main [role="status"] [data-bars]')).toBeNull(), { timeout: 4000 });
  await act(() => new Promise((resolve) => setTimeout(resolve, 60)));
  const asked = requests.flatMap((request) => [...new URL(request.url).searchParams.keys()]);
  return DATES.filter((name) => asked.includes(name));
}

describe('dates in the top bar', () => {
  // The page is opened and its requests are read, so a page that starts to use the dates fails here.
  it.each([
    '/findings',
    '/work',
    '/exceptions',
    '/readiness',
    '/inventory/exclusions',
    '/inventory/merges',
    '/plan',
    '/plan/upgrades',
    '/plan/budget',
    '/plan/obligations',
    '/dependencies/facts',
    '/boms',
    '/boms/suppliers',
    '/code',
    `/cboms/supplier/${BILL_ID}`,
    `/cboms/code/${CODE_SCAN_ID}`,
    '/integrations',
    '/people',
    '/about',
    '/inventory/assets',
    '/inventory/software',
    '/inventory/certificates',
    '/inventory/designations',
    '/inventory/lifecycle',
    '/inventory/training',
  ])('are left out on %s, which does not ask for them', async (path) => {
    expect(await datesAsked(path)).toEqual([]);
    expect(screen.queryByLabelText('Time window')).not.toBeInTheDocument();
    expect(screen.queryByText(/^View an earlier date$|Showing only what was known/)).not.toBeInTheDocument();
    expect(screen.getByLabelText('Site')).toBeVisible();
  });

  it.each([
    ['/audit', 'admin.both'],
    ['/boms/upload', 'admin.both'],
  ])('are left out on %s as well', async (path, user) => {
    expect(await datesAsked(path, user)).toEqual([]);
    expect(screen.queryByLabelText('Time window')).not.toBeInTheDocument();
  });

  it.each([
    '/',
    '/figures',
    '/systems',
    '/certificates',
    '/observations',
    '/services',
    PAYROLL_PATH,
    '/dependencies',
    '/sites',
    '/inventory/systems',
    '/inventory/endpoints',
    '/inventory/crypto',
    '/cboms',
    `/cboms/system/${PAYROLL.id}`,
  ])('are shown on %s, which asks for them', async (path) => {
    expect(await datesAsked(path)).toEqual(DATES);
    expect(screen.getByLabelText('Time window')).toBeInTheDocument();
    expect(screen.getByText(/Showing only what was known on/)).toBeVisible();
  });

  it('are shown where they go into what a person starts: a snapshot, an evaluation, a report, a question', () => {
    for (const path of ['/readiness/snapshots', '/readiness/evaluate', '/reports', '/chat'])
      expect(datesUsedOn(path)).toEqual({ window: true, asOf: true });
  });

  it('offer only the earlier date where nothing else counts', async () => {
    expect(await datesAsked('/inventory/exposure')).toEqual([]);
    expect(screen.queryByLabelText('Time window')).not.toBeInTheDocument();
    expect(screen.getByLabelText('What was known on (UTC)')).toBeVisible();
    for (const path of ['/matching', '/findings/fnd-000001'])
      expect(datesUsedOn(path)).toEqual({ window: false, asOf: true });
  });
});

describe('on a phone', () => {
  const narrow = () =>
    vi.stubGlobal('matchMedia', () => ({
      matches: false,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }));

  it('closes the menu on Escape and goes back to its button', async () => {
    narrow();
    const { user } = renderApp('/about');
    const menu = await screen.findByRole('button', { name: 'Menu' });
    await user.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'true');
    await user.tab();
    expect(menu).not.toHaveFocus();
    await user.keyboard('{Escape}');
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(menu).toHaveFocus();
  });

  it('shows no glass while the scope is open, as the bar then scrolls away with the page', async () => {
    narrow();
    const { user } = renderApp('/systems');
    const change = await screen.findByRole('button', { name: 'Change scope' });
    const bar = document.querySelector('[data-topbar]');
    const glass = document.querySelector('.topbar-glass');
    // In a short window the bar never sticks. The two rules hold for the same height.
    expect(bar).toHaveClass('sticky', '[@media(max-height:600px)]:static');
    expect(glass).toHaveClass('[@media(max-height:600px)]:hidden');
    expect(glass).not.toHaveClass('max-md:hidden');
    await user.click(change);
    expect(bar).not.toHaveClass('sticky');
    expect(glass).toHaveClass('max-md:hidden');
    await user.click(change);
    expect(glass).not.toHaveClass('max-md:hidden');
  });

  it('has one account button, named after the person, and says the scope in a line', async () => {
    narrow();
    const { user } = renderApp('/systems');
    await user.click(await screen.findByRole('button', { name: 'Avery Lindqvist' }));
    expect(document.querySelectorAll('[aria-controls="user-menu"]')).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeVisible();
    expect(screen.getByText('West · Demo day, Dec 1, 2026')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Change scope' })).toHaveAttribute('aria-controls', 'scope-controls');
  });
});

describe('changing the site', () => {
  it('leaves an open code review, which belongs to the old site', async () => {
    const { user, url } = renderApp(`/code/${CODE_SCAN_ID}?site=west`, { user: 'analyst.both' });
    await screen.findByRole('heading', { name: 'Payroll' });
    await user.selectOptions(screen.getByLabelText('Site'), 'east');
    await waitFor(() => expect(url().path).toBe('/code'));
    expect(url().params.get('site')).toBe('east');
  });

  it('leaves an open CBOM, which belongs to the old site', async () => {
    const { user, url } = renderApp(`/cboms/system/${PAYROLL.id}?site=west`, { user: 'analyst.both' });
    await screen.findByRole('heading', { level: 1, name: 'Payroll' });
    await user.selectOptions(screen.getByLabelText('Site'), 'east');
    await waitFor(() => expect(url().path).toBe('/cboms'));
  });

  it('drops the limit to a goal, which the other site does not have', async () => {
    const { user, url } = renderApp('/findings?site=west&goal=00000000-0000-4000-8000-000000000001', { user: 'analyst.both' });
    await user.selectOptions(await screen.findByLabelText('Site'), 'east');
    await waitFor(() => expect(url().params.get('site')).toBe('east'));
    expect(url().params.get('goal')).toBeNull();
    expect(screen.queryByText(/This goal no longer exists/)).not.toBeInTheDocument();
  });
});
