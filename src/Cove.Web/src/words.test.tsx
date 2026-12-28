import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { setAppearance } from './lib/appearance';
import { problemResponse, renderApp } from './test/render';

afterEach(() => setAppearance({ time: 'utc' }));

describe('About', () => {
  it('shows the version of the product, not the number of the console package', async () => {
    const props = readFileSync(join(process.cwd(), '../../Directory.Build.props'), 'utf8');
    const version = /<Version>([^<]+)<\/Version>/.exec(props)?.[1] ?? 'none';
    expect(version).toMatch(/^\d+\.\d+\.\d+$/);
    renderApp('/about');
    expect(await screen.findByRole('heading', { name: 'About', level: 1 })).toBeVisible();
    expect(screen.getByText('Version').parentElement).toHaveTextContent(`Version${version}`);
  });
});

describe('the glossary', () => {
  const glossary = async () => (await screen.findByText('Glossary')).closest('details') as HTMLDetailsElement;

  it('is a closed part of About, with its size in view, and narrows the list while typing', async () => {
    const { user, url } = renderApp('/');
    const help = await screen.findByRole('navigation', { name: 'Help' });
    await user.click(within(help).getByRole('link', { name: 'About' }));
    expect(await screen.findByRole('heading', { name: 'About', level: 1 })).toBeVisible();
    const fold = await glossary();
    expect(fold.open).toBe(false);
    expect(fold.querySelector('summary')).toHaveTextContent(/^Glossary · \d+ words used on these pages$/);
    // It is the last thing on the page.
    expect(screen.getByRole('main').querySelector('details:last-of-type')).toBe(fold);
    await user.click(screen.getByText('Glossary'));
    expect(fold.open).toBe(true);
    expect(url().path).toBe('/about');
    expect(screen.getByText('Diver')).toBeVisible();
    await user.type(screen.getByRole('searchbox', { name: 'Find a word' }), 'harvest');
    expect(screen.getByText('Harvest now, decrypt later')).toBeVisible();
    expect(screen.queryByText('Diver')).not.toBeInTheDocument();
    await user.type(screen.getByRole('searchbox', { name: 'Find a word' }), 'zzz');
    expect(screen.getByText('No word matches')).toBeVisible();
  });

  it('opens by itself from the old address of "Words used here", and keeps the site', async () => {
    const { url } = renderApp('/words?site=west');
    const fold = await glossary();
    expect(fold.open).toBe(true);
    expect([url().path, url().params.get('site')]).toEqual(['/about', 'west']);
    expect(screen.queryByRole('link', { name: 'Words used here' })).not.toBeInTheDocument();
  });
});

it('explains the nouns the pages use, in the order people look them up', async () => {
  renderApp('/about#glossary');
  const fold = (await screen.findByText('Glossary')).closest('details') as HTMLElement;
  const words = within(fold)
    .getAllByRole('term')
    .map((term) => term.textContent ?? '');
  for (const word of ['Connection to COVE', 'Confirmed connection', 'Delivery', 'Machine', 'Path step', 'Service', 'Snapshot', 'System'])
    expect(words).toContain(word);
  const letters = words.slice(1);
  expect(letters).toEqual([...letters].sort((a, b) => a.localeCompare(b, 'en')));
});

describe('the help desk role', () => {
  it('has Home, Systems and Certificates in its menu, About below, and nothing else', async () => {
    renderApp('/', { user: 'helpdesk.west' });
    await screen.findByRole('heading', { level: 1, name: /server addresses still need/ });
    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(within(nav).getAllByRole('link', { hidden: true }).map((link) => link.textContent)).toEqual([
      'Home',
      'Systems',
      'Certificates',
    ]);
    const help = screen.getByRole('navigation', { name: 'Help' });
    expect(within(help).getAllByRole('link').map((link) => link.textContent)).toEqual(['About']);
  });

  it('opens Systems and Certificates', async () => {
    renderApp('/systems', { user: 'helpdesk.west' });
    expect(await screen.findByRole('heading', { name: /systems? with a server address, worst first$/ })).toBeVisible();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reads the certificates without the form to change alerts', async () => {
    renderApp('/certificates', { user: 'helpdesk.west' });
    expect(await screen.findByRole('region', { name: 'Certificates' })).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Add alert' })).not.toBeInTheDocument();
  });

  it('is told which role a page needs and who gives it', async () => {
    renderApp('/findings', { user: 'helpdesk.west' });
    const [alert] = await screen.findAllByRole('alert');
    expect(alert).toHaveTextContent('Not included in your role');
    expect(alert).toHaveTextContent('Analysts, service owners and three other roles can.');
    expect(alert).toHaveTextContent('An instance administrator can change roles.');
  });
});

describe('a refusal', () => {
  it('without any role speaks of COVE, not of a page', async () => {
    renderApp('/', { override: (_, { pathname }) => (pathname === '/auth/session' ? problemResponse(403, 'forbidden') : undefined) });
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot open COVE. An instance administrator can change roles.');
  });
});

describe('the clock', () => {
  it('changes the times on the pages, and back', async () => {
    const { user } = renderApp('/people', { user: 'admin.both' });
    const row = async () =>
      within(await screen.findByRole('region', { name: 'Accounts table' })).getByRole('row', { name: /Avery Lindqvist/ });
    const setClock = async (name: string) => {
      // A person's own settings are in their profile, one step from the menu at the top right.
      await user.click(document.querySelector('[aria-controls="user-menu"]') as HTMLElement);
      await user.click(screen.getByRole('link', { name: 'Profile' }));
      await user.click(within(await screen.findByRole('group', { name: 'Show times in' })).getByRole('button', { name }));
      await user.click(screen.getByRole('link', { name: 'People and roles', hidden: true }));
    };
    expect(await row()).toHaveTextContent(/Dec 2(, 2026)? 09:00:00/);
    expect(screen.getByRole('columnheader', { name: 'Last sign-in (UTC)' })).toBeVisible();
    await setClock('Local');
    expect(await row()).toHaveTextContent(/Dec 2(, 2026)? 04:00:00/);
    expect(screen.getByRole('columnheader', { name: 'Last sign-in (local time)' })).toBeVisible();
    await setClock('UTC');
    expect(await row()).toHaveTextContent(/Dec 2(, 2026)? 09:00:00/);
  });
});
