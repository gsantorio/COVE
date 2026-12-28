import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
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
const DRAFT: Schemas['TicketDraft'] = {
  title: 'Upgrade Payroll',
  body: 'What is wrong\n<script>alert(1)</script> is old.',
  namesShared: false,
  model: 'local-model',
};
/** The first finding waits for confirming connections, when nobody needs a ticket. This one is open. */
const ROUTE = '/api/v1/findings/fnd-000002/ticket-draft';
const TITLE = 'Timekeeping clients must use quantum-safe key exchange';

type Reply = (count: number, request: Request) => Response | Promise<Response>;

function openFinding(options: { user?: string; status?: Partial<Schemas['Assistant']>; reply?: Reply } = {}) {
  let count = 0;
  return renderApp('/findings/fnd-000002?site=west', {
    user: options.user,
    override: (request, url) =>
      url.pathname === ROUTE
        ? (options.reply?.(++count, request) ?? Response.json(DRAFT))
        : url.pathname === '/api/v1/assistant'
          ? Response.json({ ...STATUS, ...options.status })
          : undefined,
  });
}

const button = () => screen.findByRole('button', { name: 'Draft a ticket' });
const panel = () => screen.findByRole('dialog', { name: 'Draft a ticket' });
const rewrite = async () => screen.findByRole('button', { name: 'Rewrite with COVE AI' });
const title = () => screen.findByRole('textbox', { name: 'Title' });
const ticket = () => screen.getByRole('textbox', { name: 'Ticket' });

afterEach(forgetChats);

it.each(['analyst.west', 'owner.west', 'auditor.west'])(
  'gives %s the ticket at once, from the finding and without COVE AI',
  async (name) => {
    const { user, calls } = openFinding({ user: name, status: { configured: false, enabled: false } });
    const draft = await button();
    // The page's one bright button is not this one.
    expect(draft).not.toHaveClass('btn-primary');
    await user.click(draft);
    expect(within(await panel()).getByRole('textbox', { name: 'Title' })).toHaveValue(TITLE);
    const text = (ticket() as HTMLTextAreaElement).value;
    for (const part of [
      '4 connections were seen on this path step in the window; 1 of them uses a key exchange method the rule does not accept (X25519).',
      'Server address: timekeeping.example.test:443',
      '- wks-time-07 (firefox.exe, Firefox 115.9.0)',
      'Update the browser on the affected workstation.',
      'Finish by Nov 30, 2026.',
      'Last seen: Nov 19, 2026.',
    ])
      expect(text).toContain(part);
    expect(screen.queryByText(/not set up/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rewrite with COVE AI' })).not.toBeInTheDocument();
    expect(calls(ROUTE)).toHaveLength(0);
  },
);

it('is not there for the help desk, which may not read findings', async () => {
  openFinding({ user: 'helpdesk.west' });
  expect(await screen.findByText('Not included in your role')).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Draft a ticket' })).not.toBeInTheDocument();
});

it('keeps the text while COVE AI rewrites it, and can go back to it', async () => {
  let answer: (response: Response) => void = () => {};
  const { user, calls } = openFinding({ reply: () => new Promise((resolve) => (answer = resolve)) });
  await user.click(await button());
  await user.click(await rewrite());
  expect(await screen.findByText('This can take up to two minutes.')).toBeVisible();
  expect(await title()).toHaveValue(TITLE);
  await waitFor(() => expect(calls(ROUTE)).toHaveLength(1));
  answer(Response.json(DRAFT));

  await waitFor(async () => expect(await title()).toHaveValue(DRAFT.title));
  // What looks like HTML is text in the field, and nothing else.
  expect(ticket()).toHaveValue(DRAFT.body);
  expect((await panel()).querySelector('script')).toBeNull();
  expect(screen.getByText(/COVE AI rewrote this\. Check it.* The provider got no names/)).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Back to the first text' }));
  expect(await title()).toHaveValue(TITLE);
});

it('does not speak of missing names when names were shared', async () => {
  const { user } = openFinding({ reply: () => Response.json({ ...DRAFT, namesShared: true }) });
  await user.click(await button());
  await user.click(await rewrite());
  expect(await screen.findByText(/COVE AI rewrote this/)).toBeVisible();
  expect(screen.queryByText(/The provider got no names/)).not.toBeInTheDocument();
});

it('copies the corrected title and text together, and says so until the text changes', async () => {
  const { user } = openFinding();
  const written = vi.spyOn(navigator.clipboard, 'writeText');
  await user.click(await button());
  const body = (ticket() as HTMLTextAreaElement).value;
  await user.type(await title(), ' now');
  await user.click(screen.getByRole('button', { name: 'Copy' }));
  expect(written).toHaveBeenCalledWith(`${TITLE} now\n\n${body}`);
  expect(await screen.findByText('Copied')).toBeVisible();
  await user.type(ticket(), '!');
  expect(screen.queryByText('Copied')).not.toBeInTheDocument();
});

it('says that a rewrite replaces changes, and keeps the text when it fails', async () => {
  const { user } = openFinding({
    reply: () =>
      Response.json({ title: 'x', code: 'assistant_no_answer', detail: 'The provider is busy.' }, { status: 502 }),
  });
  await user.click(await button());
  await rewrite();
  expect(screen.queryByText(/replaces your changes/)).not.toBeInTheDocument();
  await user.type(await title(), '!');
  expect(screen.getByText(/replaces your changes/)).toBeVisible();
  await user.click(await rewrite());
  expect(await screen.findByText('The provider is busy.')).toBeVisible();
  expect(await title()).toHaveValue(`${TITLE}!`);
});

it('calls the request back when the panel closes, and keeps no draft and no chat', async () => {
  const signals: AbortSignal[] = [];
  const { user } = openFinding({
    reply: (_, request) => {
      signals.push(request.signal);
      return new Promise(() => {});
    },
  });
  await user.click(await button());
  await user.click(await rewrite());
  await waitFor(() => expect(signals).toHaveLength(1));
  await user.keyboard('{Escape}');
  expect(signals[0]?.aborted).toBe(true);
  expect(await button()).toHaveFocus();
  await user.click(await button());
  expect(await title()).toHaveValue(TITLE);
  await user.keyboard('{Escape}');
  await user.click(await screen.findByRole('button', { name: 'COVE AI' }));
  expect(await screen.findByText('What would you like to know?')).toBeVisible();
});
