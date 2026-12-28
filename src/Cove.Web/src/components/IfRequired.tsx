import { useQuery } from '@tanstack/react-query';
import type { Schemas } from '../api/client';
import { serviceClientsQuery } from '../api/queries';
import { formatCount, formatPeriod, formatWhen, plural, releaseLabel } from '../lib/format';
import { useScope } from '../lib/scope';
import { Address } from './address';

/** How many addresses stand open. The rest of a long list folds. */
const SHOWN = 3;

const VERDICTS = [
  { verdict: 'lose', text: 'would lose the connection', tone: 'font-semibold text-bad' },
  { verdict: 'notKnown', text: 'cannot be judged', tone: 'font-semibold' },
  { verdict: 'keep', text: 'would keep it', tone: 'font-semibold' },
] as const;

/**
 * Who would lose the connection if a server required more, from the connections seen. A reading, not a promise. The section above it
 * shows an error of the same answer, so this one stays silent.
 */
export function IfRequired({ serviceId }: { serviceId: string }) {
  const { data } = useQuery(serviceClientsQuery(useScope(), serviceId));
  if (!data || data.ifRequired.length === 0) return null;
  const { from, to } = data.window;
  const first = data.ifRequired.slice(0, SHOWN);
  const rest = data.ifRequired.slice(SHOWN);
  return (
    <section aria-labelledby="if-required" className="section">
      <h2 id="if-required">Before you make it a requirement</h2>
      <p className="mb-3 max-w-[var(--cove-measure)] text-muted">
        {(data.clientsNotJudged ?? 0) > 0 && `${plural(data.clientsNotJudged ?? 0, 'more client')} not judged: only the ones seen last are. `}
        Clients {from && to ? `seen ${formatPeriod(from, to)}` : 'seen in this time window'}. A monthly job may not be among them.
      </p>
      <Servers of={first} hidden={data.detailHidden} />
      {rest.length > 0 && (
        <details className="mt-3">
          <summary className="w-fit text-muted">{plural(rest.length, 'more address', 'more addresses')}</summary>
          <Servers of={rest} hidden={data.detailHidden} />
        </details>
      )}
      {data.moreIfRequired > 0 && (
        <p className="mt-3 text-muted">{plural(data.moreIfRequired, 'more address', 'more addresses')} not listed.</p>
      )}
    </section>
  );
}

const Servers = ({ of, hidden }: { of: Schemas['ServerRequirement'][]; hidden: boolean }) => (
  <div className="space-y-3">
    {of.map((server, index) => (
      <article key={`${server.hostname} ${server.port} ${index}`} className="panel">
        <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 border-b border-line px-4 py-2">
          <h3 className="font-mono">
            <Address
              text={
                server.hostname
                  ? `${server.hostname}${server.port ? `:${server.port}` : ''}`
                  : server.port
                    ? `Port ${server.port}`
                    : 'Address not known'
              }
            />
          </h3>
          {!server.accepts && <p className="text-sm text-muted">Not known to accept quantum-safe key exchange</p>}
        </div>
        <div className="divide-y divide-line">
          <Requirement what="quantum-safe key exchange" of={server.quantumSafe} hidden={hidden} />
          {server.tls13 && <Requirement what="TLS 1.3" of={server.tls13} hidden={hidden} />}
        </div>
        {server.oneSided && (
          <p className="border-t border-line px-4 py-2 text-sm text-muted">
            A log here names only clients without quantum-safe key exchange, so others can be missing.
          </p>
        )}
      </article>
    ))}
  </div>
);

function Requirement({ what, of, hidden }: { what: string; of: Schemas['Requirement']; hidden: boolean }) {
  return (
    <details className="px-4 py-2">
      <summary>
        <span>
          If this server required {what}:{' '}
          {VERDICTS.map(({ verdict, text, tone }, index) => (
            <span key={verdict}>
              {index > 0 && ', '}
              <span className={of[verdict] > 0 ? tone : 'font-normal text-muted'}>
                {formatCount(of[verdict])} {text}
              </span>
            </span>
          ))}
        </span>
      </summary>
      <div className="space-y-3 pt-2 pb-1 pl-[1.35rem]">
        {VERDICTS.map(({ verdict, text }) => {
          const groups = of.groups.filter((group) => group.verdict === verdict);
          if (groups.length === 0) return null;
          return (
            <div key={verdict}>
              <h4 className="font-semibold first-letter:uppercase">{text}</h4>
              <ul className="space-y-1.5">
                {groups.map((group, index) => (
                  <li key={index}>
                    <Clients group={group} hidden={hidden} />
                  </li>
                ))}
              </ul>
            </div>
          );
        })}
        {of.moreGroups > 0 && <p className="text-muted">{plural(of.moreGroups, 'more program')} not listed.</p>}
        {of.unnamed > 0 && (
          <p className="text-muted">
            {plural(of.unnamed, 'connection')} {of.unnamed === 1 ? 'names' : 'name'} no client and{' '}
            {of.unnamed === 1 ? 'is' : 'are'} not counted.
          </p>
        )}
      </div>
    </details>
  );
}

function Clients({ group, hidden }: { group: Schemas['RequirementClients']; hidden: boolean }) {
  const { program, release, clients, seen, reason } = group;
  const name = release ? releaseLabel(release) : (program ?? (hidden ? 'Program not known, or not shown to your role' : 'Program not known'));
  return (
    <>
      {name}
      {release && program && <span className="text-muted"> in {program}</span>} on {plural(clients, 'machine')}.{' '}
      <span className="text-muted">{reason}</span>
      {seen.length > 0 && (
        <span className="block text-sm text-muted">
          {seen.map((machine, index) => (
            <span key={index}>
              {index > 0 && ', '}
              <Address text={machine.name ?? machine.address ?? 'Address not known'} />
              {machine.lastSeenAt && ` (${formatWhen(machine.lastSeenAt)})`}
            </span>
          ))}
          {clients > seen.length && `, and ${formatCount(clients - seen.length)} more`}
        </span>
      )}
    </>
  );
}
