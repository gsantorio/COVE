import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { GITHUB_HOST_ID, GITLAB_HOST_ID } from '../mock/code.ts';
import { systemId } from '../mock/g2.ts';
import type { Schemas } from './api/client';
import { actionText, detailText } from './lib/audit';
import { hostOf, repositoryIn } from './pages/code/FromRepository';
import { pipelineLines } from './pages/code/UploadKeys';
import { problemResponse, renderApp } from './test/render';

const HOSTS = '/api/v1/code-hosts';
const FETCH = '/api/v1/code-scans/from-repository';
const KEYS = '/api/v1/code-upload-keys';
/** Made up, and long enough for the mock to keep its last four characters. */
const TOKEN = 'made-up-token-for-tests-only';

const dialog = async (name: string) => within(await screen.findByRole('dialog', { name }));
const button = (name: string) => screen.findByRole('button', { name });
type App = ReturnType<typeof renderApp>;
const sent = async ({ calls }: App, path: string, method: string): Promise<unknown> => {
  const call = calls(path).findLast(({ request }) => request.method === method);
  return call?.request.clone().json();
};
/** What the console still holds: the page, the address bar and what the query client remembers. */
const heldBy = ({ client, url }: App) =>
  [
    document.body.innerHTML,
    JSON.stringify(client.getQueryCache().getAll().map(({ state }) => state.data)),
    JSON.stringify(client.getMutationCache().getAll().map(({ state }) => state)),
    url().params.toString(),
  ].join('\n');

