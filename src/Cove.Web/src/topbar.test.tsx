import { readFileSync } from 'node:fs';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { reloadAppearance } from './lib/appearance';
import { renderApp } from './test/render';

const narrow = () =>
  vi.stubGlobal('matchMedia', () => ({
    matches: false,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));

it.each(['its button', 'nothing'])('closes one menu at a time on Escape, with focus on %s', async (focus) => {
  narrow();
  const { user } = renderApp('/about');
  const menu = await screen.findByRole('button', { name: 'Menu' });
  const account = screen.getByRole('button', { name: 'Avery Lindqvist' });
  await user.click(menu);
  await user.click(account);
  // Words in the menu take no focus, so pressing them leaves it on nothing.
  if (focus === 'nothing') await user.click(screen.getByText(/^Active site/));
  await user.keyboard('{Escape}');
  expect(account).toHaveAttribute('aria-expanded', 'false');
  expect(account).toHaveFocus();
  expect(menu).toHaveAttribute('aria-expanded', 'true');
  await user.keyboard('{Escape}');
  expect(menu).toHaveAttribute('aria-expanded', 'false');
  expect(menu).toHaveFocus();
});

it('closes the account menu when the phone menu is opened after it', async () => {
  narrow();
  const { user } = renderApp('/about');
  const menu = await screen.findByRole('button', { name: 'Menu' });
  const account = screen.getByRole('button', { name: 'Avery Lindqvist' });
  await user.click(account);
  await user.click(screen.getByText(/^Active site/));
  expect(account).toHaveAttribute('aria-expanded', 'true');
  await user.click(menu);
  expect(account).toHaveAttribute('aria-expanded', 'false');
  await user.keyboard('{Escape}');
  expect(menu).toHaveAttribute('aria-expanded', 'false');
});

it.each(['/matching', '/systems'])('moves focus to the earlier date and back to its link on %s', async (path) => {
  const { user } = renderApp(path);
  const link = await screen.findByRole('button', { name: 'View an earlier date' });
  link.focus();
  await user.keyboard('{Enter}');
  expect(screen.getByLabelText('What was known on (UTC)')).toHaveFocus();
  await user.keyboard('2026-12-01 20:00{Enter}');
  const now = await screen.findByRole('button', { name: 'Back to now' });
  now.focus();
  await user.keyboard('{Enter}');
  await waitFor(() => expect(screen.getByRole('button', { name: 'View an earlier date' })).toHaveFocus());
  expect(screen.queryByLabelText('What was known on (UTC)')).not.toBeInTheDocument();
});

it('leaves focus alone when a link with an earlier date is opened', async () => {
  renderApp('/matching?site=west&asOf=2026-12-01T20:00:00Z');
  expect(await screen.findByLabelText('What was known on (UTC)')).not.toHaveFocus();
});

it('puts the field for an earlier date away on Escape, until a date is applied', async () => {
  const { user } = renderApp('/systems');
  await user.click(await screen.findByRole('button', { name: 'View an earlier date' }));
  const field = screen.getByLabelText('What was known on (UTC)');
  expect(field).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(field).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'View an earlier date' })).toHaveFocus();

  await user.keyboard('{Enter}');
  await user.keyboard('2026-12-01 20:00{Enter}');
  await screen.findByRole('button', { name: 'Back to now' });
  await user.keyboard('{Escape}');
  expect(screen.getByLabelText('What was known on (UTC)')).toBeInTheDocument();
});

it.each([
  ['/plan/obligations', 'Obligations', 400, 500, 110],
  ['/plan', 'Schedule', -60, 40, -60],
])('starts the tabs of %s with the open one in sight', async (path, name, left, right, moved) => {
  const rects = vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
    return this.matches('.tab') ? new DOMRect(left, 0, right - left, 40) : new DOMRect(0, 0, 390, 40);
  });
  renderApp(path);
  const tab = await screen.findByRole('link', { name });
  expect(tab).toHaveAttribute('aria-current', 'page');
  // The tabs move after they are drawn, which on a busy machine is not yet when the tab is first found.
  await waitFor(() => expect(tab.closest('nav')?.scrollLeft).toBe(moved));
  rects.mockRestore();
});

