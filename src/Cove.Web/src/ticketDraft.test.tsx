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
const ROUTE = '/api/v1/findings/fnd-000001/ticket-draft';

type Reply = (count: number, request: Request) => Response | Promise<Response>;

function openFinding(options: { user?: string; status?: Partial<Schemas['Assistant']>; reply?: Reply } = {}) {
  let count = 0;
  return renderApp('/findings/fnd-000001?site=west', {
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
const title = () => screen.findByRole('textbox', { name: 'Title' });
const ticket = () => screen.getByRole('textbox', { name: 'Ticket' });

afterEach(forgetChats);

it.each(['analyst.west', 'owner.west', 'auditor.west'])(
  'offers a draft to %s and asks for nothing yet',
  async (user) => {
    const { calls } = openFinding({ user });
    const draft = await button();
    // The page's one bright button is not this one.
    expect(draft).not.toHaveClass('btn-primary');
    expect(calls(ROUTE)).toHaveLength(0);
  },
);

it('is not there for the help desk, which may not ask', async () => {
  openFinding({ user: 'helpdesk.west' });
  expect(await screen.findByText('Not included in your role')).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Draft a ticket' })).not.toBeInTheDocument();
});

it('shows that it waits, then the draft in fields a person can correct', async () => {
  let answer: (response: Response) => void = () => {};
  const { user, calls } = openFinding({ reply: () => new Promise((resolve) => (answer = resolve)) });
  await user.click(await button());
  expect(await within(await panel()).findByText('Loading a draft from COVE AI')).toBeInTheDocument();
  expect(screen.getByText('This can take up to two minutes.')).toBeVisible();
  await waitFor(() => expect(calls(ROUTE)).toHaveLength(1));
  answer(Response.json(DRAFT));

  expect(await title()).toHaveValue(DRAFT.title);
  // What looks like HTML is text in the field, and nothing else.
  expect(ticket()).toHaveValue(DRAFT.body);
  expect((await panel()).querySelector('script')).toBeNull();
  expect(
    screen.getByText(
      /COVE AI wrote this from the finding\. Check it, then send it yourself\. The provider got no names/,
    ),
  ).toBeVisible();
});

it('does not speak of missing names when names were shared', async () => {
  const { user } = openFinding({ reply: () => Response.json({ ...DRAFT, namesShared: true }) });
  await user.click(await button());
  await title();
  expect(screen.queryByText(/The provider got no names/)).not.toBeInTheDocument();
});

it('copies the corrected title and text together, and says so until the text changes', async () => {
  const { user } = openFinding();
  const written = vi.spyOn(navigator.clipboard, 'writeText');
  await user.click(await button());
  await user.type(await title(), ' now');
  await user.click(screen.getByRole('button', { name: 'Copy' }));
  expect(written).toHaveBeenCalledWith(`${DRAFT.title} now\n\n${DRAFT.body}`);
  expect(await screen.findByText('Copied')).toBeVisible();
  await user.type(ticket(), '!');
  expect(screen.queryByText('Copied')).not.toBeInTheDocument();
});

it('drafts again in place, and keeps the draft when that fails', async () => {
  const { user, calls } = openFinding({
    reply: (count) =>
      count === 3
        ? Response.json({ title: 'x', code: 'assistant_no_answer', detail: 'The provider is busy.' }, { status: 502 })
        : Response.json({ ...DRAFT, title: `Draft ${count}` }),
  });
  await user.click(await button());
  expect(await title()).toHaveValue('Draft 1');
  await user.click(screen.getByRole('button', { name: 'Draft again' }));
  await waitFor(async () => expect(await title()).toHaveValue('Draft 2'));
  await user.click(screen.getByRole('button', { name: 'Draft again' }));
  expect(await screen.findByText('The provider is busy.')).toBeVisible();
  expect(await title()).toHaveValue('Draft 2');
  expect(calls(ROUTE)).toHaveLength(3);
});

it('says that drafting again replaces changes, once there are any', async () => {
  const warning = 'Drafting again replaces your changes.';
  const { user } = openFinding({ reply: (count) => Response.json({ ...DRAFT, title: `Draft ${count}` }) });
  await user.click(await button());
  await title();
  expect(screen.queryByText(warning)).not.toBeInTheDocument();
  await user.type(ticket(), ' Mine.');
  expect(screen.getByText(warning)).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Draft again' }));
  await waitFor(async () => expect(await title()).toHaveValue('Draft 2'));
  expect(ticket()).toHaveValue(DRAFT.body);
  expect(screen.queryByText(warning)).not.toBeInTheDocument();
  await user.type(await title(), '!');
  expect(screen.getByText(warning)).toBeVisible();
});

it('says why there is no draft and can be tried again', async () => {
  const { user } = openFinding({
    reply: (count) =>
      count === 1
        ? Response.json(
            { title: 'x', code: 'assistant_no_answer', detail: 'The provider refused the key.' },
            { status: 502 },
          )
        : Response.json(DRAFT),
  });
  await user.click(await button());
  expect(await screen.findByText('The provider refused the key.')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Draft again' }));
  expect(await title()).toHaveValue(DRAFT.title);
});

it.each([
  [{ configured: false, enabled: false }, 'COVE AI is not set up for this site', /can set it up under Connections/],
  [{ enabled: false }, 'COVE AI is switched off', /can switch it on under Connections/],
])('says who can help where COVE AI does not answer: %o', async (status, heading, who) => {
  const { user, calls } = openFinding({ status });
  await user.click(await button());
  expect(await within(await panel()).findByText(heading)).toBeVisible();
  expect(screen.getByText(who)).toBeVisible();
  expect(calls(ROUTE)).toHaveLength(0);
});

it('calls the request back when the panel closes, and keeps no draft and no chat', async () => {
  const signals: AbortSignal[] = [];
  const { user, calls } = openFinding({
    reply: (count, request) => {
      signals.push(request.signal);
      return count === 1 ? new Promise(() => {}) : Response.json({ ...DRAFT, title: `Draft ${count}` });
    },
  });
  await user.click(await button());
  await waitFor(() => expect(signals).toHaveLength(1));
  await user.keyboard('{Escape}');
  expect(signals[0]?.aborted).toBe(true);
  expect(await button()).toHaveFocus();
  await user.click(await button());
  expect(await title()).toHaveValue('Draft 2');
  await user.keyboard('{Escape}');
  await user.click(await button());
  await waitFor(async () => expect(await title()).toHaveValue('Draft 3'));
  expect(calls(ROUTE)).toHaveLength(3);
  await user.keyboard('{Escape}');
  await user.click(await screen.findByRole('button', { name: 'COVE AI' }));
  expect(await screen.findByText('What would you like to know?')).toBeVisible();
});

it('is answered by the sample server as a question is', async () => {
  const { user } = renderApp('/findings/fnd-000001?site=west');
  await user.click(await button());
  expect(await screen.findByText('COVE AI is not set up for this site')).toBeVisible();
});
