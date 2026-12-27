import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createMock } from '../mock/handler.ts';
import type { Schemas } from './api/client';
import { createQueryClient } from './App';
import { AssistantSetup } from './components/assistant';
import { Markdown } from './components/markdown';
import { forgetChats } from './lib/chatStore';
import { actionText } from './lib/audit';
import { ScopeProvider } from './lib/scope';
import { problemResponse, renderApp } from './test/render';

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
  reply: '<b>Two</b> servers.\nSee [this](https://link.example.test).',
  model: 'local-model',
  provider: 'LiteLLM',
  namesShared: false,
  leftOut: 0,
  followUps: [],
};
const ASK = '/api/v1/assistant/messages';

/** The chat page with a helper already set up. `reply` answers a question. */
const openChat = (
  options: { user?: string; status?: Partial<Schemas['Assistant']>; reply?: () => Response | Promise<Response> } = {},
  path = '/chat',
) =>
  renderApp(path, {
    user: options.user,
    override: (_, url) =>
      url.pathname === ASK
        ? (options.reply?.() ?? Response.json(ANSWER))
        : url.pathname === '/api/v1/assistant'
          ? Response.json({ ...STATUS, ...options.status })
          : undefined,
  });

/** The setup form by itself, as the Connections page mounts it. */
async function openSetup(user: string) {
  const mock = createMock({ user });
  const requests: Request[] = [];
  vi.stubGlobal('fetch', (request: Request) => {
    requests.push(request.clone());
    return mock.handle(request);
  });
  const me = (await (
    await mock.handle(new Request('http://localhost/api/v1/me', { headers: { 'X-Cove-Site': 'west' } }))
  ).json()) as Schemas['Me'];
  const { container } = render(
    <QueryClientProvider client={createQueryClient({ retry: false })}>
      <MemoryRouter>
        <ScopeProvider me={me} site="west">
          <AssistantSetup />
        </ScopeProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  const saved = async () =>
    (await requests
      .filter(({ method }) => method === 'PUT')
      .at(-1)
      ?.clone()
      .json()) as Schemas['AssistantSetUp'];
  return { user: userEvent.setup(), container, requests, saved };
}

// A chat outlives its page, so it is ended between tests.
afterEach(forgetChats);

describe('setting up COVE AI', () => {
  it('shows the right example for each provider and suggests a model for Claude', async () => {
    const { user, requests } = await openSetup('admin.both');
    const provider = await screen.findByRole('combobox', { name: 'Provider' });
    const address = () => screen.getByRole('textbox', { name: 'Address' });
    expect(address()).toHaveAttribute('placeholder', 'http://host:3000/api');
    for (const [name, example] of [
      ['LiteLLM', 'http://host:4000'],
      ['Ollama', 'http://host:11434/v1'],
      ['Other OpenAI-compatible server', 'http://host:8000/v1'],
    ] as const) {
      await user.selectOptions(provider, name);
      expect(address()).toHaveAttribute('placeholder', example);
    }
    await user.selectOptions(provider, 'Claude (Anthropic)');
    expect(address()).toHaveValue('https://api.anthropic.com');
    expect(screen.getByRole('textbox', { name: 'Model' })).toHaveValue('claude-opus-5-6');
    // A key is typed like a password, and Claude is not saved without one.
    expect(screen.getByLabelText('API key')).toHaveAttribute('type', 'password');
    expect(screen.getByLabelText('API key')).toHaveAttribute('autocomplete', 'off');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Claude needs a key');
    expect(requests.some(({ method }) => method === 'PUT')).toBe(false);
  });

  it('takes the key itself, sends it once and never shows it again', async () => {
    const typed = 'made-up-key-for-this-test-0123';
    const { user, saved, requests, container } = await openSetup('admin.both');
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Provider' }), 'Claude (Anthropic)');
    await user.type(screen.getByLabelText('API key'), typed);
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('On')).toBeVisible();
    expect(await saved()).toMatchObject({ provider: 'anthropic', key: typed });
    expect(await saved()).not.toHaveProperty('keyName');

    // Afterwards the field is empty, says only how the key ends, and nothing on the page or from the server holds it.
    const field = await screen.findByLabelText('API key (saved)');
    expect(field).toHaveValue('');
    expect(field).toHaveAttribute('placeholder', 'Ends in 0123. Empty keeps it.');
    expect(container.innerHTML).not.toContain(typed);
    const status = await (
      await fetch(new Request('http://localhost/api/v1/assistant', { headers: { 'X-Cove-Site': 'west' } }))
    ).text();
    expect(status).not.toContain(typed);
    expect(JSON.parse(status)).toMatchObject({ keySet: true, keyEnding: '0123', keyFile: false });

    // Saving again without typing keeps it, and sends no key.
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(requests.filter(({ method }) => method === 'PUT')).toHaveLength(2));
    expect(await saved()).not.toHaveProperty('key');
    expect(await saved()).not.toHaveProperty('keyName');
  });

  it('saves with counts only unless names are chosen, then tests, keeps the key and removes', async () => {
    const { user, saved, requests } = await openSetup('admin.both');
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Provider' }), 'LiteLLM');
    await user.type(screen.getByRole('textbox', { name: 'Address' }), 'http://models.example.test:4000');
    await user.type(screen.getByRole('textbox', { name: 'Model' }), 'local-model');
    await user.click(screen.getByText('Use a key file on the server instead'));
    await user.type(screen.getByLabelText('Name of the key file (optional)'), 'assistant-key');
    expect(screen.getByRole('radio', { name: /Counts only/ })).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('On')).toBeVisible();
    expect(await saved()).toEqual({
      provider: 'litellm',
      address: 'http://models.example.test:4000',
      model: 'local-model',
      keyName: 'assistant-key',
      shareNames: false,
      enabled: true,
    });

    await user.click(screen.getByRole('button', { name: 'Test the saved settings' }));
    expect(await screen.findByText('LiteLLM answered with the model local-model.')).toBeVisible();

    // The key field starts empty: neither the key nor the name of its file comes back, and leaving it empty keeps it.
    expect(screen.getByLabelText('API key (saved)')).toHaveValue('');
    expect(screen.getByLabelText('API key (saved)')).toHaveAttribute(
      'placeholder',
      'A key file on the server is in use',
    );
    await user.click(screen.getByRole('radio', { name: /Counts and names/ }));
    await user.click(screen.getByRole('checkbox', { name: 'People in this site can ask it questions' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Switched off')).toBeVisible();
    expect(await saved()).toMatchObject({ shareNames: true, enabled: false });
    expect(await saved()).not.toHaveProperty('keyName');
    expect(await saved()).not.toHaveProperty('key');

    await user.click(screen.getByRole('button', { name: 'Remove' }));
    await user.click(screen.getByRole('button', { name: 'Remove' }));
    expect(await screen.findByText('Not set up')).toBeVisible();
    expect(requests.some(({ method }) => method === 'DELETE')).toBe(true);
  });

  it('says why settings were refused', async () => {
    const { user } = await openSetup('admin.both');
    await user.type(await screen.findByRole('textbox', { name: 'Address' }), 'http://models.example.test');
    await user.type(screen.getByRole('textbox', { name: 'Model' }), 'm');
    await user.click(screen.getByText('Use a key file on the server instead'));
    await user.type(screen.getByLabelText('Name of the key file (optional)'), 'pasted');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('No key file is stored on the server under that name');
  });

  it('shows nothing to anyone else and asks for nothing', async () => {
    const { container, requests } = await openSetup('operator.both');
    expect(container).toBeEmptyDOMElement();
    expect(requests).toHaveLength(0);
  });
});

describe('COVE AI', () => {
  const box = () => screen.findByRole('textbox', { name: 'Message' });

  it('says when it is not set up and who can do it', async () => {
    renderApp('/chat', { user: 'viewer.west' });
    expect(await screen.findByText('COVE AI is not set up for this site')).toBeVisible();
    expect(screen.getByText(/A platform administrator can set it up under Connections/)).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Open Connections' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Message' })).not.toBeInTheDocument();
  });

  it('still opens from the address it had before it was renamed', async () => {
    openChat({}, '/assistant?site=west');
    expect(await screen.findByRole('heading', { name: 'COVE AI', level: 1 })).toBeVisible();
    expect(await box()).toBeVisible();
  });

  it('starts with examples that fill the message box and send nothing', async () => {
    const { user, calls } = openChat();
    const examples = within(await screen.findByRole('list', { name: 'Examples' })).getAllByRole('button');
    expect(examples).toHaveLength(3);
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'What should we fix first?' }));
    expect(await box()).toHaveValue('What should we fix first?');
    expect(await box()).toHaveFocus();
    expect(calls(ASK)).toHaveLength(0);
    expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled();
  });

  it('shows an answer with formatting but never as markup, and sends the chat so far with the next question', async () => {
    const { user, calls } = openChat();
    await user.type(await box(), 'How many?{Enter}');
    const first = await screen.findByRole('article', { name: 'Question 1' });
    await within(first).findByText(/servers\./);
    expect(first).toHaveTextContent('How many?');
    expect(first).toHaveTextContent('<b>Two</b> servers. See [this](https://link.example.test).');
    expect(first.querySelector('a, b, img')).toBeNull();
    expect(screen.getByText(/Can be wrong\. Check against the pages\./)).toBeVisible();
    expect(await box()).toHaveValue('');

    await user.type(await box(), 'Which ones?');
    await user.click(screen.getByRole('button', { name: 'Send' }));
    await within(await screen.findByRole('article', { name: 'Question 2' })).findByText(/servers\./);
    const sent = calls(ASK).at(-1);
    expect(await sent?.request.json()).toEqual({
      messages: [
        { role: 'user', text: 'How many?' },
        { role: 'assistant', text: ANSWER.reply },
        { role: 'user', text: 'Which ones?' },
      ],
    });
    expect(sent?.url.searchParams.get('from')).toBe('2026-12-01T00:00:00Z');

    await user.click(screen.getByRole('button', { name: 'New chat' }));
    expect(screen.queryByRole('article')).not.toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Examples' })).toBeVisible();
  });

  it('offers what to ask next under the newest answer, and choosing one only fills the box', async () => {
    const { user, calls } = openChat({
      reply: () => Response.json({ ...ANSWER, followUps: ['Which ones are they?', 'What comes first?'] }),
    });
    await user.type(await box(), 'How many?{Enter}');
    const next = within(await screen.findByRole('list', { name: 'Ask next' })).getAllByRole('button');
    expect(next.map((button) => button.textContent)).toEqual(['Which ones are they?', 'What comes first?']);
    await user.click(screen.getByRole('button', { name: 'Which ones are they?' }));
    expect(await box()).toHaveValue('Which ones are they?');
    expect(calls(ASK)).toHaveLength(1);

    await user.keyboard('{Enter}');
    await within(await screen.findByRole('article', { name: 'Question 2' })).findByRole('list', { name: 'Ask next' });
    // Only the newest answer offers them.
    expect(screen.getAllByRole('list', { name: 'Ask next' })).toHaveLength(1);
  });

  it('shows the wait, can be stopped, and asks again in the same place', async () => {
    let release: (response: Response) => void = () => {};
    const { user, calls } = openChat({
      reply: () => new Promise<Response>((resolve) => (release = resolve)),
    });
    await user.type(await box(), 'How many?{Enter}');
    const waiting = await screen.findByText(/Waiting for an answer/);
    expect(waiting).toBeVisible();
    expect(waiting.querySelector('.cove-orbit-turn')).not.toBeNull();
    // Typing goes on while waiting, but nothing more is sent.
    await user.type(await box(), 'And then?{Enter}');
    expect(calls(ASK)).toHaveLength(1);
    expect(calls(ASK)[0]?.request.signal.aborted).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Stop' }));
    expect(await screen.findByText('Stopped. No answer was added.')).toBeVisible();
    expect(waiting).not.toBeInTheDocument();
    // The page shows "Stopped" at once; the request's own signal can follow a moment later.
    await waitFor(() => expect(calls(ASK)[0]?.request.signal.aborted).toBe(true));
    expect(await box()).toHaveValue('And then?');

    await user.click(screen.getByRole('button', { name: 'Ask again' }));
    await waitFor(() => expect(calls(ASK)).toHaveLength(2));
    release(Response.json(ANSWER));
    await within(await screen.findByRole('article', { name: 'Question 1' })).findByText(/servers\./);
    expect(screen.getAllByRole('article')).toHaveLength(1);
    // The stopped try is not part of the conversation.
    expect(await calls(ASK)[1]?.request.json()).toEqual({ messages: [{ role: 'user', text: 'How many?' }] });
  });

  it('gives the reason when there is no answer, where the answer would be, and tries again', async () => {
    let fail = true;
    const { user, calls } = openChat({
      reply: () =>
        fail
          ? Response.json(
              { title: 'x', status: 502, code: 'assistant_no_answer', detail: 'The provider refused the key.' },
              { status: 502 },
            )
          : Response.json(ANSWER),
    });
    await user.type(await box(), 'How many?{Enter}');
    const turn = await screen.findByRole('article', { name: 'Question 1' });
    expect(await within(turn).findByRole('alert')).toHaveTextContent('The provider refused the key.');
    expect(turn).toHaveTextContent('How many?');

    fail = false;
    await user.click(within(turn).getByRole('button', { name: 'Try again' }));
    await within(turn).findByText(/servers\./);
    expect(screen.getAllByRole('article')).toHaveLength(1);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(calls(ASK)).toHaveLength(2);
  });

  it('brings back earlier questions with the arrow keys and gives the draft back', async () => {
    const { user } = openChat();
    for (const [index, question] of ['First?', 'Second?'].entries()) {
      await user.type(await box(), `${question}{Enter}`);
      await within(await screen.findByRole('article', { name: `Question ${index + 1}` })).findByText(/servers\./);
    }
    await user.type(await box(), 'Draft');
    await user.keyboard('{ArrowUp}');
    expect(await box()).toHaveValue('Second?');
    await user.keyboard('{ArrowUp}{ArrowUp}');
    expect(await box()).toHaveValue('First?');
    await user.keyboard('{ArrowDown}{ArrowDown}');
    expect(await box()).toHaveValue('Draft');
  });

  it('keeps the chat while other pages are opened, and ends it for the next person', async () => {
    const { user } = openChat();
    await user.type(await box(), 'How many?{Enter}');
    await within(await screen.findByRole('article', { name: 'Question 1' })).findByText(/servers\./);
    await user.type(await box(), 'Half typed');
    await user.click(screen.getByRole('link', { name: 'About' }));
    await screen.findByRole('heading', { name: 'About', level: 1 });
    await user.click(screen.getByRole('link', { name: 'COVE AI' }));
    expect(await screen.findByRole('article', { name: 'Question 1' })).toHaveTextContent('How many?');
    expect(await box()).toHaveValue('Half typed');

    forgetChats();
    await waitFor(() => expect(screen.queryByRole('article')).not.toBeInTheDocument());
  });

  it('stays inside the limits of the server in a long chat', async () => {
    const { user, calls } = openChat({ reply: () => Response.json({ ...ANSWER, reply: 'x'.repeat(5000) }) });
    for (let n = 1; n <= 11; n += 1) {
      await user.type(await box(), `q${n}{Enter}`);
      await within(await screen.findByRole('article', { name: `Question ${n}` })).findByText(/^x+$/);
    }
    const { messages } = (await calls(ASK).at(-1)?.request.json()) as Schemas['AssistantQuestion'];
    expect(messages).toHaveLength(19);
    expect(messages[0]).toEqual({ role: 'user', text: 'q2' });
    expect(messages.at(-1)).toEqual({ role: 'user', text: 'q11' });
    expect(Math.max(...messages.map(({ text }) => text.length))).toBe(4000);
  });

  it.each([
    [
      'analyst.west',
      false,
      'No names of systems, servers, certificates or code projects. The administrator chose totals only.',
      true,
    ],
    [
      'analyst.west',
      true,
      'Names that you may see: systems, services, servers, destinations, certificate subjects, code projects, suppliers with their products and versions, the most common algorithms in code',
      true,
    ],
    ['viewer.west', true, 'because your role sees totals only', false],
  ])('tells %s what is sent when sharing names is %s', async (who, shareNames, text, certificates) => {
    const { user } = openChat({ user: who, status: { shareNames } });
    await user.click(await screen.findByRole('button', { name: 'What is sent' }));
    const panel = await screen.findByRole('dialog', { name: 'What is sent' });
    expect(within(panel).getByText(text, { exact: false })).toBeInTheDocument();
    expect(within(panel).queryByText(/certificates by time left/) !== null).toBe(certificates);
    expect(within(panel).queryByText(/certificate alerts/) !== null).toBe(certificates);
    expect(within(panel).getByText(/Fixed instructions and a guide to the pages/)).toBeInTheDocument();
    expect(within(panel).getByText(/A name that looks like an address, a path or an account is left out/)).toBeInTheDocument();
    expect(within(panel).getByText(/It stays in this browser tab until you choose New chat/)).toBeInTheDocument();
  });

  it('says how many names did not fit', async () => {
    const { user } = openChat({ reply: () => Response.json({ ...ANSWER, namesShared: true, leftOut: 12 }) });
    await user.type(await box(), 'List them{Enter}');
    expect(await screen.findByText(/12 named items did not fit and were not sent/)).toBeVisible();
  });

  it('copies an answer as it was written', async () => {
    const { user } = openChat();
    const written = vi.spyOn(navigator.clipboard, 'writeText');
    await user.type(await box(), 'How many?{Enter}');
    await user.click(await screen.findByRole('button', { name: 'Copy answer' }));
    expect(written).toHaveBeenCalledWith(ANSWER.reply);
    expect(await screen.findByRole('button', { name: 'Copied' })).toBeVisible();
  });

  it('can be tried again when its state could not be read', async () => {
    renderApp('/chat', {
      override: (_, url) => (url.pathname === '/api/v1/assistant' ? problemResponse(500, 'internal_error') : undefined),
    });
    expect(await screen.findByRole('button', { name: 'Try again' })).toBeVisible();
  });
});

