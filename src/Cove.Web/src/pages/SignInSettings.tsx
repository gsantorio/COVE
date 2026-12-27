import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useInstanceMutation, useSecretRequest } from '../api/mutations';
import {
  instanceEventsQuery,
  instanceSitesQuery,
  mappingsQuery,
  providersQuery,
  signInPolicyQuery,
} from '../api/queries';
import { InstanceGate } from '../components/access';
import { QueryView } from '../components/data';
import {
  CheckField,
  ConfirmButton,
  explained,
  Form,
  Refusal,
  SecretField,
  SelectField,
  TextField,
  type Values,
} from '../components/forms';
import { EntitlementFields, entitlementsFrom, entitlementText, ROLES } from '../components/grants';
import { CopyButton } from '../components/howTo';
import { FormInPlace, FormPanel } from '../components/openForm';
import { SidePanel } from '../components/SidePanel';
import { ActionButton, Badge, Definition, ErrorNotice, LoadMore, Notice, PageTitle, Skeleton } from '../components/ui';
import { actionText, detailText, targetText } from '../lib/audit';
import { formatUtc, label, plural } from '../lib/format';
import { useScopedLink, useUrlState } from '../lib/scope';

type S = Schemas;
type Provider = S['Provider'];
type Preset = S['ProviderPreset'];

export const SignInSettings = () => (
  <InstanceGate title="Sign-in">
    <SignInPage />
  </InstanceGate>
);

