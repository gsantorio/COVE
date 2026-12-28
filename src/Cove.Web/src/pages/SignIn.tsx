import { useMutation, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { useState } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router';
import { ApiProblem, rootApi, unwrap, type Schemas } from '../api/client';
import { useSecretRequest } from '../api/mutations';
import { demoUsersQuery, SESSION_KEY, signInOptionsQuery } from '../api/queries';
import { FrontPanel } from '../components/FrontPanel';
import { explained, Form, NewPasswordFields, PasswordField, passwordProblem, TextField } from '../components/forms';
import { DemoBanner } from '../components/Shell';
import { CodeField, TwoStepSetup, useFocusOnArrival } from '../components/twoStep';
import { ActionButton, ErrorNotice, Notice, PageTitle, Skeleton } from '../components/ui';
import { getAppearance } from '../lib/appearance';
import { label } from '../lib/format';
import { Setup } from './Setup';

type S = Schemas;

/** The demo's all-roles account, when the seed provides it. */
const FULL_ACCESS = 'demo:all';
const DEMO_START_SITE = 'west';

/** Why the last sign-in at the identity provider did not work. The server names one of these (SignInFailure.cs). */
const FAILED = new Map([
  ['unreachable', 'COVE cannot reach your organization’s sign-in service.'],
  ['certificate', 'COVE does not trust the certificate of your organization’s sign-in service.'],
  ['settings', 'COVE and your organization’s sign-in service are not set up to work together.'],
  ['again', 'The sign-in was refused, or it took too long. Try again.'],
  ['disabled', 'Your account is switched off in COVE. Ask an administrator.'],
  ['domain', 'Your account at the sign-in service belongs to a different organization than the one set up here.'],
]);
/** Reasons that the log of COVE has nothing to add to. */
const OWN_FAULT = new Set(['again', 'disabled', 'domain']);

/** Everything before a session: setting COVE up, or signing in. */
export function Front() {
  const client = useQueryClient();
  const options = useQuery(signInOptionsQuery);
  const [settingUp, setSettingUp] = useState(false);
  // Asked again, and awaited: the console takes the place of this page as soon as there is a session.
  const enter = () => client.refetchQueries({ queryKey: SESSION_KEY });
  if (options.data && (options.data.setup === 'required' || (settingUp && options.data.setup === 'offered')))
    return (
      <Setup
        needsSite={options.data.setupNeedsSite}
        onBack={options.data.setup === 'offered' ? () => setSettingUp(false) : undefined}
        onDone={enter}
      />
    );
  return <SignIn options={options} onEnter={enter} onSetUp={() => setSettingUp(true)} />;
}

function SignIn({
  options,
  onEnter,
  onSetUp,
}: {
  options: UseQueryResult<S['SignInOptions']>;
  onEnter: () => Promise<unknown>;
  onSetUp: () => void;
}) {
  const [params] = useSearchParams();
  const [step, setStep] = useState<Step>();
  const [expired, setExpired] = useState(false);
  const reason = params.get('signin') ?? '';
  const failed = FAILED.get(reason);
  const sample = options.data?.sampleAccounts;
  return (
    <FrontPanel
      wide={!step && sample}
      lead={!step && 'See which systems are ready for quantum computers, and what to fix first.'}
    >
      {step ? (
        <NextStep
          key={step.next}
          step={step}
          onStep={setStep}
          onEnter={onEnter}
          onLeave={(tooLate) => {
            setExpired(tooLate);
            setStep(undefined);
          }}
        />
      ) : (
        <>
          <PageTitle title="Sign in" />
          {failed && !expired && (
            <div className="mb-4">
              <Notice alert tone="warn" title="You are not signed in">
                {failed}
                {!OWN_FAULT.has(reason) && ' Tell the person who runs COVE: its log says what to check.'}
              </Notice>
            </div>
          )}
          {expired && (
            <div className="mb-4">
              <Notice alert tone="warn" title="That took too long">
                Sign in again.
              </Notice>
            </div>
          )}
          {options.isPending ? (
            <Skeleton label="sign-in options" rows={3} showOrbit />
          ) : options.isError ? (
            <ErrorNotice error={options.error} subject="sign-in options" onRetry={() => void options.refetch()} />
          ) : sample ? (
            <SampleAccounts />
          ) : (
            <Ways options={options.data} onStep={setStep} onEnter={onEnter} />
          )}
          {options.data?.setup === 'offered' && (
            <p className="mt-8 border-t border-line pt-4 text-muted">
              COVE has no root administrator yet.{' '}
              <button type="button" className="link" onClick={onSetUp}>
                Make one with a setup code
              </button>
            </p>
          )}
        </>
      )}
    </FrontPanel>
  );
}

/** What is still to do after the password. The username goes along for password managers; the password does not. */
type Step = { username: string } & (
  { next: 'twoStep' | 'newPassword' } | { next: 'twoStepSetup'; start: S['TwoStepStart'] }
);

/** Goes where the server sends: into COVE, or to the next step. A two-step set-up is started on the way there. */
async function follow(next: S['SignInStep']['next'], username: string, onEnter: () => Promise<unknown>) {
  if (next === 'done') {
    await onEnter();
    return undefined;
  }
  if (next !== 'twoStepSetup') return { next, username };
  return { next, username, start: await unwrap(rootApi.POST('/auth/password/two-step-setup')) };
}

type Go = { onStep: (step: Step | undefined) => void; onEnter: () => Promise<unknown> };

/** The ways in that are switched on. With password sign-in off only root has a password, so its form is folded away. */
function Ways({ options, onStep, onEnter }: { options: S['SignInOptions'] } & Go) {
  const { pathname, search } = useLocation();
  const { providers, passwordSignIn } = options;
  const form = <PasswordForm onStep={onStep} onEnter={onEnter} bright={passwordSignIn || providers.length === 0} />;
  // Back to the page that was asked for, without the reason of an earlier failure.
  const back = new URLSearchParams(search);
  back.delete('signin');
  const address = `${pathname}${back.size ? `?${back}` : ''}`;
  const from = address === '/' ? '' : `?returnUrl=${encodeURIComponent(address)}`;
  return (
    <div className="space-y-6">
      {passwordSignIn && form}
      {providers.length > 0 && (
        <div className={`flex flex-col gap-2 ${passwordSignIn ? 'border-t border-line pt-6' : ''}`}>
          {providers.map(({ code, name }) => (
            <a
              key={code}
              className={`btn front-wide whitespace-normal ${!passwordSignIn && providers.length === 1 ? 'btn-primary' : ''}`}
              href={`/auth/login/${encodeURIComponent(code)}${from}`}
            >
              Sign in with {name}
            </a>
          ))}
        </div>
      )}
      {!passwordSignIn &&
        (providers.length > 0 ? (
          <details>
            <summary className="text-muted">Root administrator</summary>
            <div className="pt-3">{form}</div>
          </details>
        ) : (
          <>
            <p className="text-muted">Only the root administrator can sign in now.</p>
            {form}
          </>
        ))}
    </div>
  );
}

function PasswordForm({ onStep, onEnter, bright }: { bright: boolean } & Go) {
  const request = useSecretRequest(async (body: S['PasswordSignIn']) => {
    const signIn = async () => {
      const { next } = await unwrap(rootApi.POST('/auth/password', { body }));
      return follow(next, body.username, onEnter);
    };
    // The account changed at the same moment. The form is still here, so it only has to be sent again.
    return explained(signIn(), {
      sign_in_expired: 'That sign-in could not be finished. Type your password again.',
    });
  }, onStep);
  return (
    <Form
      label="Sign in"
      submit="Sign in"
      kind={bright ? 'primary' : 'plain'}
      pending={request.pending}
      doing="Signing in…"
      error={request.error}
      fields={{ sign_in_failed: 'password', sign_in_expired: 'password' }}
      onSubmit={(values) => {
        request.send({ username: values('username') ?? '', password: values('password') ?? '' });
        return undefined;
      }}
    >
      <div className="w-full space-y-4 pb-1">
        <TextField name="username" text="Username" width="w-80" autoComplete="username" plain maxLength={64} required />
        <PasswordField name="password" text="Password" />
      </div>
    </Form>
  );
}

const STEPS = {
  twoStep: { title: 'Two-step sign-in', text: undefined },
  newPassword: {
    title: 'Choose your own password',
    text: 'The temporary one was only for your first sign-in.',
  },
  twoStepSetup: { title: 'Set up two-step sign-in', text: 'Your administrator requires it. You do this once.' },
} as const;

/** One small step after the password, in the place of the sign-in form. */
function NextStep({ step, onStep, onEnter, onLeave }: { step: Step; onLeave: (tooLate: boolean) => void } & Go) {
  const { title, text } = STEPS[step.next];
  const { username } = step;
  const place = useFocusOnArrival<HTMLDivElement>();
  const [recovery, setRecovery] = useState(false);
  /** A sign-in that was left waiting for too long starts again from the password. */
  const inTime = async <T,>(call: Promise<T>): Promise<T | undefined> => {
    try {
      return await call;
    } catch (error) {
      if (!(error instanceof ApiProblem) || error.code !== 'sign_in_expired') throw error;
      onLeave(true);
      return undefined;
    }
  };
  const answer = useSecretRequest(
    (send: () => Promise<S['SignInStep']>) => inTime(send().then(({ next }) => follow(next, username, onEnter))),
    (next) => next && onStep(next),
  );
  return (
    <>
      <PageTitle title={title}>{text}</PageTitle>
      <div ref={place} tabIndex={-1} className="outline-none">
        {step.next === 'twoStepSetup' ? (
          <TwoStepSetup
            start={step.start}
            account={username}
            confirm={async (code) =>
              (await inTime(unwrap(rootApi.POST('/auth/password/two-step-setup/confirm', { body: { code } }))))
                ?.recoveryCodes ?? []
            }
            onDone={() => void onEnter()}
            doneText="Open COVE"
          />
        ) : step.next === 'newPassword' ? (
          <Form
            label={title}
            submit="Save and go on"
            kind="primary"
            pending={answer.pending}
            doing="Saving…"
            error={answer.error}
            fields={{ weak_password: 'password' }}
            onSubmit={(values) => {
              const wrong = passwordProblem(values);
              if (wrong) return wrong;
              const password = values('password') ?? '';
              answer.send(() => unwrap(rootApi.POST('/auth/password/new', { body: { password } })));
              return undefined;
            }}
          >
            <div className="w-full space-y-4 pb-1">
              <NewPasswordFields text="New password" username={username} />
            </div>
          </Form>
        ) : (
          <Form
            key={String(recovery)}
            label={title}
            submit="Sign in"
            kind="primary"
            pending={answer.pending}
            doing="Signing in…"
            error={answer.error}
            fields={{ code_wrong: 'code' }}
            onSubmit={(values) => {
              const code = values('code') ?? '';
              answer.send(() =>
                unwrap(rootApi.POST('/auth/password/two-step', { body: recovery ? { recoveryCode: code } : { code } })),
              );
              return undefined;
            }}
          >
            {recovery ? (
              <TextField
                name="code"
                text="One of your recovery codes"
                width="w-80"
                plain
                maxLength={64}
                required
                note="Each one works once."
              />
            ) : (
              <CodeField text="Code from your authenticator app" />
            )}
          </Form>
        )}
      </div>
      <div className="mt-4 flex flex-wrap gap-x-5 gap-y-2">
        {step.next === 'twoStep' && (
          <button type="button" className="link" onClick={() => setRecovery(!recovery)}>
            {recovery ? 'Use the app instead' : 'Use a recovery code instead'}
          </button>
        )}
        <button type="button" className="link" onClick={() => onLeave(false)}>
          Back to sign-in
        </button>
      </div>
    </>
  );
}

/** The sample installation: accounts to enter with a click. */
function SampleAccounts() {
  const users = useQuery(demoUsersQuery);
  if (users.isPending) return <Skeleton label="sign-in options" rows={3} showOrbit />;
  if (users.isError)
    return <ErrorNotice error={users.error} subject="sign-in options" onRetry={() => void users.refetch()} />;
  if (!users.data) return null;
  return (
    <>
      {users.data.synthetic && (
        <div className="mb-3">
          <DemoBanner />
        </div>
      )}
      <DemoUsers users={users.data.users} synthetic={users.data.synthetic} />
    </>
  );
}

function DemoUsers({ users, synthetic }: { users: Schemas['DemoUser'][]; synthetic: boolean }) {
  const client = useQueryClient();
  const login = useMutation({
    mutationFn: (user: string) => unwrap(rootApi.POST('/auth/demo/login', { body: { user } })),
    onSuccess: (me) => client.setQueryData(SESSION_KEY, me),
  });
  const [params] = useSearchParams();
  const { pathname, hash } = useLocation();
  const navigate = useNavigate();
  const full = users.find((user) => user.user === FULL_ACCESS);
  /**
   * The demo's fuller site, so the first screen has something on it. An address that names a site is left alone, and so
   * is a site and a page that were chosen in the profile.
   */
  const signInFull = (user: Schemas['DemoUser']) => {
    const { startSite, startPage } = getAppearance();
    if (!params.has('site') && !startSite && user.sites.includes(DEMO_START_SITE)) {
      const next = new URLSearchParams({ ...Object.fromEntries(params), site: DEMO_START_SITE });
      void navigate(
        { pathname: pathname === '/' ? (startPage ?? '/') : pathname, search: next.toString(), hash },
        { replace: true },
      );
    }
    login.mutate(user.user);
  };
  const signingIn = ({ user }: Schemas['DemoUser']) => ({
    pending: login.isPending && login.variables === user,
    doing: 'Signing in…',
    disabled: login.isPending,
  });
  const others = users.filter((user) => user !== full);
  const row = (user: Schemas['DemoUser']) => (
    <li key={user.user} className="flex items-center justify-between gap-3 py-1">
      <p className="min-w-0 flex-1 leading-snug">
        <span className="font-semibold">{user.displayName}</span>{' '}
        <span className="block text-xs text-muted sm:inline-block">
          {user.roles.map(label).join(', ')} · {user.sites.join(', ')}
        </span>
      </p>
      {/* Quiet, and set against the right edge: eleven outlined buttons would be all a person sees. */}
      <ActionButton
        className="btn btn-quiet px-1 [&>span]:justify-items-end"
        aria-label={`Sign in as ${user.displayName}`}
        {...signingIn(user)}
        onClick={() => login.mutate(user.user)}
      >
        Sign in
      </ActionButton>
    </li>
  );
  return (
    <>
      {!synthetic && (
        <p className="mb-4 text-muted">
          The data here comes from connected systems. These accounts have no password, so keep this console on a private
          network.
        </p>
      )}
      {login.isError && (
        <div className="mb-3">
          <ErrorNotice error={login.error} subject="this demo user" />
        </div>
      )}
      {full && (
        <>
          <ActionButton
            aria-label={`Sign in as ${full.displayName}`}
            className="btn btn-primary front-wide"
            {...signingIn(full)}
            onClick={() => signInFull(full)}
          >
            Sign in with full access
          </ActionButton>
          <p className="mt-2 text-xs text-muted">
            {synthetic ? 'One account with every role in both sites.' : 'One account with every role.'}
          </p>
        </>
      )}
      {full ? (
        <section aria-labelledby="one-role" className="mt-6 border-t border-line pt-4">
          <h2 id="one-role" className="text-sm font-semibold text-muted">
            Or sign in as one role
          </h2>
          <ul className="mt-1 divide-y divide-line">{others.map(row)}</ul>
        </section>
      ) : (
        <ul aria-label="Accounts" className="divide-y divide-line">
          {others.map(row)}
        </ul>
      )}
    </>
  );
}