describe('the COVE AI pill', () => {
  const pill = () => screen.findByRole('button', { name: 'COVE AI' });
  const box = () => screen.findByRole('textbox', { name: 'Message' });

  it('opens the conversation over any page, keeps it, and gives focus back when closed', async () => {
    const { user, calls } = openChat({}, '/about');
    await screen.findByRole('heading', { name: 'About', level: 1 });
    await user.click(await pill());
    const panel = await screen.findByRole('dialog', { name: 'COVE AI' });
    expect(screen.queryByRole('button', { name: 'COVE AI' })).not.toBeInTheDocument();
    await waitFor(async () => expect(await box()).toHaveFocus());
    // The page behind is still there and still in use.
    expect(screen.getByRole('heading', { name: 'About', level: 1 })).toBeVisible();

    await user.type(await box(), 'How many?{Enter}');
    await within(await within(panel).findByRole('article', { name: 'Question 1' })).findByText(/servers\./);
    expect(calls(ASK)).toHaveLength(1);

    await user.click(within(panel).getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('dialog', { name: 'COVE AI' })).not.toBeInTheDocument();
    await waitFor(async () => expect(await pill()).toHaveFocus());

    await user.click(await pill());
    expect(await screen.findByRole('article', { name: 'Question 1' })).toHaveTextContent('How many?');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'COVE AI' })).not.toBeInTheDocument());
  });

  it('opens the same conversation as a full page, where there is no pill', async () => {
    const { user, url } = openChat({}, '/about');
    await user.click(await pill());
    await user.type(await box(), 'How many?{Enter}');
    await screen.findByRole('article', { name: 'Question 1' });
    await user.click(screen.getByRole('link', { name: 'Full page' }));
    expect(await screen.findByRole('heading', { name: 'COVE AI', level: 1 })).toBeVisible();
    expect(url().path).toBe('/chat');
    expect(screen.queryByRole('dialog', { name: 'COVE AI' })).not.toBeInTheDocument();
    expect(await screen.findByRole('article', { name: 'Question 1' })).toHaveTextContent('How many?');
    expect(screen.queryByRole('button', { name: 'COVE AI' })).not.toBeInTheDocument();
  });

  it('tells what is sent from inside the panel', async () => {
    const { user } = openChat({}, '/about');
    await user.click(await pill());
    await user.click(await screen.findByRole('button', { name: 'What is sent' }));
    expect(await screen.findByRole('dialog', { name: 'What is sent' })).toHaveTextContent(/No names of systems/);
  });

  it('is absent where COVE AI is not switched on, and for a role that may not ask', async () => {
    renderApp('/about', { user: 'viewer.west' });
    await screen.findByRole('heading', { name: 'About', level: 1 });
    await screen.findByRole('link', { name: 'COVE AI' });
    expect(screen.queryByRole('button', { name: 'COVE AI' })).not.toBeInTheDocument();
  });

  it('asks for nothing when the role may not ask', async () => {
    const { calls } = openChat({ user: 'helpdesk.west' }, '/about');
    await screen.findByRole('heading', { name: 'About', level: 1 });
    expect(screen.queryByRole('button', { name: 'COVE AI' })).not.toBeInTheDocument();
    expect(calls('/api/v1/assistant')).toHaveLength(0);
  });
});