it('gives the focus back to the mark on the timeline that opened a milestone, not to its row in the table', async () => {
  const { user } = renderApp('/plan?site=west');
  const list = await screen.findByRole('list', { name: 'Milestones by due date' });
  const [mark] = list.querySelectorAll('button');
  mark?.focus();
  await user.keyboard('{Enter}');
  await screen.findByRole('dialog');
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(mark).toHaveFocus();
});

it('marks the foot of the list of pages while more of it lies below, and not at its end', async () => {
  renderApp('/about');
  const pages = await screen.findByRole('navigation', { name: 'Main' });
  const height = (name: string, value: number) => Object.defineProperty(pages, name, { value, configurable: true });
  height('clientHeight', 600);
  height('scrollHeight', 700);
  fireEvent.scroll(pages);
  expect(pages).toHaveAttribute('data-more');
  pages.scrollTop = 100;
  fireEvent.scroll(pages);
  expect(pages).not.toHaveAttribute('data-more');
});

it('folds the menu beside the page to its pictures, keeps every name, and remembers it in this browser', async () => {
  const { user } = renderApp('/about');
  const pages = await screen.findByRole('navigation', { name: 'Main' });
  await user.click(screen.getByRole('button', { name: 'Collapse menu' }));
  expect(pages.closest('[data-menu]')).toHaveAttribute('data-menu', 'icons');
  // A name that is no longer drawn is still what the link is called.
  for (const name of ['Home', 'Systems', 'About']) expect(screen.getByRole('link', { name })).toBeVisible();
  expect(within(pages).getByText('Systems')).toHaveClass('sr-only');
  // The mark alone is still the logo.
  expect(within(pages.parentElement as HTMLElement).getByRole('img', { name: 'COVE' })).toBeVisible();
  // Folded, the name stands beside what the keyboard is on, and Escape puts it away.
  const systems = screen.getByRole('link', { name: 'Systems' });
  systems.focus();
  await waitFor(() => expect(screen.getAllByText('Systems')).toHaveLength(2));
  await user.keyboard('{Escape}');
  expect(screen.getAllByText('Systems')).toHaveLength(1);

  cleanup();
  reloadAppearance();
  renderApp('/about');
  await user.click(await screen.findByRole('button', { name: 'Expand menu' }));
  expect(screen.getByRole('button', { name: 'Collapse menu' })).toBeVisible();
  expect(within(screen.getByRole('navigation', { name: 'Main' })).getByText('Systems')).not.toHaveClass('sr-only');
  expect(window.localStorage.getItem('cove.menu')).toBeNull();
});

it('always names the pages in the phone menu, whatever was chosen on a wide screen', async () => {
  window.localStorage.setItem('cove.menu', 'icons');
  reloadAppearance();
  narrow();
  const { user } = renderApp('/about');
  await user.click(await screen.findByRole('button', { name: 'Menu' }));
  expect(within(screen.getByRole('navigation', { name: 'Main' })).getByText('Systems')).not.toHaveClass('sr-only');
  expect(document.querySelector('[data-menu]')).toBeNull();
  window.localStorage.removeItem('cove.menu');
  reloadAppearance();
});

it('uses three corner sizes, all of them named', () => {
  const css = readFileSync('src/index.css', 'utf8');
  // The status dot of a badge, a row of a wide edge and the round pill are the only other values.
  const own = [...css.matchAll(/border-radius: ([^;]+);/g)].map(([, value]) => value);
  expect(new Set(own.filter((value) => !value?.startsWith('var(--cove-radius')))).toEqual(new Set(['50%', '0', '999px']));
});
