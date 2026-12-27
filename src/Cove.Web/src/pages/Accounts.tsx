import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useInstanceMutation, useSecretRequest } from '../api/mutations';
import { instanceAccountQuery, instanceAccountsQuery, instanceSitesQuery, type AccountFilter } from '../api/queries';
import { InstanceGate } from '../components/access';
import { DataTable, QueryView, type Column } from '../components/data';
import { CheckField, ConfirmButton, Form, Refusal, TextField, UrlFilters } from '../components/forms';
import { EntitlementFields, entitlementsFrom, entitlementText, RoleFields, rolesFrom } from '../components/grants';
import { CopyButton } from '../components/howTo';
import { FormInPlace, FormPanel } from '../components/openForm';
import { SidePanel } from '../components/SidePanel';
import { SitesPanel } from '../components/sites';
import { useFocusOnArrival } from '../components/twoStep';
import { ActionButton, Badge, Definition, ErrorNotice, LoadMore, Notice, PageTitle, Skeleton } from '../components/ui';
import { useAccount } from '../lib/account';
import { formatWhen, label, plural, whenHeading } from '../lib/format';
import { useScopedLink, useUrlState } from '../lib/scope';

type S = Schemas;
type Account = S['InstanceAccount'];

export const Accounts = () => (
  <InstanceGate title="Accounts">
    <AccountsPage />
  </InstanceGate>
);

const KINDS = [
  { value: 'local', text: 'A password' },
  { value: 'external', text: 'A provider' },
];
const STATES = [
  { value: 'active', text: 'Active' },
  { value: 'disabled', text: 'Switched off' },
];

/** What an account is beyond its roles in the sites. */
const rank = (account: Pick<Account, 'root' | 'instanceAdministrator'>) =>
  account.root ? 'Root administrator' : account.instanceAdministrator ? 'Instance administrator' : undefined;

/** What stands in the way of signing in, or that nothing does. */
function State({ account }: { account: Account }) {
  if (account.disabled) return <Badge>Switched off</Badge>;
  if (account.waitingUntil) return <Badge tone="warn">Waiting after failed sign-ins</Badge>;
  if (account.temporaryPassword) return <Badge>Temporary password</Badge>;
  return 'Active';
}

const twoStepText = (account: Account) =>
  account.kind === 'external' ? 'Up to the provider' : account.twoStep ? 'On' : 'Off';

/** The roles over all sites in a line or two. Which site has which is in the opened account. */
function RolesInShort({ account }: { account: Account }) {
  const { sites, own, fromGroups } = account.roleSummary;
  const roles = [...new Set([...own, ...fromGroups])].map(label);
  if (account.root) return 'Root administrator';
  const through = fromGroups.length === 0 ? '' : own.length === 0 ? ', through a group' : ', partly through a group';
  return (
    <>
      {account.instanceAdministrator && <div>Instance administrator</div>}
      {roles.length > 0 ? (
        <>
          {roles.length > 3 ? `${roles.slice(0, 2).join(', ')} and ${roles.length - 2} more` : roles.join(', ')}
          <div className="text-xs text-muted">
            In {plural(sites, 'site')}
            {through}
          </div>
        </>
      ) : (
        !account.instanceAdministrator && 'None'
      )}
    </>
  );
}