describe('who sees what on Code', () => {
  it.each([
    ['auditor.west', false, false],
    ['steward.west', false, false],
    ['analyst.west', true, false],
    ['owner.west', true, false],
    ['operator.both', true, true],
    ['admin.both', false, true],
  ])('%s: repository %s, keys %s', async (user, repository, keys) => {
    const { requests } = renderApp('/code', { user });
    await screen.findByRole('heading', { level: 1, name: 'Code' });
    await waitFor(() =>
      expect(screen.queryAllByRole('button', { name: 'Review a repository' })).toHaveLength(repository ? 1 : 0),
    );
    expect(screen.queryAllByRole('button', { name: 'Pipeline keys' })).toHaveLength(keys ? 1 : 0);
    // Nothing is asked before a panel opens.
    expect(requests.filter(({ url }) => url.includes(HOSTS) || url.includes(KEYS))).toHaveLength(0);
  });

  it('shows nothing of it to a role without Code', async () => {
    renderApp('/code', { user: 'viewer.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Review a repository' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pipeline keys' })).not.toBeInTheDocument();
  });
});

describe('GitHub and GitLab on Connections', () => {
  it('lists them for an administrator, with the end of the token and who changed it', async () => {
    renderApp('/integrations', { user: 'admin.both' });
    const rows = within(await screen.findByRole('list', { name: 'GitHub and GitLab' })).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent(/GitHub.*github\.com.*Token set, ends in demo.*2026-11-10.*Pat Lindqvist/);
    expect(rows[1]).toHaveTextContent(/GitLab in the plant.*No token.*Public repositories only/);
    expect(screen.getByText(
        'Connect one to review a repository without a zip file. The code itself is not kept. Only the lines where something is found are kept, without quoted text other than algorithm names.',
      )).toBeVisible();
  });

  it('lets an operator look and test, and change nothing', async () => {
    const { user } = renderApp('/integrations', { user: 'operator.both' });
    await user.click(await button('GitHub'));
    const panel = await dialog('GitHub');
    expect(panel.getByText('Token set')).toBeVisible();
    expect(screen.queryByText(/ends in/)).not.toBeInTheDocument();
    for (const name of ['Change', 'Remove', 'Connect GitHub or GitLab'])
      expect(screen.queryByRole('button', { name, hidden: true })).not.toBeInTheDocument();
    await user.click(panel.getByRole('button', { name: 'Test' }));
    expect(await panel.findByText('It works')).toBeVisible();
  });

  it('is closed for an analyst, and asks for no hosts', async () => {
    const { calls } = renderApp('/integrations', { user: 'analyst.west' });
    expect(await screen.findByText('Not included in your role')).toBeVisible();
    expect(calls(HOSTS)).toHaveLength(0);
  });

  it('does not open the form for an operator who follows its address', async () => {
    renderApp('/integrations?host=new', { user: 'operator.both' });
    await screen.findByRole('list', { name: 'GitHub and GitLab' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('fills in the address and name of the kind, and keeps what was typed', async () => {
    const { user } = renderApp('/integrations', { user: 'admin.both' });
    await user.click(await button('Connect GitHub or GitLab'));
    const panel = await dialog('Connect GitHub or GitLab');
    expect(panel.getByLabelText('Address')).toHaveValue('https://github.com');
    expect(panel.getByText(
        'In GitHub, make a fine-grained token and give it read-only access to Contents. A connection without a token reads public repositories only.',
      )).toBeVisible();
    await user.selectOptions(panel.getByLabelText('Kind'), 'gitlab');
    expect(panel.getByLabelText('Address')).toHaveValue('https://gitlab.com');
    expect(panel.getByLabelText('Name')).toHaveValue('GitLab');
    expect(panel.getByText(/^In GitLab, make an access token with the scope read_api\. A connection without a token/)).toBeVisible();
    await user.clear(panel.getByLabelText('Address'));
    await user.type(panel.getByLabelText('Address'), 'https://code.example.test');
    await user.selectOptions(panel.getByLabelText('Kind'), 'github');
    expect(panel.getByLabelText('Address')).toHaveValue('https://code.example.test');
    expect(panel.getByLabelText('Name')).toHaveValue('GitHub');
  });

  it('adds one, tests it, and never shows or keeps the token', async () => {
    const app = renderApp('/integrations', { user: 'admin.both' });
    const { user, calls } = app;
    await user.click(await button('Connect GitHub or GitLab'));
    const form = await dialog('Connect GitHub or GitLab');
    await user.clear(form.getByLabelText('Name'));
    await user.type(form.getByLabelText('Name'), 'Office');
    await user.type(form.getByLabelText('Access token (optional)'), TOKEN);
    await user.click(form.getByRole('button', { name: 'Save and test' }));
    const panel = await dialog('Office');
    expect(await panel.findByText('It works')).toBeVisible();
    expect(await sent(app, HOSTS, 'POST')).toEqual({
      name: 'Office',
      kind: 'github',
      baseUrl: 'https://github.com',
      token: TOKEN,
    });
    expect(calls(HOSTS).filter(({ request }) => request.method === 'POST')).toHaveLength(1);
    expect(panel.getByText('Token set, ends in only')).toBeVisible();
    await user.click(panel.getByRole('button', { name: 'Change' }));
    expect(panel.getByLabelText('Access token (saved)')).toHaveValue('');
    expect(heldBy(app)).not.toContain(TOKEN);
  });

  it('says a taken name at its field', async () => {
    const { user } = renderApp('/integrations?host=new', { user: 'admin.both' });
    const form = await dialog('Connect GitHub or GitLab');
    await user.click(form.getByRole('button', { name: 'Save and test' }));
    expect(await form.findByRole('alert')).toHaveTextContent('Another connection has this name.');
    expect(form.getByLabelText('Name')).toBeInvalid();
  });

  it('keeps the token when none is typed, and asks for it again with a new address', async () => {
    const app = renderApp(`/integrations?host=${GITHUB_HOST_ID}`, { user: 'admin.both' });
    const { user } = app;
    const path = `${HOSTS}/${GITHUB_HOST_ID}`;
    const panel = await dialog('GitHub');
    await user.click(panel.getByRole('button', { name: 'Change' }));
    await user.clear(panel.getByLabelText('Address'));
    await user.type(panel.getByLabelText('Address'), 'https://code.example.test');
    await user.click(panel.getByRole('button', { name: 'Save and test' }));
    expect(await panel.findByRole('alert')).toHaveTextContent(/Give the token again/);
    expect(panel.getByLabelText('Access token (saved)')).toBeInvalid();
    expect(await sent(app, path, 'PUT')).not.toHaveProperty('token');
    await user.type(panel.getByLabelText('Access token (saved)'), TOKEN);
    await user.click(panel.getByRole('button', { name: 'Save and test' }));
    expect(await panel.findByText('It works')).toBeVisible();
    expect(panel.getByText('Token set, ends in only')).toBeVisible();
    expect(heldBy(app)).not.toContain(TOKEN);
  });

  it('stops using a token when asked', async () => {
    const app = renderApp(`/integrations?host=${GITHUB_HOST_ID}`, { user: 'admin.both' });
    const panel = await dialog('GitHub');
    await app.user.click(panel.getByRole('button', { name: 'Change' }));
    await app.user.click(panel.getByLabelText('Stop using the token'));
    await app.user.click(panel.getByRole('button', { name: 'Save and test' }));
    expect(await panel.findByText('No token')).toBeVisible();
    expect(await sent(app, `${HOSTS}/${GITHUB_HOST_ID}`, 'PUT')).toMatchObject({ token: '' });
  });

  it('says why a test failed', async () => {
    const { user } = renderApp(`/integrations?host=${GITLAB_HOST_ID}`, { user: 'admin.both' });
    const panel = await dialog('GitLab in the plant');
    await user.click(panel.getByRole('button', { name: 'Test' }));
    expect(await panel.findByText('It does not work yet')).toBeVisible();
    expect(panel.getByText(/did not answer. Check the address/)).toBeVisible();
  });

  it('removes one after a second press', async () => {
    const { user, calls } = renderApp(`/integrations?host=${GITLAB_HOST_ID}`, { user: 'admin.both' });
    const panel = await dialog('GitLab in the plant');
    await user.click(panel.getByRole('button', { name: 'Remove' }));
    expect(calls(`${HOSTS}/${GITLAB_HOST_ID}`)).toHaveLength(0);
    await user.click(within(panel.getByRole('group')).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() =>
      expect(within(screen.getByRole('list', { name: 'GitHub and GitLab' })).getAllByRole('listitem')).toHaveLength(1),
    );
  });
});

describe('reviewing a repository', () => {
  const open = async (options: Parameters<typeof renderApp>[1] = {}) => {
    const app = renderApp('/code', options);
    await app.user.click(await button('Review a repository'));
    return { ...app, app, panel: await dialog('Review a repository') };
  };
  const repository = (panel: ReturnType<typeof within>) => panel.findByRole('textbox', { name: 'Repository' });

  it('fetches it and leads to the result', async () => {
    const { app, user, panel, url } = await open();
    await user.type(await repository(panel), 'example/timekeeping');
    await user.type(panel.getByLabelText('Branch, tag or commit (optional)'), 'main');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    const link = await panel.findByRole('link', { name: 'Open the review' });
    expect(panel.getByText('13 of 20 uses of cryptography are not quantum-safe')).toBeVisible();
    expect(await sent(app, FETCH, 'POST')).toEqual({
      codeHostId: GITHUB_HOST_ID,
      repository: 'example/timekeeping',
      ref: 'main',
    });
    await user.click(link);
    expect(url().path).toMatch(/^\/code\/.+/);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('says that it is fetching, and that it takes a while', async () => {
    let answer: (response: Response) => void = () => undefined;
    const { user, panel } = await open({
      override: (_, url) => (url.pathname === FETCH ? new Promise((resolve) => (answer = resolve)) : undefined),
    });
    await user.type(await repository(panel), 'example/timekeeping');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByRole('status')).toHaveTextContent('Fetching the code…');
    expect(panel.getByText(/This can take a minute/)).toBeVisible();
    answer(problemResponse(502, 'code_host_unreachable'));
    expect(await panel.findByRole('alert')).toHaveTextContent(/did not answer/);
  });

  it('follows the kind of the host in its hint, and takes the address people copy', async () => {
    const { app, user, panel } = await open();
    expect(await repository(panel)).toHaveAttribute('placeholder', 'owner/name');
    await user.selectOptions(panel.getByLabelText('From'), GITLAB_HOST_ID);
    const field = await repository(panel);
    expect(field).toHaveAttribute('placeholder', 'group/project');
    await user.type(field, 'https://gitlab.example.test/plant/tools/scales.git');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    await panel.findByRole('link', { name: 'Open the review' });
    expect(await sent(app, FETCH, 'POST')).toMatchObject({ repository: 'plant/tools/scales' });
  });

  it('leaves another host in the address, for the server to refuse', () => {
    const host = { baseUrl: 'https://github.com' };
    expect(repositoryIn(' https://github.com/owner/name/ ', host)).toBe('owner/name');
    expect(repositoryIn('github.com/owner/name.git', host)).toBe('owner/name');
    expect(repositoryIn('https://github.com.example.test/owner/name', host)).toBe(
      'github.com.example.test/owner/name',
    );
  });

  it('knows the host a review came from by its whole address', () => {
    const at = (baseUrl: string) => ({ baseUrl }) as Schemas['CodeHost'];
    const hosts = [at('https://github.com'), at('https://code.example.test/git')];
    expect(hostOf(hosts, 'https://GitHub.com/example/payroll')).toBe(hosts[0]);
    expect(hostOf(hosts, 'https://code.example.test/git/plant/tools')).toBe(hosts[1]);
    expect(hostOf(hosts, 'https://github.com.example.test/example/payroll')).toBeUndefined();
  });

  it('is told in the audit trail in words, also when it failed', () => {
    expect(actionText('codeScan.fetch_refused')).toBe('Tried to fetch a repository for a code review');
    expect(detailText({ name: 'problem', value: 'code_host_refused' })).toBe('Problem: GitHub or GitLab refused');
    expect(detailText({ name: 'codeHost', value: 'GitHub' })).toBe('Connection: GitHub');
  });

  it('says at the field how to write a repository', async () => {
    const { user, panel } = await open();
    await user.type(await repository(panel), 'timekeeping');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByRole('alert')).toHaveTextContent('Write it as owner/name.');
    expect(await repository(panel)).toBeInvalid();
  });

  it('says a private repository needs a token, where the host has none', async () => {
    const { user, panel } = await open();
    await repository(panel);
    await user.selectOptions(panel.getByLabelText('From'), GITLAB_HOST_ID);
    await user.type(await repository(panel), 'plant/private-tools');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByRole('alert')).toHaveTextContent(
      'Check its name and the branch, tag or commit. If it is private, a platform administrator has to add a token under Connections.',
    );
  });

  it.each([
    [502, 'code_host_unreachable', /did not answer.*Nothing was read/],
    [502, 'code_host_redirect_refused', /another address.*The redirect was not followed/],
    [413, 'payload_too_large', /Too large to read.*Upload a zip of the part that matters/],
  ])('explains %s %s in plain words', async (status, code, words) => {
    const { user, panel } = await open({
      override: (_, url) => (url.pathname === FETCH ? problemResponse(status, code) : undefined),
    });
    await user.type(await repository(panel), 'example/timekeeping');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    const alert = await panel.findByRole('alert');
    expect(alert).toHaveTextContent(words);
    // The host said no, and nothing here is broken: amber, not red.
    expect(alert).toHaveClass('notice-warn');
  });

  it('says why GitHub or GitLab refused in the words of the server, and when to try again after too many fetches', async () => {
    const refusal = (status: number, code: string, detail?: string) => Response.json({ title: code, status, code, detail }, { status });
    let answer = refusal(502, 'code_host_refused', 'GitHub refused the token.');
    const { user, panel } = await open({ override: (_, url) => (url.pathname === FETCH ? answer : undefined) });
    await user.type(await repository(panel), 'example/timekeeping');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    // A token that ended is not a wrong name: the person reads which one it was.
    expect(await panel.findByRole('alert')).toHaveTextContent('GitHub refused the token.');
    answer = refusal(429, 'rate_limited');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByText(/Wait a minute, then try again\./)).toBeVisible();
  });

  it('does not ask which host when there is one', async () => {
    const only: Schemas['CodeHost'] = {
      id: GITHUB_HOST_ID,
      name: 'GitHub',
      kind: 'github',
      baseUrl: 'https://github.com',
      tokenSet: true,
      tokenEnding: null,
      changedBy: 'Pat Lindqvist',
      changedAt: '2026-11-10T08:30:00Z',
    };
    const { panel } = await open({
      override: (_, url) => (url.pathname === HOSTS ? Response.json({ items: [only] }) : undefined),
    });
    expect(await repository(panel)).toBeVisible();
    expect(panel.queryByLabelText('Code host')).not.toBeInTheDocument();
    expect(panel.getByText(/^From GitHub/)).toBeVisible();
  });

  it.each([
    ['analyst.west', false],
    ['operator.both', true],
  ])('says who can connect one when there is none: %s', async (user, link) => {
    const { panel } = await open({
      user,
      override: (_, url) => (url.pathname === HOSTS ? Response.json({ items: [] }) : undefined),
    });
    expect(await panel.findByText(/A platform administrator can connect one under/)).toHaveTextContent(
      /under Connections\.$/,
    );
    expect(panel.queryAllByRole('link', { name: 'Connections' })).toHaveLength(link ? 1 : 0);
  });

  it('gives an operator the counts and the way to delete, and a system to choose', async () => {
    const { app, user, panel, calls, requests } = await open({ user: 'operator.both' });
    await user.type(await repository(panel), 'example/timekeeping');
    await panel.findByRole('option', { name: 'Timekeeping' });
    await user.selectOptions(panel.getByLabelText('System (optional)'), 'Timekeeping');
    await user.click(panel.getByRole('button', { name: 'Fetch and review' }));
    expect(await panel.findByText(/Your role cannot open the findings/)).toBeVisible();
    expect(panel.queryByRole('link')).not.toBeInTheDocument();
    await user.click(panel.getByRole('button', { name: 'Delete this review' }));
    await user.click(within(panel.getByRole('group')).getByRole('button', { name: 'Delete this review' }));
    expect(await panel.findByText('Review deleted')).toBeVisible();
    expect(calls(FETCH)).toHaveLength(1);
    expect(await sent(app, FETCH, 'POST')).toMatchObject({ systemId: systemId('Timekeeping') });
    // That list is closed to this role.
    expect(requests.filter(({ url }) => url.includes('/applications'))).toHaveLength(0);
  });
});

describe('pipeline keys', () => {
  const open = async (user = 'operator.both') => {
    const app = renderApp('/code', { user });
    await app.user.click(await button('Pipeline keys'));
    const panel = await dialog('Pipeline keys');
    await panel.findByRole('list', { name: 'Pipeline keys' });
    return { ...app, app, panel };
  };

  it.each(['operator.both', 'admin.both'])('lists them for %s, revoked ones apart', async (who) => {
    const { panel, user } = await open(who);
    const list = within(panel.getByRole('list', { name: 'Pipeline keys' })).getAllByRole('listitem');
    expect(list).toHaveLength(1);
    expect(list[0]).toHaveTextContent(
      /Payroll.*Payroll, github\.com\/example\/payroll.*Made 2026-11-15.*Sam Ortiz.*Last used 2026-11-18/,
    );
    await user.click(panel.getByText('Revoked'));
    const revoked = within(panel.getByRole('list', { name: 'Revoked keys' }));
    expect(revoked.getByRole('listitem')).toHaveTextContent(/Shift planner, Ruby.*Never used.*Revoked 2026-10-20/);
    expect(revoked.queryByRole('button')).not.toBeInTheDocument();
  });

  it('shows a new key once, with the lines for a pipeline, and forgets it when the panel closes', async () => {
    const { app, user, panel } = await open();
    await user.click(panel.getByRole('button', { name: 'Make a key' }));
    await user.type(panel.getByLabelText('Project'), 'Timekeeping');
    await user.type(panel.getByLabelText('Repository address (optional)'), 'https://github.com/example/timekeeping');
    await user.click(panel.getByRole('button', { name: 'Make the key' }));
    const made = within(await panel.findByRole('region', { name: 'The new key' }));
    const key = made.getByText(/^west\.[0-9a-f]{32}\.made-up-key-1$/).textContent ?? '';
    expect(made.getByText('Copy it now. It is not shown again.')).toBeVisible();
    expect(made.getByText(/^Save the key as a secret named/)).toHaveTextContent(
      'Save the key as a secret named COVE_KEY in your pipeline, then run:',
    );
    const lines = made.getByLabelText('Pipeline lines for Timekeeping').textContent;
    expect(lines).toContain('Authorization: Bearer $COVE_KEY');
    expect(lines).not.toContain(key);
    expect(lines).toContain('-F ref="$(git rev-parse HEAD)"');
    await user.click(made.getByRole('button', { name: 'Copy the key' }));
    expect(await navigator.clipboard.readText()).toBe(key);

    await user.click(panel.getByRole('button', { name: 'Close' }));
    await user.click(await button('Pipeline keys'));
    const again = await dialog('Pipeline keys');
    const list = await again.findByRole('list', { name: 'Pipeline keys' });
    await waitFor(() => expect(within(list).getAllByRole('listitem')).toHaveLength(2));
    await user.click(again.getAllByText('Lines for the pipeline')[0] as HTMLElement);
    expect(again.getByLabelText('Pipeline lines for Timekeeping')).toBeVisible();
    expect(heldBy(app)).not.toContain(key);
  });

  it('puts the key away on Done too', async () => {
    const { user, panel } = await open();
    await user.click(panel.getByRole('button', { name: 'Make a key' }));
    await user.type(panel.getByLabelText('Project'), 'Timekeeping');
    await user.click(panel.getByRole('button', { name: 'Make the key' }));
    await user.click(await panel.findByRole('button', { name: 'Done' }));
    expect(screen.queryByText(/made-up-key-1/)).not.toBeInTheDocument();
  });

  it('sends the commit only for a key with a repository', () => {
    expect(pipelineLines(false)).not.toContain('ref=');
    expect(pipelineLines(true)).toBe(
      [
        'git archive --format=zip --output=code.zip HEAD',
        'curl --fail-with-body \\',
        '  -H "Authorization: Bearer $COVE_KEY" \\',
        '  -F file=@code.zip \\',
        '  -F ref="$(git rev-parse HEAD)" \\',
        `  ${location.origin}/pipeline/code-scans`,
      ].join('\n'),
    );
  });

  it('says at its field that a repository address cannot be used', async () => {
    const { user, panel } = await open();
    await user.click(panel.getByRole('button', { name: 'Make a key' }));
    await user.type(panel.getByLabelText('Project'), 'Timekeeping');
    await user.type(panel.getByLabelText('Repository address (optional)'), 'timekeeping');
    await user.click(panel.getByRole('button', { name: 'Make the key' }));
    expect(await panel.findByRole('alert')).toBeVisible();
    expect(panel.getByLabelText('Repository address (optional)')).toBeInvalid();
  });

  it('revokes a key after a second press', async () => {
    const { user, panel, requests } = await open();
    const posts = () => requests.filter(({ method }) => method === 'POST');
    await user.click(panel.getByRole('button', { name: 'Revoke the key for Payroll' }));
    expect(posts()).toHaveLength(0);
    await user.click(within(panel.getByRole('group', { name: /Revoke this key/ })).getByRole('button', { name: /^Revoke/ }));
    expect(await panel.findByText('No keys in use.')).toBeVisible();
    expect(posts()).toHaveLength(1);
    expect(panel.getByText('· 2')).toBeVisible();
  });
});
