import { useState } from 'react';
import { api, rootApi, unwrap, type Schemas } from '../api/client';
import { useSecretRequest } from '../api/mutations';
import { FrontPanel } from '../components/FrontPanel';
import { Form, NewPasswordFields, passwordProblem, Refusal, TextField } from '../components/forms';
import { TwoStepSetup, useFocusOnArrival } from '../components/twoStep';
import { ActionButton, PageTitle } from '../components/ui';

/** Made once per installation: the root administrator, and the first site when there is none. Then two-step is offered. */
export function Setup({
  needsSite,
  onBack,
  onDone,
}: {
  needsSite: boolean;
  /** Only where signing in is possible too. */
  onBack?: () => void;
  onDone: () => Promise<unknown>;
}) {
  /** Set once the account exists. The password is held only for as long as two-step is on offer, so it is asked once. */
  const [made, setMade] = useState<{ username: string; password: string }>();
  const setUp = useSecretRequest(
    (body: Schemas['SetUp']) => unwrap(rootApi.POST('/auth/setup', { body })),
    (_, { username, password }) => setMade({ username, password }),
  );
  return (
    <FrontPanel>
      {made ? (
        <OfferTwoStep {...made} onDone={onDone} />
      ) : (
        <>
          <PageTitle title="Set up COVE">
            Make the root administrator. This account can do everything in COVE.
          </PageTitle>
          <Form
            label="Set up COVE"
            submit="Set up COVE"
            kind="primary"
            pending={setUp.pending}
            doing="Setting up…"
            error={setUp.error}
            fields={{
              setup_code_wrong: 'code',
              invalid_username: 'username',
              invalid_name: 'displayName',
              weak_password: 'password',
              site_name_needed: 'siteName',
            }}
            onSubmit={(values) => {
              const wrong = passwordProblem(values);
              if (wrong) return wrong;
              setUp.send({
                code: values('code') ?? '',
                username: values('username') ?? '',
                displayName: values('displayName') ?? '',
                password: values('password') ?? '',
                ...(needsSite && { siteName: values('siteName') }),
              });
              return undefined;
            }}
          >
            <div className="w-full space-y-4 pb-1">
              <TextField
                name="code"
                text="Setup code"
                width="w-80"
                plain
                maxLength={64}
                required
                note={
                  <>
                    The installer printed it. <code className="font-mono">./cove setup-code</code> on the server makes a
                    new one.
                  </>
                }
              />
              <TextField
                name="displayName"
                text="Your name"
                width="w-80"
                autoComplete="name"
                maxLength={200}
                required
              />
              <TextField
                name="username"
                text="Username"
                width="w-80"
                autoComplete="username"
                plain
                maxLength={64}
                required
              />
              <NewPasswordFields />
              {needsSite && (
                <TextField
                  name="siteName"
                  text="Name of your first site"
                  width="w-80"
                  hint="Head office"
                  maxLength={200}
                  required
                  note="A site is one place or network, with its own records and roles."
                />
              )}
            </div>
          </Form>
          {onBack && (
            <button type="button" className="btn btn-quiet mt-3" onClick={onBack}>
              Back to sign-in
            </button>
          )}
        </>
      )}
    </FrontPanel>
  );
}

function OfferTwoStep({
  username,
  password,
  onDone,
}: {
  username: string;
  password: string;
  onDone: () => Promise<unknown>;
}) {
  const [start, setStart] = useState<Schemas['TwoStepStart']>();
  const [leaving, setLeaving] = useState(false);
  const place = useFocusOnArrival<HTMLDivElement>();
  const begin = useSecretRequest(() => unwrap(api.POST('/profile/two-step', { body: { password } })), setStart);
  const leave = () => {
    setLeaving(true);
    void onDone().finally(() => setLeaving(false));
  };
  if (start)
    return (
      <>
        <PageTitle title="Two-step sign-in" />
        <TwoStepSetup
          start={start}
          account={username}
          confirm={async (code) =>
            (await unwrap(api.POST('/profile/two-step/confirm', { body: { code } }))).recoveryCodes
          }
          onDone={leave}
          doneText="Open COVE"
        />
      </>
    );
  return (
    <div ref={place} tabIndex={-1} className="outline-none">
      <PageTitle title="COVE is set up">
        You are signed in as {username}. Two-step sign-in asks for a code from your phone as well as the password, so a
        stolen password is not enough. You can also add it later in your profile.
      </PageTitle>
      <div className="flex flex-wrap items-center gap-2">
        <ActionButton
          className="btn btn-primary"
          pending={begin.pending}
          disabled={leaving}
          doing="Starting…"
          onClick={() => begin.send(undefined)}
        >
          Add two-step now
        </ActionButton>
        <ActionButton pending={leaving} disabled={begin.pending} doing="Opening…" onClick={leave}>
          Later
        </ActionButton>
      </div>
      <div className="mt-3">
        <Refusal error={begin.error} />
      </div>
    </div>
  );
}
