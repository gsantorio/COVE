import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Schemas } from './api/client';
import { forgetChats } from './lib/chatStore';
import { renderApp } from './test/render';

const STATUS: Schemas['Assistant'] = {
  configured: true,
  enabled: true,
  provider: 'litellm',
  providerLabel: 'LiteLLM',
  model: 'local-model',
  shareNames: false,
  address: null,
  keySet: null,
  keyEnding: null,
  keyFile: null,
  changedBy: null,
  changedAt: null,
};
const ANSWER: Schemas['AssistantAnswer'] = {
  reply: 'Two servers.',
  model: 'local-model',
  provider: 'LiteLLM',
  namesShared: false,
  leftOut: 0,
  followUps: [],
};
const ASK = '/api/v1/assistant/messages';

/** A window `rem` wide, as far as media queries on its width can tell. `still` is a reader who asks for less motion. */
function windowOf(rem: number, still = false) {
  vi.stubGlobal('matchMedia', (query: string) => {
    const [, side, size] = /\((min-width:|max-width:|width <) ([\d.]+)rem\)/.exec(query) ?? [];
    const matches =
      side === 'min-width:'
        ? rem >= Number(size)
        : side === 'max-width:'
          ? rem <= Number(size)
          : side === 'width <'
            ? rem < Number(size)
            : still && query === '(prefers-reduced-motion: reduce)';
    return { matches, media: query, addEventListener: () => {}, removeEventListener: () => {} };
  });
}

function open(
  path: string,
  options: {
    rem?: number;
    still?: boolean;
    user?: string;
    enabled?: boolean;
    reply?: () => Response | Promise<Response>;
  } = {},
) {
  windowOf(options.rem ?? 90, options.still);
  return renderApp(path, {
    user: options.user,
    override: (_, url) =>
      url.pathname === ASK
        ? (options.reply?.() ?? Response.json(ANSWER))
        : url.pathname === '/api/v1/assistant'
          ? Response.json({ ...STATUS, enabled: options.enabled ?? true })
          : undefined,
  });
}

const pill = () => screen.findByRole('button', { name: 'COVE AI' });
const box = () => screen.findByRole('textbox', { name: 'Message' });
const panel = () => screen.queryByRole('dialog', { name: 'COVE AI' });
/** Presses the shortcut and tells whether the browser was left to do what it does with the key. */
const press = (init: KeyboardEventInit = { ctrlKey: true }) =>
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'j', ...init });

function scrollTo(y: number) {
  act(() => {
    vi.stubGlobal('scrollY', y);
    window.dispatchEvent(new Event('scroll'));
  });
}

afterEach(forgetChats);

it('takes the focus to the message box without scrolling, so a low window opens the panel at its top', async () => {
  const focus = vi.spyOn(HTMLElement.prototype, 'focus');
  const { user } = open('/systems');
  await user.click(await pill());
  const message = await box();
  expect(message).toHaveFocus();
  const calls = focus.mock.contexts.flatMap((element, index) => (element === message ? [focus.mock.calls[index]] : []));
  expect(calls).toEqual([[{ preventScroll: true }]]);
  focus.mockRestore();
});

describe('the shortcut for COVE AI', () => {
  it('opens and closes it, also from inside the message box', async () => {
    open('/about?site=west');
    expect(await pill()).toHaveAttribute('aria-keyshortcuts', 'Control+J Meta+J');
    expect((await pill()).title).toMatch(/J\)$/);
    expect(press()).toBe(false);
    await waitFor(async () => expect(await box()).toHaveFocus());
    expect(press({ metaKey: true })).toBe(false);
    expect(panel()).not.toBeInTheDocument();
    await waitFor(async () => expect(await pill()).toHaveFocus());
  });

  it.each<[string, string, { user?: string; enabled?: boolean }, string]>([
    ['COVE AI is switched off', '/about?site=west', { enabled: false }, 'About'],
    ['the role may not ask', '/about?site=west', { user: 'helpdesk.west' }, 'About'],
    ['COVE AI has the page', '/chat?site=west', {}, 'COVE AI'],
  ])('is left to the browser where %s', async (_, path, options, title) => {
    const { calls } = open(path, options);
    await screen.findByRole('heading', { name: title, level: 1 });
    if (options.user === undefined) await waitFor(() => expect(calls('/api/v1/assistant')).not.toHaveLength(0));
    expect(press()).toBe(true);
    expect(panel()).not.toBeInTheDocument();
  });

  it('is left to the browser under a side panel, where the pill is not drawn', async () => {
    const { user } = open('/about?site=west');
    await user.click(await pill());
    await user.click(await screen.findByRole('button', { name: 'What is sent' }));
    await screen.findByRole('dialog', { name: 'What is sent' });
    expect(press()).toBe(true);
    await user.keyboard('{Escape}');
    // One Escape closes one layer.
    expect(screen.queryByRole('dialog', { name: 'What is sent' })).not.toBeInTheDocument();
    expect(panel()).toBeInTheDocument();
  });
});

