import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader } from '../api/queries';
import { can } from '../lib/access';
import { formatUtc, plural } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { Address } from './address';
import { QueryView } from './data';
import { Form, MutationRefusal, TextField } from './forms';
import { FormInPlace } from './openForm';
import { ActionButton, Notice } from './ui';

type S = Schemas;
type Props = { connector: S['Connector'] };

/** The kinds that test servers and can meet one that inventory does not hold. The network scan adds those itself. */
const isScanner = (kind: string) => kind.startsWith('tenable.');

/** The name, the system of record and the removal of a connection, and what a scanner tested outside inventory. */
export function RemoveConnection({ connector }: Props) {
  const { me } = useScope();
  return (
    <>
      {isScanner(connector.adapterKind) && can(me, 'detail.read') && <NotInInventory connector={connector} />}
      {me.roles.includes('platformAdministrator') && (
        <>
          <NameAndRecord connector={connector} />
          <Remove connector={connector} />
        </>
      )}
    </>
  );
}

function NotInInventory({ connector }: Props) {
  const { site } = useScope();
  const query = useQuery({
    queryKey: ['site', site, 'not-in-inventory', connector.id],
    queryFn: ({ signal }) =>
      unwrap(
        api.GET('/scan-results/not-in-inventory', {
          params: { header: siteHeader(site), query: { connectorId: connector.id } },
          signal,
        }),
      ),
  });
  return (
    <QueryView query={query} subject="scanned servers that are not in inventory">
      {({ total, items }) =>
        total === 0 ? null : (
          <Notice tone="warn" title={`${plural(total, 'scanned server')} not in inventory`}>
            <p>Their results do not count yet. They count once you add the servers to your inventory.</p>
            <Addresses items={items} total={total} />
          </Notice>
        )
      }
    </QueryView>
  );
}

const FIRST = 10;

/** The servers to add, which is what the notice asks for. A long list shows its first ten. */
function Addresses({ items, total }: S['ScannedOutside']) {
  const [all, setAll] = useState(false);
  const shown = all ? items : items.slice(0, FIRST);
  return (
    <>
      <ul className="mt-2 space-y-1">
        {shown.map((row) => (
          <li key={`${row.address ?? ''} ${row.hostname ?? ''}`}>
            <span className="font-mono">
              <Address text={row.address ?? row.hostname ?? 'Unknown address'} />
            </span>
            {row.address && row.hostname && row.hostname !== row.address && (
              <>
                {' '}
                (<Address text={row.hostname} />)
              </>
            )}
            , port {row.ports.join(', ')}, tested {formatUtc(row.lastTestedAt)}
          </li>
        ))}
      </ul>
      {shown.length < items.length ? (
        <button type="button" className="btn mt-2" onClick={() => setAll(true)}>
          Show all {items.length}
        </button>
      ) : (
        total > items.length && <p className="mt-2">This list shows the first {items.length}.</p>
      )}
    </>
  );
}

function NameAndRecord({ connector }: Props) {
  const update = useSiteMutation((body: Omit<S['ConnectorUpdate'], 'version'>, site) =>
    unwrap(
      api.PATCH('/connectors/{id}', {
        params: { path: { id: connector.id }, header: siteHeader(site) },
        body: { ...body, version: connector.version },
      }),
    ),
  );
  // Only a source that can send its whole inventory says something by leaving a record out.
  const inventory = connector.adapterKind.startsWith('cmdb.') || connector.authoritative;
  return (
    <FormInPlace title="Change name and role" onOpen={update.reset}>
      <Form
        key={connector.version}
        label="Name and role"
        submit="Save"
        pending={update.isPending}
        onSubmit={(values) => {
          const name = values('name');
          if (!name) return { field: 'name', message: 'Give the connection a name' };
          const authoritative = inventory ? values('authoritative') === 'on' : connector.authoritative;
          update.mutate({
            ...(name !== connector.name && { name }),
            ...(authoritative !== connector.authoritative && { authoritative }),
          });
          return undefined;
        }}
      >
        <TextField name="name" text="Name" required defaultValue={connector.name} />
        {inventory && (
          <label className="flex basis-full items-start gap-2">
            <input type="checkbox" name="authoritative" className="mt-1" defaultChecked={connector.authoritative} />
            <span>
              This is the system of record
              <span className="block text-xs text-muted">
                A record missing from a later complete file is retired. Host names from this connection need no approval.
              </span>
            </span>
          </label>
        )}
      </Form>
      <MutationRefusal mutation={update} />
      {update.isSuccess && <p role="status">Saved.</p>}
    </FormInPlace>
  );
}

