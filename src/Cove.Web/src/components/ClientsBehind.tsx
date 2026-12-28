import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import { serviceClientsQuery } from '../api/queries';
import { formatCount, formatWhen, plural, releaseLabel } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { Address } from './address';
import { TABLE_HASH } from './ObservationExplorer';
import { ErrorNotice } from './ui';

export const CLIENTS_HASH = '#clients';
/** What stands open. The rest of a long list folds. */
const SHOWN = 6;

/** Who connects without the quantum-safe key exchange a server accepts, and what to do about it. Nothing to say, no section. */
export function ClientsBehind({ serviceId }: { serviceId: string }) {
  const scope = useScope();
  const location = useLocation();
  const query = useQuery(serviceClientsQuery(scope, serviceId));
  const heading = useRef<HTMLHeadingElement>(null);
  const asked = location.hash === CLIENTS_HASH;
  // Systems links here with a hash. The section comes after its data, so focus moves when it is there.
  useEffect(() => {
    if (asked && query.isSuccess) heading.current?.focus();
  }, [asked, location.key, query.isSuccess]);

  if (query.isPending) return null;
  const servers = query.data?.servers ?? [];
  if (!query.isError && servers.length === 0 && !asked) return null;
  return (
    <section aria-labelledby="clients" className="section">
      <h2 id="clients" ref={heading} tabIndex={-1}>
        Clients that do not use quantum-safe key exchange
      </h2>
      {query.isError ? (
        <ErrorNotice error={query.error} subject="these clients" onRetry={() => void query.refetch()} />
      ) : servers.length === 0 ? (
        <p className="text-muted">No such client seen in this time window at an address known to accept it.</p>
      ) : (
        <div className="space-y-3">
          {servers.map((server) => (
            <Server
              key={`${server.hostname} ${server.port} ${server.protocol}`}
              server={server}
              hidden={query.data?.detailHidden ?? false}
            />
          ))}
          {(query.data?.clientsNotJudged ?? 0) > 0 && (
            <p className="text-muted">
              {plural(query.data?.clientsNotJudged ?? 0, 'more client')} not looked at. Only the ones seen last are.
            </p>
          )}
          {(query.data?.moreServers ?? 0) > 0 && (
            <p className="text-muted">{plural(query.data?.moreServers ?? 0, 'more address', 'more addresses')} not listed.</p>
          )}
        </div>
      )}
    </section>
  );
}

function Server({ server, hidden }: { server: Schemas['ServerClients']; hidden: boolean }) {
  const { hostname, port, connections, notQuantumSafe, notRead, programs, morePrograms } = server;
  return (
    <article className="panel">
      <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 border-b border-line px-4 py-2">
        <h3 className="font-mono">
          <Address text={hostname ? `${hostname}${port ? `:${port}` : ''}` : port ? `Port ${port}` : 'Address not known'} />
        </h3>
        <p className="max-w-none text-sm text-muted">
          {server.acceptedBy === 'test' ? 'Accepts it, shown by a test' : 'Accepts it, shown by other connections'}
          {'. '}
          {connections === null
            ? `${plural(notQuantumSafe, 'connection')} without it`
            : `${formatCount(notQuantumSafe)} of ${plural(connections, 'connection')} without it`}
          {notRead > 0 && `, ${formatCount(notRead)} not read`}.
        </p>
      </div>
      <ul className="divide-y divide-line">
        {programs.map((program) => (
          <li key={`${program.program} ${program.release}`} className="space-y-1.5 px-4 py-3">
            <Program program={program} hidden={hidden} />
          </li>
        ))}
        {morePrograms > 0 && (
          <li className="px-4 py-3 text-muted">{plural(morePrograms, 'more program')} not listed.</li>
        )}
      </ul>
    </article>
  );
}

function Program({ program: group, hidden }: { program: Schemas['ClientProgram']; hidden: boolean }) {
  const scoped = useScopedLink();
  const location = useLocation();
  const { program, release, machines, seen, notQuantumSafe, keyExchanges, step } = group;
  const name = release ? releaseLabel(release) : (program ?? (hidden ? 'Program not known, or not shown to your role' : 'Program not known'));
  const first = seen.slice(0, SHOWN);
  const rest = seen.slice(SHOWN);
  return (
    <>
      <p>
        <span className="font-semibold">{name}</span>
        {release && program && <span className="text-muted"> in {program}</span>}
        {machines > 0 && <> on {plural(machines, 'machine')}</>}
        <span className="text-muted">
          , {plural(notQuantumSafe, 'connection')}
          {keyExchanges.length > 0 && ` with ${keyExchanges.join(', ')}`}
        </span>
      </p>
      <p>
        <span className="font-semibold">Next step: </span>
        {step}
      </p>
      {first.length > 0 && <Machines of={first} />}
      {rest.length > 0 && (
        <details>
          <summary className="w-fit text-muted">{formatCount(machines - SHOWN)} more</summary>
          <Machines of={rest} />
          {machines > seen.length && <p className="text-muted">{formatCount(machines - seen.length)} not listed.</p>}
        </details>
      )}
      {!hidden && (
        <Link
          className="link text-sm"
          to={
            scoped(location.pathname, {
              protection: 'notQuantumSafe',
              clientRelease: release ?? undefined,
              process: release ? undefined : (program ?? undefined),
            }) + TABLE_HASH
          }
        >
          Show connections<span className="sr-only"> of {name}</span>
        </Link>
      )}
    </>
  );
}

const Machines = ({ of }: { of: Schemas['ClientMachine'][] }) => (
  <ul className="grid gap-x-8 gap-y-1 @3xl:grid-cols-2">
    {of.map((machine, index) => (
      <li key={machine.assetId ?? `${machine.name} ${machine.address} ${index}`}>
        <Address text={machine.name ?? machine.address ?? 'Address not known'} />
        <span className="text-sm text-muted">
          {machine.name && machine.address && ` ${machine.address}`}
          {machine.lastSeenAt && `, last seen ${formatWhen(machine.lastSeenAt)}`}
          {machine.alsoQuantumSafe && ', quantum-safe since'}
        </span>
      </li>
    ))}
  </ul>
);
