import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import type { Schemas } from '../../api/client';
import { codeHostsQuery, reviewRepository } from '../../api/codeSources';
import { useSiteMutation } from '../../api/mutations';
import { ConnectionsLink } from '../../components/access';
import { Address } from '../../components/address';
import { HOST_KINDS, KEPT, NOT_CONNECTED } from '../../components/codeHosts';
import { QueryView } from '../../components/data';
import { explained, FieldRow, Form, SelectField, TextField } from '../../components/forms';
import { FormPanel } from '../../components/openForm';
import { Notice } from '../../components/ui';
import { can, eitherRole, rolesWith } from '../../lib/access';
import { useScope } from '../../lib/scope';
import { NewReview } from './DeleteReview';
import { SystemField } from './SystemField';
import { SAME_PROJECT } from './words';

type S = Schemas;
type Host = S['CodeHost'];

/** What an upload shows of its result, so that a fetched repository shows the same. */
export type ShowResult = (scan: S['CodeScan'], close: () => void) => ReactNode;

const ADMINISTRATOR = eitherRole(rolesWith('connectors.create'));

/** The next step where the server's sentence has none. Why GitHub or GitLab refused is the server's to say: a wrong name, a token that ended and a limit read alike here. */
const wordsFor = (host: Host, ref: string | undefined) => ({
  rate_limited: 'Wait a minute, then try again.',
  unknown_code_host: 'Close this form and open it again.',
  code_host_unreachable: 'Nothing was read. Try again later, or ask an administrator to test it under Connections.',
  code_host_redirect_refused: 'The redirect was not followed. An administrator can check its address under Connections.',
  payload_too_large: 'The repository is too large to read at once. Upload a zip of the part that matters.',
  invalid_repository: `Write it as ${HOST_KINDS[host.kind].repository}.${ref ? ' Check the branch, tag or commit too.' : ''}`,
});

export const useFetch = () =>
  useSiteMutation(({ host, ...body }: Omit<S['CodeFromRepository'], 'codeHostId'> & { host: Host }, site) =>
    explained(reviewRepository({ ...body, codeHostId: host.id }, site), wordsFor(host, body.ref)),
  );
type Fetch = ReturnType<typeof useFetch>;

/** People copy the address from the browser. What the host needs is the part after its own name. */
export function repositoryIn(text: string, { baseUrl }: Pick<Host, 'baseUrl'>): string {
  const plain = (value: string) => value.replace(/^https:\/\//i, '').replace(/\/+$/, '');
  const [wanted, home] = [plain(text.trim()), `${plain(baseUrl)}/`];
  return (wanted.toLowerCase().startsWith(home.toLowerCase()) ? wanted.slice(home.length) : wanted).replace(
    /\.git$/,
    '',
  );
}

/** The code host a repository was fetched from, if COVE still has it. */
export const hostOf = (hosts: Host[], url: string) =>
  hosts.find(({ baseUrl }) => url.toLowerCase().startsWith(`${baseUrl.toLowerCase().replace(/\/+$/, '')}/`));

/** Fetches a repository from a code host and reviews it, beside the upload of a zip. */
export function ReviewRepository({ result }: { result: ShowResult }) {
  const fetched = useFetch();
  return (
    <FormPanel title="Review a repository" onOpen={() => !fetched.isPending && fetched.reset()}>
      {(close) =>
        fetched.data ? (
          <NewReview scan={fetched.data}>{result(fetched.data, close)}</NewReview>
        ) : (
          <WithHosts fetched={fetched} />
        )
      }
    </FormPanel>
  );
}

function WithHosts({ fetched }: { fetched: Fetch }) {
  const { site } = useScope();
  const hosts = useQuery(codeHostsQuery(site));
  return (
    <QueryView query={hosts} subject="GitHub and GitLab" showOrbit>
      {({ items }) => (items[0] ? <FetchForm hosts={items} first={items[0]} fetched={fetched} /> : <NoHost />)}
    </QueryView>
  );
}

const NoHost = () => (
  <Notice title={NOT_CONNECTED}>
    A {ADMINISTRATOR} can connect one under <ConnectionsLink />.
  </Notice>
);

/** `again` is the review this one follows, from the code host `first`: its repository, name and system are filled in. */
export function FetchForm({
  hosts,
  first,
  fetched,
  again,
}: {
  hosts: Host[];
  first: Host;
  fetched: Fetch;
  again?: S['CodeScan'];
}) {
  const { me } = useScope();
  const [chosen, setChosen] = useState(first.id);
  const host = hosts.find(({ id }) => id === chosen) ?? first;
  return (
    <>
      <p className="text-muted">{KEPT}</p>
      {hosts.length === 1 && (
        <p>
          From {host.name}, <Address text={host.baseUrl} />
        </p>
      )}
      <Form
        label="Review a repository"
        submit="Fetch and review"
        kind="primary"
        pending={fetched.isPending}
        doing="Fetching the code…"
        error={fetched.error}
        fields={{ invalid_repository: 'repository', invalid_name: 'name' }}
        onSubmit={(values) => {
          fetched.mutate({
            host,
            repository: repositoryIn(values('repository') ?? '', host),
            ref: values('ref'),
            name: values('name'),
            systemId: values('system'),
          });
          return undefined;
        }}
      >
        <FieldRow>
          {hosts.length > 1 && (
            <SelectField
              name="host"
              text="From"
              required
              options={hosts.map(({ id, name }) => ({ value: id, text: name }))}
              value={host.id}
              onChange={setChosen}
            />
          )}
          <TextField
            name="repository"
            text="Repository"
            width="w-80"
            plain
            required
            defaultValue={again?.repository ? repositoryIn(again.repository.url, first) : undefined}
            hint={HOST_KINDS[host.kind].repository}
            note="Or paste its address."
          />
          <TextField name="ref" text="Branch, tag or commit" plain maxLength={200} hint="The default branch" />
          <TextField
            name="name"
            text="Project"
            maxLength={200}
            defaultValue={again?.name}
            hint="The repository’s name"
            note={SAME_PROJECT}
          />
          <SystemField was={again?.system} />
        </FieldRow>
      </Form>
      {fetched.isPending && (
        <p className="text-muted">
          This can take a minute.
          {can(me, 'code.read') && ' You can close this. The review then appears in the list.'}
        </p>
      )}
    </>
  );
}