function AccountsPage() {
  const [params, patch] = useUrlState();
  const [kind, status] = [params.get('kind'), params.get('status')];
  const filter: AccountFilter = {
    search: params.get('search') || undefined,
    kind: kind === 'local' || kind === 'external' ? kind : undefined,
    status: status === 'active' || status === 'disabled' ? status : undefined,
  };
  const query = useInfiniteQuery(instanceAccountsQuery(filter));
  const rows = query.data?.pages.flatMap(({ items }) => items) ?? [];
  const total = query.data?.pages[0]?.total ?? 0;
  const filtered = Object.values(filter).some(Boolean);
  const open = params.get('account');
  const columns: Column<Account>[] = [
    {
      header: 'Account',
      kind: 'wrap',
      cell: (row) => (
        <>
          <button
            type="button"
            id={`account-${row.id}`}
            className="link text-left font-medium"
            aria-haspopup="dialog"
            onClick={() => patch({ account: row.id })}
          >
            {row.displayName}
          </button>
          <div className="text-xs text-muted lg:min-w-44">{row.username ?? row.email ?? row.subject}</div>
        </>
      ),
    },
    { header: 'Signs in with', cell: (row) => row.provider?.name ?? 'Password' },
    { header: 'Roles', cell: (row) => <RolesInShort account={row} /> },
    { header: 'Two-step', cell: twoStepText },
    {
      header: whenHeading('Last sign-in'),
      kind: 'tight',
      cell: (row) => (row.lastSignInAt ? formatWhen(row.lastSignInAt) : 'Never'),
    },
    { header: 'State', cell: (row) => <State account={row} /> },
  ];
  return (
    <>
      <PageTitle
        title="Accounts"
        aside={
          <div className="flex flex-wrap gap-2">
            <SitesPanel />
            <AddAccount onOpen={(id) => patch({ account: id })} />
          </div>
        }
      >
        Everyone who can sign in. People from a sign-in provider appear when they first sign in.
      </PageTitle>
      <UrlFilters
        search={{ name: 'search', text: 'Name, username or e-mail' }}
        selects={[
          { name: 'kind', text: 'Signs in with', options: KINDS },
          { name: 'status', text: 'State', options: STATES },
        ]}
      />
      {query.isPending ? (
        <Skeleton label="accounts" rows={6} showOrbit />
      ) : query.isError && rows.length === 0 ? (
        <ErrorNotice error={query.error} subject="accounts" onRetry={() => void query.refetch()} />
      ) : rows.length === 0 ? (
        <Notice title={filtered ? 'No accounts match' : 'No accounts yet'}>
          {filtered ? 'Clear or change a filter to see others.' : 'Add the first one.'}
        </Notice>
      ) : (
        <>
          <p className="mb-2 text-muted">
            {rows.length < total ? `${rows.length} of ${plural(total, 'account')}` : plural(total, 'account')}
          </p>
          <DataTable
            name="Accounts table"
            columns={columns}
            rows={rows}
            rowKey={(row) => row.id}
            busy={query.isPlaceholderData}
          />
          <LoadMore query={query} />
        </>
      )}
      {open && <AccountPanel key={open} id={open} onClose={() => patch({ account: undefined })} />}
    </>
  );
}

/** A password that COVE made, shown here and never again. */
function TemporaryPassword({ password, name, children }: { password: string; name: string; children?: ReactNode }) {
  const place = useFocusOnArrival<HTMLElement>();
  return (
    <section
      ref={place}
      aria-label="Temporary password"
      tabIndex={-1}
      className="panel space-y-3 px-4 py-3 outline-none"
    >
      <p className="font-semibold">Temporary password for {name}</p>
      <div className="flex flex-wrap items-center gap-3">
        <code className="font-mono text-lg break-all">{password}</code>
        <CopyButton text={password}>Copy</CopyButton>
      </div>
      <p className="max-w-[var(--cove-measure)] text-muted">
        Shown only now. Give it to them in a safe way. It works for 7 days, and they choose their own password when they
        first sign in.
      </p>
      {children}
    </section>
  );
}

function AddAccount({ onOpen }: { onOpen: (id: string) => void }) {
  const me = useAccount();
  const client = useQueryClient();
  const [made, setMade] = useState<S['NewAccount']>();
  const create = useSecretRequest(
    (body: S['AccountCreate']) => unwrap(api.POST('/instance/accounts', { body })),
    (account) => {
      setMade(account);
      void client.invalidateQueries({ queryKey: ['instance', 'accounts'] });
    },
  );
  return (
    <FormPanel title="Add an account" next onOpen={() => setMade(undefined)}>
      {(close) =>
        made ? (
          <TemporaryPassword password={made.temporaryPassword} name={made.account.displayName}>
            <button
              type="button"
              className="btn btn-primary"
              onClick={() => {
                setMade(undefined);
                close();
                onOpen(made.account.id);
              }}
            >
              Give them a role
            </button>
          </TemporaryPassword>
        ) : (
          <>
            <p className="max-w-[var(--cove-measure)] text-muted">
              For someone who signs in with a username and a password. They get a temporary password.
            </p>
            <Form
              label="Add an account"
              submit="Add account"
              kind="primary"
              pending={create.pending}
              doing="Adding…"
              error={create.error}
              fields={{
                invalid_username: 'username',
                username_taken: 'username',
                invalid_name: 'displayName',
                invalid_email: 'email',
              }}
              onSubmit={(values) => {
                create.send({
                  displayName: values('displayName') ?? '',
                  username: values('username') ?? '',
                  email: values('email') ?? null,
                  instanceAdministrator: values('administrator') !== undefined,
                });
                return undefined;
              }}
            >
              <div className="w-full space-y-4 pb-1">
                <TextField name="displayName" text="Name" width="w-80" maxLength={200} required />
                <TextField name="username" text="Username" width="w-80" plain maxLength={64} required />
                <TextField name="email" text="E-mail" type="email" width="w-80" maxLength={254} />
                {me?.root && (
                  <CheckField name="administrator">
                    Instance administrator: manages accounts, sign-in and sites
                  </CheckField>
                )}
              </div>
            </Form>
          </>
        )
      }
    </FormPanel>
  );
}

