// Dev and test only. Accounts, sign-in, providers and profiles, kept in memory. Every name, password and code is made up.
import type { components } from '../src/api/schema.d.ts';
import { rolesWith } from '../src/lib/access.ts';
import { SITES, USERS, uuid, type MockUser } from './data.ts';
import { createServerCertificate, type OwnCertificate } from './serverCertificate.ts';

type S = components['schemas'];

/** What signs in every sample account of an installation (`demo: false`), the setup code, and the code every authenticator app shows. */
export const MOCK_PASSWORD = 'a made-up password';
export const MOCK_TEMPORARY_PASSWORD = 'abcd-efgh-jkmn-pqrs';
export const MOCK_SETUP_CODE = 'ABCD-EFGH-JKMN-PQRS';
export const MOCK_CODE = '123456';
const RECOVERY = Array.from({ length: 10 }, (_, index) => `code-${String(index).padStart(4, '0')}-made-upup`);

const NOW = '2026-12-02T12:00:00Z';
const HUMAN = () => rolesWith('home.read');
const NOTHING = { evidence: false, export: false, approval: false };
const EVERYTHING = { evidence: true, export: true, approval: true };

export const DEFAULT_PREFERENCES: S['Preferences'] = {
  theme: 'dark',
  solidPanels: false,
  time: 'utc',
  startSite: null,
  startPage: null,
  aiPill: true,
};

type Own = { roles: string[]; entitlements: S['SiteRoles']['entitlements'] };
type Stored = Omit<S['InstanceAccount'], 'roleSummary'> & {
  password: string | null;
  recoveryCodesLeft: number;
  pendingTwoStep: boolean;
  preferences: S['Preferences'];
  preferencesUnset: boolean;
  own: Record<string, Own>;
  groups: string[];
};

const PRESETS: S['ProviderPreset'][] = (
  [
    ['entra', 'Microsoft Entra ID', 'https://login.microsoftonline.com/<tenant ID>/v2.0', 'groups'],
    ['adfs', 'AD FS', 'https://adfs.example.test/adfs', 'groups'],
    ['okta', 'Okta', 'https://example.okta.com', 'groups'],
    ['keycloak', 'Keycloak', 'https://idp.example.test/realms/cove', 'groups'],
    ['google', 'Google', 'https://accounts.google.com', null],
    ['other', 'Other OpenID Connect', 'https://idp.example.test', 'groups'],
  ] as const
).map(([code, name, issuerHint, groupsClaim]) => ({
  code,
  name,
  issuerHint,
  scopes: ['openid', 'profile', 'email'],
  groupsClaim,
  nameClaim: 'name',
  emailClaim: 'email',
  asksHostedDomain: code === 'google',
  register: ['Register COVE as a web application with a client secret.', 'Enter the redirect address shown here.'],
}));

function account(n: number, own: Partial<Stored> & Pick<Stored, 'displayName'>): Stored {
  return {
    id: uuid(7000 + n),
    subject: `account:${uuid(7000 + n).replaceAll('-', '')}`,
    kind: 'local',
    username: null,
    provider: null,
    email: null,
    root: false,
    instanceAdministrator: false,
    disabled: false,
    twoStep: false,
    temporaryPassword: false,
    waitingUntil: null,
    createdAt: '2026-11-01T09:00:00Z',
    lastSignInAt: null,
    password: MOCK_PASSWORD,
    recoveryCodesLeft: 0,
    pendingTwoStep: false,
    preferences: { ...DEFAULT_PREFERENCES },
    preferencesUnset: true,
    own: {},
    groups: [],
    ...own,
  };
}

const PROVIDERS = (): S['Provider'][] => [
  {
    code: 'settings',
    name: 'Your organization',
    preset: 'other',
    issuer: 'https://idp.example.test/realms/cove',
    clientId: 'cove',
    secretSet: true,
    scopes: ['openid', 'profile'],
    groupsClaim: 'groups',
    nameClaim: 'name',
    emailClaim: 'email',
    hostedDomain: null,
    enabled: true,
    fromSettings: true,
    redirectAddress: 'https://cove.example.test/auth/callback',
    accounts: 1,
    mappings: 1,
    changedAt: null,
  },
  {
    code: 'entra',
    name: 'Example Entra ID',
    preset: 'entra',
    issuer: 'https://login.example.test/tenant/v2.0',
    clientId: '00000000-0000-4000-8000-000000000001',
    secretSet: true,
    scopes: ['openid', 'profile', 'email'],
    groupsClaim: 'groups',
    nameClaim: 'name',
    emailClaim: 'email',
    hostedDomain: null,
    enabled: true,
    fromSettings: false,
    redirectAddress: 'https://cove.example.test/auth/callback/entra',
    accounts: 0,
    mappings: 1,
    changedAt: '2026-11-20T10:00:00Z',
  },
];