describe('an answer’s formatting', () => {
  const show = (text: string) => render(<Markdown text={text} />).container;

  it('turns simple Markdown into headings, lists, bold, code and tables', () => {
    const page = show(
      [
        '## Summary',
        'Two servers are **not quantum-safe**. Use `X25519MLKEM768`.',
        '',
        '1. Fix the gateway',
        '   - today',
        '2. Fix the *mail* server',
        '',
        '| Server | Result |',
        '|---|---|',
        '| gw | not safe |',
        '',
        '```',
        'openssl s_client',
        '```',
      ].join('\n'),
    );
    expect(page.querySelector('h4')).toHaveTextContent('Summary');
    expect(page.querySelector('strong')).toHaveTextContent('not quantum-safe');
    expect(page.querySelector('p code')).toHaveTextContent('X25519MLKEM768');
    expect([...page.querySelectorAll('ol > li')].map((item) => item.firstChild?.textContent)).toEqual([
      'Fix the gateway',
      'Fix the ',
    ]);
    expect(page.querySelector('ol ul li')).toHaveTextContent('today');
    expect(page.querySelector('em')).toHaveTextContent('mail');
    expect([...page.querySelectorAll('th')].map((cell) => cell.textContent)).toEqual(['Server', 'Result']);
    expect([...page.querySelectorAll('td')].map((cell) => cell.textContent)).toEqual(['gw', 'not safe']);
    expect(page.querySelector('pre')).toHaveTextContent('openssl s_client');
    expect(screen.getByRole('button', { name: 'Copy code' })).toBeInTheDocument();
  });

  it('leaves links, images and HTML as the text they were typed as', () => {
    const typed =
      'See [the report](https://link.example.test/?q=names) and ![x](https://link.example.test/a.png).\n<img src=x onerror=alert(1)> <a href="https://link.example.test">here</a> <script>alert(1)</script>';
    const page = show(typed);
    expect(page.querySelector('a, img, script, [href], [src], [onerror]')).toBeNull();
    expect(page.textContent).toBe(typed);
  });

  it('keeps names with underscores and stars as they are, and line breaks where they were', () => {
    const page = show('The host db_east_01 uses 2 * 3 * 4 workers.\nSecond line.');
    expect(page.querySelector('em, strong')).toBeNull();
    expect(page.textContent).toBe('The host db_east_01 uses 2 * 3 * 4 workers.\nSecond line.');
  });
});

it('names what was done to COVE AI in the audit trail', () => {
  expect(['configured', 'removed', 'tested', 'asked'].map((verb) => actionText(`assistant.${verb}`))).toEqual([
    'Set up or changed COVE AI',
    'Removed COVE AI',
    'Tested COVE AI',
    'Asked COVE AI a question',
  ]);
});
