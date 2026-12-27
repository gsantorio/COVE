import { readFileSync } from 'node:fs';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CoveLogo, CoveMark } from './components/Brand';
import { ConfirmButton, Form } from './components/forms';
import { ActionButton, Skeleton, SLOW_MS } from './components/ui';
import { forgetChats } from './lib/chatStore';
import { PAYROLL_PATH, problemResponse, renderApp } from './test/render';

// eslint-disable-next-line no-restricted-globals -- each test is a browser session of its own
afterEach(() => sessionStorage.clear());

const bars = () => document.querySelector('[data-bars]');
const arriving = () => document.querySelector('.arriving');

describe('loading', () => {
  it('is said at once, and drawn only when it takes long', () => {
    vi.useFakeTimers();
    render(<Skeleton label="systems" />);
    expect(screen.getByRole('status')).toHaveTextContent('Loading systems');
    act(() => vi.advanceTimersByTime(SLOW_MS - 1));
    expect(bars()).not.toBeVisible();
    act(() => vi.advanceTimersByTime(1));
    expect(bars()).toBeVisible();
    expect(bars()?.querySelector('.cove-orbit-turn')).toBeNull();
    expect(document.querySelector('[class*="animate"]')).toBeNull();
  });

  it('uses one delayed, decorative Orbit without adding a row or a second announcement', () => {
    vi.useFakeTimers();
    const { unmount } = render(<Skeleton label="site access" rows={3} showOrbit />);
    expect(screen.getByRole('status')).toHaveTextContent('Loading site access');
    expect(bars()?.children).toHaveLength(3);
    expect(document.querySelector('.cove-orbit-turn')).toBeNull();
    act(() => vi.advanceTimersByTime(SLOW_MS));
    expect(bars()).toBeVisible();
    expect(bars()?.children).toHaveLength(3);
    expect(screen.getAllByRole('status')).toHaveLength(1);
    expect(screen.queryByRole('img')).toBeNull();
    expect(document.querySelectorAll('.cove-orbit-turn')).toHaveLength(1);
    unmount();
    expect(document.querySelector('.cove-orbit-turn')).toBeNull();
  });

  it('only turns the pending mark and provides a still default for reduced motion', () => {
    const { rerender } = render(<CoveMark loading />);
    expect(document.querySelector('.cove-orbit-turn')).not.toBeNull();
    rerender(<CoveMark />);
    expect(document.querySelector('.cove-orbit-turn')).toBeNull();
    rerender(<CoveLogo />);
    expect(screen.getByRole('img', { name: 'COVE' })).toBeVisible();
    expect(document.querySelector('.cove-orbit-turn')).toBeNull();
    const css = readFileSync('src/index.css', 'utf8');
    expect(css).toMatch(/@media screen and \(prefers-reduced-motion: no-preference\)\s*\{\s*\.cove-orbit-turn\s*\{[^}]*animation: cove-orbit/);
    expect(css.match(/animation: cove-orbit/g)).toHaveLength(1);
  });
});

/** A request whose answer the test gives when it is ready. */
function held() {
  let answer: (response: Response) => void = () => {};
  const response = new Promise<Response>((resolve) => (answer = resolve));
  return { response, answer: (value: Response) => answer(value) };
}
const never = () => new Promise<Response>(() => {});
const turning = () => document.querySelectorAll('.cove-orbit-turn');

describe('a button that waits for its request', () => {
  it.each([
    ['success', () => new Response('time\n', { headers: { 'content-type': 'text/csv' } })],
    ['error', () => problemResponse(500, 'unexpected')],
  ])('shows the mark and says so once, and loses both on %s', async (outcome, response) => {
    URL.createObjectURL = () => 'blob:x';
    URL.revokeObjectURL = () => {};
    const request = held();
    const { user, calls } = renderApp('/observations?site=west', {
      override: (_, url) => (url.pathname.endsWith('/observations/export') ? request.response : undefined),
    });
    const button = await screen.findByRole('button', { name: 'Export this list (CSV)' });
    expect(turning()).toHaveLength(0);
    await user.click(button);
    await waitFor(() => expect(button.querySelector('.cove-orbit-turn')).not.toBeNull());
    expect(turning()).toHaveLength(1);
    expect(button).toHaveTextContent('Preparing…');
    // Still named after what it does, still where the keyboard is, and deaf to a second press.
    expect(button).toHaveAccessibleName('Export this list (CSV)');
    expect(button).toHaveFocus();
    expect(button).toHaveAttribute('aria-disabled', 'true');
    await user.click(button);
    expect(calls('/api/v1/observations/export')).toHaveLength(1);
    expect(screen.getAllByRole('status').filter((status) => status.textContent === 'Preparing…')).toHaveLength(1);
    request.answer(response());
    await waitFor(() => expect(turning()).toHaveLength(0));
    expect(button).not.toHaveTextContent('Preparing…');
    expect(button).not.toHaveAttribute('aria-disabled');
    expect(screen.queryAllByRole('status').some((status) => status.textContent === 'Preparing…')).toBe(false);
    if (outcome === 'error') expect(await screen.findByText('The change failed')).toBeVisible();
  });

  it('is the one that was pressed, where several share one request', () => {
    const two = (pending: boolean) => (
      <>
        <Form label="One" submit="Save one" doing="Saving…" pending={pending} onSubmit={() => undefined} />
        <ConfirmButton text="Remove it" question="Remove it?" pending={pending} onConfirm={() => {}} />
      </>
    );
    const { rerender } = render(two(false));
    const [save, remove] = [
      () => screen.getByRole('button', { name: 'Save one' }),
      () => screen.getByRole('button', { name: 'Remove it' }),
    ];
    fireEvent.click(save());
    rerender(two(true));
    expect(within(save()).getByText('Saving…')).toBeInTheDocument();
    expect(turning()).toHaveLength(1);
    expect(remove()).toBeDisabled();
    rerender(two(false));
    expect(turning()).toHaveLength(0);
    fireEvent.click(remove());
    fireEvent.click(remove());
    rerender(two(true));
    expect(save()).toBeDisabled();
    expect(remove().querySelector('.cove-orbit-turn')).not.toBeNull();
    expect(remove()).toHaveFocus();
    expect(screen.getAllByRole('status')).toHaveLength(1);
  });

  it('does not submit its form again', () => {
    const onSubmit = vi.fn((event: { preventDefault: () => void }) => event.preventDefault());
    render(
      <form aria-label="F" onSubmit={onSubmit}>
        <ActionButton type="submit" pending>
          Send
        </ActionButton>
      </form>,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

describe('the mark on the COVE AI pill', () => {
  afterEach(forgetChats);

  it('turns only while an answer is on its way', async () => {
    const request = held();
    const { user } = renderApp('/systems?site=west', {
      override: (_, url) =>
        url.pathname === '/api/v1/assistant/messages'
          ? request.response
          : url.pathname === '/api/v1/assistant'
            ? Response.json({ configured: true, enabled: true, provider: 'litellm', providerLabel: 'LiteLLM', model: 'm' })
            : undefined,
    });
    const pill = await screen.findByRole('button', { name: 'COVE AI' });
    await screen.findByRole('heading', { name: /worst first/ });
    expect(turning()).toHaveLength(0);
    await user.click(pill);
    await user.type(await screen.findByRole('textbox', { name: 'Message' }), 'How ready is this site?{Enter}');
    await user.click(screen.getByRole('button', { name: 'Close' }));
    const closed = await screen.findByRole('button', { name: 'COVE AI' });
    expect(closed.querySelector('.cove-orbit-turn')).not.toBeNull();
    expect(closed).toHaveAccessibleDescription('COVE AI: waiting for an answer');
    act(() => request.answer(Response.json({ reply: 'Two.', model: 'm', provider: 'LiteLLM', leftOut: 0, followUps: [] })));
    await waitFor(() => expect(turning()).toHaveLength(0));
    expect(screen.getByRole('button', { name: 'COVE AI' }).title).toMatch(/J\)$/);
  });
});

describe('the one load a page waits for', () => {
  // Everything but the session hangs, so each page stands still at its first load.
  it.each([
    '/',
    '/figures',
    '/systems',
    '/certificates',
    '/services',
    PAYROLL_PATH,
    '/integrations',
    '/inventory/systems',
    '/inventory/endpoints',
    '/findings',
    '/work',
    '/exceptions',
    '/readiness',
    '/readiness/evaluate',
    '/plan',
    '/plan/upgrades',
    '/plan/budget',
    '/plan/obligations',
    '/dependencies',
    '/matching',
    '/inventory/exclusions',
    '/inventory/merges',
    '/boms',
    '/boms/suppliers',
  ])('has the mark, once, on %s', async (path) => {
    // Connections is open to operators and administrators only; every other page here is an analyst's.
    const user = path === '/integrations' ? 'operator.both' : 'analyst.west';
    renderApp(path, { user, override: (_, url) => (url.pathname.startsWith('/api/') ? never() : undefined) });
    await waitFor(() => expect(turning()).toHaveLength(1), { timeout: 3000 });
    expect(turning()[0]?.closest('[role="status"]')).toHaveTextContent(/^Loading /);
    // Past the loading of the page's own code, whose place its first request takes.
    await waitFor(() => expect(screen.queryByText('Loading page')).toBeNull(), { timeout: 3000 });
    await waitFor(() => expect(turning()).toHaveLength(1), { timeout: 3000 });
  });

  it.each([
    ['/figures', 'analyst.both'],
    ['/sites', 'analyst.both'],
    ['/reports', 'analyst.both'],
    ['/observations', 'analyst.both'],
    ['/people', 'admin.both'],
  ])(
    'is without the mark for the parts and tables of %s',
    async (path, user) => {
      renderApp(path, {
        user,
        override: (request, url) =>
          url.pathname.startsWith('/api/') && !url.pathname.endsWith('/readiness') && request.method === 'GET'
            ? never()
            : undefined,
      });
      await screen.findByRole('heading', { level: 1 }, { timeout: 3000 });
      await act(() => new Promise((resolve) => setTimeout(resolve, SLOW_MS + 100)));
      expect(turning()).toHaveLength(0);
    },
  );

  it('is never in a table cell', () => {
    // The mark is one drawing for each request. In a cell the button keeps its words and the stylesheet hides the mark.
    render(
      <table>
        <tbody>
          <tr>
            <td>
              <ActionButton pending doing="Preparing…">
                Download
              </ActionButton>
            </td>
          </tr>
        </tbody>
      </table>,
    );
    const cell = screen.getByRole('cell');
    expect(within(cell).getByRole('button')).toHaveTextContent('Preparing…');
    for (const mark of cell.querySelectorAll('svg')) expect(mark).toHaveClass('in-[td]:hidden');
  });
});

describe('the arrival of Home', () => {
  it('plays on the first view of a session and not when coming back', async () => {
    const { user } = renderApp('/');
    await screen.findByRole('region', { name: 'Since yesterday' });
    expect(arriving()).not.toBeNull();
    await user.click(screen.getByRole('link', { name: 'About' }));
    await screen.findByRole('heading', { name: 'About' });
    await user.click(screen.getByRole('link', { name: 'Home' }));
    await screen.findByRole('region', { name: 'Since yesterday' });
    expect(arriving()).toBeNull();
  });
});

describe('bars', () => {
  it('grow from the baseline on every page, not only while Home arrives', () => {
    const css = readFileSync('src/index.css', 'utf8');
    expect(css).toMatch(/^ {2}\.grow \{[^}]*animation: grow /m);
    expect(css).toMatch(/^ {2}\.grow-up \{[^}]*animation: grow-up /m);
    expect(css).not.toMatch(/\.arriving[^{]*\.grow/);
  });
});
