import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { ApiProblem, type Schemas } from '../api/client';
import { fellBackQuery } from '../api/queries';
import { formatCount, formatDayOf, formatMoment, plural, releaseLabel } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { Address } from './address';
import { SidePanel } from './SidePanel';
import { ErrorNotice } from './ui';

type Data = Schemas['FellBack'];
type Server = Schemas['FellBackServer'];
type Client = Schemas['FellBackClient'];

/** What stands open. The rest of a long list folds. */
const SHOWN = 6;

const counted = ({ servers, clients }: Data) =>
  [servers > 0 && plural(servers, 'server address', 'server addresses'), clients > 0 && plural(clients, 'client')]
    .filter(Boolean)
    .join(' and ');

/** One line below what changed since yesterday, and only when something fell back. The count opens the list. */
export function FellBackLine() {
  const scope = useScope();
  const { data, error, refetch } = useQuery(fellBackQuery(scope));
  const [open, setOpen] = useState(false);
  // No line means that nothing fell back, so a failure must not look the same.
  if (error && !(error instanceof ApiProblem && error.status === 403))
    return <ErrorNotice error={error} subject="what fell back" onRetry={() => void refetch()} />;
  if (!data || data.servers + data.clients === 0) return null;
  return (
    <section aria-labelledby="fell-back" className="flex flex-wrap items-baseline gap-x-6 gap-y-1">
      <h2 id="fell-back" className="text-base">
        Fell back from quantum-safe
      </h2>
      <button type="button" className="text-left text-sm" aria-haspopup="dialog" onClick={() => setOpen(true)}>
        <strong className="link text-bad">{counted(data)}</strong>
      </button>
      {open && (
        <SidePanel title="Fell back from quantum-safe" onClose={() => setOpen(false)}>
          <Lists data={data} everywhere />
        </SidePanel>
      )}
    </section>
  );
}

/** What fell back at one service. Nothing to say, no section. */
export function FellBackHere({ serviceId }: { serviceId: string }) {
  const scope = useScope();
  const query = useQuery(fellBackQuery(scope, serviceId));
  if (query.isPending) return null;
  if (!query.isError && query.data.servers + query.data.clients + query.data.notTested === 0) return null;
  return (
    <section aria-labelledby="fell-back" className="section">
      <h2 id="fell-back">Fell back from quantum-safe</h2>
      {query.isError ? (
        <ErrorNotice error={query.error} subject="what fell back" onRetry={() => void query.refetch()} />
      ) : (
        <Lists data={query.data} />
      )}
    </section>
  );
}

function Lists({ data, everywhere = false }: { data: Data; everywhere?: boolean }) {
  const { servers, serverList, clients, clientList, mixed, notTested, notTestedList } = data;
  return (
    <div className="space-y-4">
      {servers > 0 && (
        <List title="Server addresses, by their tests" total={servers}>
          {serverList.map((server) => (
            <ServerItem key={server.endpointId} server={server} />
          ))}
        </List>
      )}
      {clients > 0 && (
        <List title="Clients, by their connections" total={clients}>
          {clientList.map((client, index) => (
            <ClientItem key={index} client={client} hidden={data.detailHidden} linked={everywhere} />
          ))}
        </List>
      )}
      {servers + clients > 0 && (
        <p className="max-w-none text-sm text-muted">
          Usual causes: a setting lost in an update, an older build rolled out, or a middlebox in the path.
        </p>
      )}
      {notTested > 0 && (
        <details>
          <summary className="w-fit text-muted">
            {plural(notTested, 'server address was', 'server addresses were')} quantum-safe, with no usable test since
          </summary>
          <List total={notTested}>
            {notTestedList.map((server) => (
              <ServerItem key={server.endpointId} server={server} />
            ))}
          </List>
        </details>
      )}
      <p className="max-w-none text-sm text-muted">
        {mixed > 0 && `${plural(mixed, 'client')} used both kinds in the same period and ${mixed === 1 ? 'is' : 'are'} not listed. `}
        Covers tests since {formatDayOf(data.testsFrom)} and connections since {formatDayOf(data.connectionsFrom)}.
      </p>
    </div>
  );
}

