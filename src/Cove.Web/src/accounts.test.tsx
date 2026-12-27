import type { QueryClient } from '@tanstack/react-query';
import { act, cleanup, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { MOCK_CODE, MOCK_PASSWORD, MOCK_SETUP_CODE, MOCK_TEMPORARY_PASSWORD } from '../mock/accounts.ts';
import type { Schemas } from './api/client';
import { getAppearance, reloadAppearance, setAppearance } from './lib/appearance';
import { problemResponse, renderApp } from './test/render';

const LONG = 'a long and made-up one';
const SECRET = 'a-made-up-client-value';
type User = ReturnType<typeof renderApp>['user'];

afterEach(() => {
  window.localStorage.clear();
  reloadAppearance();
});

/** Nothing secret stays behind: not in what was asked, not in what was sent, not in the address or the browser's store. */
function expectForgotten(client: QueryClient, ...secrets: string[]) {
  const kept = JSON.stringify([
    client
      .getQueryCache()
      .getAll()
      .map(({ queryKey, state }) => [queryKey, state.data]),
    client
      .getMutationCache()
      .getAll()
      .map(({ state }) => [state.variables, state.data]),
    window.location.href,
    { ...window.localStorage },
  ]);
  for (const secret of secrets) expect(kept).not.toContain(secret);
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const signIn = async (user: User, name: string, password = MOCK_PASSWORD) => {
  await user.type(await screen.findByLabelText('Username'), name);
  await user.type(screen.getByLabelText('Password'), password);
  await user.click(button('Sign in'));
};
const refuse =
  (path: string) =>
  (_: Request, { pathname }: URL) =>
    pathname.endsWith(path) ? problemResponse(403, 'instance_administrator_needed') : undefined;

describe('first launch', () => {
  const fill = async (user: User, code = MOCK_SETUP_CODE, password = LONG, repeat = password) => {
    await user.type(await screen.findByLabelText('Setup code'), code);
    await user.type(screen.getByLabelText('Your name'), 'Rowan Root');
    await user.type(screen.getByLabelText('Username'), 'rowan');
    await user.type(screen.getByLabelText('Password'), password);
    await user.type(screen.getByLabelText('The same again'), repeat);
    await user.type(screen.getByLabelText('Name of your first site'), 'Head office');
    await user.click(button('Set up COVE'));
  };

  it('is the whole console, at any address, until the root administrator is there', async () => {
    renderApp('/systems', { user: null, setup: 'required' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Set up COVE' })).toBeVisible();
    expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
    expect(screen.getByText('./cove setup-code')).toBeVisible();
    expect(screen.getByText(/on the server makes a new one/)).toBeVisible();
    expect(screen.getByLabelText('Username')).toHaveAttribute('autocomplete', 'username');
    expect(screen.getByLabelText('Password')).toHaveAttribute('autocomplete', 'new-password');
  });

  it('makes the root administrator, offers two-step without asking for the password again, and opens COVE', async () => {
    const { user, client, calls } = renderApp('/', { user: null, setup: 'required' });
    await fill(user);
    expect(await screen.findByRole('heading', { name: 'COVE is set up' })).toBeVisible();
    expect(await calls('/auth/setup')[0]?.request.json()).toMatchObject({ siteName: 'Head office', username: 'rowan' });
    await user.click(button('Add two-step now'));
    expect(await screen.findByRole('img', { name: /QR code/ })).toBeVisible();
    await waitFor(() => expect(screen.getByLabelText('The code the app shows now')).toHaveFocus());
    await user.type(screen.getByLabelText('The code the app shows now'), `${MOCK_CODE}{Enter}`);
    const codes = await screen.findByRole('region', { name: 'Recovery codes' });
    expect(within(codes).getAllByRole('listitem')).toHaveLength(10);
    expect(codes).toHaveFocus();
    await user.click(button('Open COVE'));
    expect(await screen.findByRole('button', { name: 'Rowan Root' })).toBeInTheDocument();
    expectForgotten(client, LONG, MOCK_SETUP_CODE, 'MADEUPSECRET', 'code-0000');
  });

  it('opens COVE at once for who leaves two-step for later', async () => {
    const { user } = renderApp('/', { user: null, setup: 'required' });
    await fill(user);
    await user.click(await screen.findByRole('button', { name: 'Later' }));
    expect(await screen.findByRole('button', { name: 'Rowan Root' })).toBeInTheDocument();
  });

  it('says at the field what is wrong: the code, a short password, two that differ', async () => {
    const { user, calls } = renderApp('/', { user: null, setup: 'required' });
    await fill(user, 'not-the-code');
    expect(await screen.findByRole('alert')).toHaveTextContent('That is not the setup code.');
    expect(screen.getByLabelText('Setup code')).toHaveFocus();
    cleanup();
    const second = renderApp('/', { user: null, setup: 'required' });
    await fill(second.user, MOCK_SETUP_CODE, 'short');
    expect(screen.getByRole('alert')).toHaveTextContent('Use at least 12 characters.');
    cleanup();
    const third = renderApp('/', { user: null, setup: 'required' });
    await fill(third.user, MOCK_SETUP_CODE, LONG, `${LONG} `);
    expect(screen.getByRole('alert')).toHaveTextContent('The two passwords are not the same.');
    expect(calls('/auth/setup')).toHaveLength(1);
    expect(third.calls('/auth/setup')).toHaveLength(0);
  });

  it('is a quiet offer on an updated installation, with the way back', async () => {
    const { user } = renderApp('/', { user: null, setup: 'offered' });
    await user.click(await screen.findByRole('button', { name: 'Make one with a setup code' }));
    expect(screen.getByRole('heading', { name: 'Set up COVE' })).toBeVisible();
    expect(screen.queryByLabelText('Name of your first site')).not.toBeInTheDocument();
    await user.click(button('Back to sign-in'));
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  });
});

describe('signing in with a password', () => {
  it('opens the page that was asked for and keeps no password', async () => {
    const { user, client, url } = renderApp('/systems', { user: null, demo: false });
    expect(await screen.findByLabelText('Password')).toHaveAttribute('autocomplete', 'current-password');
    await signIn(user, 'analyst.west');
    expect(await screen.findByRole('heading', { level: 1, name: 'Systems' })).toBeVisible();
    expect(url().path).toBe('/systems');
    expectForgotten(client, MOCK_PASSWORD);
  });

  it('gives one answer for a wrong password, at the field, and empties it', async () => {
    const { user } = renderApp('/', { user: null, demo: false });
    await signIn(user, 'analyst.west', 'not this one');
    expect(await screen.findByRole('alert')).toHaveTextContent('The username or the password is not right.');
    expect(screen.getByLabelText('Password')).toHaveValue('');
    expect(screen.getByLabelText('Password')).toHaveFocus();
    expect(screen.getByLabelText('Username')).toHaveValue('analyst.west');
  });

  it('sends a password as typed, spaces included', async () => {
    const { user, calls } = renderApp('/', { user: null, demo: false });
    await signIn(user, 'analyst.west', ' with spaces ');
    await screen.findByRole('alert');
    expect(await calls('/auth/password')[0]?.request.json()).toEqual({
      username: 'analyst.west',
      password: ' with spaces ',
    });
  });

  it('says how long to wait after too many tries', async () => {
    const { user } = renderApp('/', { user: null, demo: false });
    await signIn(user, 'wes.waiting');
    expect(await screen.findByRole('alert')).toHaveTextContent('Too many triesWait 10 minutes, then try again.');
  });

  it('asks for the code of the app, or a recovery code instead', async () => {
    const { user, client } = renderApp('/', { user: null, demo: false });
    await signIn(user, 'teo.twostep');
    const code = await screen.findByLabelText('Code from your authenticator app');
    expect(code).toHaveFocus();
    expect(code).toHaveAttribute('autocomplete', 'one-time-code');
    await user.type(code, '000000{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('That code is not right.');
    await user.click(button('Use a recovery code instead'));
    await user.type(screen.getByLabelText('One of your recovery codes'), 'code-0001-made-upup{Enter}');
    // This account has no role yet.
    expect(await screen.findByRole('button', { name: 'Sign out' })).toBeVisible();
    expectForgotten(client, MOCK_PASSWORD, 'code-0001');
  });

  it('leads through an own password and a two-step that the policy asks for', async () => {
    const { user, client, mock } = renderApp('/', { user: 'root', demo: false });
    await screen.findByRole('button', { name: 'Rowan Root' });
    await mock.handle(
      new Request('http://localhost/api/v1/instance/sign-in-policy', {
        method: 'PUT',
        headers: { 'X-CSRF-Token': 'mock-csrf-token' },
        body: JSON.stringify({ passwordSignIn: true, requireTwoStep: true }),
      }),
    );
    await user.click(button('Rowan Root'));
    await user.click(button('Sign out'));
    await signIn(user, 'nora.new', MOCK_TEMPORARY_PASSWORD);
    expect(await screen.findByRole('heading', { name: 'Choose your own password' })).toBeVisible();
    expect(screen.getByLabelText('New password')).toHaveFocus();
    await user.type(screen.getByLabelText('New password'), LONG);
    await user.type(screen.getByLabelText('The same again'), LONG);
    await user.click(button('Save and go on'));
    expect(await screen.findByRole('heading', { name: 'Set up two-step sign-in' })).toBeVisible();
    await user.type(screen.getByLabelText('The code the app shows now'), `${MOCK_CODE}{Enter}`);
    await user.click(await screen.findByRole('button', { name: 'Open COVE' }));
    expect(await screen.findByRole('button', { name: 'Sign out' })).toBeVisible();
    expectForgotten(client, LONG, MOCK_TEMPORARY_PASSWORD, 'MADEUPSECRET', 'code-0000');
  });

  it('asks for the password once more when the account changed at the same moment', async () => {
    const { user } = renderApp('/', {
      user: null,
      demo: false,
      override: (_, { pathname }) =>
        pathname === '/auth/password' ? problemResponse(409, 'sign_in_expired') : undefined,
    });
    await signIn(user, 'analyst.west');
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'That sign-in could not be finished. Type your password again.',
    );
    expect(screen.getByLabelText('Username')).toHaveValue('analyst.west');
    expect(screen.getByLabelText('Password')).toHaveValue('');
  });

  it('says that the account at the provider belongs to another organization', async () => {
    renderApp('/?signin=domain', { user: null, demo: false });
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Your account at the sign-in service belongs to a different organization');
    expect(alert).not.toHaveTextContent('Tell the person who runs COVE');
  });

  it('starts again when a step was left waiting for too long', async () => {
    const { user } = renderApp('/', {
      user: null,
      demo: false,
      override: (_, { pathname }) =>
        pathname === '/auth/password/two-step' ? problemResponse(409, 'sign_in_expired') : undefined,
    });
    await signIn(user, 'teo.twostep');
    await user.type(await screen.findByLabelText('Code from your authenticator app'), `${MOCK_CODE}{Enter}`);
    expect(await screen.findByRole('alert')).toHaveTextContent('That took too longSign in again.');
    expect(screen.getByLabelText('Username')).toBeVisible();
  });
});

describe('the ways to sign in', () => {
  const options =
    (own: object) =>
    (_: Request, { pathname }: URL) =>
      pathname === '/auth/options'
        ? Response.json({
            setup: 'done',
            setupNeedsSite: false,
            passwordSignIn: true,
            providers: [],
            sampleAccounts: false,
            ...own,
          })
        : undefined;

  it('shows no provider where there is none', async () => {
    renderApp('/', { user: null, demo: false, override: options({}) });
    expect(await screen.findByLabelText('Username')).toBeVisible();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('folds the password away for root when password sign-in is off', async () => {
    const providers = [{ code: 'entra', name: 'Example Entra ID' }];
    const { user } = renderApp('/systems?site=west&signin=disabled', {
      user: null,
      demo: false,
      override: options({ passwordSignIn: false, providers }),
    });
    const link = await screen.findByRole('link', { name: 'Sign in with Example Entra ID' });
    // Back to the page that was asked for, without the reason of the last failure.
    expect(link).toHaveAttribute('href', '/auth/login/entra?returnUrl=%2Fsystems%3Fsite%3Dwest');
    expect(screen.getByRole('alert')).toHaveTextContent(/Your account is switched off in COVE/);
    expect(screen.getByLabelText('Username')).not.toBeVisible();
    await user.click(screen.getByText('Root administrator'));
    expect(screen.getByLabelText('Username')).toBeVisible();
  });
});

describe('who sees the pages of the whole installation', () => {
  const adminLinks = async () => {
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    return within(nav)
      .getAllByRole('link', { hidden: true })
      .map((link) => link.textContent)
      .filter((text) => text === 'Accounts' || text === 'Sign-in');
  };

  it.each([
    [{ demo: false, user: 'root' }, ['Accounts', 'Sign-in']],
    [{ demo: false, user: 'admin.both' }, []],
    [{ demo: true, user: 'admin.both' }, []],
  ])('%o: %j in the menu', async (who, expected) => {
    renderApp('/about', who);
    expect(await adminLinks()).toEqual(expected);
  });

  it.each(['/accounts', '/sign-in'])('refuses %s to anyone else and asks the server nothing', async (path) => {
    const { requests } = renderApp(path, { demo: false, user: 'admin.both' });
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Only the root administrator and instance administrators can do this.',
    );
    expect(requests.filter(({ url }) => url.includes('/instance/'))).toHaveLength(0);
  });

  it('says the same when the server refuses', async () => {
    renderApp('/accounts', { demo: false, user: 'root', override: refuse('/instance/accounts') });
    expect(await screen.findByRole('alert')).toHaveTextContent('Only for administrators of COVE');
  });

  it('opens them without a role in any site', async () => {
    const { user } = renderApp('/', { demo: false, user: 'ines.admin' });
    expect(await screen.findByText('You have no role in a site')).toBeVisible();
    await user.click(screen.getByRole('link', { name: 'Accounts' }));
    expect(await screen.findByRole('region', { name: 'Accounts table' })).toBeVisible();
    await user.click(screen.getByRole('link', { name: 'Profile' }));
    expect(await screen.findByRole('group', { name: 'Theme' })).toBeVisible();
  });
});

describe('Accounts', () => {
  const open = async (user: User, name: string) => {
    const table = within(await screen.findByRole('region', { name: 'Accounts table' }));
    await user.click(table.getByRole('button', { name }));
    await screen.findByRole('heading', { name: 'Roles' });
    return within(screen.getByRole('dialog'));
  };

  it('finds an account by its name', async () => {
    const { user } = renderApp('/accounts', { demo: false, user: 'root' });
    await user.type(await screen.findByLabelText('Name, username or e-mail'), 'alice{Enter}');
    const table = await screen.findByRole('region', { name: 'Accounts table' });
    await waitFor(() => expect(within(table).getAllByRole('row')).toHaveLength(2));
    expect(within(table).getByRole('row', { name: /Alice Example/ })).toHaveTextContent('Your organization');
  });

  it('adds one, shows its temporary password once, and goes on to its roles', async () => {
    const { user, client, requests } = renderApp('/accounts', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Add an account' }));
    const panel = within(screen.getByRole('dialog'));
    await user.type(panel.getByLabelText('Name'), 'Sam Sample');
    await user.type(panel.getByLabelText('Username'), 'nora.new');
    await user.click(panel.getByRole('button', { name: 'Add account' }));
    expect(await panel.findByRole('alert')).toHaveTextContent('Another account has this username.');
    await user.clear(panel.getByLabelText('Username'));
    await user.type(panel.getByLabelText('Username'), 'sam.sample');
    await user.click(panel.getByRole('button', { name: 'Add account' }));
    expect(await panel.findByText(MOCK_TEMPORARY_PASSWORD)).toBeVisible();
    expectForgotten(client, MOCK_TEMPORARY_PASSWORD);
    await user.click(panel.getByRole('button', { name: 'Give them a role' }));
    await user.click(await screen.findByRole('button', { name: 'Give roles' }));
    await user.click(await screen.findByLabelText('Analyst'));
    await user.click(screen.getByLabelText('Create and download reports'));
    await user.click(button('Save roles'));
    expect(await screen.findByText('Saved for West.')).toBeVisible();
    expect(screen.queryByText(MOCK_TEMPORARY_PASSWORD)).not.toBeInTheDocument();
    const put = requests.find(({ method }) => method === 'PUT');
    expect(put?.url).toMatch(/\/sites\/west$/);
    expect(await put?.json()).toEqual({
      roles: ['analyst'],
      entitlements: { evidence: false, export: true, approval: false },
    });
    expect(await screen.findByText('May also: Create and download reports')).toBeVisible();
  });

  it('resets a password only after a second press, and forgets it', async () => {
    const { user, client } = renderApp('/accounts', { demo: false, user: 'root' });
    const panel = await open(user, 'Teo Twostep');
    await user.click(panel.getByRole('button', { name: 'Reset password' }));
    expect(screen.queryByText(MOCK_TEMPORARY_PASSWORD)).not.toBeInTheDocument();
    await user.click(panel.getByRole('button', { name: 'Reset password' }));
    expect(await panel.findByText(MOCK_TEMPORARY_PASSWORD)).toBeVisible();
    expectForgotten(client, MOCK_TEMPORARY_PASSWORD);
  });

  it('ends a wait, switches an account off and on, and deletes it', async () => {
    const { user, url } = renderApp('/accounts', { demo: false, user: 'root' });
    const panel = await open(user, 'Wes Waiting');
    await user.click(panel.getByRole('button', { name: 'End the wait' }));
    await waitFor(() => expect(panel.queryByRole('button', { name: 'End the wait' })).not.toBeInTheDocument());
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    await user.click(await panel.findByRole('button', { name: 'Switch on' }));
    await user.click(await panel.findByRole('button', { name: 'Delete' }));
    await user.click(panel.getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(url().params.has('account')).toBe(false);
    await waitFor(() => expect(screen.queryByText('Wes Waiting')).not.toBeInTheDocument());
  });

  it('marks root, and offers nothing that would stop it or the person who is signed in', async () => {
    const { user } = renderApp('/accounts', { demo: false, user: 'root' });
    const panel = await open(user, 'Rowan Root');
    expect(panel.getByText('Root has every role in every site.')).toBeVisible();
    expect(panel.getByRole('link', { name: 'your profile' })).toBeVisible();
    for (const name of ['Switch off', 'Delete', 'Reset password', 'Give roles', 'Change roles'])
      expect(panel.queryByRole('button', { name })).not.toBeInTheDocument();
  });

  it('lets an instance administrator look at root and change nothing', async () => {
    const { user } = renderApp('/accounts', { demo: false, user: 'ines.admin' });
    const root = await open(user, 'Rowan Root');
    expect(root.getByText('Only the root administrator can change this account.')).toBeVisible();
    expect(root.getAllByRole('button').map(({ textContent }) => textContent)).toEqual(['Close']);
    await user.click(root.getByRole('button', { name: 'Close' }));
    const nora = await open(user, 'Nora New');
    expect(nora.getByRole('button', { name: 'Reset password' })).toBeVisible();
    expect(nora.queryByRole('button', { name: 'Make instance administrator' })).not.toBeInTheDocument();
  });

  it('does not offer to delete a switched-off account of a provider, and says why', async () => {
    const { user } = renderApp('/accounts', { demo: false, user: 'root' });
    const panel = await open(user, 'Alice Example');
    expect(panel.getByRole('button', { name: 'Delete' })).toBeVisible();
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    expect(await panel.findByText('Keep this account switched off to keep this person out.')).toBeVisible();
    expect(panel.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });

  it.each([
    ['disabled_provider_account', 'Keep this account switched off to keep this person out.'],
    ['account_changed', 'Not saved yet'],
  ])('explains the refusal %s', async (code, words) => {
    const { user } = renderApp('/accounts', {
      demo: false,
      user: 'root',
      override: ({ method }) => (method === 'DELETE' ? problemResponse(409, code) : undefined),
    });
    const panel = await open(user, 'Alice Example');
    await user.click(panel.getByRole('button', { name: 'Delete' }));
    await user.click(panel.getByRole('button', { name: 'Delete' }));
    expect(await panel.findByRole('alert')).toHaveTextContent(words);
  });

  it('shows what comes through a group, and does not send it when the own roles are saved', async () => {
    const { user, requests } = renderApp('/accounts', { demo: false, user: 'root' });
    const row = within(await screen.findByRole('region', { name: 'Accounts table' })).getByRole('row', {
      name: /Alice Example/,
    });
    expect(row).toHaveTextContent('In 1 site, through a group');
    const panel = await open(user, 'Alice Example');
    expect(panel.getByText(/through the group COVE administrators/)).toHaveTextContent(
      'May also: Create and download reports',
    );
    expect(panel.queryByRole('button', { name: 'Reset password' })).not.toBeInTheDocument();
    await user.click(panel.getByRole('button', { name: 'Change roles' }));
    expect(await panel.findByText('Also has, and keeps')).toBeVisible();
    expect(panel.getByLabelText('Create and download reports')).not.toBeChecked();
    for (const box of panel.getAllByRole('checkbox')) expect(box).not.toBeChecked();
    await user.click(panel.getByLabelText('Auditor'));
    await user.click(panel.getByRole('button', { name: 'Save roles' }));
    await panel.findByText('Saved for West.');
    expect(await requests.find(({ method }) => method === 'PUT')?.json()).toEqual({
      roles: ['auditor'],
      entitlements: { evidence: false, export: false, approval: false },
    });
    await waitFor(() => expect(row).toHaveTextContent('In 1 site, partly through a group'));
  });

  it('says in the list what each person is', async () => {
    renderApp('/accounts', { demo: false, user: 'root' });
    const table = within(await screen.findByRole('region', { name: 'Accounts table' }));
    expect(table.getByRole('row', { name: /Rowan Root/ })).toHaveTextContent('Root administrator');
    expect(table.getByRole('row', { name: /Ines Okafor/ })).toHaveTextContent('Instance administrator');
    expect(table.getByRole('row', { name: /Avery Lindqvist/ })).toHaveTextContent('AnalystIn 1 site');
    expect(table.getByRole('row', { name: /Nora New/ })).toHaveTextContent('None');
  });
});

describe('sites', () => {
  it('adds one, names the next step, and offers it at once in the top bar', async () => {
    const { user, calls } = renderApp('/sites?site=west', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Add or rename sites' }));
    const panel = within(screen.getByRole('dialog'));
    await user.click(await panel.findByRole('button', { name: 'Add a site' }));
    await user.type(panel.getByLabelText('Name'), 'West');
    await user.click(panel.getByRole('button', { name: 'Add site' }));
    expect(await panel.findByRole('alert')).toBeVisible();
    expect(panel.getByLabelText(/^Short name/)).toHaveFocus();
    await user.clear(panel.getByLabelText('Name'));
    await user.type(panel.getByLabelText('Name'), 'Café Nord 2');
    expect(panel.getByLabelText(/^Short name/)).toHaveValue('cafe-nord-2');
    const before = calls('/auth/session').length;
    await user.click(panel.getByRole('button', { name: 'Add site' }));
    const added = await panel.findByRole('region', { name: 'Site added' });
    expect(added).toHaveTextContent('Next, give people roles in it.');
    expect(added).toHaveFocus();
    await waitFor(() => expect(calls('/auth/session').length).toBeGreaterThan(before));
    await user.click(within(added).getByRole('link', { name: 'Go to accounts' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Accounts' })).toBeVisible();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('renames one, also for an administrator without a role in any site', async () => {
    const { user } = renderApp('/accounts', { demo: false, user: 'ines.admin' });
    await user.click(await screen.findByRole('button', { name: 'Add or rename sites' }));
    const panel = within(screen.getByRole('dialog'));
    await user.click(await panel.findByRole('button', { name: 'Rename West' }));
    await user.clear(panel.getByLabelText('Name'));
    await user.type(panel.getByLabelText('Name'), 'West campus');
    await user.click(panel.getByRole('button', { name: 'Save' }));
    expect(await panel.findByRole('button', { name: 'Rename West campus' })).toBeVisible();
  });

  it('is not offered to anyone else', async () => {
    renderApp('/sites', { demo: false, user: 'admin.both' });
    await screen.findByRole('heading', { name: 'Compare sites' });
    expect(screen.queryByRole('button', { name: 'Add or rename sites' })).not.toBeInTheDocument();
  });
});

describe('Sign-in settings', () => {
  it('adds a provider from a preset with the address to register, and forgets the secret', async () => {
    const { user, client, calls } = renderApp('/sign-in', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Add a provider' }));
    await user.selectOptions(screen.getByLabelText('Which one do you use?'), 'okta');
    expect(screen.getByText('https://cove.example.test/auth/callback/okta')).toBeVisible();
    await user.type(screen.getByLabelText('Address of the provider (issuer)'), 'http://okta.example.test');
    await user.type(screen.getByLabelText('Client ID'), 'cove-console');
    await user.type(screen.getByLabelText('Client secret'), SECRET);
    await user.click(button('Add provider'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Give the address as https://');
    await user.clear(screen.getByLabelText('Address of the provider (issuer)'));
    await user.type(screen.getByLabelText('Address of the provider (issuer)'), 'https://okta.example.test');
    await user.click(button('Add provider'));
    expect(await screen.findByRole('heading', { name: 'Groups and roles' })).toBeVisible();
    const sent = calls('/api/v1/instance/providers').filter(({ request }) => request.method === 'POST');
    expect(await sent.at(-1)?.request.json()).toMatchObject({
      code: 'okta',
      preset: 'okta',
      clientSecret: SECRET,
      groupsClaim: 'groups',
      enabled: true,
    });
    expect(document.body.innerHTML).not.toContain(SECRET);
    expectForgotten(client, SECRET);
  });

  it('keeps the secret when none is typed, and never shows that one is there but in words', async () => {
    const { user, calls } = renderApp('/sign-in?provider=entra', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Change settings' }));
    expect(screen.getByLabelText('Client secret (saved)')).toHaveValue('');
    await user.click(button('Save'));
    await waitFor(() => expect(calls('/api/v1/instance/providers/entra')).toHaveLength(1));
    expect(await calls('/api/v1/instance/providers/entra')[0]?.request.json()).not.toHaveProperty('clientSecret');
  });

  it('asks for the allowed domain at Google, and shows a wrong one at the field', async () => {
    const { user, calls } = renderApp('/sign-in', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Add a provider' }));
    await user.selectOptions(screen.getByLabelText('Which one do you use?'), 'okta');
    expect(screen.getByLabelText('Allowed domain (optional)').closest('details')).not.toBeNull();
    await user.selectOptions(screen.getByLabelText('Which one do you use?'), 'google');
    const domain = screen.getByLabelText('Allowed domain (optional)');
    expect(domain.closest('details')).toBeNull();
    await user.type(screen.getByLabelText('Address of the provider (issuer)'), 'https://accounts.example.test');
    await user.type(screen.getByLabelText('Client ID'), 'cove-console');
    await user.type(screen.getByLabelText('Client secret'), SECRET);
    await user.type(domain, 'not a domain');
    await user.click(button('Add provider'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Give the domain alone');
    expect(domain).toHaveFocus();
    await user.clear(domain);
    await user.type(domain, 'example.test');
    await user.click(button('Add provider'));
    expect(await screen.findByText('example.test')).toBeVisible();
    const sent = calls('/api/v1/instance/providers').filter(({ request }) => request.method === 'POST');
    expect(await sent.at(-1)?.request.json()).toMatchObject({ hostedDomain: 'example.test', enabled: true });
  });

  it.each([
    ['root_needed', 'Another instance administrator signs in through this provider.'],
    ['own_account', 'You sign in through this provider yourself, so this would lock you out.'],
  ])('explains %s when a provider cannot be switched off', async (code, words) => {
    const { user, requests } = renderApp('/sign-in?provider=entra', {
      demo: false,
      user: 'root',
      override: ({ method }) => (method === 'PUT' ? problemResponse(403, code) : undefined),
    });
    const panel = within(await screen.findByRole('dialog'));
    await user.click(await panel.findByRole('button', { name: 'Switch off' }));
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    expect(await panel.findByRole('alert')).toHaveTextContent(words);
    const body: unknown = await requests.find(({ method }) => method === 'PUT')?.json();
    expect(body).toMatchObject({ enabled: false, hostedDomain: null });
    expect(body).not.toHaveProperty('clientSecret');
    // The same words in the form, which has a request of its own.
    await user.click(panel.getByRole('button', { name: 'Change settings' }));
    await user.click(panel.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(panel.getAllByRole('alert')).toHaveLength(2));
  });

  it('keeps an instance administrator from closing their own way in', async () => {
    const { user } = renderApp('/sign-in', { demo: false, user: 'ines.admin' });
    const passwords = within(await screen.findByRole('region', { name: 'Passwords' }));
    await user.click((await passwords.findAllByRole('button', { name: 'Switch off' }))[0] as HTMLElement);
    await user.click(passwords.getByRole('button', { name: 'Switch off' }));
    expect(await passwords.findByRole('alert')).toHaveTextContent('You sign in with a password yourself');
    expect(passwords.getByText('Sign in with a username and a password: on')).toBeVisible();
  });

  it('says in words what a test found', async () => {
    const { user } = renderApp('/sign-in?provider=entra', { demo: false, user: 'root' });
    await user.click(await screen.findByRole('button', { name: 'Test' }));
    expect(await screen.findByText('This provider can be used')).toBeVisible();
    const panel = within(screen.getByRole('dialog'));
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    await user.click(panel.getByRole('button', { name: 'Switch off' }));
    await panel.findByRole('button', { name: 'Switch on' });
    await user.click(button('Test'));
    expect(await screen.findByText('It does not work yet')).toBeVisible();
    expect(screen.getByText(/The identity provider cannot be reached/)).toBeVisible();
  });

  it('offers no change to the provider from the settings file but its groups', async () => {
    const { user } = renderApp('/sign-in?provider=settings', { demo: false, user: 'root' });
    expect(await screen.findByText(/in the server’s settings file/)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Change settings' })).not.toBeInTheDocument();
    await user.click(button('Give a group a role'));
    const group = await screen.findByLabelText('Group, as the provider sends it');
    await user.type(group, 'crypto-analysts');
    await user.selectOptions(screen.getByLabelText('Site', { selector: '[name=site]' }), 'west');
    await user.selectOptions(screen.getByLabelText('Role'), 'analyst');
    await user.click(button('Give the role'));
    expect(await screen.findByText('crypto-analysts')).toBeVisible();
    expect(screen.getByText('Analyst in West')).toBeVisible();
  });

  it('warns before a rule that could keep people out, and only then changes it', async () => {
    const { user, calls } = renderApp('/sign-in', { demo: false, user: 'root' });
    const passwords = within(await screen.findByRole('region', { name: 'Passwords' }));
    await user.click((await passwords.findAllByRole('button', { name: 'Switch off' }))[0] as HTMLElement);
    expect(passwords.getByText(/This signs out everyone else with a password, and they cannot come back/)).toBeVisible();
    const puts = () => calls('/api/v1/instance/sign-in-policy').filter(({ request }) => request.method === 'PUT');
    expect(puts()).toHaveLength(0);
    await user.click(passwords.getByRole('button', { name: 'Switch off' }));
    expect(await passwords.findByText('Sign in with a username and a password: off')).toBeVisible();
    expect(await puts()[0]?.request.json()).toEqual({ passwordSignIn: false, requireTwoStep: false });
  });

  it('lists sign-ins, which are in no site’s audit trail', async () => {
    const { user } = renderApp('/audit?site=west', { demo: false, user: 'root' });
    await screen.findByRole('heading', { name: 'Audit trail' });
    const page = within(screen.getByRole('main'));
    await user.click(await page.findByRole('link', { name: 'Sign-in' }));
    await user.click(await screen.findByRole('button', { name: 'See sign-ins and changes' }));
    expect(await screen.findByText('Way: password', { exact: false })).toBeVisible();
  });
});

describe('Profile', () => {
  it('changes the name, also in the top bar', async () => {
    const { user } = renderApp('/profile', { demo: false, user: 'analyst.west' });
    const name = await screen.findByLabelText('Name');
    await user.clear(name);
    await user.type(name, 'Avery Lind');
    await user.click(button('Save'));
    expect(await screen.findByRole('button', { name: 'Avery Lind' })).toBeInTheDocument();
  });

  it('changes the password: the present one first, and nothing of it is kept', async () => {
    const { user, client } = renderApp('/profile', { demo: false, user: 'analyst.west' });
    const change = async (present: string) => {
      await user.type(screen.getByLabelText('Your password now'), present);
      await user.clear(screen.getByLabelText('New password'));
      await user.type(screen.getByLabelText('New password'), LONG);
      await user.clear(screen.getByLabelText('The same again'));
      await user.type(screen.getByLabelText('The same again'), LONG);
      await user.click(button('Change password'));
    };
    await user.click(await screen.findByRole('button', { name: 'Change password' }));
    await change('not this one');
    expect(await screen.findByRole('alert')).toHaveTextContent('That is not your present password.');
    await change(MOCK_PASSWORD);
    expect(await screen.findByText('Password changed. You are signed out everywhere else.')).toBeVisible();
    expect(screen.queryByLabelText('New password')).not.toBeInTheDocument();
    expectForgotten(client, LONG, MOCK_PASSWORD);
  });

  it('sets two-step up and switches it off again', async () => {
    const { user, client } = renderApp('/profile', { demo: false, user: 'analyst.west' });
    await user.click(await screen.findByRole('button', { name: 'Set up two-step' }));
    await user.type(screen.getByLabelText('Your password'), MOCK_PASSWORD);
    await user.click(button('Go on'));
    expect(await screen.findByText('MADE UPSE CRET MADE UPSE CRET MADE UPSE')).toBeVisible();
    await user.type(screen.getByLabelText('The code the app shows now'), `${MOCK_CODE}{Enter}`);
    await user.click(await screen.findByRole('button', { name: 'Done' }));
    expect(await screen.findByText('10 recovery codes left.')).toBeVisible();
    expectForgotten(client, MOCK_PASSWORD, 'MADEUPSECRET', 'code-0000');
    await user.click(button('Switch off two-step'));
    await user.type(screen.getByLabelText('Your password'), MOCK_PASSWORD);
    await user.click(button('Switch off'));
    expect(await screen.findByRole('button', { name: 'Set up two-step' })).toBeVisible();
  });

  it('shows a provider account its provider and no password', async () => {
    renderApp('/profile', { demo: false, user: '9d3c5f0e-1111-4222-8333-444455556666' });
    expect(await screen.findByText(/Your organization keeps your name/)).toBeVisible();
    expect(screen.getByText('alice@example.test')).toBeVisible();
    expect(screen.queryByRole('heading', { name: 'Password' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Two-step sign-in' })).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Theme' })).toBeVisible();
  });
});

describe('preferences', () => {
  const PREFERENCES = '/api/v1/profile/preferences';

  it('apply at once and are kept with the account; the browser holds only the look', async () => {
    const { user, calls } = renderApp('/profile?site=west', { demo: false, user: 'analyst.both' });
    await user.click(await screen.findByRole('button', { name: 'Light' }));
    expect(document.documentElement).toHaveAttribute('data-theme', 'light');
    await user.selectOptions(screen.getByLabelText('Site to open first'), 'east');
    await user.selectOptions(screen.getByLabelText('Page to open first'), 'Systems');
    await waitFor(() => expect(calls(PREFERENCES)).toHaveLength(3));
    expect(await calls(PREFERENCES)[2]?.request.json()).toMatchObject({
      theme: 'light',
      startSite: 'east',
      startPage: '/systems',
    });
    expect(JSON.parse(window.localStorage.getItem('cove.appearance') ?? '{}')).toEqual({
      theme: 'light',
      solid: false,
      time: 'utc',
      inAccount: true,
    });
  });

  it('come back as they were when the server refuses', async () => {
    const { user } = renderApp('/profile', {
      demo: false,
      user: 'analyst.west',
      override: (_, { pathname }) => (pathname === PREFERENCES ? problemResponse(500, 'failed') : undefined),
    });
    await user.click(await screen.findByRole('button', { name: 'Light' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The change failed');
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
    expect(button('Dark')).toHaveAttribute('aria-pressed', 'true');
  });

  it('stay in the browser for a sample account, and are sent nowhere', async () => {
    const { user, requests } = renderApp('/profile?site=west', { user: 'analyst.both' });
    await user.click(await screen.findByRole('switch', { name: 'Solid panels' }));
    await user.selectOptions(screen.getByLabelText('Page to open first'), 'Systems');
    expect(requests.filter(({ url }) => url.includes('/profile'))).toHaveLength(0);
    expect(document.documentElement).toHaveAttribute('data-solid', 'true');
    cleanup();
    const next = renderApp('/', { user: 'analyst.both' });
    await waitFor(() => expect(next.url().path).toBe('/systems'));
  });

  it('open the chosen site and page on arrival, and never replace an address that names them', async () => {
    const sample = renderApp('/about', { demo: false, user: 'analyst.both' });
    await screen.findByRole('heading', { name: 'About' });
    cleanup();
    const session = async (request: Request) => {
      const me = (await (await sample.mock.handle(request)).json()) as Schemas['Me'];
      return Response.json({ ...me, preferences: { ...me.preferences, startSite: 'east', startPage: '/systems' } });
    };
    const override = (request: Request, { pathname }: URL) =>
      pathname === '/auth/session' ? session(request) : undefined;
    const arrived = renderApp('/', { demo: false, user: 'analyst.both', override });
    await waitFor(() => expect(arrived.url().path).toBe('/systems'));
    await waitFor(() => expect(arrived.url().params.get('site')).toBe('east'));
    await arrived.user.click(await screen.findByRole('link', { name: 'Home' }));
    await waitFor(() => expect(arrived.url().path).toBe('/'));
    cleanup();
    const linked = renderApp('/?site=west', { demo: false, user: 'analyst.both', override });
    await screen.findByRole('heading', { level: 1, name: /server addresses still need/ });
    expect(linked.url().path).toBe('/');
    expect(linked.url().params.get('site')).toBe('west');
  });

  describe('from before accounts kept them', () => {
    const OLD = { theme: 'light', solid: true, time: 'local' };
    const old = () => {
      window.localStorage.setItem('cove.appearance', JSON.stringify(OLD));
      reloadAppearance();
    };
    const puts = (app: ReturnType<typeof renderApp>) => app.calls(PREFERENCES);

    it('are copied into the account once, and the look never changes', async () => {
      old();
      const app = renderApp('/about', { demo: false, user: 'analyst.west' });
      await waitFor(() => expect(puts(app)).toHaveLength(1));
      expect(await puts(app)[0]?.request.json()).toEqual({
        ...{ theme: 'light', solidPanels: true, time: 'local' },
        ...{ startSite: null, startPage: null, aiPill: true },
      });
      await waitFor(() => expect(window.localStorage.getItem('cove.appearance')).toContain('inAccount'));
      expect(document.documentElement).toHaveAttribute('data-theme', 'light');
      expect(document.documentElement).toHaveAttribute('data-solid', 'true');
      cleanup();
      // The next person at this computer, whose account has none either, gets the standard look and not this one.
      reloadAppearance();
      const next = renderApp('/about', { demo: false, user: 'auditor.west' });
      await screen.findByRole('heading', { name: 'About' });
      expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
      expect(puts(next)).toHaveLength(0);
    });

    it('never replace what the account has saved, even the standard choices', async () => {
      const first = renderApp('/profile', { demo: false, user: 'analyst.west' });
      await first.user.click(await screen.findByRole('button', { name: 'Local' }));
      await first.user.click(button('UTC'));
      await waitFor(() => expect(puts(first)).toHaveLength(2));
      const me = await (await first.mock.handle(new Request('http://localhost/auth/session'))).json();
      cleanup();
      old();
      const again = renderApp('/about', {
        demo: false,
        user: 'analyst.west',
        override: (_, { pathname }) => (pathname === '/auth/session' ? Response.json(me) : undefined),
      });
      await screen.findByRole('heading', { name: 'About' });
      expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
      expect(puts(again)).toHaveLength(0);
    });

    it('stay in the browser and are tried again when the server does not take them', async () => {
      old();
      const app = renderApp('/about', {
        demo: false,
        user: 'analyst.west',
        override: (_, { pathname }) => (pathname === PREFERENCES ? problemResponse(500, 'failed') : undefined),
      });
      await waitFor(() => expect(puts(app)).toHaveLength(1));
      expect(document.documentElement).toHaveAttribute('data-theme', 'light');
      expect(JSON.parse(window.localStorage.getItem('cove.appearance') ?? '{}')).toEqual(OLD);
    });
  });

  it('hide the COVE AI pill, with COVE AI still in the menu', async () => {
    const override = (_: Request, { pathname }: URL) =>
      pathname === '/api/v1/assistant' ? Response.json({ configured: true, enabled: true }) : undefined;
    renderApp('/about?site=west', { user: 'analyst.west', override });
    expect(await screen.findByRole('button', { name: 'COVE AI' })).toBeVisible();
    act(() => setAppearance({ aiPill: false }));
    expect(screen.queryByRole('button', { name: 'COVE AI' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'COVE AI' })).toBeVisible();
  });

  it('follow the computer when asked to', () => {
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: query.includes('light') }));
    setAppearance({ theme: 'system' });
    expect(document.documentElement).toHaveAttribute('data-theme', 'light');
    expect(getAppearance().theme).toBe('system');
  });
});
