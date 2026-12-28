import { useMutation, useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { type Schemas } from '../api/client';
import { codeHostsQuery, removeCodeHost, saveCodeHost, testCodeHost } from '../api/codeSources';
import { useRefreshSite, useSecretRequest, useSiteMutation } from '../api/mutations';
import { can, eitherRole, rolesWith } from '../lib/access';
import { formatMoment } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { Address } from './address';
import { QueryView } from './data';
import { CheckField, ConfirmButton, explained, Form, Refusal, SecretField, SelectField, TextField } from './forms';
import { Icon } from './icons';
import { FormInPlace } from './openForm';
import { SidePanel } from './SidePanel';
import { ActionButton, Definition, Notice } from './ui';

type S = Schemas;
type Host = S['CodeHost'];
type Kind = S['CodeHostKind'];

/** What each kind needs: the address most sites use, and the smallest right its token has to carry. */
export const HOST_KINDS: Record<Kind, { name: string; address: string; repository: string; scope: string }> = {
  github: {
    name: 'GitHub',
    address: 'https://github.com',
    repository: 'owner/name',
    scope: 'In GitHub, make a fine-grained token and give it read-only access to Contents.',
  },
  gitlab: {
    name: 'GitLab',
    address: 'https://gitlab.com',
    repository: 'group/project',
    scope: 'In GitLab, make an access token with the scope read_api.',
  },
};
const KINDS = Object.entries(HOST_KINDS) as [Kind, (typeof HOST_KINDS)[Kind]][];

/** What stays after a review, in the same words wherever code comes in. */
export const KEPT =
  'The code itself is not kept. Only the lines where something is found are kept, without quoted text other than algorithm names.';
export const NOT_CONNECTED = 'GitHub or GitLab is not connected yet';

const NEW = 'new';

const tokenText = ({ tokenSet, tokenEnding }: Host) =>
  !tokenSet ? 'No token' : tokenEnding ? `Token set, ends in ${tokenEnding}` : 'Token set';

/** GitHub and GitLab for this site, on Connections. The API calls them code hosts, a term that people are not shown.
 * Each opens in the side panel, and so does the form for a new one. */
export function CodeHosts() {
  const { me, site } = useScope();
  const [params, patch] = useUrlState();
  const query = useQuery(codeHostsQuery(site));
  const test = useMutation({ mutationFn: (id: string) => testCodeHost(id, site) });
  const mayChange = can(me, 'connectors.create');
  const wanted = params.get('host') ?? undefined;
  const host = query.data?.items.find(({ id }) => id === wanted);
  const open = (id?: string) => {
    test.reset();
    patch({ host: id });
  };
  const form = (from?: Host) => (
    <HostForm
      host={from}
      onSaved={({ id }) => {
        open(id);
        test.mutate(id);
      }}
    />
  );
  return (
    <section aria-labelledby="code-hosts" className="section">
      <h2 id="code-hosts">GitHub and GitLab</h2>
      <p className="mb-3 text-muted">
        {mayChange && 'Connect one to review a repository without a zip file. '}
        {KEPT}
      </p>
      <QueryView query={query} subject="GitHub and GitLab">
        {({ items }) =>
          items.length === 0 ? (
            <Notice title={NOT_CONNECTED}>
              {!mayChange && `A ${eitherRole(rolesWith('connectors.create'))} can connect one.`}
            </Notice>
          ) : (
            <ul aria-label="GitHub and GitLab" className="connections">
              {items.map((row) => (
                <li key={row.id} className="connection">
                  <span aria-hidden="true" className="connection-icon">
                    <Icon name="CodeXml" size={20} />
                  </span>
                  <div className="min-w-0">
                    <button type="button" className="connection-name" data-host={row.id} onClick={() => open(row.id)}>
                      {row.name}
                    </button>
                    <p className="text-muted">
                      {row.name !== HOST_KINDS[row.kind].name && `${HOST_KINDS[row.kind].name}, `}
                      <Address text={row.baseUrl} />
                    </p>
                  </div>
                  <div>
                    <p className="font-semibold">{tokenText(row)}</p>
                    {!row.tokenSet && <p className="text-xs text-muted">Public repositories only</p>}
                  </div>
                  <p className="text-xs text-muted">
                    Changed {formatMoment(row.changedAt)} by {row.changedBy}
                  </p>
                  <Icon name="ChevronRight" size={18} className="hidden text-quiet sm:block" />
                </li>
              ))}
            </ul>
          )
        }
      </QueryView>
      {mayChange && query.isSuccess && (
        <button type="button" className="btn mt-3" data-host={NEW} onClick={() => open(NEW)}>
          Connect GitHub or GitLab
        </button>
      )}
      {(host ?? (wanted === NEW && mayChange)) && (
        <SidePanel
          key={wanted}
          title={host?.name ?? 'Connect GitHub or GitLab'}
          returnFocusSelector={`[data-host="${CSS.escape(wanted ?? NEW)}"]`}
          onClose={() => open()}
        >
          {host ? (
            <HostDetail
              key={host.changedAt}
              host={host}
              test={test}
              onTest={() => test.mutate(host.id)}
              onRemoved={() => open()}
            >
              {form(host)}
            </HostDetail>
          ) : (
            form()
          )}
        </SidePanel>
      )}
    </section>
  );
}

type Test = { data?: { ok: boolean; message: string }; error: unknown; isPending: boolean };

/** One host: what is set, whether it works, and for an administrator the way to change or remove it. */
function HostDetail({
  host,
  test,
  onTest,
  onRemoved,
  children,
}: {
  host: Host;
  test: Test;
  onTest: () => void;
  onRemoved: () => void;
  children: ReactNode;
}) {
  const { me } = useScope();
  const remove = useSiteMutation(async (_: undefined, site) => {
    await removeCodeHost(host.id, site);
    onRemoved();
  });
  return (
    <div className="space-y-5">
      <dl className="grid gap-x-8 gap-y-2 sm:grid-cols-2">
        <Definition term="Kind">{HOST_KINDS[host.kind].name}</Definition>
        <Definition term="Address">
          <Address text={host.baseUrl} />
        </Definition>
        <Definition term="Access">{tokenText(host)}</Definition>
        <Definition term="Changed">
          {formatMoment(host.changedAt)} by {host.changedBy}
        </Definition>
      </dl>
      {can(me, 'connectors.write') && (
        <div className="space-y-3">
          <ActionButton pending={test.isPending} doing="Testing…" onClick={onTest}>
            Test
          </ActionButton>
          <Refusal error={test.error} />
          <div role="status">
            {test.data && (
              <Notice tone={test.data.ok ? 'info' : 'warn'} title={test.data.ok ? 'It works' : 'It does not work yet'}>
                {test.data.message}
              </Notice>
            )}
          </div>
        </div>
      )}
      {can(me, 'connectors.create') ? (
        <>
          <FormInPlace title="Change">{children}</FormInPlace>
          <div className="space-y-3">
            <ConfirmButton
              text="Remove"
              question="Remove this connection and its token? Reviews stay."
              removes
              pending={remove.isPending}
              doing="Removing…"
              onConfirm={() => remove.mutate(undefined)}
            />
            <Refusal error={remove.error} />
          </div>
        </>
      ) : (
        <p className="text-muted">A {eitherRole(rolesWith('connectors.create'))} can change it.</p>
      )}
    </div>
  );
}

const FIELDS = {
  invalid_name: 'name',
  name_taken: 'name',
  invalid_kind: 'kind',
  invalid_address: 'address',
  invalid_token: 'token',
  token_needed: 'token',
};

/** In place of the server's words, which name a code host. */
const WORDS = { invalid_name: 'Give it a name.', name_taken: 'Another connection has this name.' };

function HostForm({ host, onSaved }: { host?: Host; onSaved: (saved: Host) => void }) {
  const { site } = useScope();
  const refresh = useRefreshSite();
  const [kind, setKind] = useState<Kind>(host?.kind ?? 'github');
  const [name, setName] = useState(host?.name ?? HOST_KINDS[kind].name);
  const [address, setAddress] = useState(host?.baseUrl ?? HOST_KINDS[kind].address);
  // Not a mutation: that would remember the token it sent.
  const save = useSecretRequest(async (body: S['CodeHostSetUp']) => {
    const saved = await explained(saveCodeHost(site, host?.id, body), WORDS);
    await refresh();
    return saved;
  }, onSaved);
  return (
    <Form
      label={host ? 'Change this connection' : 'Connect GitHub or GitLab'}
      submit="Save and test"
      kind="primary"
      pending={save.pending}
      doing="Saving…"
      error={save.error}
      fields={FIELDS}
      onSubmit={(values) => {
        const token = values('noToken') ? '' : values('token');
        save.send({ name, kind, baseUrl: address, ...(token !== undefined && { token }) });
        return undefined;
      }}
    >
      <SelectField
        name="kind"
        text="Kind"
        required
        options={KINDS.map(([value, { name: text }]) => ({ value, text }))}
        value={kind}
        onChange={(value) => {
          const next = value as Kind;
          // What was filled in for the other kind goes with it. What a person typed stays.
          if (address === HOST_KINDS[kind].address) setAddress(HOST_KINDS[next].address);
          if (name === HOST_KINDS[kind].name) setName(HOST_KINDS[next].name);
          setKind(next);
        }}
      />
      <TextField name="name" text="Name" required maxLength={100} value={name} onValue={setName} />
      <div className="min-w-0 basis-full">
        <TextField
          name="address"
          text="Address"
          width="w-80"
          plain
          required
          value={address}
          onValue={setAddress}
          note="Change it for a server of your own."
        />
      </div>
      <div className="min-w-0 basis-full">
        <SecretField
          name="token"
          text={host?.tokenSet ? 'Access token (saved)' : 'Access token (optional)'}
          hint={
            host?.tokenSet
              ? `${host.tokenEnding ? `Ends in ${host.tokenEnding}. ` : ''}Leave empty to keep it.`
              : 'Paste the token'
          }
        />
      </div>
      {host?.tokenSet && <CheckField name="noToken">Stop using the token</CheckField>}
      <p className="w-full text-muted">
        {HOST_KINDS[kind].scope} A connection without a token reads public repositories only.
      </p>
    </Form>
  );
}