function List({ title, total, children }: { title?: string; total: number; children: ReactNode[] }) {
  const rows = (of: ReactNode[]) => <ul className="divide-y divide-line border-y border-line">{of}</ul>;
  return (
    <div>
      {title && <h3 className="mb-1">{title}</h3>}
      {rows(children.slice(0, SHOWN))}
      {children.length > SHOWN && (
        <details>
          <summary className="w-fit text-muted">{formatCount(total - SHOWN)} more</summary>
          {rows(children.slice(SHOWN))}
          {total > children.length && <p className="text-muted">{formatCount(total - children.length)} not listed.</p>}
        </details>
      )}
    </div>
  );
}

/** Both days, or both moments when it was one day. */
function days(before: string, since: string): [string, string] {
  const [first, second] = [formatDayOf(before), formatDayOf(since)];
  return first === second ? [formatMoment(before), formatMoment(since)] : [first, second];
}

function ServerItem({ server }: { server: Server }) {
  const scoped = useScopedLink();
  const { hostname, port, systemName, now, lastQuantumSafeAt, since, offered, offers, lastTestedAt } = server;
  const [before, after] = days(lastQuantumSafeAt, since ?? lastQuantumSafeAt);
  return (
    <li className="py-2">
      <Address text={hostname ? `${hostname}:${port}` : `Port ${port}`} />
      <p>
        {now === 'notTested'
          ? `Was quantum-safe on ${formatDayOf(lastQuantumSafeAt)}, not tested since.`
          : now === 'weaker'
            ? `Offered ML-KEM on ${before}, a quantum-safe method without it since ${after}.`
            : `Was quantum-safe on ${before}, classical since ${after}.`}
      </p>
      {now !== 'notTested' && (
        <p className="max-w-none text-sm text-muted">
          Offered {offered.join(', ')}
          {offers.length > 0 && `, now ${offers.join(', ')}`}. Last tested {formatDayOf(lastTestedAt)}.
        </p>
      )}
      {systemName && (
        // The row of the system says what each address takes, or who can test it.
        <Link className="link text-sm" to={scoped('/systems', { system: systemName })}>
          See what {systemName} needs
        </Link>
      )}
    </li>
  );
}

function ClientItem({ client: row, hidden, linked }: { client: Client; hidden: boolean; linked: boolean }) {
  const scoped = useScopedLink();
  const [before, after] = days(row.lastQuantumSafeAt, row.classicalSince);
  const name = row.client ?? row.address;
  const changed = (was: string | null, is: string | null) => was && is && was !== is && `${was} before, ${is} now.`;
  return (
    <li className="py-2">
      <p>
        {name ? <Address text={name} /> : hidden ? 'A client' : 'Client not known'}
        {row.program && ` with ${row.program}`} to{' '}
        <Address text={row.hostname ? `${row.hostname}${row.port ? `:${row.port}` : ''}` : (row.serviceName ?? 'a server')} />
      </p>
      <p>
        Was quantum-safe on {before}, classical since {after}.
      </p>
      <p className="max-w-none text-sm text-muted">
        {[
          changed(row.releaseBefore && releaseLabel(row.releaseBefore), row.releaseNow && releaseLabel(row.releaseNow)),
          changed(row.keyExchangeBefore, row.keyExchangeNow),
          `${plural(row.classical, 'connection')} since, the last on ${formatDayOf(row.lastClassicalAt)}.`,
        ]
          .filter(Boolean)
          .join(' ')}
      </p>
      {linked && row.serviceName && (
        <Link className="link text-sm" to={scoped(`/services/${row.serviceId}`)}>
          Open {row.serviceName}
        </Link>
      )}
    </li>
  );
}