describe('Escape', () => {
  it('closes the column from the page and leaves the focus where it was', async () => {
    const { user } = open('/about?site=west');
    await user.click(await pill());
    await box();
    const link = screen.getByRole('link', { name: 'Systems' });
    link.focus();
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
    await pill();
    expect(link).toHaveFocus();
  });

  it('closes the account menu first', async () => {
    const { user } = open('/about?site=west');
    await user.click(await pill());
    await box();
    const [account] = [...document.querySelectorAll<HTMLElement>('[aria-controls="user-menu"]')];
    await user.click(account as HTMLElement);
    await user.keyboard('{Escape}');
    expect(account).toHaveAttribute('aria-expanded', 'false');
    expect(panel()).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
  });

  it.each(['a control of the page', 'nothing'])('closes a floating panel with the focus on %s', async (focus) => {
    const { user } = open('/about?site=west', { rem: 60 });
    await user.click(await pill());
    expect(await screen.findByRole('dialog', { name: 'COVE AI' })).not.toHaveAttribute('aria-modal');
    const link = screen.getByRole('link', { name: 'Systems' });
    link.focus();
    if (focus === 'nothing') link.blur();
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
    await pill();
    expect(focus === 'nothing' ? document.body : link).toHaveFocus();
  });

  it('leaves the panel open while it puts a chart label away', async () => {
    const { user } = open('/plan?site=west');
    await user.click(await pill());
    await box();
    const [mark] = await screen.findAllByRole('button', { name: /: due .*2027/ });
    act(() => mark?.focus());
    expect(document.querySelector('main [data-tip]')).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(document.querySelector('main [data-tip]')).not.toBeInTheDocument();
    expect(panel()).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
  });

  it('closes a floating panel whose focused control is gone', async () => {
    const { user } = open('/about?site=west', { rem: 60 });
    await user.click(await pill());
    await waitFor(async () => expect(await box()).toHaveFocus());
    act(() => (document.activeElement as HTMLElement).blur());
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
  });
});

describe('a floating panel', () => {
  /** The panel lies right of 500, from 100 down to 700. Everything else lies in the free space, but for these places. */
  function place(places: [Element, DOMRect][]) {
    vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
      if (this.matches('[data-ai-panel]')) return new DOMRect(500, 100, 400, 600);
      return places.find(([element]) => element === this)?.[1] ?? new DOMRect(100, 200, 100, 40);
    });
  }
  /** Opens the panel over a page, and gives three neighbors in the Tab order. */
  async function floating(rem = 60) {
    const { user } = open('/about?site=west', { rem });
    await user.click(await pill());
    await waitFor(async () => expect(await box()).toHaveFocus());
    const link = (name: string) => screen.getByRole('link', { name });
    return { user, before: link('Home'), middle: link('Systems'), after: link('Certificates') };
  }
  // jsdom has no layout, so it has neither of these.
  beforeEach(() => {
    Element.prototype.scrollIntoView = () => {};
    Element.prototype.checkVisibility = () => true;
  });
  afterEach(() => {
    vi.restoreAllMocks();
    Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
    Reflect.deleteProperty(Element.prototype, 'checkVisibility');
  });
  const BENEATH = new DOMRect(600, 200, 100, 40);

  it('is passed over by Tab, both ways, and stays open until Escape', async () => {
    const { user, before, middle, after } = await floating();
    place([[middle, BENEATH]]);
    act(() => before.focus());
    await user.tab();
    expect(after).toHaveFocus();
    await user.tab({ shift: true });
    expect(before).toHaveFocus();
    expect(panel()).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(panel()).not.toBeInTheDocument();
    // With the panel gone the control is one like any other.
    act(() => before.focus());
    await user.tab();
    expect(middle).toHaveFocus();
  });

  it.each<[string, number, DOMRect]>([
    ['beside it', 60, new DOMRect(100, 200, 100, 40)],
    ['above it', 60, new DOMRect(600, 20, 100, 40)],
    ['that starts beside it and runs beneath it', 60, new DOMRect(100, 200, 700, 40)],
    ['of the page beside a column', 90, BENEATH],
  ])('leaves a control %s in the Tab order', async (_, rem, rect) => {
    const { user, before, middle } = await floating(rem);
    place([[middle, rect]]);
    act(() => before.focus());
    await user.tab();
    expect(middle).toHaveFocus();
    expect(panel()).toBeInTheDocument();
  });

  it('takes the focus itself when every control that follows lies beneath it', async () => {
    const { user, before } = await floating();
    const rest = [...document.querySelectorAll('a, button, input, select, summary')].filter(
      (element) => element !== before && !element.closest('[data-ai-panel]'),
    );
    place(rest.map((element) => [element, BENEATH]));
    act(() => before.focus());
    await user.tab();
    expect(panel()).toContainElement(document.activeElement as HTMLElement);
  });

  it('stays open when the focus reaches a control beneath it in another way', async () => {
    const { middle } = await floating();
    place([[middle, BENEATH]]);
    act(() => middle.focus());
    expect(panel()).toBeInTheDocument();
    expect(middle).toHaveFocus();
  });
});

