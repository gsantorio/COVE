import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSecretRequest } from '../api/mutations';
import { profileQuery, SESSION_KEY } from '../api/queries';
import { QueryView } from '../components/data';
import { Form, NewPasswordFields, PasswordField, passwordProblem, TextField } from '../components/forms';
import { FormInPlace } from '../components/openForm';
import { Preferences } from '../components/preferences';
import { RecoveryCodes, TwoStepSetup } from '../components/twoStep';
import { Badge, Definition, PageTitle } from '../components/ui';
import { useAccount } from '../lib/account';
import { formatWhen, plural } from '../lib/format';

type S = Schemas;

export function Profile() {
  const account = useAccount();
  return (
    <>
      <PageTitle title="Profile" />
      <div className="max-w-2xl space-y-10">
        {account ? (
          <Account />
        ) : (
          <p className="text-muted">This is a sample account. Your choices stay in this browser.</p>
        )}
        <Section id="preferences" title="Preferences">
          <Preferences />
        </Section>
      </div>
    </>
  );
}

const Section = ({ id, title, children }: { id: string; title: string; children: ReactNode }) => (
  <section aria-labelledby={id} className="section">
    <h2 id={id}>{title}</h2>
    {children}
  </section>
);

function Account() {
  const query = useQuery(profileQuery);
  return (
    <QueryView query={query} subject="your account" showOrbit>
      {(profile) => (
        <>
          <Section id="you" title="You">
            <dl className="mb-4 grid grid-cols-2 gap-x-8 gap-y-2">
              {profile.account.username && <Definition term="Username">{profile.account.username}</Definition>}
              {profile.account.provider && (
                <Definition term="You sign in with">{profile.account.provider.name}</Definition>
              )}
              <Definition term="Last sign-in">{formatWhen(profile.lastSignInAt)}</Definition>
              {profile.account.provider && (
                <>
                  <Definition term="Name">{profile.displayName}</Definition>
                  <Definition term="E-mail">{profile.email ?? 'None'}</Definition>
                </>
              )}
            </dl>
            {profile.account.provider ? (
              <p className="text-muted">
                {profile.account.provider.name} keeps your name, e-mail address and password.
              </p>
            ) : (
              <NameForm profile={profile} />
            )}
          </Section>
          {!profile.account.provider && (
            <>
              <Password username={profile.account.username} />
              <TwoStep profile={profile} />
            </>
          )}
        </>
      )}
    </QueryView>
  );
}

function NameForm({ profile }: { profile: S['Profile'] }) {
  const client = useQueryClient();
  const save = useMutation({
    mutationFn: (body: S['ProfileChange']) => unwrap(api.PUT('/profile', { body })),
    onSuccess: (saved) => {
      client.setQueryData(profileQuery.queryKey, saved);
      // The name stands in the top bar too.
      client.setQueryData<S['Me'] | null>(SESSION_KEY, (me) => me && { ...me, displayName: saved.displayName });
      void client.invalidateQueries({ predicate: ({ queryKey }) => queryKey[0] === 'site' && queryKey[2] === 'me' });
    },
  });
  return (
    <>
      <Form
        label="Your name and e-mail"
        submit="Save"
        pending={save.isPending}
        doing="Saving…"
        error={save.error}
        fields={{ invalid_name: 'displayName', invalid_email: 'email' }}
        onSubmit={(values) => {
          save.mutate({ displayName: values('displayName') ?? '', email: values('email') ?? null });
          return undefined;
        }}
      >
        <TextField
          name="displayName"
          text="Name"
          width="w-72"
          autoComplete="name"
          defaultValue={profile.displayName}
          maxLength={200}
          required
        />
        <TextField
          name="email"
          text="E-mail"
          type="email"
          width="w-72"
          autoComplete="email"
          defaultValue={profile.email ?? undefined}
          maxLength={254}
        />
      </Form>
      <Said>{save.isSuccess && 'Saved.'}</Said>
    </>
  );
}

/** One line that is read out when it appears. */
const Said = ({ children }: { children: ReactNode }) => (
  <p role="status" className="mt-2 text-muted empty:hidden">
    {children}
  </p>
);