function AccountPanel({ id, onClose }: { id: string; onClose: () => void }) {
  const query = useQuery(instanceAccountQuery(id));
  return (
    <SidePanel
      title={query.data?.account.displayName ?? 'Account'}
      returnFocusSelector={`#account-${CSS.escape(id)}`}
      onClose={onClose}
    >
      <QueryView query={query} subject="this account" showOrbit>
        {(detail) => <AccountDetail detail={detail} onClose={onClose} />}
      </QueryView>
    </SidePanel>
  );
}

function AccountDetail({ detail, onClose }: { detail: S['InstanceAccountDetail']; onClose: () => void }) {
  const { account } = detail;
  const me = useAccount();
  const scoped = useScopedLink();
  const own = me?.id === account.id;
  // Only root changes root and the instance administrators. The server refuses anybody else.
  const mayChange = me?.root === true || !(account.root || account.instanceAdministrator);
  return (
    <div className="space-y-8">
      <div className="space-y-3">
        <dl className="grid grid-cols-2 gap-x-8 gap-y-3">
          {account.username && <Definition term="Username">{account.username}</Definition>}
          <Definition term="Signs in with">{account.provider?.name ?? 'Password'}</Definition>
          <Definition term="E-mail">{account.email ?? 'None'}</Definition>
          <Definition term="Two-step">{twoStepText(account)}</Definition>
          <Definition term={whenHeading('Last sign-in')}>
            {account.lastSignInAt ? formatWhen(account.lastSignInAt) : 'Never'}
          </Definition>
          <Definition term="State">
            <State account={account} />
          </Definition>
          <Definition term="Administrator">{rank(account) ?? 'No'}</Definition>
          <Definition term="Account ID">
            <span className="font-mono text-sm">{account.subject}</span>
          </Definition>
        </dl>
        {!mayChange && <p className="text-muted">Only the root administrator can change this account.</p>}
        {mayChange && !account.provider && <Rename account={account} />}
      </div>
      <Roles detail={detail} mayChange={mayChange && !account.root} />
      {own ? (
        <p className="text-muted">
          This is your account. Your password and two-step sign-in are in{' '}
          <Link className="link" to={scoped('/profile')}>
            your profile
          </Link>
          .
        </p>
      ) : (
        mayChange && <Changes account={account} onDeleted={onClose} />
      )}
    </div>
  );
}

function Rename({ account }: { account: Account }) {
  const change = useChange(account.id);
  return (
    <FormInPlace key={`${account.displayName} ${account.email}`} title="Change name or e-mail" onOpen={change.reset}>
      <Form
        label="Change name or e-mail"
        submit="Save"
        pending={change.isPending}
        doing="Saving…"
        error={change.error}
        fields={{ invalid_name: 'displayName', invalid_email: 'email' }}
        onSubmit={(values) => {
          change.mutate({ displayName: values('displayName') ?? '', email: values('email') ?? '' });
          return undefined;
        }}
      >
        <TextField name="displayName" text="Name" defaultValue={account.displayName} maxLength={200} required />
        <TextField name="email" text="E-mail" type="email" defaultValue={account.email ?? undefined} maxLength={254} />
      </Form>
    </FormInPlace>
  );
}

const useChange = (id: string) =>
  useInstanceMutation((body: S['AccountChange']) =>
    unwrap(api.PATCH('/instance/accounts/{id}', { params: { path: { id } }, body })),
  );