it('ignores a key event that names no key, as autofill sends it', async () => {
  open('/about?site=west');
  await pill();
  const failed = vi.fn();
  window.addEventListener('error', failed);
  const event = new Event('keydown', { bubbles: true });
  Object.assign(event, { ctrlKey: true, metaKey: false, altKey: false, shiftKey: false });
  document.body.dispatchEvent(event);
  window.removeEventListener('error', failed);
  expect(failed).not.toHaveBeenCalled();
});

it('is a modal layer on a phone: the page is inert, Tab stays inside, and closing gives both back', async () => {
  const { user } = open('/about?site=west', { rem: 24 });
  await user.click(await pill());
  const dialog = await screen.findByRole('dialog', { name: 'COVE AI' });
  expect(dialog).toHaveAttribute('aria-modal', 'true');
  const root = document.getElementById('main')?.closest('body > *');
  expect(root).toHaveAttribute('inert');
  for (let n = 0; n < 12; n += 1) {
    await user.tab();
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
  }

  // A side panel on top takes over, and hands back to the layer beneath it.
  await user.click(await screen.findByRole('button', { name: 'What is sent' }));
  await screen.findByRole('dialog', { name: 'What is sent' });
  expect(dialog.closest('body > *')).toHaveAttribute('inert');
  await user.keyboard('{Escape}');
  expect(dialog.closest('body > *')).not.toHaveAttribute('inert');
  expect(root).toHaveAttribute('inert');

  await user.keyboard('{Escape}');
  expect(root).not.toHaveAttribute('inert');
  await waitFor(async () => expect(await pill()).toHaveFocus());
});

it('takes the pill away while a side panel is open over the page, and gives it back', async () => {
  const { user } = open('/integrations?site=west', { user: 'operator.both' });
  await pill();
  const main = document.getElementById('main') as HTMLElement;
  const [row] = (await within(main).findAllByRole('listitem')).flatMap((item) => within(item).queryAllByRole('button'));
  await user.click(row as HTMLElement);
  await screen.findByRole('dialog');
  // `hidden`: the page beneath is inert, and the pill must not be drawn there either.
  expect(screen.queryByRole('button', { name: 'COVE AI', hidden: true })).not.toBeInTheDocument();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(await pill()).toBeVisible();
});

it('folds the pill to the mark while the page is read down, and keeps its name', async () => {
  open('/about?site=west');
  expect(await pill()).not.toHaveAttribute('data-small');
  scrollTo(60);
  expect(await pill()).not.toHaveAttribute('data-small');
  scrollTo(100);
  expect(await pill()).toHaveAttribute('data-small');
  expect(await pill()).toHaveAccessibleName('COVE AI');
  scrollTo(400);
  scrollTo(396);
  expect(await pill()).toHaveAttribute('data-small');
  scrollTo(380);
  expect(await pill()).not.toHaveAttribute('data-small');
  scrollTo(470);
  expect(await pill()).toHaveAttribute('data-small');
  scrollTo(0);
  expect(await pill()).not.toHaveAttribute('data-small');
});

it('is the mark alone on a phone from the top of the page, and keeps its name', async () => {
  open('/about?site=west', { rem: 39.9 });
  expect(await pill()).toHaveAttribute('data-small', 'always');
  expect((await pill()).title).toMatch(/^COVE AI/);
  scrollTo(400);
  scrollTo(0);
  expect(await pill()).toHaveAttribute('data-small', 'always');
});