type Tools = {
  json: (body: unknown, status?: number) => Response;
  fail: (status: number, code: string, title: string, detail?: string) => Response;
  page: <T>(items: T[], params: URLSearchParams) => { items: T[]; nextCursor: string | null };
};

export type Setup = S['SignInOptions']['setup'];

export function createAccounts(
  setup: Setup,
  sample: boolean,
  { json, fail, page }: Tools,
  certificate: OwnCertificate = 'selfSigned',
) {
  const serverCertificate = createServerCertificate(certificate, { json, fail });
  let state = setup;
  let next = 100;
  let policy: S['SignInPolicy'] = { passwordSignIn: true, requireTwoStep: false };
  let pending: { account: Stored; step: S['SignInStep']['next'] } | null = null;
  const sites = SITES.map(({ ref }) => ({ ...ref, createdAt: '2026-11-01T09:00:00Z' }));
  const providers = PROVIDERS();
  const mappings = new Map<string, S['GroupMapping'][]>(
    providers.map(({ code }, index) => [
      code,
      [
        {
          id: uuid(7900 + index),
          group: code === 'settings' ? 'cove-admins' : '00000000-0000-4000-8000-0000000000aa',
          displayName: 'COVE administrators',
          site: SITES[0]?.ref ?? { code: 'west', name: 'West' },
          role: 'platformAdministrator',
          // A form that starts from what the account may do in all, and not from its own, would give this away for good.
          entitlements: { ...NOTHING, export: true },
          createdAt: '2026-11-20T10:00:00Z',
        },
      ],
    ]),
  );
  const accounts: Stored[] = sample
    ? []
    : [
        ...(state === 'done'
          ? [account(1, { username: 'root', displayName: 'Rowan Root', root: true, instanceAdministrator: true })]
          : []),
        // Manages accounts and holds no role in any site.
        account(2, {
          username: 'ines.admin',
          displayName: 'Ines Okafor',
          instanceAdministrator: true,
          email: 'ines@example.test',
        }),
        account(3, {
          username: null,
          kind: 'external',
          provider: { code: 'settings', name: 'Your organization' },
          subject: '9d3c5f0e-1111-4222-8333-444455556666',
          displayName: 'Alice Example',
          email: 'alice@example.test',
          password: null,
          groups: ['cove-admins'],
          lastSignInAt: '2026-12-01T08:00:00Z',
        }),
        account(4, {
          username: 'nora.new',
          displayName: 'Nora New',
          temporaryPassword: true,
          password: MOCK_TEMPORARY_PASSWORD,
        }),
        account(5, { username: 'teo.twostep', displayName: 'Teo Twostep', twoStep: true, recoveryCodesLeft: 10 }),
        account(6, { username: 'dora.disabled', displayName: 'Dora Disabled', disabled: true }),
        account(7, { username: 'wes.waiting', displayName: 'Wes Waiting', waitingUntil: '2026-12-02T12:10:00Z' }),
        ...USERS.map((user, index) =>
          account(20 + index, {
            username: user.user,
            subject: user.subject,
            displayName: user.displayName,
            lastSignInAt: user.user === 'analyst.west' ? '2026-12-02T09:00:00Z' : null,
            own: Object.fromEntries(
              user.sites.map((site) => [
                site,
                {
                  roles: user.roles,
                  entitlements: { evidence: user.evidence, export: !!user.export, approval: !!user.approval },
                },
              ]),
            ),
          }),
        ),
      ];

  const byName = (username: string) =>
    accounts.find((one) => one.username?.toLowerCase() === username.trim().toLowerCase());
  const siteRoles = (one: Stored): S['SiteRoles'][] =>
    sites.flatMap(({ code, name }) => {
      if (one.root) {
        const nothing = { own: [], ownEntitlements: NOTHING, groups: [], fromGroups: [] };
        return [{ site: { code, name }, roles: HUMAN(), entitlements: EVERYTHING, ...nothing }];
      }
      const own = one.own[code];
      const through = (mappings.get(one.provider?.code ?? '') ?? []).filter(
        (mapping) => mapping.site.code === code && one.groups.includes(mapping.group),
      );
      if (!own?.roles.length && !through.length) return [];
      const all = [own?.entitlements ?? NOTHING, ...through.map(({ entitlements }) => entitlements)];
      return [
        {
          site: { code, name },
          roles: [...new Set([...(own?.roles ?? []), ...through.map(({ role }) => role)])].sort(),
          entitlements: {
            evidence: all.some(({ evidence }) => evidence),
            export: all.some((item) => item.export),
            approval: all.some(({ approval }) => approval),
          },
          own: own?.roles ?? [],
          ownEntitlements: own?.roles.length ? own.entitlements : NOTHING,
          groups: [...new Set(through.map(({ group }) => group))],
          fromGroups: through.map(({ group, displayName, role, entitlements }) => ({
            ...{ group, displayName, role, entitlements },
          })),
        },
      ];
    });
  const identity = ({
    id,
    kind,
    username,
    provider,
    root,
    instanceAdministrator,
    twoStep,
  }: Stored): S['AccountIdentity'] => ({
    ...{ id, kind, username, provider, root, instanceAdministrator, twoStep },
  });
  const summary = (one: Stored): S['RoleSummary'] => {
    const all = siteRoles(one);
    const distinct = (roles: string[]) => [...new Set(roles)].sort();
    return {
      sites: all.length,
      own: distinct(all.flatMap(({ own }) => own)),
      fromGroups: distinct(all.flatMap(({ fromGroups }) => fromGroups.map(({ role }) => role))),
    };
  };
  const shown = (one: Stored): S['InstanceAccount'] => ({
    ...identity(one),
    subject: one.subject,
    displayName: one.displayName,
    email: one.email,
    disabled: one.disabled,
    temporaryPassword: one.temporaryPassword,
    waitingUntil: one.waitingUntil,
    createdAt: one.createdAt,
    lastSignInAt: one.lastSignInAt,
    roleSummary: summary(one),
  });
  const detail = (one: Stored): S['InstanceAccountDetail'] => ({ account: shown(one), sites: siteRoles(one) });
  const profile = (one: Stored): S['Profile'] => ({
    account: identity(one),
    subject: one.subject,
    displayName: one.displayName,
    email: one.email,
    createdAt: one.createdAt,
    lastSignInAt: one.lastSignInAt,
    twoStep: { on: one.twoStep, required: policy.requireTwoStep, recoveryCodesLeft: one.recoveryCodesLeft },
    preferences: one.preferences,
    sites: siteRoles(one),
  });

  const invalid = (code: string, detail: string) => fail(422, code, 'The request is invalid.', detail);
  const conflict = (code: string, detail: string) =>
    fail(409, code, 'The request conflicts with the current state.', detail);
  const gone = () => fail(404, 'not_found', 'The resource was not found.');
  const done = () => new Response(null, { status: 204 });
  const expired = () => conflict('sign_in_expired', 'This sign-in took too long. Start again.');
  const providerAccount = () =>
    conflict('provider_account', 'This account signs in through a provider. Change this at the provider.');
  const wrongPassword = () => invalid('password_wrong', 'That is not your present password.');
  const wrongCode = () => invalid('code_wrong', 'That code is not right. Wait for the next one and try again.');
  const weak = (password: string, username: string | null) =>
    password.length < 12
      ? invalid('weak_password', 'Use at least 12 characters.')
      : password.toLowerCase() === username?.toLowerCase()
        ? invalid('weak_password', 'The password must not be the username.')
        : /^(.)\1+$/.test(password) || password === 'password1234'
          ? invalid('weak_password', 'That password is one of the most common ones. Choose another.')
          : undefined;
  const start = (one: Stored): S['TwoStepStart'] => ({
    secret: 'MADEUPSECRETMADEUPSECRETMADEUPSE',
    uri: `otpauth://totp/COVE:${encodeURIComponent(one.username ?? '')}?secret=MADEUPSECRETMADEUPSECRETMADEUPSE&issuer=COVE`,
  });

  /** The sample person behind a username, for the handler. */
  function person(name: string | null): MockUser | undefined {
    if (sample) return USERS.find(({ user }) => user === name);
    const one = accounts.find((candidate) => (candidate.username ?? candidate.subject) === name);
    if (!one || one.disabled) return undefined;
    const roles = siteRoles(one);
    return {
      user: one.username ?? one.subject,
      subject: one.subject,
      displayName: one.displayName,
      roles: [...new Set(roles.flatMap((item) => item.roles))],
      sites: roles.map(({ site }) => site.code),
      evidence: roles.some(({ entitlements }) => entitlements.evidence),
      export: roles.some(({ entitlements }) => entitlements.export),
      approval: roles.some(({ entitlements }) => entitlements.approval),
    };
  }
  const own = (user: MockUser) => accounts.find((one) => (one.username ?? one.subject) === user.user);

  /** What `Me` says about the account: nothing for a sample account. */
  const me = (user: MockUser): Pick<S['Me'], 'account' | 'preferences' | 'preferencesUnset'> => {
    const one = own(user);
    return {
      account: one ? identity(one) : null,
      preferences: one?.preferences ?? null,
      preferencesUnset: one?.preferencesUnset ?? false,
    };
  };

  /** The sign-in routes. `signIn` opens the session. */
  async function auth(request: Request, path: string, signIn: (user: string) => void): Promise<Response | undefined> {
    const route = `${request.method} ${path}`;
    if (route === 'GET /auth/options')
      return json({
        setup: state,
        setupNeedsSite: state === 'required',
        passwordSignIn: policy.passwordSignIn && !sample,
        providers: sample ? [] : providers.filter(({ enabled }) => enabled).map(({ code, name }) => ({ code, name })),
        sampleAccounts: sample,
      } satisfies S['SignInOptions']);
    if (sample || request.method !== 'POST' || !(path === '/auth/setup' || path.startsWith('/auth/password')))
      return undefined;
    const body = (await request.json().catch(() => ({}))) as Record<string, string | undefined>;

    if (path === '/auth/setup') {
      if (state === 'done') return conflict('already_set_up', 'COVE is set up already. Sign in.');
      const bare = (text = '') => text.replaceAll(/[\s-]/g, '').toUpperCase();
      if (bare(body.code) !== bare(MOCK_SETUP_CODE))
        return invalid(
          'setup_code_wrong',
          'That is not the setup code. Run the setup-code command on the server to get a new one.',
        );
      if (!/^[A-Za-z0-9][A-Za-z0-9._@-]{1,63}$/.test(body.username ?? ''))
        return invalid('invalid_username', 'Use 2 to 64 letters, digits, dots, hyphens, underscores or @.');
      const refused = weak(body.password ?? '', body.username ?? null);
      if (refused) return refused;
      if (state === 'required' && !body.siteName) return invalid('site_name_needed', 'Give the first site a name.');
      const root = account(1, {
        username: body.username ?? '',
        displayName: body.displayName ?? '',
        root: true,
        instanceAdministrator: true,
        password: body.password ?? '',
        lastSignInAt: NOW,
      });
      accounts.unshift(root);
      state = 'done';
      signIn(root.username ?? '');
      return json({ next: 'done' } satisfies S['SignInStep']);
    }

    const advance = (one: Stored, after: S['SignInStep']['next'] | null) => {
      const steps: [S['SignInStep']['next'], boolean][] = [
        ['twoStep', one.twoStep && after === null],
        ['newPassword', one.temporaryPassword],
        ['twoStepSetup', policy.requireTwoStep && !one.twoStep],
      ];
      const step = steps.find(([, needed]) => needed)?.[0] ?? 'done';
      pending = step === 'done' ? null : { account: one, step };
      if (step === 'done') {
        one.lastSignInAt = NOW;
        signIn(one.username ?? '');
      }
      return step;
    };
    if (path === '/auth/password') {
      const one = byName(body.username ?? '');
      if (one?.waitingUntil)
        return Response.json(
          {
            title: 'Too many failed sign-ins.',
            status: 429,
            code: 'sign_in_wait',
            detail: 'Too many sign-ins failed. Wait 10 minutes, then try again.',
            retryAfterSeconds: 600,
          } satisfies S['Problem'],
          { status: 429, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '600' } },
        );
      if (
        !one ||
        one.disabled ||
        one.password === null ||
        one.password !== body.password ||
        (!policy.passwordSignIn && !one.root)
      )
        return invalid('sign_in_failed', 'The username or the password is not right.');
      return json({ next: advance(one, null) } satisfies S['SignInStep']);
    }
    // Read through a function: TypeScript would otherwise keep what `advance` changed.
    const waiting = pending as { account: Stored; step: string } | null;
    const step = { '/auth/password/two-step': 'twoStep', '/auth/password/new': 'newPassword' }[path] ?? 'twoStepSetup';
    if (waiting?.step !== step) return expired();
    const one = waiting.account;
    if (step === 'twoStep') {
      if (body.recoveryCode ? !RECOVERY.includes(body.recoveryCode) : body.code?.replaceAll(' ', '') !== MOCK_CODE)
        return wrongCode();
      if (body.recoveryCode) one.recoveryCodesLeft -= 1;
      return json({ next: advance(one, 'twoStep') } satisfies S['SignInStep']);
    }
    if (step === 'newPassword') {
      const refused = weak(body.password ?? '', one.username);
      if (refused) return refused;
      one.password = body.password ?? '';
      one.temporaryPassword = false;
      return json({ next: advance(one, 'newPassword') } satisfies S['SignInStep']);
    }
    if (path === '/auth/password/two-step-setup') return json(start(one));
    if (path !== '/auth/password/two-step-setup/confirm') return gone();
    if (body.code?.replaceAll(' ', '') !== MOCK_CODE) return wrongCode();
    one.twoStep = true;
    one.recoveryCodesLeft = 10;
    advance(one, 'twoStepSetup');
    return json({ next: 'done', recoveryCodes: RECOVERY } satisfies S['TwoStepRecovery']);
  }

  async function profileRoutes(request: Request, rest: string, one: Stored): Promise<Response> {
    const route = `${request.method} ${rest}`.trim();
    if (route === 'GET') return json(profile(one));
    const body = (await request.json().catch(() => ({}))) as Record<string, unknown>;
    if (route === 'PUT preferences') {
      const wanted = body as S['Preferences'];
      if (wanted.startPage && !/^\/[a-z0-9/-]*$/.test(wanted.startPage))
        return invalid('invalid_preferences', 'The first page must be a page of this app.');
      one.preferences = { ...wanted };
      one.preferencesUnset = false;
      return json(one.preferences);
    }
    if (one.kind === 'external') return providerAccount();
    if (route === 'PUT') {
      const { displayName, email } = body as S['ProfileChange'];
      if (!displayName.trim()) return invalid('invalid_name', 'Give a name of 1 to 200 characters.');
      if (email && !/^[^@\s]+@[^@\s]+$/.test(email))
        return invalid('invalid_email', 'That does not look like an e-mail address.');
      one.displayName = displayName.trim();
      one.email = email || null;
      return json(profile(one));
    }
    if (route === 'POST password') {
      const { present, password } = body as S['PasswordChange'];
      if (present !== one.password) return wrongPassword();
      const refused = weak(password, one.username);
      if (refused) return refused;
      one.password = password;
      return done();
    }
    if (route === 'POST two-step/confirm') {
      if (!one.pendingTwoStep) return conflict('two_step_not_started', 'Start the set-up again.');
      if ((body as S['TwoStepCode']).code.replaceAll(' ', '') !== MOCK_CODE) return wrongCode();
      one.pendingTwoStep = false;
      one.twoStep = true;
      one.recoveryCodesLeft = 10;
      return json({ recoveryCodes: RECOVERY } satisfies S['RecoveryCodes']);
    }
    if ((body as S['PasswordConfirmation']).password !== one.password) return wrongPassword();
    if (route === 'POST two-step') {
      if (one.twoStep) return conflict('two_step_on', 'Two-step sign-in is on already.');
      one.pendingTwoStep = true;
      return json(start(one));
    }
    if (!one.twoStep) return conflict('two_step_off', 'Two-step sign-in is not on.');
    if (route === 'POST two-step/off') {
      if (policy.requireTwoStep)
        return conflict('two_step_required', 'Your administrator requires two-step sign-in, so it stays on.');
      one.twoStep = false;
      one.recoveryCodesLeft = 0;
      return done();
    }
    if (route === 'POST two-step/recovery-codes') {
      one.recoveryCodesLeft = 10;
      return json({ recoveryCodes: RECOVERY } satisfies S['RecoveryCodes']);
    }
    return gone();
  }

  async function instance(
    request: Request,
    segments: string[],
    params: URLSearchParams,
    caller: Stored,
  ): Promise<Response> {
    const [area, id, child, last] = segments;
    const method = request.method;
    const body = (method === 'GET' || method === 'DELETE' ? {} : await request.json().catch(() => ({}))) as never;
    const rootOnly = () => fail(403, 'root_needed', 'Forbidden.', 'Only the root administrator can do this.');
    const self = () => conflict('own_account', 'You cannot do this to your own account.');
    const valueRequired = (field: string) => invalid('value_required', `State ${field} as true or false.`);
    /** Nobody but root closes a way in that another instance administrator uses, or their own. `null` is the password. */
    const wayIn = (provider: string | null, closing: boolean): Response | undefined => {
      if (caller.root) return undefined;
      if (closing && (caller.provider?.code ?? null) === provider) return self();
      return accounts.some(
        (one) => one.instanceAdministrator && !one.root && one !== caller && (one.provider?.code ?? null) === provider,
      )
        ? rootOnly()
        : undefined;
    };

    if (area === 'accounts') {
      if (!id && method === 'GET') {
        const search = (params.get('search') ?? '').toLowerCase();
        const found = accounts
          .filter(
            (one) =>
              [one.displayName, one.username, one.email].some((text) => (text ?? '').toLowerCase().includes(search)) &&
              (!params.has('kind') || params.get('kind') === one.kind) &&
              (!params.has('status') || (params.get('status') === 'disabled') === one.disabled),
          )
          .sort((a, b) => a.displayName.localeCompare(b.displayName));
        return json({ ...page(found.map(shown), params), total: found.length } satisfies S['InstanceAccountPage']);
      }
      if (!id) {
        const wanted: S['AccountCreate'] = body;
        if (wanted.instanceAdministrator && !caller.root) return rootOnly();
        if (!/^[A-Za-z0-9][A-Za-z0-9._@-]{1,63}$/.test(wanted.username))
          return invalid('invalid_username', 'Use 2 to 64 letters, digits, dots, hyphens, underscores or @.');
        if (byName(wanted.username)) return conflict('username_taken', 'Another account has this username.');
        const one = account((next += 1), {
          username: wanted.username,
          displayName: wanted.displayName,
          email: wanted.email || null,
          instanceAdministrator: !!wanted.instanceAdministrator,
          temporaryPassword: true,
          password: MOCK_TEMPORARY_PASSWORD,
          createdAt: NOW,
        });
        accounts.push(one);
        return json({ account: shown(one), temporaryPassword: MOCK_TEMPORARY_PASSWORD } satisfies S['NewAccount'], 201);
      }
      const one = accounts.find((candidate) => candidate.id === id);
      if (!one) return gone();
      if (method === 'GET') return json(detail(one));
      if ((one.root || one.instanceAdministrator) && !caller.root) return rootOnly();
      const rootStays = () =>
        conflict('root_protected', 'The root administrator cannot be disabled or deleted, and has every role.');
      if (method === 'PATCH') {
        const wanted: S['AccountChange'] = body;
        if (wanted.instanceAdministrator !== undefined && !caller.root) return rootOnly();
        if (wanted.disabled && one.root) return rootStays();
        if (wanted.disabled && one === caller) return self();
        if (one.kind === 'external' && (wanted.displayName !== undefined || wanted.email !== undefined))
          return providerAccount();
        if (wanted.displayName !== undefined) one.displayName = wanted.displayName;
        if (wanted.email !== undefined) one.email = wanted.email || null;
        if (wanted.disabled !== undefined) one.disabled = wanted.disabled;
        if (wanted.instanceAdministrator !== undefined && !one.root)
          one.instanceAdministrator = wanted.instanceAdministrator;
        return json(detail(one));
      }
      if (method === 'DELETE') {
        if (one.root) return rootStays();
        if (one === caller) return self();
        if (one.kind === 'external' && one.disabled)
          return conflict(
            'disabled_provider_account',
            'Keep this account disabled to keep this person out. Without it they could sign in through the provider again, as someone new.',
          );
        accounts.splice(accounts.indexOf(one), 1);
        return done();
      }
      if (child === 'clear-wait') {
        one.waitingUntil = null;
        return done();
      }
      if (child === 'sites') {
        if (one.root) return rootStays();
        const wanted: S['RoleAssignment'] = body;
        if (!sites.some(({ code }) => code === last)) return gone();
        if (wanted.roles.some((role) => !HUMAN().includes(role))) return invalid('invalid_role', 'That is not a role.');
        one.own[last ?? ''] = wanted;
        return json(detail(one));
      }
      if (one.kind === 'external') return providerAccount();
      if (one === caller) return self();
      if (child === 'reset-password') {
        one.password = MOCK_TEMPORARY_PASSWORD;
        one.temporaryPassword = true;
        one.waitingUntil = null;
        return json({ temporaryPassword: MOCK_TEMPORARY_PASSWORD } satisfies S['TemporaryPassword']);
      }
      if (child === 'reset-two-step') {
        if (!one.twoStep) return conflict('two_step_off', 'Two-step sign-in is not on.');
        one.twoStep = false;
        one.recoveryCodesLeft = 0;
        return done();
      }
      return gone();
    }

    if (area === 'providers') {
      const visible = (provider: S['Provider']): S['Provider'] => ({
        ...provider,
        accounts: accounts.filter((one) => one.provider?.code === provider.code).length,
        mappings: mappings.get(provider.code)?.length ?? 0,
      });
      if (!id && method === 'GET')
        return json({ items: providers.map(visible), presets: PRESETS } satisfies S['Providers']);
      const check = (wanted: S['ProviderChange']) =>
        !/^https:\/\/[^?#@\s]+$/.test(wanted.issuer)
          ? invalid('invalid_issuer', 'Give the address as https://, without a user name, a question mark or a #.')
          : !wanted.clientId.trim()
            ? invalid('invalid_client', 'Give the client ID.')
            : !wanted.name.trim()
              ? invalid('invalid_name', 'Give a name of 1 to 60 characters.')
              : typeof wanted.enabled !== 'boolean'
                ? valueRequired('enabled')
                : wanted.hostedDomain && !/^[a-z0-9-]+(\.[a-z0-9-]+)+$/i.test(wanted.hostedDomain.trim())
                  ? invalid('invalid_domain', 'Give the domain alone, like example.test.')
                  : undefined;
      const asked = ({ scopes }: { scopes: string[] }) => scopes.filter((scope) => scope !== 'openid').join(' ');
      const domain = (wanted: S['ProviderChange']) => wanted.hostedDomain?.trim().toLowerCase() || null;
      if (!id) {
        const { clientSecret, ...wanted }: S['ProviderCreate'] = body;
        if (
          !/^[a-z0-9][a-z0-9-]{1,31}$/.test(wanted.code) ||
          ['settings', 'cove', 'demo', 'account'].includes(wanted.code)
        )
          return invalid('invalid_code', 'Use 2 to 32 small letters, digits and hyphens.');
        if (providers.some(({ code }) => code === wanted.code))
          return conflict('code_taken', 'Another provider has or had this code.');
        const refused = check(wanted);
        if (refused) return refused;
        const added: S['Provider'] = {
          ...wanted,
          hostedDomain: domain(wanted),
          secretSet: !!clientSecret,
          fromSettings: false,
          redirectAddress: `https://cove.example.test/auth/callback/${wanted.code}`,
          accounts: 0,
          mappings: 0,
          changedAt: NOW,
        };
        providers.push(added);
        mappings.set(added.code, []);
        return json(visible(added), 201);
      }
      const provider = providers.find(({ code }) => code === id);
      const list = mappings.get(id);
      if (!provider || !list) return gone();
      if (child === 'test')
        return json({
          ok: provider.enabled,
          checks: provider.enabled
            ? [
                { result: 'ok', message: 'The provider answers, and its certificate is trusted.' },
                { result: 'ok', message: 'The provider accepts the client ID and the secret.' },
                { result: 'note', message: 'Whether it sends groups shows only when someone signs in.' },
              ]
            : [
                {
                  result: 'failed',
                  message: 'The identity provider cannot be reached. Check its name, its port and the network from this server.',
                },
              ],
        } satisfies S['ProviderTest']);
      if (child === 'mappings') {
        if (method === 'GET') return json({ items: list } satisfies S['GroupMappings']);
        if (method === 'DELETE') {
          const at = list.findIndex((mapping) => mapping.id === last);
          if (at < 0) return gone();
          list.splice(at, 1);
          return done();
        }
        const wanted: S['GroupMappingCreate'] = body;
        const site = sites.find(({ code }) => code === wanted.site);
        if (!site) return invalid('unknown_site', 'There is no such site.');
        if (!wanted.group.trim()) return invalid('invalid_group', 'Give the group as the provider sends it.');
        if (!HUMAN().includes(wanted.role)) return invalid('invalid_role', 'That is not a role.');
        if (
          list.some(
            (mapping) =>
              mapping.group === wanted.group && mapping.site.code === site.code && mapping.role === wanted.role,
          )
        )
          return conflict('mapping_exists', 'This group has that role in this site already.');
        const added: S['GroupMapping'] = {
          ...wanted,
          id: uuid(8000 + (next += 1)),
          displayName: wanted.displayName ?? null,
          site: { code: site.code, name: site.name },
          createdAt: NOW,
        };
        list.push(added);
        return json(added, 201);
      }
      if (provider.fromSettings)
        return conflict('provider_from_settings', 'This provider is set in the settings file on the server.');
      if (method === 'DELETE') {
        const refused = wayIn(id, true);
        if (refused) return refused;
        providers.splice(providers.indexOf(provider), 1);
        mappings.delete(id);
        return done();
      }
      if (method !== 'PUT') return gone();
      const { clientSecret, ...wanted }: S['ProviderChange'] = body;
      const closing = provider.enabled && !wanted.enabled;
      const moves =
        closing ||
        clientSecret !== undefined ||
        wanted.issuer !== provider.issuer ||
        wanted.clientId !== provider.clientId ||
        asked(wanted) !== asked(provider) ||
        domain(wanted) !== provider.hostedDomain;
      const refused = check(wanted) ?? (moves ? wayIn(id, closing) : undefined);
      if (refused) return refused;
      if (wanted.issuer !== provider.issuer && provider.secretSet && clientSecret === undefined)
        return invalid('secret_needed', 'The address is new. Give the client secret again.');
      Object.assign(provider, wanted, { hostedDomain: domain(wanted), changedAt: NOW });
      if (clientSecret !== undefined) provider.secretSet = clientSecret !== '';
      return json(visible(provider));
    }

    if (area === 'server-certificate') return serverCertificate.own(method, segments.slice(1), body);
    // Whoever adds an authority could stand in for any provider, so the rule for changing one holds for all of them together.
    if (area === 'trusted-authorities' && method === 'POST' && !caller.root) {
      if (accounts.some((one) => one.instanceAdministrator && !one.root && one !== caller && one.provider))
        return rootOnly();
    }
    if (area === 'trusted-authorities') return serverCertificate.trust(method, segments.slice(1), body);
    if (area === 'sign-in-policy') {
      if (method === 'PUT') {
        const wanted: S['SignInPolicy'] = body;
        if (typeof wanted.passwordSignIn !== 'boolean') return valueRequired('passwordSignIn');
        if (typeof wanted.requireTwoStep !== 'boolean') return valueRequired('requireTwoStep');
        const refused = policy.passwordSignIn && !wanted.passwordSignIn ? wayIn(null, true) : undefined;
        if (refused) return refused;
        policy = { ...wanted };
      }
      return json(policy);
    }
    if (area === 'sites') {
      if (method === 'GET') return json({ items: sites } satisfies S['InstanceSites']);
      const { name } = body as S['SiteChange'];
      if (!name?.trim()) return invalid('invalid_name', 'Give a name of 1 to 200 characters.');
      if (method === 'PUT') {
        const site = sites.find(({ code }) => code === id);
        if (!site) return gone();
        site.name = name.trim();
        return json({ code: site.code, name: site.name } satisfies S['SiteRef']);
      }
      const { code } = body as S['SiteCreate'];
      if (!/^[a-z0-9][a-z0-9-]{0,62}$/.test(code))
        return invalid('invalid_site_code', 'Use small letters, digits and hyphens.');
      if (sites.some((site) => site.code === code)) return conflict('site_exists', 'There is a site with this code.');
      sites.push({ code, name: name.trim(), createdAt: NOW });
      return json({ code, name: name.trim() } satisfies S['SiteRef'], 201);
    }
    if (area === 'audit-events') {
      const events = (
        [
          ['2026-12-02T09:00:00Z', 'session.signed_in', 'session', [['way', 'password']]],
          ['2026-12-01T16:00:00Z', 'account.created', 'account', [['username', 'nora.new']]],
          ['2026-11-20T10:00:00Z', 'provider.created', 'provider', [['provider', 'entra']]],
        ] as const
      ).map(([at, action, resourceKind, details], index): S['AuditEvent'] => ({
        id: uuid(9801 + index),
        at,
        actor: caller.subject,
        actorName: caller.displayName,
        actorKind: 'user',
        action,
        resourceKind,
        resourceId: null,
        resourceName: null,
        details: details.map(([name, value]) => ({ name, value })),
      }));
      return json(page(events, params) satisfies S['AuditEventPage']);
    }
    return gone();
  }

  /** The routes that belong to no site. Undefined means the route belongs to someone else. */
  async function api(
    request: Request,
    segments: string[],
    params: URLSearchParams,
    user: MockUser,
  ): Promise<Response | undefined> {
    if (segments[0] !== 'profile' && segments[0] !== 'instance') return undefined;
    const one = own(user);
    if (!one) return fail(403, 'no_account', 'Forbidden.', 'Sample accounts have no profile.');
    if (segments[0] === 'profile') return profileRoutes(request, segments.slice(1).join('/'), one);
    if (!one.instanceAdministrator)
      return fail(
        403,
        'instance_administrator_needed',
        'Forbidden.',
        'Only the root administrator and instance administrators can do this.',
      );
    return instance(request, segments.slice(1), params, one);
  }

  return { auth, api, me, person, needsSetup: () => state === 'required' };
}