const PARTS: readonly [Exclude<keyof S['RemovalCounts'], 'shared'>, string, string?][] = [
  ['systems', 'system'],
  ['services', 'service'],
  ['assets', 'computer or device', 'computers and devices'],
  ['flows', 'connection seen in traffic', 'connections seen in traffic'],
  ['scanResults', 'scan result'],
  ['certificates', 'certificate'],
  ['facts', 'stated fact'],
];

function Remove({ connector }: Props) {
  const { site } = useScope();
  const [, patch] = useUrlState();
  const [asked, setAsked] = useState(false);
  const [typed, setTyped] = useState('');
  const target = (code: string) => ({ params: { path: { id: connector.id }, header: siteHeader(code) } });
  const preview = useQuery({
    queryKey: ['site', site, 'connector-removal', connector.id],
    queryFn: ({ signal }) => unwrap(api.GET('/connectors/{id}/removal', { ...target(site), signal })),
    enabled: asked,
    // What a removal takes away must be read when it is asked for, not remembered.
    staleTime: 0,
  });
  const remove = useSiteMutation(async (body: S['RemovalRequest'], code) => {
    const counts = await unwrap(api.POST('/connectors/{id}/removal', { ...target(code), body }));
    // Its page is gone with it.
    patch({ source: undefined });
    return counts;
  });
  return (
    <section aria-labelledby="remove" className="space-y-3">
      <h3 id="remove">Remove</h3>
      {!asked ? (
        <button type="button" className="btn btn-danger" onClick={() => setAsked(true)}>
          Remove this connection
        </button>
      ) : (
        <QueryView query={preview} subject="what this removes" showOrbit>
          {({ name, version, counts, divers, busy }) => {
            const parts = PARTS.filter(([key]) => counts[key] > 0).map(([key, one, many]) =>
              plural(counts[key], one, many),
            );
            return (
              <form
                aria-label="Remove this connection"
                className="panel space-y-3 px-4 py-3"
                onSubmit={(event) => {
                  event.preventDefault();
                  remove.mutate({ name: typed.trim(), version });
                }}
              >
                <p>
                  {parts.length > 0
                    ? `Only this connection brought ${parts.join(', ')}. They leave your figures.`
                    : 'This connection brought nothing of its own, so your figures stay.'}
                </p>
                {counts.shared > 0 && (
                  <p>
                    {counts.shared === 1
                      ? '1 record stays, because another connection has it too.'
                      : `${plural(counts.shared, 'record')} stay, because another connection has them too.`}
                  </p>
                )}
                {divers > 0 && <p>This also revokes {plural(divers, 'diver')} of this connection.</p>}
                <p>The evidence and the audit trail stay. You cannot undo this.</p>
                {busy && (
                  <Notice tone="warn" title="A delivery is still being read">
                    Wait until it finishes, then remove the connection.
                  </Notice>
                )}
                <label className="block">
                  <span className="field-label">
                    Type <strong className="[overflow-wrap:anywhere]">{name}</strong> to confirm
                  </span>
                  <input
                    className="field w-full max-w-sm"
                    value={typed}
                    onChange={(event) => setTyped(event.target.value)}
                    autoComplete="off"
                    spellCheck={false}
                  />
                </label>
                <div className="flex flex-wrap gap-2">
                  <ActionButton
                    type="submit"
                    className="btn btn-danger-fill"
                    pending={remove.isPending}
                    doing="Removing…"
                    disabled={busy || typed.trim() !== name}
                  >
                    Remove
                  </ActionButton>
                  <button
                    type="button"
                    className="btn btn-quiet"
                    disabled={remove.isPending}
                    onClick={() => setAsked(false)}
                  >
                    Keep it
                  </button>
                </div>
                <MutationRefusal mutation={remove} />
              </form>
            );
          }}
        </QueryView>
      )}
    </section>
  );
}