function Roles({ detail: { account, sites }, mayChange }: { detail: S['InstanceAccountDetail']; mayChange: boolean }) {
  return (
    <section aria-labelledby="account-roles" className="space-y-3">
      <h3 id="account-roles">Roles</h3>
      {account.root ? (
        <p className="text-muted">Root has every role in every site.</p>
      ) : sites.length === 0 ? (
        <p className="text-muted">
          None yet.{' '}
          {account.instanceAdministrator
            ? 'This person manages accounts and sign-in, and sees no site.'
            : 'Until they have one, they can sign in but see nothing.'}
        </p>
      ) : (
        <ul className="panel divide-y divide-line">
          {sites.map(({ site, own, ownEntitlements, fromGroups }) => {
            const more = entitlementText(ownEntitlements);
            return (
              <li key={site.code} className="px-4 py-2.5">
                <p className="font-medium">{site.name}</p>
                {own.length > 0 && <p>{own.map(label).join(', ')}</p>}
                {more && <p className="text-muted">May also: {more}</p>}
                <FromGroups given={fromGroups} />
              </li>
            );
          })}
        </ul>
      )}
      {mayChange && <ChangeRoles id={account.id} held={sites} />}
    </section>
  );
}

/** What comes through the groups of the sign-in provider. It is only shown: nobody changes it on the account. */
const FromGroups = ({ given }: { given: S['GroupRole'][] }) =>
  given.map(({ group, displayName, role, entitlements }) => {
    const more = entitlementText(entitlements);
    return (
      <p key={`${group} ${role}`} className="w-full [overflow-wrap:anywhere]">
        {label(role)}, through the group {displayName ?? group}
        {more && <span className="block text-muted">May also: {more}</span>}
      </p>
    );
  });

function ChangeRoles({ id, held }: { id: string; held: S['SiteRoles'][] }) {
  const sites = useQuery(instanceSitesQuery);
  const [chosen, setChosen] = useState<string>();
  const save = useInstanceMutation(({ site, body }: { site: string; body: S['RoleAssignment'] }) =>
    unwrap(api.PUT('/instance/accounts/{id}/sites/{site}', { params: { path: { id, site } }, body })),
  );
  return (
    <FormInPlace title={held.length > 0 ? 'Change roles' : 'Give roles'} onOpen={save.reset}>
      <QueryView query={sites} subject="the sites">
        {({ items }) => {
          const site = chosen ?? held[0]?.site.code ?? items[0]?.code ?? '';
          const now = held.find((entry) => entry.site.code === site);
          const name = items.find(({ code }) => code === site)?.name ?? site;
          return (
            <div className="space-y-3">
              {items.length > 1 && (
                <label className="block">
                  <span className="field-label">Site</span>
                  <select
                    className="field"
                    value={site}
                    onChange={(event) => {
                      save.reset();
                      setChosen(event.target.value);
                    }}
                  >
                    {items.map(({ code, name: siteName }) => (
                      <option key={code} value={code}>
                        {siteName}
                      </option>
                    ))}
                  </select>
                </label>
              )}
              {/* Another site, or roles that were saved meanwhile, start the boxes again. */}
              <Form
                key={`${site} ${now?.own.join()} ${now && entitlementText(now.ownEntitlements)}`}
                label={`Roles in ${name}`}
                submit="Save roles"
                kind="primary"
                pending={save.isPending}
                doing="Saving…"
                error={save.error}
                onSubmit={(values) => {
                  save.mutate({ site, body: { roles: rolesFrom(values), entitlements: entitlementsFrom(values) } });
                  return undefined;
                }}
              >
                <RoleFields held={now?.own ?? []} />
                <EntitlementFields given={now?.ownEntitlements} />
                {now && now.fromGroups.length > 0 && (
                  <div className="w-full">
                    <p className="field-label">Also has, and keeps</p>
                    <FromGroups given={now.fromGroups} />
                    <p className="text-muted">Change the roles of a group under Sign-in, at the provider.</p>
                  </div>
                )}
              </Form>
              <p role="status" className="text-muted empty:hidden">
                {save.isSuccess && `Saved for ${name}.`}
              </p>
            </div>
          );
        }}
      </QueryView>
    </FormInPlace>
  );
}

