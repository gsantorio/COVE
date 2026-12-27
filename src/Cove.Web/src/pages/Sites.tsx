import { useQueries, useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { capabilityQuery, readinessQuery } from '../api/queries';
import { Mark } from '../components/data';
import { agoText } from '../components/freshness';
import { SitesPanel } from '../components/sites';
import { PageTitle } from '../components/ui';
import { useAccount } from '../lib/account';
import { formatShareInFull, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { notKnownText, tally } from '../lib/systems';

type Site = Schemas['SiteRef'];
type Loaded<Data> = { data: Data | undefined; isPending: boolean; isError: boolean; refetch: () => unknown };

/** The share a site is ranked by. A site whose tests give no figure, or that could not be read, has none and goes last. */
function shareOf(capability: Schemas['Capability'] | undefined): number {
  if (!capability) return 3;
  const { known, safe, total } = tally(capability.endpoints);
  return known ? safe / total : 2;
}

/** The same figures for every site the person may open, each asked for within its own site. */
export function Sites() {
  const { me, from, to, asOf } = useScope();
  const account = useAccount();
  const capability = useQueries({
    queries: me.sites.map((site) => capabilityQuery({ site: site.code, from, to, asOf })),
  });
  const rows = me.sites.map((site, index) => ({
    site,
    capability: capability[index],
    share: shareOf(capability[index]?.data),
  }));
  // The order is settled once, when every site has answered, so no row moves under the reader's eyes twice.
  if (capability.every((query) => !query.isPending))
    rows.sort((a, b) => a.share - b.share || a.site.name.localeCompare(b.site.name));
  return (
    <>
      <PageTitle title="Compare sites" aside={account?.instanceAdministrator && <SitesPanel />}>
        {me.sites.length > 1 ? 'Lowest share of quantum-safe servers first.' : 'You have access to one site.'}
      </PageTitle>
      <ul aria-label="Colors in the bars" className="mb-4 flex flex-wrap gap-x-5 gap-y-1 text-sm text-muted">
        <li className="flex items-center gap-1.5">
          <Mark fill="bg-teal" /> quantum-safe
        </li>
        <li className="flex items-center gap-1.5">
          <Mark fill="bg-classic" /> not quantum-safe
        </li>
        <li className="flex items-center gap-1.5">
          <Mark fill="fill-unknown" /> method not read
        </li>
        <li className="flex items-center gap-1.5">
          <Mark fill="fill-none" /> not tested or nothing known
        </li>
      </ul>
      {/* Laid out as a grid, which takes a table's own meaning away in some browsers: the roles give it back. */}
      <div role="table" aria-label="All your sites" className="table-region">
        <div role="row" className={`${ROW} py-2 text-sm text-quiet`}>
          <span role="columnheader">Site</span>
          <span role="columnheader" className={SERVERS}>
            Quantum-safe servers
          </span>
          <span role="columnheader" className={TRAFFIC}>
            Quantum-safe share of encrypted traffic
          </span>
          <span role="columnheader" className={DELIVERY}>
            Last delivery
          </span>
        </div>
        {rows.map(
          ({ site, capability }) => capability && <SiteRow key={site.code} site={site} capability={capability} />,
        )}
      </div>
      <details className="mt-8 max-w-[var(--cove-measure)] text-muted">
        <summary>How these figures are counted</summary>
        <p className="mt-2">
          Each site is counted by itself, for the time window above. Nothing is added across sites: two sites can know
          the same server.
        </p>
        <ul className="mt-2 list-disc space-y-1 pl-5">
          <li>
            Servers: those whose newest scan found quantum-safe key exchange, of all known, tested or not. With half or
            more of the tests out of date, there is no figure.
          </li>
          <li>
            Traffic: the encrypted connections that were quantum-safe, of all matched to a service. One whose method
            could not be read stays in the total. Connections with no encryption are left out.
          </li>
          <li>Last delivery: how long ago anything last arrived.</li>
        </ul>
      </details>
    </>
  );
}

/** One line per site. Where there is no room for that, the name and the age stand over the two bars. */
const ROW =
  'grid grid-cols-2 items-start gap-x-5 gap-y-1.5 border-b border-line last:border-b-0 @4xl:items-center @4xl:grid-cols-[minmax(7rem,1fr)_minmax(0,2.4fr)_minmax(0,3fr)_6.5rem]';
const SERVERS = 'order-3 @4xl:order-none';
const TRAFFIC = 'order-4 @4xl:order-none';
const DELIVERY = 'order-2 text-right @4xl:order-none @4xl:text-left';

/** A figure that failed to load is said to have failed, next to the ones that did load. */
function Value<Data>({ query, show }: { query: Loaded<Data>; show: (data: Data) => ReactNode }) {
  if (query.data !== undefined) return show(query.data);
  if (!query.isError) return <span className="text-muted">Loading…</span>;
  return (
    <span>
      Could not be loaded{' '}
      <button type="button" className="link min-h-[24px]" onClick={() => void query.refetch()}>
        Try again
      </button>
    </span>
  );
}

/** One bar over the same width for every site, so that the bars can be compared, and its share in words. */
function Bar({
  safe,
  unsafe,
  rest,
  words,
  children,
}: {
  safe: number;
  unsafe: number;
  /** What is in the total and not known: hatched where a connection's method was not read, outlined where nothing was tested. */
  rest: { fill: 'fill-unknown' | 'fill-none'; count: number };
  words: string;
  children: ReactNode;
}) {
  const parts = [{ fill: 'bg-teal', count: safe }, { fill: 'bg-classic', count: unsafe }, rest].filter(
    ({ count }) => count > 0,
  );
  return (
    <div className={`grid items-center gap-x-3 gap-y-1 ${words}`}>
      <div aria-hidden="true" className="grow keep-color strip h-[14px]">
        {parts.length === 0 ? (
          <span className="fill-none flex-1" />
        ) : (
          parts.map(({ fill, count }) => (
            <span key={fill} className={`min-w-1 basis-0 ${fill}`} style={{ flexGrow: count }} />
          ))
        )}
      </div>
      <span className="leading-tight">{children}</span>
    </div>
  );
}

const NotKnown = ({ why }: { why: string }) => (
  <>
    Not known <span className="block text-sm text-muted">{why}</span>
  </>
);

function Servers({ endpoints }: Schemas['Capability']) {
  const counts = tally(endpoints);
  const { known, safe, unsafe, untested, total } = counts;
  return (
    <Bar
      safe={safe}
      unsafe={unsafe}
      rest={{ fill: 'fill-none', count: untested }}
      words="@4xl:grid-cols-[minmax(4rem,1fr)_9rem]"
    >
      {known ? (
        formatShareInFull(safe, total)
      ) : (
        <NotKnown why={total === 0 ? 'no servers seen' : notKnownText(counts)} />
      )}
    </Bar>
  );
}

function Traffic({ observedPqKeySelection: counts }: Schemas['Readiness']) {
  const { numerator, denominator } = counts.pqRate;
  return (
    <Bar
      safe={numerator}
      unsafe={counts.classical}
      rest={{ fill: 'fill-unknown', count: counts.unknown }}
      words="@4xl:grid-cols-[minmax(4rem,1fr)_10.5rem]"
    >
      {denominator === 0 ? (
        'None seen'
      ) : numerator + counts.classical === 0 ? (
        <NotKnown why={`${plural(denominator, 'connection')}, method not read`} />
      ) : (
        formatShareInFull(numerator, denominator)
      )}
    </Bar>
  );
}

function SiteRow({ site, capability }: { site: Site; capability: Loaded<Schemas['Capability']> }) {
  const current = useScope();
  const scoped = useScopedLink();
  const { from, to, asOf } = current;
  const readiness = useQuery(readinessQuery({ site: site.code, from, to, asOf }));
  return (
    <div role="row" className={`${ROW} min-h-[46px] py-2 @4xl:py-1.5`}>
      <span role="rowheader" className="font-semibold [overflow-wrap:anywhere]">
        <Link to={scoped('/', { site: site.code })} className="inline-flex min-h-[24px] items-center">
          {site.name}
        </Link>
        {site.code === current.site && <span className="font-normal text-muted"> (open now)</span>}
      </span>
      <div role="cell" className={SERVERS}>
        <Value query={capability} show={Servers} />
      </div>
      <div role="cell" className={TRAFFIC}>
        <Value query={readiness} show={Traffic} />
      </div>
      <span role="cell" className={`text-sm text-muted ${DELIVERY}`}>
        <Value
          query={readiness}
          show={({ freshness, window }) =>
            freshness.latestIngestAt ? agoText(freshness.latestIngestAt, window.asOf) : 'Nothing delivered yet'
          }
        />
      </span>
    </div>
  );
}