function Password({ username }: { username: string | null }) {
  const [changed, setChanged] = useState(0);
  const change = useSecretRequest(
    (body: S['PasswordChange']) => unwrap(api.POST('/profile/password', { body })),
    () => setChanged(changed + 1),
  );
  return (
    <Section id="password" title="Password">
      {/* Drawn afresh after a change: closed, and with nothing left in its fields. */}
      <FormInPlace key={changed} title="Change password">
        <Form
          label="Change password"
          submit="Change password"
          kind="primary"
          pending={change.pending}
          doing="Changing…"
          error={change.error}
          fields={{ password_wrong: 'present', weak_password: 'password' }}
          onSubmit={(values) => {
            const wrong = passwordProblem(values);
            if (wrong) return wrong;
            change.send({ present: values('present') ?? '', password: values('password') ?? '' });
            return undefined;
          }}
        >
          <div className="w-full space-y-4 pb-1">
            <PasswordField name="present" text="Your password now" />
            <NewPasswordFields text="New password" username={username} />
          </div>
        </Form>
      </FormInPlace>
      <Said>{changed > 0 && 'Password changed. You are signed out everywhere else.'}</Said>
    </Section>
  );
}

type Secret = { kind: 'setup'; start: S['TwoStepStart'] } | { kind: 'codes'; codes: string[] };

function TwoStep({ profile }: { profile: S['Profile'] }) {
  const client = useQueryClient();
  const { on, required, recoveryCodesLeft } = profile.twoStep;
  /** What was shown once. It lives here, not with what is read from the server, and goes when it is put away. */
  const [secret, setSecret] = useState<Secret>();
  const account = profile.account.username ?? '';
  const done = () => {
    setSecret(undefined);
    void client.invalidateQueries({ queryKey: profileQuery.queryKey });
  };
  return (
    <Section id="two-step" title="Two-step sign-in">
      {secret?.kind === 'codes' ? (
        <RecoveryCodes codes={secret.codes} account={account} onDone={done} />
      ) : secret ? (
        <TwoStepSetup
          start={secret.start}
          account={account}
          confirm={async (code) =>
            (await unwrap(api.POST('/profile/two-step/confirm', { body: { code } }))).recoveryCodes
          }
          onDone={done}
        />
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
            {on ? <Badge tone="good">On</Badge> : <Badge>Off</Badge>}
            <span className="text-muted">
              {on
                ? `${plural(recoveryCodesLeft, 'recovery code')} left.${required ? ' Your administrator requires two-step, so it stays on.' : ''}`
                : 'A code from your phone as well as your password, so a stolen password is not enough.'}
            </span>
          </div>
          {on ? (
            <div className="flex flex-wrap items-start gap-2">
              <WithPassword
                key="codes"
                title="New recovery codes"
                text="The old codes stop working."
                submit="Make new codes"
                username={account}
                run={(body) => unwrap(api.POST('/profile/two-step/recovery-codes', { body }))}
                onDone={({ recoveryCodes }) => setSecret({ kind: 'codes', codes: recoveryCodes })}
              />
              {!required && (
                <WithPassword
                  key="off"
                  title="Switch off two-step"
                  submit="Switch off"
                  removes
                  username={account}
                  run={(body) => unwrap(api.POST('/profile/two-step/off', { body }))}
                  onDone={done}
                />
              )}
            </div>
          ) : (
            <WithPassword
              key="on"
              title="Set up two-step"
              submit="Go on"
              username={account}
              run={(body) => unwrap(api.POST('/profile/two-step', { body }))}
              onDone={(start) => setSecret({ kind: 'setup', start })}
            />
          )}
        </div>
      )}
    </Section>
  );
}

/** A change to two-step asks for the password first, so an open console on a desk is not enough. */
function WithPassword<Result>({
  title,
  text,
  submit,
  removes = false,
  username,
  run,
  onDone,
}: {
  title: string;
  text?: string;
  submit: string;
  removes?: boolean;
  username: string;
  run: (body: S['PasswordConfirmation']) => Promise<Result>;
  onDone: (result: Result) => void;
}) {
  const request = useSecretRequest(run, onDone);
  return (
    <FormInPlace title={title}>
      {text && <p className="text-muted">{text}</p>}
      <Form
        label={title}
        submit={submit}
        kind={removes ? 'danger' : 'primary'}
        pending={request.pending}
        error={request.error}
        fields={{ password_wrong: 'password' }}
        onSubmit={(values) => {
          request.send({ password: values('password') ?? '' });
          return undefined;
        }}
      >
        <input type="text" className="hidden" autoComplete="username" value={username} readOnly />
        <PasswordField name="password" text="Your password" />
      </Form>
    </FormInPlace>
  );
}