/** What an administrator does to somebody else's account: help them back in, or close the door. */
function Changes({ account, onDeleted }: { account: Account; onDeleted: () => void }) {
  const me = useAccount();
  const client = useQueryClient();
  const path = { id: account.id };
  const [password, setPassword] = useState<string>();
  const change = useChange(account.id);
  const reset = useSecretRequest(
    () => unwrap(api.POST('/instance/accounts/{id}/reset-password', { params: { path } })),
    ({ temporaryPassword }) => {
      setPassword(temporaryPassword);
      void client.invalidateQueries({ queryKey: ['instance'] });
    },
  );
  const resetTwoStep = useInstanceMutation(() =>
    unwrap(api.POST('/instance/accounts/{id}/reset-two-step', { params: { path } })),
  );
  const clearWait = useInstanceMutation(() =>
    unwrap(api.POST('/instance/accounts/{id}/clear-wait', { params: { path } })),
  );
  const remove = useSecretRequest(
    () => unwrap(api.DELETE('/instance/accounts/{id}', { params: { path } })),
    () => {
      // Closed first: an open panel would ask once more for an account that is gone.
      onDeleted();
      client.removeQueries({ queryKey: ['instance', 'account', account.id] });
      void client.invalidateQueries({ queryKey: ['instance', 'accounts'] });
      void client.invalidateQueries({ queryKey: ['instance', 'providers'] });
    },
  );
  const busy = change.isPending || reset.pending || resetTwoStep.isPending || clearWait.isPending || remove.pending;
  const local = account.kind === 'local';
  // Deleted, the person could sign in through the provider again, as someone new.
  const keptOut = !local && account.disabled;
  return (
    <section aria-labelledby="account-changes" className="space-y-3">
      <h3 id="account-changes">Help or stop this person</h3>
      {password && <TemporaryPassword key={password} password={password} name={account.displayName} />}
      {account.waitingUntil && (
        <div className="flex flex-wrap items-center gap-3">
          <span>Too many sign-ins failed. They can try again at {formatWhen(account.waitingUntil)}.</span>
          <ActionButton
            pending={clearWait.isPending}
            doing="Ending…"
            disabled={busy}
            onClick={() => clearWait.mutate(undefined)}
          >
            End the wait
          </ActionButton>
        </div>
      )}
      <div className="flex flex-wrap items-center gap-2">
        {local && (
          <ConfirmButton
            text="Reset password"
            question="This signs them out and gives them a temporary password."
            pending={busy}
            doing="Resetting…"
            onConfirm={() => reset.send(undefined)}
          />
        )}
        {local && account.twoStep && (
          <ConfirmButton
            text="Reset two-step"
            question="For a lost phone. This signs them out, and two-step is off until they set it up again."
            pending={busy}
            doing="Resetting…"
            onConfirm={() => resetTwoStep.mutate(undefined)}
          />
        )}
        {me?.root && !account.root && (
          <ConfirmButton
            text={account.instanceAdministrator ? 'Remove as administrator' : 'Make instance administrator'}
            question={
              account.instanceAdministrator
                ? 'They can no longer manage accounts, sign-in and sites.'
                : 'They can manage accounts, sign-in and sites.'
            }
            pending={busy}
            doing="Saving…"
            onConfirm={() => change.mutate({ instanceAdministrator: !account.instanceAdministrator })}
          />
        )}
        {account.disabled ? (
          <ActionButton
            pending={change.isPending}
            doing="Saving…"
            disabled={busy}
            onClick={() => change.mutate({ disabled: false })}
          >
            Switch on
          </ActionButton>
        ) : (
          !account.root && (
            <ConfirmButton
              text="Switch off"
              question="This signs them out at once, and they cannot sign in again."
              pending={busy}
              doing="Saving…"
              onConfirm={() => change.mutate({ disabled: true })}
            />
          )
        )}
        {!account.root && !keptOut && (
          <ConfirmButton
            text="Delete"
            question={
              local
                ? 'Delete this account and its roles? The audit trail keeps what it did.'
                : 'Delete this account and its roles? They can sign in again and then start with no roles of their own.'
            }
            pending={busy}
            doing="Deleting…"
            removes
            onConfirm={() => remove.send(undefined)}
          />
        )}
      </div>
      {keptOut && <p className="text-muted">Keep this account switched off to keep this person out.</p>}
      <Refusal error={change.error ?? reset.error ?? resetTwoStep.error ?? clearWait.error ?? remove.error} />
    </section>
  );
}