function SignInPage() {
  const query = useQuery(providersQuery);
  const [params, patch] = useUrlState();
  const open = params.get('provider');
  return (
    <>
      <PageTitle title="Sign-in">How people sign in.</PageTitle>
      <QueryView query={query} subject="the sign-in settings" showOrbit>
        {({ items, presets }) => {
          const provider = items.find(({ code }) => code === open);
          return (
            <div className="max-w-4xl space-y-10">
              <section aria-labelledby="providers" className="section">
                <h2 id="providers">Sign-in providers</h2>
                <p className="mb-3 max-w-[var(--cove-measure)] text-muted">
                  Your organization’s own sign-in service, over OpenID Connect. Each provider is a button on the sign-in
                  page.
                </p>
                {items.length > 0 && (
                  <ul className="panel mb-4 divide-y divide-line">
                    {items.map((item) => (
                      <ProviderRow key={item.code} provider={item} onOpen={() => patch({ provider: item.code })} />
                    ))}
                  </ul>
                )}
                <AddProvider items={items} presets={presets} onAdded={(code) => patch({ provider: code })} />
              </section>
              <Policy providers={items} />
              <section aria-labelledby="activity" className="section">
                <h2 id="activity">Activity</h2>
                <FormPanel title="See sign-ins and changes">
                  <Activity />
                </FormPanel>
              </section>
              {provider && (
                <SidePanel
                  title={provider.name}
                  returnFocusSelector={`#provider-${CSS.escape(provider.code)}`}
                  onClose={() => patch({ provider: undefined })}
                >
                  <ProviderDetail
                    key={provider.code}
                    provider={provider}
                    preset={presets.find(({ code }) => code === provider.preset)}
                    onRemoved={() => patch({ provider: undefined })}
                  />
                </SidePanel>
              )}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}

const OnOff = ({ on }: { on: boolean }) => (on ? <Badge tone="good">On</Badge> : <Badge>Switched off</Badge>);

function ProviderRow({ provider, onOpen }: { provider: Provider; onOpen: () => void }) {
  return (
    <li className="flex flex-wrap items-center justify-between gap-x-6 gap-y-1 px-4 py-3">
      <div className="min-w-0 flex-1 basis-60">
        <button
          type="button"
          id={`provider-${provider.code}`}
          className="link text-left font-medium"
          aria-haspopup="dialog"
          onClick={onOpen}
        >
          {provider.name}
        </button>
        <p className="font-mono text-xs [overflow-wrap:anywhere] text-muted">{provider.issuer}</p>
      </div>
      <span className="text-muted">
        {provider.accounts === 1 ? '1 person' : `${provider.accounts} people`},{' '}
        {plural(provider.mappings, 'group mapping')}
      </span>
      <OnOff on={provider.enabled} />
    </li>
  );
}

/* --- Adding and changing a provider ------------------------------------------------------------------------------- */

/** The server builds the address from the public address of COVE. A provider that is there shows what that is. */
const redirectBase = (items: Provider[]) =>
  (items[0]?.redirectAddress ?? `${window.location.origin}/auth/callback`).replace(/\/auth\/callback.*$/, '');

/** "entra", or "entra-2" when that is taken. */
function freeCode(preset: string, items: Provider[]) {
  const base = preset === 'other' ? 'sso' : preset;
  const taken = (code: string) => items.some((item) => item.code === code);
  if (!taken(base)) return base;
  let number = 2;
  while (taken(`${base}-${number}`)) number += 1;
  return `${base}-${number}`;
}

function AddProvider({
  items,
  presets,
  onAdded,
}: {
  items: Provider[];
  presets: Preset[];
  onAdded: (code: string) => void;
}) {
  const [chosen, setChosen] = useState<Preset>();
  return (
    <FormPanel title="Add a provider" next onOpen={() => setChosen(undefined)}>
      {(close) => (
        <>
          <label className="block">
            <span className="field-label">Which one do you use?</span>
            <select
              className="field"
              value={chosen?.code ?? ''}
              onChange={(event) => setChosen(presets.find(({ code }) => code === event.target.value))}
            >
              <option value="" disabled>
                Choose one
              </option>
              {presets.map(({ code, name }) => (
                <option key={code} value={code}>
                  {name}
                </option>
              ))}
            </select>
          </label>
          {chosen && (
            <NewProvider
              key={chosen.code}
              preset={chosen}
              items={items}
              onAdded={(code) => {
                close();
                onAdded(code);
              }}
            />
          )}
        </>
      )}
    </FormPanel>
  );
}

function NewProvider({
  preset,
  items,
  onAdded,
}: {
  preset: Preset;
  items: Provider[];
  onAdded: (code: string) => void;
}) {
  const client = useQueryClient();
  const [code, setCode] = useState(() => freeCode(preset.code, items));
  const create = useSecretRequest(
    (body: S['ProviderCreate']) => unwrap(api.POST('/instance/providers', { body })),
    async (added) => {
      await client.invalidateQueries({ queryKey: providersQuery.queryKey });
      onAdded(added.code);
    },
  );
  return (
    <>
      <Register name={preset.name} steps={preset.register} address={`${redirectBase(items)}/auth/callback/${code}`} />
      <Form
        label="Add a provider"
        submit="Add provider"
        kind="primary"
        pending={create.pending}
        doing="Adding…"
        error={create.error}
        fields={FIELDS}
        onSubmit={(values) => {
          create.send({
            code,
            ...settingsFrom(values, preset.code),
            ...(values('clientSecret') && { clientSecret: values('clientSecret') }),
          });
          return undefined;
        }}
      >
        <SettingsFields
          preset={preset}
          given={{
            ...preset,
            name: preset.code === 'other' ? '' : preset.name,
            issuer: '',
            clientId: '',
            hostedDomain: null,
            enabled: true,
          }}
          code={
            <label className="block">
              <span className="field-label">Short name, the end of the redirect address</span>
              <input
                className="field w-56"
                name="code"
                value={code}
                required
                maxLength={32}
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                onChange={(event) => setCode(event.target.value.toLowerCase().replaceAll(/[^a-z0-9-]/g, ''))}
              />
              <span className="mt-1 block text-xs text-muted">You cannot change it later.</span>
            </label>
          }
        />
      </Form>
    </>
  );
}

const FIELDS = {
  invalid_name: 'name',
  invalid_issuer: 'issuer',
  invalid_client: 'clientId',
  secret_needed: 'clientSecret',
  invalid_domain: 'hostedDomain',
};

/** Why only root closes a way in that another administrator needs, and nobody but root their own. */
const PROVIDER_REFUSALS = {
  root_needed:
    'Another instance administrator signs in through this provider. Only the root administrator can switch it off, remove it, or change its address, client, scopes or allowed domain.',
  own_account: 'You sign in through this provider yourself, so this would lock you out. Ask the root administrator.',
};
const POLICY_REFUSALS = {
  root_needed:
    'Another instance administrator signs in with a password. Only the root administrator can switch this off.',
  own_account: 'You sign in with a password yourself, so this would lock you out. Ask the root administrator.',
};

/** What to do at the provider, before the form asks for what comes out of it. */
function Register({ name, steps, address }: { name: string; steps: string[]; address: string }) {
  return (
    <section aria-label={`At ${name}`} className="panel space-y-3 px-4 py-3">
      <p className="font-semibold">First, at {name}</p>
      <ol className="list-decimal space-y-1 pl-5 text-muted">
        {steps.map((step) => (
          <li key={step}>{step}</li>
        ))}
      </ol>
      <RedirectAddress address={address} />
    </section>
  );
}

const RedirectAddress = ({ address }: { address: string }) => (
  <div>
    <p className="field-label">Redirect address to register</p>
    <div className="flex flex-wrap items-center gap-3">
      <code className="font-mono [overflow-wrap:anywhere]">{address}</code>
      <CopyButton text={address}>Copy</CopyButton>
    </div>
  </div>
);

type Settings = Pick<
  Provider,
  'name' | 'issuer' | 'clientId' | 'scopes' | 'groupsClaim' | 'nameClaim' | 'emailClaim' | 'hostedDomain' | 'enabled'
>;

/** The settings of a provider. The names of its claims come from the preset, and few people ever change them. */
function SettingsFields({
  preset,
  given,
  secretSet = false,
  code,
}: {
  preset?: Preset;
  given: Settings;
  secretSet?: boolean;
  code?: ReactNode;
}) {
  const domain = (
    <TextField
      name="hostedDomain"
      text="Allowed domain"
      plain
      hint="example.com"
      defaultValue={given.hostedDomain ?? undefined}
      maxLength={253}
      note={
        preset?.asksHostedDomain
          ? 'Only people from this domain get in. If empty, every account of the provider gets in.'
          : 'Only people from this domain get in.'
      }
    />
  );
  return (
    <div className="w-full space-y-4 pb-1">
      <TextField
        name="name"
        text="Name on the button"
        width="w-80"
        defaultValue={given.name}
        maxLength={60}
        required
        note="The button reads “Sign in with” and then this."
      />
      <TextField
        name="issuer"
        text="Address of the provider (issuer)"
        width="w-full sm:w-[30rem]"
        plain
        hint={preset?.issuerHint}
        defaultValue={given.issuer}
        required
      />
      <TextField
        name="clientId"
        text="Client ID"
        width="w-full sm:w-[30rem]"
        plain
        defaultValue={given.clientId}
        maxLength={256}
        required
      />
      <SecretField
        name="clientSecret"
        text={secretSet ? 'Client secret (saved)' : 'Client secret'}
        hint={secretSet ? 'Empty keeps it' : 'Paste the secret'}
      />
      <p className="text-muted">The secret is stored encrypted and never shown again.</p>
      {preset?.asksHostedDomain && domain}
      <CheckField name="enabled" checked={given.enabled}>
        Show it on the sign-in page
      </CheckField>
      <details>
        <summary>More settings</summary>
        <div className="space-y-4 pt-2 pl-1">
          {code}
          <TextField
            name="groupsClaim"
            text="Claim that holds the groups"
            plain
            defaultValue={given.groupsClaim ?? undefined}
            maxLength={200}
            note="Leave empty when the provider sends no groups."
          />
          <TextField
            name="nameClaim"
            text="Claim that holds the name"
            plain
            defaultValue={given.nameClaim}
            maxLength={200}
            required
          />
          <TextField
            name="emailClaim"
            text="Claim that holds the e-mail address"
            plain
            defaultValue={given.emailClaim}
            maxLength={200}
            required
          />
          <TextField
            name="scopes"
            text="Scopes to ask for"
            width="w-80"
            plain
            defaultValue={given.scopes.join(' ')}
            required
            note="Put a space between them."
          />
          {!preset?.asksHostedDomain && domain}
        </div>
      </details>
    </div>
  );
}

const settingsFrom = (values: Values, preset: S['ProviderPresetCode']): S['ProviderChange'] => ({
  preset,
  name: values('name') ?? '',
  issuer: values('issuer') ?? '',
  clientId: values('clientId') ?? '',
  scopes: (values('scopes') ?? 'openid').split(/[\s,]+/),
  groupsClaim: values('groupsClaim') ?? null,
  nameClaim: values('nameClaim') ?? '',
  emailClaim: values('emailClaim') ?? '',
  hostedDomain: values('hostedDomain') ?? null,
  enabled: values('enabled') !== undefined,
});

/* --- One provider ------------------------------------------------------------------------------------------------- */

function ProviderDetail({
  provider,
  preset,
  onRemoved,
}: {
  provider: Provider;
  preset?: Preset;
  onRemoved: () => void;
}) {
  const client = useQueryClient();
  const path = { code: provider.code };
  const put = (body: S['ProviderChange']) =>
    explained(unwrap(api.PUT('/instance/providers/{code}', { params: { path }, body })), PROVIDER_REFUSALS);
  const again = () => void client.invalidateQueries({ queryKey: ['instance'] });
  const save = useSecretRequest(put, again);
  // Apart from the form's request: the form is closed while this one is pressed, so its refusal is shown below.
  const toggle = useSecretRequest(put, again);
  const test = useInstanceMutation(() => unwrap(api.POST('/instance/providers/{code}/test', { params: { path } })));
  const remove = useSecretRequest(
    () => explained(unwrap(api.DELETE('/instance/providers/{code}', { params: { path } })), PROVIDER_REFUSALS),
    () => {
      onRemoved();
      void client.invalidateQueries({ queryKey: ['instance'] });
    },
  );
  const busy = save.pending || toggle.pending || test.isPending || remove.pending;
  const { name, issuer, clientId, scopes, groupsClaim, nameClaim, emailClaim, hostedDomain, enabled } = provider;
  const settings = { name, issuer, clientId, scopes, groupsClaim, nameClaim, emailClaim, hostedDomain, enabled };
  const people = provider.accounts === 1 ? '1 person' : `${provider.accounts} people`;
  return (
    <div className="space-y-8">
      <div className="space-y-4">
        <OnOff on={enabled} />
        <dl className="grid gap-x-8 gap-y-3 sm:grid-cols-2">
          <Definition term="Address">{issuer}</Definition>
          <Definition term="Client ID">{clientId}</Definition>
          {hostedDomain && <Definition term="Allowed domain">{hostedDomain}</Definition>}
          <Definition term="Client secret">{provider.secretSet ? 'Saved' : 'None'}</Definition>
          <Definition term="Signed in through it so far">{people}</Definition>
        </dl>
        <RedirectAddress address={provider.redirectAddress} />
        <ActionButton pending={test.isPending} doing="Testing…" disabled={busy} onClick={() => test.mutate(undefined)}>
          Test
        </ActionButton>
        <div role="status">{test.data && <TestResult result={test.data} />}</div>
        <Refusal error={test.error} />
      </div>
      <Mappings provider={provider} />
      <section aria-labelledby="provider-settings" className="space-y-3">
        <h3 id="provider-settings">Settings</h3>
        {provider.fromSettings ? (
          <p className="max-w-[var(--cove-measure)] text-muted">
            This provider is in the server’s settings file. Whoever runs the server changes it there.
          </p>
        ) : (
          <div className="flex flex-wrap items-start gap-2">
            {/* Drawn afresh once saved: closed, and the secret gone from its field. */}
            <FormInPlace key={`${provider.changedAt} ${JSON.stringify(settings)}`} title="Change settings">
              <Form
                label="Change settings"
                submit="Save"
                kind="primary"
                pending={busy}
                doing="Saving…"
                error={save.error}
                fields={FIELDS}
                onSubmit={(values) => {
                  test.reset();
                  save.send({
                    ...settingsFrom(values, provider.preset),
                    // Nothing typed: the server keeps the one it has.
                    ...(values('clientSecret') && { clientSecret: values('clientSecret') }),
                  });
                  return undefined;
                }}
              >
                <SettingsFields preset={preset} given={settings} secretSet={provider.secretSet} />
              </Form>
            </FormInPlace>
            <ConfirmButton
              text={enabled ? 'Switch off' : 'Switch on'}
              question={
                enabled
                  ? `This ${provider.accounts > 0 ? `signs out ${people} and ` : ''}ends sign-in through this provider.`
                  : 'Show it on the sign-in page?'
              }
              pending={busy}
              doing="Saving…"
              onConfirm={() => toggle.send({ preset: provider.preset, ...settings, enabled: !enabled })}
            />
            <ConfirmButton
              text="Remove"
              question={`Remove it with its group mappings and the accounts of ${people}? This cannot be undone.`}
              pending={busy}
              doing="Removing…"
              removes
              onConfirm={() => remove.send(undefined)}
            />
          </div>
        )}
        <Refusal error={toggle.error ?? remove.error} />
      </section>
    </div>
  );
}

const CHECK: Record<S['ProviderTest']['checks'][number]['result'], ReactNode> = {
  ok: <Badge tone="good">Right</Badge>,
  failed: <Badge tone="warn">Wrong</Badge>,
  note: <Badge>Note</Badge>,
};

const TestResult = ({ result }: { result: S['ProviderTest'] }) => (
  <Notice
    title={result.ok ? 'This provider can be used' : 'It does not work yet'}
    tone={result.ok ? 'neutral' : 'warn'}
  >
    <ul className="mt-1 space-y-1.5">
      {result.checks.map(({ result: outcome, message }) => (
        <li key={message} className="flex items-baseline gap-3">
          <span className="w-16 shrink-0">{CHECK[outcome]}</span>
          <span>{message}</span>
        </li>
      ))}
    </ul>
  </Notice>
);

/* --- Groups ------------------------------------------------------------------------------------------------------- */

/** Which groups of the provider give which role. Worked out again whenever someone signs in. */
function Mappings({ provider }: { provider: Provider }) {
  const scoped = useScopedLink();
  const query = useQuery(mappingsQuery(provider.code));
  const remove = useInstanceMutation((id: string) =>
    unwrap(api.DELETE('/instance/providers/{code}/mappings/{id}', { params: { path: { code: provider.code, id } } })),
  );
  return (
    <section aria-labelledby="mappings" className="space-y-3">
      <h3 id="mappings">Groups and roles</h3>
      {provider.groupsClaim ? (
        <p className="max-w-[var(--cove-measure)] text-muted">
          People in a group get its role each time they sign in, and lose it when they leave the group.
        </p>
      ) : (
        <p className="max-w-[var(--cove-measure)] text-muted">
          This provider sends no groups. Give each person their roles under{' '}
          <Link className="link" to={scoped('/accounts')}>
            Accounts
          </Link>
          .
        </p>
      )}
      <QueryView query={query} subject="the group mappings">
        {({ items }) =>
          items.length === 0 ? (
            provider.groupsClaim && <p>No group has a role yet.</p>
          ) : (
            <ul className="panel divide-y divide-line">
              {items.map((mapping) => {
                const more = entitlementText(mapping.entitlements);
                const name = mapping.displayName ?? mapping.group;
                return (
                  <li
                    key={mapping.id}
                    className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-2.5"
                  >
                    <div className="min-w-0 flex-1 basis-60 [overflow-wrap:anywhere]">
                      <p className="font-medium">{name}</p>
                      {mapping.displayName && <p className="font-mono text-xs text-muted">{mapping.group}</p>}
                      <p>
                        {label(mapping.role)} in {mapping.site.name}
                      </p>
                      {more && <p className="text-muted">May also: {more}</p>}
                    </div>
                    <ConfirmButton
                      text="Remove"
                      question={`Take this role from ${name}?`}
                      pending={remove.isPending}
                      doing="Removing…"
                      removes
                      onConfirm={() => remove.mutate(mapping.id)}
                    />
                  </li>
                );
              })}
            </ul>
          )
        }
      </QueryView>
      <Refusal error={remove.error} />
      {provider.groupsClaim && <AddMapping provider={provider} />}
    </section>
  );
}

function AddMapping({ provider }: { provider: Provider }) {
  const sites = useQuery(instanceSitesQuery);
  const add = useInstanceMutation((body: S['GroupMappingCreate']) =>
    unwrap(api.POST('/instance/providers/{code}/mappings', { params: { path: { code: provider.code } }, body })),
  );
  return (
    // Drawn afresh once a mapping is there, so the next one starts empty.
    <FormInPlace key={provider.mappings} title="Give a group a role" onOpen={add.reset}>
      <QueryView query={sites} subject="the sites">
        {({ items }) => (
          <Form
            label="Give a group a role"
            submit="Give the role"
            kind="primary"
            pending={add.isPending}
            doing="Saving…"
            error={add.error}
            fields={{ invalid_group: 'group', mapping_exists: 'group', invalid_name: 'displayName' }}
            onSubmit={(values) => {
              add.mutate({
                group: values('group') ?? '',
                displayName: values('displayName') ?? null,
                site: values('site') ?? '',
                role: values('role') ?? '',
                entitlements: entitlementsFrom(values),
              });
              return undefined;
            }}
          >
            <TextField
              name="group"
              text="Group, as the provider sends it"
              width="w-80"
              plain
              maxLength={256}
              required
              note={
                provider.preset === 'entra' ? 'Entra ID sends the object ID of the group, not its name.' : undefined
              }
            />
            <TextField name="displayName" text="Name for people" maxLength={200} />
            <SelectField
              name="site"
              text="Site"
              required
              empty={items.length > 1 ? 'Choose one' : undefined}
              options={items.map(({ code, name }) => ({ value: code, text: name }))}
            />
            <SelectField
              name="role"
              text="Role"
              required
              empty="Choose one"
              options={ROLES.map((role) => ({ value: role, text: label(role) }))}
            />
            <EntitlementFields />
          </Form>
        )}
      </QueryView>
    </FormInPlace>
  );
}

/* --- The policy --------------------------------------------------------------------------------------------------- */

/** The rules for accounts with a password. Each change is asked twice, because each can keep people out. */
function Policy({ providers }: { providers: Provider[] }) {
  const query = useQuery(signInPolicyQuery);
  const save = useInstanceMutation((body: S['SignInPolicy']) =>
    explained(unwrap(api.PUT('/instance/sign-in-policy', { body })), POLICY_REFUSALS),
  );
  const anyProvider = providers.some(({ enabled }) => enabled);
  return (
    <section aria-labelledby="passwords" className="section">
      <h2 id="passwords">Passwords</h2>
      <QueryView query={query} subject="the rules for passwords">
        {(policy) => (
          <ul className="panel divide-y divide-line">
            <Rule
              title="Sign in with a username and a password"
              on={policy.passwordSignIn}
              text={
                policy.passwordSignIn
                  ? 'Everyone with a password account can.'
                  : 'Only the root administrator can, so that nobody is ever locked out for good.'
              }
              question={
                policy.passwordSignIn
                  ? `This signs out everyone else with a password, and they cannot come back.${anyProvider ? '' : ' No provider is switched on, so only root could sign in at all.'}`
                  : 'People with a password account can sign in again.'
              }
              pending={save.isPending}
              onConfirm={() => save.mutate({ ...policy, passwordSignIn: !policy.passwordSignIn })}
            />
            <Rule
              title="Two-step for everyone with a password"
              on={policy.requireTwoStep}
              text={
                policy.requireTwoStep
                  ? 'Anyone without it sets it up at their next sign-in.'
                  : 'Each person chooses in their profile.'
              }
              question={
                policy.requireTwoStep
                  ? 'People may then switch two-step off.'
                  : 'Everyone needs an authenticator app at their next sign-in. Tell them first.'
              }
              pending={save.isPending}
              onConfirm={() => save.mutate({ ...policy, requireTwoStep: !policy.requireTwoStep })}
            />
          </ul>
        )}
      </QueryView>
      <div className="mt-3">
        <Refusal error={save.error} />
      </div>
    </section>
  );
}

const Rule = ({
  title,
  on,
  text,
  question,
  pending,
  onConfirm,
}: {
  title: string;
  on: boolean;
  text: string;
  question: string;
  pending: boolean;
  onConfirm: () => void;
}) => (
  <li className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-3">
    <div className="min-w-0 flex-1 basis-60">
      <p className="font-medium">
        {title}: {on ? 'on' : 'off'}
      </p>
      <p className="text-muted">{text}</p>
    </div>
    <ConfirmButton
      text={on ? 'Switch off' : 'Switch on'}
      question={question}
      pending={pending}
      doing="Saving…"
      onConfirm={onConfirm}
    />
  </li>
);

/* --- What happened ------------------------------------------------------------------------------------------------ */

/** Sign-ins and changes that belong to no site, so no site's audit trail has them. */
function Activity() {
  const query = useInfiniteQuery(instanceEventsQuery);
  if (query.isPending) return <Skeleton label="what happened" showOrbit />;
  if (query.isError)
    return <ErrorNotice error={query.error} subject="what happened" onRetry={() => void query.refetch()} />;
  const rows = query.data.pages.flatMap(({ items }) => items);
  if (rows.length === 0) return <Notice title="Nothing recorded yet" />;
  return (
    <>
      <p className="text-muted">
        Sign-ins, accounts, providers and password rules, newest first. Roles are in each site’s audit trail.
      </p>
      <ul className="divide-y divide-line">
        {rows.map((event) => {
          const target = targetText(event);
          const details = event.details.map(detailText).join(', ');
          return (
            <li key={event.id} className="py-2.5 [overflow-wrap:anywhere]">
              <p>
                <span className="font-medium">{event.actorName}</span>: {actionText(event.action)}
              </p>
              <p className="text-xs text-muted">{[formatUtc(event.at), target, details].filter(Boolean).join(' · ')}</p>
            </li>
          );
        })}
      </ul>
      <LoadMore query={query} />
    </>
  );
}