it('shows its name at the top of the page from 40rem up', async () => {
  open('/about?site=west', { rem: 40 });
  expect(await pill()).not.toHaveAttribute('data-small');
});

it.each([true, false])('marks the wait with a dot only where motion is reduced (reduced: %s)', async (still) => {
  let release: (response: Response) => void = () => {};
  const { user } = open('/about?site=west', {
    still,
    reply: () => new Promise<Response>((resolve) => (release = resolve)),
  });
  const dot = async () => (await pill()).querySelector('.ai-pill-dot');
  expect(await dot()).toBeNull();
  await user.click(await pill());
  await user.type(await box(), 'How many?{Enter}');
  await user.click(screen.getByRole('button', { name: 'Close' }));
  expect((await dot()) !== null).toBe(still);
  expect(await pill()).toHaveAccessibleDescription('COVE AI: waiting for an answer');
  release(Response.json(ANSWER));
  // Nothing is left on the pill once the answer is there.
  await waitFor(async () => expect((await pill()).title).toMatch(/J\)$/));
  expect(await dot()).toBeNull();
});

it('brings the question to the top of the panel when its answer arrives, and offers the end of a long one', async () => {
  // The conversation is 2,000px high in a part of the panel that shows 400 from 50 down; each question starts 300 in.
  const of = (get: (element: Element) => number) => ({
    configurable: true,
    get(this: Element) {
      return get(this);
    },
  });
  const pane = (element: Element) => element.classList.contains('chat-scroll');
  const heights = {
    scrollHeight: Object.getOwnPropertyDescriptor(Element.prototype, 'scrollHeight'),
    clientHeight: Object.getOwnPropertyDescriptor(Element.prototype, 'clientHeight'),
  };
  Object.defineProperty(
    Element.prototype,
    'scrollHeight',
    of((element) => (pane(element) ? 2000 : 0)),
  );
  Object.defineProperty(
    Element.prototype,
    'clientHeight',
    of((element) => (pane(element) ? 400 : 0)),
  );
  vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
    const scrolled = document.querySelector('.chat-scroll')?.scrollTop ?? 0;
    return new DOMRect(0, this.classList.contains('chat-turn') ? 350 - scrolled : 50, 10, 10);
  });
  vi.spyOn(window, 'getComputedStyle').mockImplementation(() => ({ overflowY: 'auto' }) as CSSStyleDeclaration);
  let release: (response: Response) => void = () => {};
  try {
    open('/about?site=west', { reply: () => new Promise<Response>((resolve) => (release = resolve)) });
    await screen.findByText('Cryptographic Oversight and Visibility Engine', { exact: false });
    await waitFor(() => expect(document.querySelector('.ai-pill')).not.toBeNull());
    press();
    await waitFor(() => expect(document.querySelector('.chat-scroll')).not.toBeNull());
    const message = document.querySelector('[data-chat-box]') as HTMLTextAreaElement;
    fireEvent.change(message, { target: { value: 'How many?' } });
    fireEvent.keyDown(message, { key: 'Enter' });
    const view = document.querySelector('.chat-scroll') as HTMLElement;
    await screen.findByText(/Waiting for an answer/);
    // Sending shows the end, where the wait is.
    expect(view.scrollTop).toBe(2000);
    expect(screen.queryByText('Jump to latest')).not.toBeInTheDocument();

    release(Response.json(ANSWER));
    await screen.findByText('Two servers.');
    // 300 into the conversation, less a little air above it.
    expect(view.scrollTop).toBe(288);
    fireEvent.click(screen.getByText('Jump to latest'));
    expect(view.scrollTop).toBe(2000);
  } finally {
    vi.restoreAllMocks();
    for (const [name, original] of Object.entries(heights))
      if (original) Object.defineProperty(Element.prototype, name, original);
  }
});

it('names the site, the time window and the provider in "What is sent", also where the page shows no window', async () => {
  const { user } = open('/people?site=west&window=last7d');
  await user.click(await pill());
  await user.click(await screen.findByRole('button', { name: 'What is sent' }));
  const told = await screen.findByRole('dialog', { name: 'What is sent' });
  expect(within(told).getByText('West, last 7 days')).toBeVisible();
  expect(told).toHaveTextContent('Answers come from LiteLLM, model local-model.');
});
