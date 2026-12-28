import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { ApiProblem, type Schemas } from '../api/client';
import { capabilityQuery, coverageQuery, findingsQuery, policiesQuery, readinessQuery } from '../api/queries';
import { ConfirmedRow, SelectionRow, type FilterLink } from '../components/Adoption';
import { Connect, OrCheckConnections, RulesLink } from '../components/access';
import { Breakdown } from '../components/breakdown';
import { shareNoun } from '../components/crypto';
import { FigureRow, QueryView, StatusCounts } from '../components/data';
import { FindingsTable } from '../components/FindingsTable';
import { FreshnessBanner, SourceLines } from '../components/freshness';
import { StoredFigures } from '../components/storedProtection';
import { NotCovered } from '../components/NotCovered';
import { useTraffic } from '../components/traffic';
import { ErrorNotice, Notice, PageTitle, Skeleton, TableRegion } from '../components/ui';
import { WhereField } from '../components/whereField';
import { can } from '../lib/access';
import { formatAge, formatCount, formatShare, formatMoment, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { classicalLine, notKnownText, stateOf, tally } from '../lib/systems';

export function Overview() {
  const { me } = useScope();
  if (can(me, 'aggregates.read')) return <Figures />;
  return (
    <>
      <PageTitle title="All figures" />
      <ErrorNotice error={new ApiProblem(403, { code: 'forbidden' })} subject="All figures" />
    </>
  );
}

function Figures() {
  const scope = useScope();
  const query = useQuery(readinessQuery(scope));
  return (
    <>
      <PageTitle title="All figures" />
      {(can(scope.me, 'detail.read') || can(scope.me, 'code.read')) && (
        <div className="mb-8">
          <WhereField />
        </div>
      )}
      {query.isPending ? (
        <Skeleton label="figures" rows={8} showOrbit />
      ) : query.isError ? (
        <ErrorNotice error={query.error} subject="the figures" onRetry={() => void query.refetch()} />
      ) : (
        <Summary data={query.data} />
      )}
    </>
  );
}

function Summary({ data }: { data: Schemas['Readiness'] }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  // The metric counts flows matched to an in-scope service, so its rows are the matched ones.
  const rows: FilterLink = (filter) => scoped('/observations', { match: 'matched', direction: 'outbound', ...filter });
  const { notEncrypted } = useTraffic();
  const noFlows = data.observedPqKeySelection.total === 0;
  return (
    <div className="space-y-10">
      <FreshnessBanner freshness={data.freshness} asOf={data.window.asOf} details={false} />

      {noFlows && (
        <Notice title="No connections seen in this time window">
          Choose a wider time window, or <OrCheckConnections />
        </Notice>
      )}
      {/* The four questions in one size: what connections used, what servers can do, and what COVE knows. */}
      <div className="grid gap-x-12 gap-y-10 @4xl:grid-cols-2">
        <section aria-labelledby="selection">
          <SelectionRow counts={data.observedPqKeySelection} to={rows} />
          {notEncrypted > 0 && (
            <p className="mt-1.5 text-muted">
              Left out:{' '}
              {can(me, 'detail.read') ? (
                <RowsLink
                  count={notEncrypted}
                  name="without any encryption, show connections"
                  to={scoped('/observations', { direction: 'outbound', protection: 'notEncrypted' })}
                />
              ) : (
                formatCount(notEncrypted)
              )}{' '}
              without any encryption
            </p>
          )}
        </section>
        <section aria-labelledby="confirmed">
          <ConfirmedRow counts={data.confirmedPqKeyEstablishment} to={rows} />
        </section>
        <Capability />
        <Coverage />
      </div>
      <Breakdown />
      {can(me, 'plan.read') && <StoredFigures />}

      <Findings />
      <ServicesNeedingAction data={data} />
      <div className="folds">
        <Explanation data={data} />
        <NotCovered />
      </div>
    </div>
  );
}

/** The page's one fold-out: what each figure counts, over which time, and what reported it. */
function Explanation({ data }: { data: Schemas['Readiness'] }) {
  const { me, asOf } = useScope();
  const { window, freshness, observedPqKeySelection: seen } = data;
  return (
    <details>
      <summary>Where these figures come from</summary>
      <div className="mt-3 space-y-3 text-muted">
        <p>
          They cover {me.activeSite.name} from {window.from ? formatMoment(window.from) : 'the first record'} to{' '}
          {window.to ? formatMoment(window.to) : 'the latest record'}
          {asOf ? `, as known on ${formatMoment(window.asOf)}` : ''}.
        </p>
        <ul className="list-disc space-y-1.5 pl-5">
          <li>
            Connections: every encrypted connection to a known system or service. One whose method was not read counts
            in the total, not as quantum-safe.
            {seen.hybrid > 0 &&
              seen.postQuantum > 0 &&
              ` Of the ${formatCount(seen.hybrid + seen.postQuantum)} quantum-safe, ${formatCount(seen.hybrid)} used a hybrid method and ${formatCount(seen.postQuantum)} a post-quantum method alone.`}
          </li>
          <li>Confirmed connections: only those that the computer or the server itself reported as completed.</li>
          <li>
            Servers: the latest scan of each server address that clients connect to. A TLS test completes a
            connection. An SSH test only reads what the server offers, then hangs up.
          </li>
          <li>Evidence on systems: the system inventory, scan results and connections seen.</li>
          <li>Certificates: all known ones that no newer one replaced, whatever the time window.</li>
        </ul>
        {freshness.sources.length > 0 && (
          <>
            <p>These sources deliver the evidence:</p>
            <SourceLines label="Sources that deliver evidence" sources={freshness.sources} />
          </>
        )}
      </div>
    </details>
  );
}

/** A figure with nothing behind it yet: that, and what to do about it. */
function Empty({ id, title, none, connect }: { id: string; title: string; none: string; connect: string }) {
  return (
    <div className="space-y-2">
      <h2 id={id} className="figure-title @4xl:flex @4xl:min-h-[2.8rem] @4xl:items-end">
        {title}
      </h2>
      <p className="text-muted">
        {none} <Connect connect={connect} />
      </p>
    </div>
  );
}

function RowsLink({ count, name, to }: { count: number; name: string; to: string }) {
  return (
    <Link to={to} className="link font-semibold tabular-nums" aria-label={`${formatCount(count)} ${name}`}>
      {formatCount(count)}
    </Link>
  );
}

function Coverage() {
  const scope = useScope();
  const scoped = useScopedLink();
  const query = useQuery(coverageQuery(scope));
  const link = (count: number, status: string) => (
    <RowsLink
      count={count}
      name={`${status} ${count === 1 ? 'system' : 'systems'}, show systems`}
      to={scoped('/inventory/systems', { coverage: status })}
    />
  );
  return (
    <section aria-labelledby="coverage">
      <QueryView
        query={query}
        subject="discovery coverage"
        fallback={<h2 id="coverage">Do we have enough evidence on each system?</h2>}
      >
        {(data) =>
          data.fullCoverage.denominator === 0 && data.excluded === 0 ? (
            <Empty
              id="coverage"
              title="Do we have enough evidence on each system?"
              none="No systems yet."
              connect="connect an inventory"
            />
          ) : (
            <FigureRow
              id="coverage"
              title="Do we have enough evidence on each system?"
              rate={formatShare(data.fullCoverage.numerator, data.fullCoverage.denominator)}
              none="No systems yet"
              text={
                data.fullCoverage.denominator === 0
                  ? 'No systems to judge yet'
                  : `${shareNoun(data.fullCoverage.numerator, data.fullCoverage.denominator, 'system')} with full, current evidence. ${required(data)}`
              }
            >
              <StatusCounts
                items={shownCounts([
                  {
                    text: 'Full',
                    count: data.full,
                    fill: 'bg-navy',
                    to: link(data.full, 'full'),
                  },
                  {
                    text: 'Partial',
                    count: data.partial,
                    fill: 'bg-quiet',
                    to: link(data.partial, 'partial'),
                  },
                  {
                    text: 'Stale',
                    count: data.stale,
                    fill: 'fill-unknown',
                    to: link(data.stale, 'stale'),
                  },
                  {
                    text: 'Unseen',
                    count: data.unseen,
                    fill: 'fill-none',
                    to: link(data.unseen, 'unseen'),
                  },
                ])}
              />
              {data.excluded > 0 && (
                <p className="text-muted">Left out: {link(data.excluded, 'excluded')} excluded from scope</p>
              )}
            </FigureRow>
          )
        }
      </QueryView>
    </section>
  );
}

function Capability() {
  const scope = useScope();
  const scoped = useScopedLink();
  const query = useQuery(capabilityQuery(scope));
  const addresses = (count: number) => (count === 1 ? 'server address' : 'server addresses');
  const link = (count: number, status: string, name: string) => (
    <RowsLink
      count={count}
      name={`${name}, show ${count === 1 ? 'it' : 'them'}`}
      to={scoped('/inventory/endpoints', { capability: status })}
    />
  );
  return (
    <section aria-labelledby="capability">
      <QueryView
        query={query}
        subject="service capability"
        fallback={<h2 id="capability">Can our servers offer quantum-safe key exchange?</h2>}
      >
        {(data) => {
          const counts = tally(data.endpoints);
          if (counts.total === 0)
            return (
              <Empty
                id="capability"
                title="Can our servers offer quantum-safe key exchange?"
                none="No servers tested yet."
                connect="scan your network"
              />
            );
          return (
            <FigureRow
              id="capability"
              title="Can our servers offer quantum-safe key exchange?"
              rate={counts.known ? formatShare(counts.safe, counts.total) : 'Not known'}
              text={
                !counts.known
                  ? `${notKnownText(counts)}.`
                  : `${shareNoun(counts.safe, counts.total, 'server address', 'server addresses')} can. Offering it is not the same as using it.${counts.obsolete > 0 ? ' The old draft was withdrawn, so it does not count.' : ''} ${classicalLine(data.endpoints) ?? ''}`.trim()
              }
            >
              <StatusCounts
                items={shownCounts([
                  {
                    text: 'Quantum-safe',
                    count: counts.safe,
                    fill: 'bg-teal',
                    // The list behind the link also holds the old drafts, so it opens only when there are none.
                    to:
                      counts.obsolete === 0 ? (
                        link(counts.safe, 'offered', `quantum-safe ${addresses(counts.safe)}`)
                      ) : (
                        <strong>{formatCount(counts.safe)}</strong>
                      ),
                  },
                  {
                    text: 'Old draft only',
                    count: counts.obsolete,
                    fill: 'bg-classic',
                    to: <strong>{formatCount(counts.obsolete)}</strong>,
                  },
                  {
                    text: 'Not quantum-safe',
                    count: data.negative,
                    fill: 'bg-classic',
                    to: link(data.negative, 'negative', `not quantum-safe ${addresses(data.negative)}`),
                  },
                  {
                    text: 'Scans disagree',
                    count: data.conflicting,
                    fill: 'bg-classic',
                    to: link(data.conflicting, 'conflicting', `${addresses(data.conflicting)} where scans disagree`),
                  },
                  {
                    text: 'Not tested',
                    count: data.untested,
                    fill: 'fill-none',
                    to: link(data.untested, 'untested', `${addresses(data.untested)} not tested`),
                  },
                ])}
              />
            </FigureRow>
          );
        }}
      </QueryView>
    </section>
  );
}

const TOP = 10;

/** Entries at zero say nothing. */
const shownCounts = <Item extends { count: number }>(items: readonly Item[]) => items.filter(({ count }) => count > 0);

const AREA: Record<string, string> = { scanner: 'a scan', observation: 'traffic seen' };

/** What "full" asks for differs per site, so the page says it instead of letting it clash with "no traffic seen". */
function required(data: Schemas['Coverage']): string {
  const areas = [...new Set(data.systems.flatMap((system) => system.areas.map(({ area }) => area)))];
  if (areas.length === 0) return '';
  const names = areas.map((area) => AREA[area] ?? area).join(' and ');
  return areas.includes('observation')
    ? `Here that means ${names}.`
    : `Here that means ${names}. Traffic is not part of it, so a system can be full and still show no traffic below.`;
}

function Findings() {
  const scope = useScope();
  const { site, me } = scope;
  const scoped = useScopedLink();
  const allowed = can(me, 'findings.read');
  const query = useQuery({
    ...findingsQuery(site, { status: 'active' }),
    enabled: allowed,
  });
  const policies = useQuery({ ...policiesQuery(site), enabled: allowed });
  const capability = useQuery(capabilityQuery(scope));
  const rules = (policies.data?.items ?? []).flatMap((profile) =>
    profile.versions.filter(({ status }) => status === 'active').flatMap((version) => version.rules.rules),
  );
  const judged = (service: string | null) =>
    rules.some(
      ({ purpose, scope: { services } = {} }) =>
        purpose === 'keyEstablishment' &&
        (!services || services.some((name) => name.toLowerCase() === service?.toLowerCase())),
    );
  // A server that fails the test but that no rule speaks about never raises a finding, so it is counted here.
  const uncovered = (capability.data?.endpoints ?? []).filter(
    (endpoint) => stateOf(endpoint) === 'unsafe' && !judged(endpoint.serviceName),
  ).length;
  const uncoveredText = uncovered > 0 && policies.data && (
    <p className="mt-2">
      {plural(uncovered, 'server address', 'server addresses')} {uncovered === 1 ? 'is' : 'are'} not quantum-safe and no
      rule covers {uncovered === 1 ? 'it' : 'them'}.{' '}
      <Link to={scoped('/systems', { state: 'unsafe' })}>See {uncovered === 1 ? 'it' : 'them'} in Systems</Link>
    </p>
  );
  if (!allowed) return null;
  return (
    <section aria-labelledby="findings" className="section">
      <h2 id="findings">What needs fixing</h2>
      <QueryView query={query} subject="findings">
        {({ items, total }) =>
          items.length === 0 && policies.data && rules.length === 0 ? (
            <Notice title="No rules are active, so nothing is checked against a deadline">
              <RulesLink />
            </Notice>
          ) : items.length === 0 ? (
            <Notice title="Nothing is open">
              No rule has an open failure. Systems without evidence are not judged, so check the coverage figure
              above.
            </Notice>
          ) : (
            <>
              <FindingsTable name="Prioritized findings table" rows={items.slice(0, TOP)} />
              <p className="mt-1.5 text-xs text-muted">
                Most urgent first.{' '}
                <Link className="link" to={scoped('/findings')}>
                  See all {plural(total, 'open finding')}
                </Link>
              </p>
            </>
          )
        }
      </QueryView>
      {uncoveredText}
    </section>
  );
}

/** Why a service is listed, in the words of the figures above. A reason that no count carries follows, as COVE wrote it. */
function reasonsOf({ keySelection, segmentCount, unobservedSegments, reasons }: Schemas['ServiceSummary']): string {
  const { classical, unknown } = keySelection;
  const said = [
    ...(classical > 0 ? [`${plural(classical, 'connection')} not quantum-safe`] : []),
    ...(unknown > 0 ? [`${formatCount(unknown)} method not read`] : []),
    ...(unobservedSegments > 0
      ? [`no traffic seen on ${formatCount(unobservedSegments)} of ${plural(segmentCount, 'path step')}`]
      : []),
    ...(segmentCount === 0 ? ['no service path on record'] : []),
    ...reasons,
  ].join('; ');
  return said.charAt(0).toUpperCase() + said.slice(1);
}

function ServicesNeedingAction({ data }: { data: Schemas['Readiness'] }) {
  const scoped = useScopedLink();
  return (
    <section aria-labelledby="action" className="section">
      <h2 id="action">Services that need attention</h2>
      {data.servicesNeedingAction.length === 0 ? (
        <Notice title="No service needs attention">Based on the evidence for this time window.</Notice>
      ) : (
        <TableRegion label="Services that need attention table">
          {/* On a phone each service is a block of its own: name, owner, reasons, last traffic. */}
          <table className="data-table @max-2xl:block">
            <thead className="@max-2xl:sr-only">
              <tr>
                <th scope="col">Service</th>
                <th scope="col">Owner</th>
                <th scope="col">Why</th>
                <th scope="col">Traffic last seen</th>
              </tr>
            </thead>
            <tbody className="@max-2xl:block">
              {data.servicesNeedingAction.map((service) => (
                <tr
                  key={service.id}
                  className="@max-2xl:block @max-2xl:border-b @max-2xl:border-line @max-2xl:py-2 @max-2xl:last:border-b-0 @max-2xl:[&>td]:block @max-2xl:[&>td]:border-0 @max-2xl:[&>td]:py-0.5"
                >
                  <td>
                    <Link className="link font-medium" to={scoped(`/services/${service.id}`)}>
                      {service.name}
                    </Link>
                  </td>
                  <td>{service.owner?.name ?? 'No owner on record'}</td>
                  <td>{reasonsOf(service)}</td>
                  <td className="whitespace-nowrap">
                    {service.lastObservedAt
                      ? `Traffic ${formatAge(service.lastObservedAt, data.window.asOf)}`
                      : 'No traffic seen'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </TableRegion>
      )}
    </section>
  );
}
