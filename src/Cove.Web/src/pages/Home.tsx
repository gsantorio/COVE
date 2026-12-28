import { useQuery } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import {
  capabilityHistoryQuery,
  capabilityQuery,
  certificateAlertsQuery,
  certificatesQuery,
  connectorStatusQuery,
  coverageQuery,
  diversQuery,
  exposureQuery,
  matchesQuery,
  pressingGoalQuery,
  readinessQuery,
  scheduleQuery,
  trafficGroupsQuery,
} from '../api/queries';
import { Address } from '../components/address';
import { CertificateTimeline } from '../components/certificateTimeline';
import { SinceYesterday } from '../components/changes';
import { Card } from '../components/charts';
import { Mark } from '../components/data';
import { Dial } from '../components/dial';
import { FellBackLine } from '../components/FellBack';
import { ServerTrend } from '../components/serverTrend';
import { ATTENTION, SOURCE_STATE } from '../components/sourceDetail';
import { TrafficFigures, useTraffic } from '../components/traffic';
import { keyExchangeWork, useOpenWorkState, workOf, type OpenWork } from '../components/openWork';
import { OwnCertificateNotice } from '../components/ownCertificate';
import { Badge, ErrorNotice, Skeleton, type Tone } from '../components/ui';
import { TakesFigure } from '../components/whatItTakes';
import { PassOn } from '../components/access';
import { can, eitherRole, rolesWith } from '../lib/access';
import { useFirstView } from '../lib/arrival';
import { addressesOf, certificateHash, certificateTally, cutText, distrustText, earlyText, firingOnce, inUse, nameOf, NEW_CHAIN, renewsItself, stopsEarly } from '../lib/certificates';
import { formatAge, formatCount, formatDayOf, formatShare, formatShareInFull, formatMoment, plural } from '../lib/format';
import { pressingText } from '../lib/goals';
import { useScope, useScopedLink } from '../lib/scope';
import { usePhone } from '../lib/screen';
import {
  expiring,
  EXPIRY_WARNING_DAYS,
  expiryText,
  expiryTone,
  notKnownText,
  outdated,
  ownersOf,
  staleSince,
  stateOf,
  systemRows,
  tally,
  type SystemEndpoint,
  type SystemRow,
} from '../lib/systems';
import { todoFor } from '../lib/takes';
import { HARVEST, spanText, threatText } from '../lib/threat';

const DAY_MS = 86_400_000;
const FIXES_SHOWN = 8;
/** Who starts a scan, to begin a sentence for a reader who cannot. */
const SCANS = 'An ' + eitherRole(rolesWith('connectors.write'));
/** Up to this many certificates each one is its own block. Above it the strip is one bar in proportion. */
const STRIP_BLOCKS = 40;

/** `to` and `action` are left out when the step is somebody else's to take: the text then says whose. */
type Step = { title: ReactNode; text: string; to?: string; action?: string; filter?: Record<string, string>; hash?: string };

/** The first screen: one answer, one thing to do next, and what there is to fix. Every other figure has its own page. */
export function Home() {
  useEffect(() => {
    document.title = 'Home · COVE';
  }, []);
  return <Summary />;
}

function Summary() {
  const scope = useScope();
  const scoped = useScopedLink();
  const arriving = useFirstView();
  const phone = usePhone();
  const detail = can(scope.me, 'detail.read');
  // The help desk reads certificates, but not traffic.
  const seesCertificates = can(scope.me, 'certificates.read');
  const capability = useQuery(capabilityQuery(scope));
  const certificates = useQuery({ ...certificatesQuery(scope.site, {}), enabled: seesCertificates });
  const readiness = useQuery(readinessQuery(scope));
  // The help desk does not read the owners. Connections are for platform administrators and integration operators.
  const aggregates = can(scope.me, 'aggregates.read');
  const connections = can(scope.me, 'connectors.read');
  const divers = useQuery({ ...diversQuery(scope.site), enabled: connections });
  const health = useQuery({ ...connectorStatusQuery(scope.site), enabled: connections });
  // What a person can act on: the open questions on the Unplaced traffic page, so this page and that one agree.
  const unplaced = useQuery({ ...matchesQuery(scope.site, { status: 'open' }), enabled: detail });
  const alerts = useQuery({ ...certificateAlertsQuery(scope.site), enabled: seesCertificates });
  const exposure = useQuery({
    ...exposureQuery(scope.site, undefined, scope.asOf),
    enabled: can(scope.me, 'plan.read'),
  });
  const coverage = useQuery({ ...coverageQuery(scope), enabled: aggregates });
  const plan = useQuery({ ...scheduleQuery(scope.site), enabled: can(scope.me, 'plan.read') });
  // A goal is about today, so a look at the past says nothing of it.
  const goals = useQuery({ ...pressingGoalQuery(scope.site), enabled: can(scope.me, 'plan.read') });
  const goal = scope.asOf ? null : goals.data?.goal;
  const { work, pending: readingWork } = useOpenWorkState();
  // The server chart always shows a month up to the end of the chosen window, so a one-day window still has a past.
  const month = { ...scope, from: new Date(Date.parse(scope.to) - 30 * DAY_MS).toISOString().replace('.000Z', 'Z') };
  const history = useQuery(capabilityHistoryQuery(month));

  if (
    capability.isPending ||
    readiness.isPending ||
    (seesCertificates && certificates.isPending) ||
    (connections && divers.isPending) ||
    // It can change the next step, and a button must not become another one under the pointer.
    readingWork
  )
    return (
      <>
        <h1 className="sr-only">Home</h1>
        <Skeleton label="home" rows={6} showOrbit />
      </>
    );
  if (capability.isError || readiness.isError)
    return (
      <>
        <h1 className="sr-only">Home</h1>
        <ErrorNotice
          error={capability.error ?? readiness.error}
          subject="the summary"
          onRetry={() => void Promise.all([capability.refetch(), readiness.refetch()])}
        />
      </>
    );

  const { endpoints } = capability.data;
  const counts = tally(endpoints);
  const { total } = counts;
  const held = certificates.data?.items ?? [];
  const certified = certificates.data && certificateTally(held);
  const systems = systemRows(endpoints, held);
  const newest = readiness.data.freshness.latestIngestAt;
  const fixes = fixesOf(systems, firingOnce(alerts.data?.items ?? []), held, work, connections);

  // A source that has stopped reporting leaves every figure on this page getting older without saying so.
  const diverSources = new Set((divers.data?.items ?? []).map((diver) => diver.sourceCode));
  const quiet = [
    ...(divers.data?.items ?? []).filter((diver) => diver.overdue).map((diver) => `${diver.name} has gone silent`),
    ...(health.data?.items ?? [])
      .filter((source) => !diverSources.has(source.code) && ATTENTION.includes(source.status))
      .map((source) => `${source.name}: ${SOURCE_STATE[source.status].text.toLowerCase()}`),
  ];
  const early = inUse(held).filter(stopsEarly);
  const step = nextStep(fixes, quiet, unplaced.data, connections);

  // Nothing was ever checked: how to begin takes the place of an empty dial, an empty history and an empty list.
  const first = total === 0;
  const open = total - counts.safe;

  const servers = first ? (
    <FirstRun />
  ) : (
    <div className="grid grid-cols-[min(190px,52vw)_minmax(0,1fr)] items-center gap-x-4 @max-[14rem]:grid-cols-[minmax(0,1fr)_auto] @max-[14rem]:gap-x-2 @max-[10rem]:grid-cols-1 @max-[10rem]:gap-y-4 min-[711px]:row-start-3 min-[711px]:block">
      <div className="space-y-3">
        <Dial
          animated={arriving}
          safe={counts.safe}
          unsafe={counts.unsafe}
          untested={counts.untested}
          figure={counts.known ? formatShare(counts.safe, total) : 'Not known'}
        >
          {counts.known ? (
            <Link to={scoped('/systems')} className="link after:absolute after:-inset-x-[24%] after:-inset-y-16 @max-[9.5rem]:after:inset-0">
              {/* A percent never stands without its counts. */}
              {total >= 100 && `${formatCount(counts.safe)} of ${formatCount(total)} `}
              server addresses are quantum-safe
            </Link>
          ) : (
            'too few current tests'
          )}
        </Dial>
        <NotSafe counts={counts} />
      </div>
      <ul aria-label="Counts" className="space-y-3 min-[711px]:hidden">
        <Count
          name="Servers"
          to="/systems"
          value={counts.known ? formatShareInFull(counts.safe, total) : 'Not known'}
        />
        <TrafficCount />
        {seesCertificates && (
          <Count
            name="Certificates"
            to="/certificates"
            value={
              !certified
                ? 'Not loaded'
                : certified.total === 0
                  ? 'None seen yet'
                  : formatShareInFull(certified.safe, certified.total)
            }
          />
        )}
      </ul>
    </div>
  );
  const why = open > 0 && (
    <div className="space-y-2 text-muted min-[711px]:col-span-2 min-[711px]:row-start-2">
      <p className="text-pretty">
        {counts.unsafe > 0
          ? 'Until every server is quantum-safe, someone could record traffic today and read it once a strong quantum computer exists. '
          : 'Until every server is tested, it is not known whether a strong quantum computer could one day read traffic recorded today. '}
        This is a risk for later, not a fault today.
      </p>
      {counts.stale > 0 && (
        <p className="text-sm">
          Old tests do not count. The last one was on {formatDayOf(counts.lastTest)}.{' '}
          {connections ? <Link to={scoped('/integrations')}>Scan again</Link> : `${SCANS} can scan again.`}
        </p>
      )}
    </div>
  );
  const pictures = first
    ? detail || readiness.data.observedPqKeySelection.total > 0 || (certified?.total ?? 0) > 0
    : aggregates || seesCertificates;
  const figures = (
    <div
      className={`space-y-6 max-[711px]:border-t max-[711px]:border-line max-[711px]:pt-5 ${first ? 'min-[711px]:col-span-2' : 'min-[711px]:col-start-2 min-[711px]:row-start-3'}`}
    >
      {pictures && (
        <div className="grid gap-x-14 gap-y-6 @[96rem]:grid-cols-2">
          <Traffic first={first} />
          {seesCertificates && (
            <Certificates
              first={first}
              held={held}
              cut={certificates.data?.cut ?? false}
              failed={certificates.isError}
            />
          )}
        </div>
      )}
      <p className="text-sm text-muted">
        {aggregates && (
          <>
            <Link to={scoped('/figures')}>All figures</Link>
            {' · '}
          </>
        )}
        {newest
          ? `Last delivery is ${formatAge(newest, readiness.data.window.asOf)}.`
          : 'Nothing delivered yet.'}
        {scope.me.sites.length > 1 && (
          <>
            {' '}
            <Link to={scoped('/sites')}>Compare your {scope.me.sites.length} sites</Link>
          </>
        )}
      </p>
    </div>
  );
  const next = !first && (
    <section aria-labelledby="next" className="max-[711px]:border-t max-[711px]:border-line max-[711px]:pt-4">
      <h2 id="next" className="text-sm font-normal text-muted">
        Next step
      </h2>
      <p className="mt-1 text-xl font-semibold text-balance">{step.title}</p>
      <p className="mt-1 mb-3 text-muted">{step.text}</p>
      {step.to && (
        <Link to={scoped(step.to, step.filter) + (step.hash ?? '')} className="cue btn btn-primary no-underline max-[711px]:w-full">
          {step.action}
        </Link>
      )}
      {plan.data?.milestones.length === 0 && goals.data?.total === 0 && (
        <p className="mt-3 text-sm text-muted">
          No plan yet. <Link to={scoped('/plan')}>Add the first milestone</Link>
        </p>
      )}
      {goal && (
        <p className="mt-3 text-sm [overflow-wrap:anywhere] text-muted">
          Goal <Link to={scoped('/plan')}>“{goal.name}”</Link> {pressingText(goal)}
        </p>
      )}
    </section>
  );
  const risk = <BiggestRisk exposures={exposure.data} services={readiness.data.servicesNeedingAction} said={open > 0} />;

  return (
    <div className={`space-y-10 ${arriving ? 'arriving' : ''}`}>
      <OwnCertificateNotice />
      {/*
       * The order in the document is the order on the screen, so Tab follows the eye. A phone has the next step early and
       * the longer parts behind it. From 711px the dial stands beside the pictures, with the risk and the next step under
       * them, or on their right on a wide screen.
       */}
      <section
        aria-labelledby="answer"
        className="flex flex-col gap-y-5 min-[711px]:grid min-[711px]:grid-cols-[16rem_minmax(0,1fr)] min-[711px]:items-start min-[711px]:gap-x-9 @[60rem]:grid-cols-[17rem_minmax(0,1fr)_15rem] @[60rem]:grid-rows-[auto_auto_1fr] @6xl:grid-cols-[21rem_minmax(0,1fr)_16rem] @[96rem]:grid-cols-[23rem_minmax(0,1fr)_20rem] @[96rem]:gap-x-14"
      >
        <div className="min-[711px]:col-span-2">
          <p className="text-sm text-muted">Are we ready for quantum computers?</p>
          <h1 id="answer" className="mt-1 text-4xl text-balance">
            {headline(counts, certified)}
          </h1>
        </div>

        {phone ? (
          <>
            {servers}
            {next}
            {why}
            {figures}
            {risk}
          </>
        ) : (
          <>
            {why}
            {servers}
            {figures}
            <div className="empty:hidden col-span-2 grid gap-x-9 gap-y-7 border-t border-line pt-5 has-[>:nth-child(2)]:grid-cols-2 @[60rem]:col-span-1 @[60rem]:col-start-3 @[60rem]:row-span-3 @[60rem]:row-start-1 @[60rem]:flex @[60rem]:flex-col @[60rem]:self-stretch @[60rem]:border-t-0 @[60rem]:border-l @[60rem]:pt-0 @[60rem]:pl-7">
              {risk}
              {next}
            </div>
          </>
        )}
      </section>

      {(!first || fixes.length > 0 || early.length > 0) && (
        <ToFix
          fixes={fixes}
          early={early}
          endpoints={endpoints}
          owners={coverage.data && ownersOf(coverage.data)}
          certificates={!seesCertificates ? 'hidden' : certificates.isError || alerts.isError ? 'failed' : 'seen'}
        />
      )}

      {!first && aggregates && (
        <div className="space-y-2">
          <SinceYesterday />
          <FellBackLine />
        </div>
      )}

      {((!first && !history.isPending) || held.length > 0) && (
        <div className="grid gap-x-12 gap-y-10 @4xl:grid-cols-2 @4xl:[&>:only-child]:col-span-2">
          {!first && history.data && (
            <div className="section empty:hidden">
              <ServerTrend history={history.data} from={month.from.slice(0, 10)} to={lastDay(scope.to)} />
            </div>
          )}
          {!first && history.isError && (
            <Card title="Server addresses over time">
              <p className="text-muted">This chart could not be loaded. Reload to try again.</p>
            </Card>
          )}
          {held.length > 0 && (
            <Card title="Certificates by time left" aside={<Link to={scoped('/certificates')}>See all</Link>}>
              <CertificateTimeline certificates={held} />
            </Card>
          )}
        </div>
      )}

      <Meaning />
    </div>
  );
}

/**
 * One thing to do: a silent source, then a certificate about to end, an overdue finding, a server to upgrade, a certificate somebody asked
 * to hear about early, a server to test, a certificate nobody uses, and the rest. For what is in "To fix" that is the order of URGENCY.
 */
function nextStep(
  fixes: readonly Fix[],
  quiet: readonly string[],
  unplaced: { total: number; items: readonly Schemas['MatchCandidate'][] } | undefined,
  connections: boolean,
): Step {
  // A scan is started on Connections. Who cannot open that page is told who can, and gets no button to it.
  const scan = connections ? { to: '/integrations', action: 'Go to Connections' } : {};
  if (quiet.length > 0)
    return {
      title:
        quiet.length === 1
          ? 'Check a connection that stopped delivering'
          : `Check ${quiet.length} connections that stopped delivering`,
      text: `${quiet.join('. ')}. Until you fix that, this page is only as new as the last delivery.`,
      to: '/integrations',
      action: 'Go to Connections',
    };
  const first = (kind: Fix['kind']) => fixes.find((fix) => fix.kind === kind);
  const soon = first('expiring');
  if (soon) return renewal(soon);
  const late = first('overdue');
  if (late)
    return {
      title: (
        <>
          Finish overdue work on <Host name={late.name} />
        </>
      ),
      text: `${late.why}. ${late.todo}.`,
      ...late.link,
      action: late.link?.filter ? 'Open the findings' : 'Open the finding',
    };
  const at = (kind: Fix['kind']) =>
    fixes.filter((fix) => fix.kind === kind).flatMap((fix) => fix.addresses.map((address) => ({ ...fix, address })));
  const weak = at('unsafe');
  if (weak[0])
    return weak.length > 1
      ? {
          title: `Fix ${plural(weak.length, 'server address', 'server addresses')}`,
          text: 'They are not quantum-safe. What each one takes is on Systems.',
          to: '/systems',
          filter: { state: 'unsafe' },
          action: 'See what each one takes',
        }
      : {
          title: (
            <>
              {weak[0].next?.verb ?? 'Fix'} <Host name={weak[0].address} />
            </>
          ),
          text: `${weak[0].why}. ${weak[0].next?.how ?? ''}`,
          to: '/systems',
          filter: { system: weak[0].name },
          action: 'See how to fix it',
        };
  const early = first('alert');
  if (early) return renewal(early);
  const untested = at('untested');
  const idle = first('unused');
  if (untested[0]) {
    const many = untested.length > 1;
    const count = plural(untested.length, 'server address', 'server addresses');
    const host = <Host name={untested[0].address} />;
    const why = many
      ? 'No current test covers them. A scan shows whether they are quantum-safe.'
      : `${untested[0].why}. A scan shows whether it is quantum-safe.`;
    return connections
      ? { title: many ? `Scan ${count}` : <>Scan {host}</>, text: why, ...scan }
      : { title: many ? `${count} need a scan` : <>{host} needs a scan</>, text: `${why} ${SCANS} can start one.` };
  }
  if (idle) return renewal(idle);
  if (unplaced && unplaced.total > 0) {
    // The page asks two things: where some traffic belongs, and whether two records are one machine or system.
    const twins = unplaced.items.filter(({ aspect }) => aspect === 'sameAsset' || aspect === 'sameSystem').length;
    const traffic = unplaced.total - twins;
    return {
      title: `Answer ${plural(unplaced.total, 'open question')}`,
      text:
        traffic > 0
          ? 'Some traffic is not counted yet, because its system is not known.'
          : 'Two records may be the same machine or system. Both count until you answer.',
      to: '/matching',
      action: 'Open Unplaced traffic',
    };
  }
  return {
    title: 'Nothing needs doing',
    text: connections
      ? 'Scan again from Connections to keep this current.'
      : `${SCANS} can scan again to keep this current.`,
    ...scan,
  };
}

/** The step for a certificate that ends soon, or that somebody asked to be told about earlier. It says what the row says. */
function renewal(soon: Fix): Step {
  const { system, addresses, name, days } = soon;
  const [only] = addresses;
  const one = !system || addresses.length === 1;
  const check = soon.todo === CHECK;
  const distrusted = soon.todo === OTHER_CHAIN;
  return {
    title: (
      <>
        {check ? 'Check that' : distrusted ? 'Replace' : soon.kind === 'unused' ? 'Renew or retire' : 'Renew'} the{' '}
        {one ? 'certificate' : 'certificates'}{' '}
        {!system ? (
          <Host name={name} />
        ) : (
          <>
            on {!one && `${addresses.length} addresses of `}
            <Host name={one ? (only ?? name) : name} />
          </>
        )}
        {check && ` renewed ${one ? 'itself' : 'themselves'}`}
      </>
    ),
    text: `${one ? soon.why : soon.what}. ${
      distrusted
        ? NEW_CHAIN
        : check
          ? 'Software renews it, not a person. If that fails, clients refuse the connection once it ends.'
          : soon.kind === 'unused'
            ? 'No scan and no traffic shows a server that presents it.'
            : days < 0
              ? 'Clients may refuse the connection until it is renewed.'
              : 'Renew it before clients refuse the connection.'
    }`,
    // What the next one must look like stands with the certificate, not with the system.
    ...{ to: '/certificates', filter: { contains: one ? (only ?? name) : '' }, hash: soon.certificateId && certificateHash(soon.certificateId) },
    action: check ? 'See the certificate' : distrusted ? 'See what to replace' : 'See what to renew',
  };
}

/** A host name in a sentence moves to the next line whole, and breaks only when it is longer than the line itself. */
const Host = ({ name }: { name: string }) => (
  <span className="inline-block max-w-full">
    <Address text={name} />
  </span>
);

/** What a site without a single checked server shows: the way through, and its first step for whoever may take it. */
function FirstRun() {
  const { me } = useScope();
  const scoped = useScopedLink();
  return (
    <div className="min-[711px]:col-span-2">
      <ol className="space-y-2.5 text-xl @4xl:flex @4xl:flex-wrap @4xl:gap-x-10 @4xl:space-y-0">
        {['Scan your network', 'See what is not quantum-safe', 'Fix it, then scan again'].map((text, index) => (
          <li key={text} className="flex items-baseline gap-2.5">
            <span className="font-semibold text-quiet">{index + 1}</span>
            {text}
          </li>
        ))}
      </ol>
      {can(me, 'connectors.create') ? (
        <Link
          to={scoped('/integrations', { connect: 'network-scan' })}
          className="cue btn btn-primary mt-6 no-underline max-[711px]:w-full"
        >
          Start a scan
        </Link>
      ) : (
        <p className="mt-5 text-muted">Ask a {eitherRole(rolesWith('connectors.create'))} to start the scan.</p>
      )}
    </div>
  );
}

/** The parts of the dial that are not quantum-safe, in words. Each opens its systems. */
function NotSafe({ counts }: { counts: Tally }) {
  const scoped = useScopedLink();
  const parts = [
    { text: 'not quantum-safe', count: counts.unsafe, fill: 'bg-classic', state: 'unsafe' },
    { text: 'not tested', count: counts.untested, fill: 'fill-none', state: 'untested' },
  ].filter(({ count }) => count > 0);
  if (parts.length === 0) return null;
  return (
    <ul
      aria-label="Server addresses that are not quantum-safe or not tested"
      className="flex flex-wrap justify-center gap-x-5 text-sm max-[711px]:hidden"
    >
      {parts.map(({ text, count, fill, state }) => (
        <li key={text} className="flex items-center gap-1.5">
          <Mark fill={fill} />
          <Link to={scoped('/systems', { state })} className="link inline-flex min-h-[24px] items-center">
            {formatCount(count)} {text}
          </Link>
        </li>
      ))}
    </ul>
  );
}

/** One line of the short list a phone shows beside the dial. Without `to` the role may read the figure, not its page. */
function Count({ name, to, value }: { name: string; to: string | undefined; value: string }) {
  const scoped = useScopedLink();
  const text = (
    <>
      <span className={`text-sm text-muted ${to ? 'link' : ''}`}>{name}</span>
      <span className="block font-semibold">{value}</span>
    </>
  );
  return (
    <li>
      {to ? (
        <Link to={scoped(to)} className="block min-h-11 no-underline">
          {text}
        </Link>
      ) : (
        text
      )}
    </li>
  );
}

/**
 * The traffic of the window, and whether it is there to be read: a figure that is still loading is not a zero. Every role
 * that may read totals gets the same one, and only a role that may read details gets a way to its rows.
 */
function useTrafficState() {
  const scope = useScope();
  const detail = can(scope.me, 'detail.read');
  const aggregates = can(scope.me, 'aggregates.read');
  const { isPending, isError } = useQuery({ ...trafficGroupsQuery(scope), enabled: aggregates });
  const traffic = useTraffic();
  const total = traffic.judged + traffic.notEncrypted;
  return {
    ...{ traffic, total, any: total + traffic.unmatched > 0, isPending: aggregates && isPending, isError },
    ...{ detail, aggregates },
  };
}

function TrafficCount() {
  const { traffic, total, detail, aggregates, isPending, isError } = useTrafficState();
  if (!aggregates) return null;
  const value = isPending
    ? '…'
    : isError
      ? 'Not loaded'
      : total === 0
        ? 'None seen'
        : `${formatCount(traffic.safe)} of ${formatCount(total)}`;
  return <Count name="Traffic" to={detail ? '/observations' : undefined} value={value} />;
}

/** A count with its picture. The heading opens its page, where the role may open it. */
function Picture({ name, to, children }: { name: string; to: string | undefined; children: ReactNode }) {
  const scoped = useScopedLink();
  return (
    <section className="space-y-2">
      <h2 className="text-base">
        {to ? (
          <Link to={scoped(to)} className="link inline-flex min-h-[24px] items-center">
            {name}
          </Link>
        ) : (
          name
        )}
      </h2>
      {children}
    </section>
  );
}

const NO_TRAFFIC = (
  <p className="text-muted">No encrypted traffic seen in this time window. Cipherazzi on a computer reports it.</p>
);

function Traffic({ first }: { first: boolean }) {
  const { traffic, any, detail, aggregates, isPending, isError } = useTrafficState();
  if (!aggregates || (first && !any)) return null;
  return (
    <Picture name="Traffic" to={detail ? '/observations' : undefined}>
      {isPending ? (
        <Skeleton label="traffic" rows={2} />
      ) : isError ? (
        <p className="text-muted">Traffic could not be loaded. Reload to try again.</p>
      ) : any ? (
        <TrafficFigures traffic={traffic} compact />
      ) : (
        NO_TRAFFIC
      )}
    </Picture>
  );
}

const CERTIFICATE_FILL = { safe: 'bg-teal', classical: 'bg-classic', unknown: 'fill-none' } as const;

function Certificates({
  held,
  cut,
  failed,
  first,
}: {
  held: readonly Schemas['Certificate'][];
  /** The list reached its limit, so the certificates whose end is farthest from today are not in it. */
  cut: boolean;
  failed: boolean;
  first: boolean;
}) {
  const { total, safe, unknown } = certificateTally(held);
  if (first && total === 0) return null;
  const parts = [
    { state: 'safe', count: safe },
    { state: 'classical', count: total - safe - unknown },
    { state: 'unknown', count: unknown },
  ] as const;
  return (
    <Picture name="Certificates" to="/certificates">
      {failed ? (
        <p className="text-muted">Certificates could not be loaded. Reload to try again.</p>
      ) : total === 0 ? (
        <p className="text-muted">None seen yet.</p>
      ) : (
        <>
          <p className="text-muted">
            <strong className="text-xl text-navy">{formatShareInFull(safe, total)}</strong>{' '}
            {safe === 1 ? 'is' : 'are'} quantum-safe.
            {unknown > 0 && ` The method of ${formatCount(unknown)} is not known.`}
          </p>
          {cut && <p className="text-sm text-muted">{cutText(held.length)}</p>}
          <div aria-hidden="true" data-strip className="grow keep-color strip h-[14px]">
            {total <= STRIP_BLOCKS
              ? parts.flatMap(({ state, count }) =>
                  Array.from({ length: count }, (_, index) => (
                    <span key={`${state}${index}`} className={`flex-1 ${CERTIFICATE_FILL[state]}`} />
                  )),
                )
              : parts.map(
                  ({ state, count }) =>
                    count > 0 && (
                      <span
                        key={state}
                        className={`min-w-1.5 basis-0 ${CERTIFICATE_FILL[state]}`}
                        style={{ flexGrow: count }}
                      />
                    ),
                )}
          </div>
        </>
      )}
    </Picture>
  );
}

/** One row of "To fix": a system and one problem, with every address of it that has the same problem. */
type Fix = {
  key: string;
  /**
   * `alert` is a certificate somebody asked to be told about, which COVE itself would not raise yet. `unused` is one
   * that no source saw in use, however close its end is.
   */
  kind: 'expiring' | 'overdue' | 'unsafe' | 'alert' | 'untested' | 'unused';
  /** The system's name, or the certificate's when no system presents it. */
  name: string;
  system: boolean;
  tone: Tone;
  /** For the list. */
  what: string;
  /** For the next step, where the address stands beside it. */
  why: string;
  todo: string;
  /** The next step for one server that is not quantum-safe, by the verdict Systems shows. */
  next?: { verb: string; how: string };
  days: number;
  /** The first one, where the row is about certificates. */
  certificateId?: string;
  addresses: string[];
  of: number;
  /** Where an overdue finding opens, and who has to act on it. */
  link?: { to: string; filter?: Record<string, string> };
  owner?: string;
  /** What is already open for a system that is not quantum-safe. */
  open?: { to: string; text: string };
};

/** The order of the next step, so the first row and the bright button never disagree. What is in use comes first. */
const URGENCY: Fix['kind'][] = ['expiring', 'overdue', 'unsafe', 'alert', 'untested', 'unused'];

/** For a certificate that software renews: nobody has to renew it, somebody has to look whether that worked. */
const CHECK = 'Check that it renewed itself';

/** For a certificate that fails before its end, whatever its end date says. */
const OTHER_CHAIN = 'Get one from another chain';
/** The day it stops being trusted, once that is as near as an end date worth saying out loud. */
const lossOf = (certificate: Schemas['Certificate']) => {
  const { date, days } = certificate.chainDistrust ?? {};
  return stopsEarly(certificate) && date && days != null && days <= EXPIRY_WARNING_DAYS ? { date, days } : undefined;
};

/** Near its end, and not failing before that for its chain: renewing it helps. */
const toRenew = (certificate: Schemas['Certificate'] | undefined) =>
  certificate !== undefined && expiring(certificate) && !stopsEarly(certificate);

const distrustFix = ({ date, days }: { date: string; days: number }) => ({
  tone: expiryTone(days),
  what: `Certificate ${distrustText({ date, days })}`,
  why: `Its certificate ${distrustText({ date, days })}`,
  todo: OTHER_CHAIN,
  days,
});

const certificateFix = (certificate: Schemas['Certificate'] | undefined, days: number) => ({
  tone: expiryTone(days),
  what: `Certificate ${expiryText(days)}`,
  why: `Its certificate ${expiryText(days)}`,
  todo: renewsItself(certificate) ? CHECK : 'Renew it',
  days,
});

/** What is wrong with one address, in the words Home and the next step use. `scans`: the reader can start a scan. */
function problemsOf({ endpoint, certificate }: SystemEndpoint, scans: boolean): (Pick<Fix, 'tone' | 'what' | 'why' | 'todo' | 'next' | 'days' | 'certificateId'> & { kind: Exclude<Fix['kind'], 'overdue'> })[] {
  const state = stateOf(endpoint);
  const again = scans ? 'Scan it again' : 'Have it scanned again';
  const keyExchange =
    endpoint.status === 'conflicting'
      ? {
          what: 'Scans disagree on quantum-safe',
          why: 'Scans disagree about its key exchange',
          todo: again,
          next: { verb: 'Check', how: 'One finds it quantum-safe and one does not: compare them.' },
        }
      : endpoint.status === 'negative'
        ? { what: 'Not quantum-safe', why: 'It does not accept quantum-safe key exchange', ...todoFor(endpoint) }
        : { what: 'Only an old draft, withdrawn', why: 'It offers only an old draft method', ...todoFor(endpoint) };
  const tested = staleSince(endpoint);
  return [
    ...(state === 'unsafe' ? [{ ...keyExchange, kind: 'unsafe' as const, tone: 'warn' as const, days: 0 }] : []),
    ...(state === 'untested'
      ? [
          {
            ...{ kind: 'untested' as const, tone: 'unknown' as const, days: 0 },
            what: tested ? 'Test out of date' : 'Not tested',
            why: tested
              ? `Its last test, on ${formatMoment(tested)}, is too old to count`
              : 'No scan has tested it yet',
            todo: tested ? again : scans ? 'Scan it' : 'Have it scanned',
          },
        ]
      : []),
    ...(certificate && toRenew(certificate)
      ? [{ ...certificateFix(certificate, certificate.daysToExpiry ?? 0), kind: 'expiring' as const, certificateId: certificate.id }]
      : []),
  ];
}

/**
 * Everything to fix, worst first: one row per system and problem, however many of its addresses share it. A firing
 * certificate alert is a row too, and so is a certificate that ends soon on an address COVE has not checked.
 */
function fixesOf(
  systems: readonly SystemRow[],
  firing: ReturnType<typeof firingOnce>,
  held: readonly Schemas['Certificate'][],
  work: OpenWork | undefined,
  scans: boolean,
): Fix[] {
  const rows = new Map<string, Fix>();
  const add = (name: string, system: SystemRow | undefined, address: string | undefined, problem: Problem) => {
    const key = [name, problem.kind, problem.what, problem.todo].join('/');
    const row = rows.get(key);
    if (row) {
      if (address) row.addresses.push(address);
    } else
      rows.set(key, {
        ...problem,
        ...{ key, name, system: system !== undefined, of: system?.endpoints.length ?? 0 },
        addresses: address ? [address] : [],
      });
  };
  for (const system of systems)
    for (const at of system.endpoints) for (const problem of problemsOf(at, scans)) add(system.name, system, at.address, problem);

  // What the timeline on this page counts as due must be here as well, also when no checked address presents it.
  const raised = new Set(
    systems.flatMap(({ endpoints }) =>
      endpoints.flatMap(({ certificate }) => (certificate && toRenew(certificate) ? [certificate.id] : [])),
    ),
  );
  const due = [
    ...firing.map((hit) => ({ ...hit, id: hit.certificateId, name: nameOf(hit.subject, [], hit.addresses) })),
    ...inUse(held)
      .filter((certificate) => (toRenew(certificate) || lossOf(certificate)) && !firing.some((hit) => hit.certificateId === certificate.id))
      .map((certificate) => {
        const addresses = addressesOf(certificate);
        const name = nameOf(certificate.subjectCommonName, certificate.subjectAlternativeNames, addresses);
        return { id: certificate.id, name, addresses, daysToExpiry: certificate.daysToExpiry ?? 0 };
      }),
  ].filter(({ id }) => !raised.has(id));
  // The day trust ends is a deadline like an end date, and the end date says nothing of it.
  const losing = new Map([
    ...inUse(held).flatMap((certificate) => {
      const loss = lossOf(certificate);
      return loss ? [[certificate.id, loss] as const] : [];
    }),
    ...firing.flatMap(({ certificateId, stopsBeingTrustedOn: date, daysToDistrust: days }) =>
      date && days != null ? [[certificateId, { date, days }] as const] : [],
    ),
  ]);
  for (const { id, name, addresses, daysToExpiry: ends } of due) {
    const lost = losing.get(id);
    const daysToExpiry = lost?.days ?? ends;
    const certificate = held.find((candidate) => candidate.id === id);
    const fix = lost ? distrustFix(lost) : certificateFix(certificate, daysToExpiry);
    const seen = addresses.length > 0 || (certificate?.uses.length ?? 0) > 0;
    const problem = seen
      ? { ...fix, kind: daysToExpiry <= EXPIRY_WARNING_DAYS ? ('expiring' as const) : ('alert' as const) }
      : {
          ...fix,
          kind: 'unused' as const,
          tone: 'warn' as const,
          what: `${fix.what}, not seen in use`,
          why: `It ${lost ? distrustText(lost) : expiryText(daysToExpiry)} and was not seen in use`,
          todo: fix.todo === CHECK || lost ? fix.todo : 'Renew or retire it',
        };
    const seenAt = new Set(addresses.map((address) => address.toLowerCase()));
    const places = systems.flatMap((system) =>
      system.endpoints.flatMap(({ address }) => (seenAt.has(address.toLowerCase()) ? [{ system, address }] : [])),
    );
    for (const { system, address } of places) add(system.name, system, address, { ...problem, certificateId: id });
    if (places.length === 0) add(name, undefined, undefined, { ...problem, certificateId: id });
  }
  for (const row of rows.values()) if (work && row.kind === 'unsafe') row.open = openFor(row.name, systems, work);
  return [...rows.values(), ...overdueOf(work?.findings ?? [])].sort((a, b) => URGENCY.indexOf(a.kind) - URGENCY.indexOf(b.kind) || a.days - b.days);
}

/** The work item on a system, or else its finding: the one thing to open. */
function openFor(name: string, systems: readonly SystemRow[], all: OpenWork): Fix['open'] {
  const services = new Set(
    systems.find((system) => system.name === name)?.endpoints.flatMap(({ endpoint }) => endpoint.serviceName ?? []),
  );
  const { item, finding } = keyExchangeWork(workOf(all, name, services));
  if (item) return { to: `/work/${item.publicId}`, text: `Work item ${item.publicId}` };
  return finding && { to: `/findings/${finding.publicId}`, text: `Finding ${finding.publicId}` };
}

/** Findings past their date, one row per system. One that an approved exception covers waits for that to end. */
function overdueOf(findings: readonly Schemas['FindingSummary'][]): Fix[] {
  const late = findings.filter((finding) => finding.overdue && finding.exceptionStatus !== 'approved');
  return [...Map.groupBy(late, (finding) => finding.systemName ?? finding.serviceName ?? finding.publicId)].flatMap(
    ([name, own]) => {
      const [first] = own.sort((a, b) => (a.deadline ?? '').localeCompare(b.deadline ?? ''));
      if (!first) return [];
      const one = own.length === 1;
      const item = first.workItem;
      return {
        ...{ key: `${name}/overdue`, kind: 'overdue' as const, name, system: false, tone: 'bad' as const },
        what: one ? `Finding overdue, was due ${formatDayOf(first.deadline)}` : `${formatCount(own.length)} findings overdue`,
        why: one
          ? `${first.title}. It was due ${formatDayOf(first.deadline)}`
          : `${formatCount(own.length)} findings are overdue, the oldest since ${formatDayOf(first.deadline)}`,
        todo: !one
          ? 'Go through them'
          : item
            ? item.assignee
              ? `${item.assigneeName ?? item.assignee} has it, on ${item.publicId}`
              : `${item.publicId} has no assignee yet`
            : 'Nobody has started work on it',
        ...{ days: 0, addresses: [], of: 0 },
        link: one ? { to: `/findings/${first.publicId}` } : { to: '/findings', filter: { overdue: 'true' } },
        owner: first.owner?.name,
      };
    },
  );
}

/** "on 3 addresses", or "on 1 of 3 addresses" when the others are fine. Nothing when the system has only the one. */
const where = ({ addresses, of }: Fix) =>
  of < 2
    ? ''
    : `, on ${addresses.length === of ? formatCount(of) : `${formatCount(addresses.length)} of ${formatCount(of)}`} addresses`;

function ToFix({
  fixes: every,
  early,
  endpoints,
  owners,
  certificates,
}: {
  fixes: readonly Fix[];
  /** Certificates that stop being trusted before their end. */
  early: readonly Schemas['Certificate'][];
  endpoints: readonly Schemas['EndpointCapability'][];
  owners: ReadonlyMap<string, string> | undefined;
  certificates: 'seen' | 'hidden' | 'failed';
}) {
  const scoped = useScopedLink();
  const { me } = useScope();
  const [mine, setMine] = useState(false);
  const ownerOf = (fix: Fix) => fix.owner || (fix.system ? owners?.get(fix.name) : undefined);
  const offered = owners !== undefined && me.roles.includes('serviceOwner');
  const same = (name: string | undefined) => name?.toLowerCase() === me.displayName.toLowerCase();
  const fixes = offered && mine ? every.filter((fix) => same(ownerOf(fix))) : every;
  // A certificate that no known system presents is not on the Systems page, so it is not promised there.
  const there = fixes.filter(({ system }) => system).length;
  const unlisted = fixes.slice(FIXES_SHOWN).filter(({ system, kind }) => !system && kind !== 'overdue').length;
  const late = fixes.slice(FIXES_SHOWN).some(({ kind }) => kind === 'overdue');
  return (
    <Card
      title="To fix"
      aside={
        <Link to={scoped('/systems')}>
          {fixes.length > FIXES_SHOWN && there > 0
            ? `See all ${formatCount(there)} problems in Systems`
            : 'See every system'}
        </Link>
      }
    >
      <TakesFigure endpoints={endpoints} />
      {early.length > 0 && (
        <p>
          <Link to={scoped('/certificates', { chain: 'affected' })}>
            {earlyText(early)}
          </Link>
          , {early.length > 1 && 'the first '}on {formatDayOf(early.map(({ chainDistrust }) => chainDistrust?.date ?? '').sort()[0])}.
        </p>
      )}
      <PassOn />
      {offered && (
        <label className="flex min-h-[24px] w-fit items-center gap-2 max-[711px]:min-h-11">
          <input type="checkbox" checked={mine} onChange={(event) => setMine(event.target.checked)} />
          Only mine
        </label>
      )}
      {fixes.length === 0 ? (
        <p>
          {mine && every.length > 0 ? 'Nothing here is yours.' : 'Nothing to fix right now.'}
          {certificates === 'hidden' && ' Your role does not include certificates, so none are listed here.'}
        </p>
      ) : (
        <ul aria-label="To fix">
          {fixes.slice(0, FIXES_SHOWN).map((fix) => (
            <li
              key={fix.key}
              className="grid gap-x-6 gap-y-1 border-b border-line py-2.5 last:border-b-0 @2xl:grid-cols-[minmax(11rem,4fr)_minmax(0,7fr)_minmax(0,6fr)] @4xl:grid-cols-[minmax(11rem,4fr)_minmax(0,7fr)_minmax(0,5fr)_minmax(0,3fr)] @2xl:items-baseline"
            >
              <Link
                to={
                  fix.link
                    ? scoped(fix.link.to, fix.link.filter)
                    : fix.system
                      ? scoped('/systems', { system: fix.name })
                      : scoped('/certificates')
                }
                className="link min-h-[24px] w-fit max-w-full font-semibold max-[711px]:min-h-11 max-[711px]:content-center"
              >
                <Address text={fix.name} />
              </Link>
              <span className="[&_.badge]:whitespace-normal">
                <Badge tone={fix.tone}>
                  {fix.what}
                  {where(fix)}
                </Badge>
              </span>
              <span className="text-muted">
                {fix.todo}
                {fix.open && (
                  <>
                    {'. '}
                    <Link to={scoped(fix.open.to)}>{fix.open.text}</Link>
                  </>
                )}
              </span>
              {/* Without room for a fourth column the owner stands under what to do. */}
              <span className="text-muted empty:hidden @2xl:col-start-3 @4xl:col-start-4">
                {owners && (ownerOf(fix) || 'No owner on record')}
              </span>
            </li>
          ))}
        </ul>
      )}
      {unlisted > 0 && (
        <p className="text-muted">
          and <Link to={scoped('/certificates')}>{plural(unlisted, 'more certificate')}</Link>
        </p>
      )}
      {late && (
        <p className="text-muted">
          and <Link to={scoped('/findings', { overdue: 'true' })}>more overdue findings</Link>
        </p>
      )}
      {certificates === 'failed' && (
        <p className="text-muted">Certificates could not be loaded, so some may be missing. Reload to try again.</p>
      )}
    </Card>
  );
}

type Problem = ReturnType<typeof problemsOf>[number];
type Tally = ReturnType<typeof tally>;

/** The window ends before its last instant: one that ends at midnight does not contain the day that starts there. */
const lastDay = (to: string) => new Date(Date.parse(to) - 1).toISOString().slice(0, 10);

/** Yes, no or not known, and how much is left. It speaks of the servers, and says when old tests are the reason. */
function headline(counts: Tally, certified: ReturnType<typeof certificateTally> | undefined): string {
  const { total, safe, unsafe } = counts;
  if (total === 0) return 'No servers checked yet';
  if (outdated(counts)) return `Not known now: ${notKnownText(counts)}`;
  const open = total - safe;
  const some = `${formatCount(open)} of ${plural(total, 'server address', 'server addresses')} still ${open === 1 ? 'needs' : 'need'}`;
  if (unsafe > 0) return `Not yet. ${some} work.`;
  if (open > 0) return `Not known yet. ${some} a test.`;
  const next = certified !== undefined && certified.total - certified.safe - certified.unknown > 0;
  return next ? 'Servers: yes. Certificates come next.' : 'Servers: yes.';
}

function Meaning() {
  return (
    <details>
      <summary>What does this mean?</summary>
      <ul className="mt-2 list-disc space-y-1.5 pl-5 text-muted">
        <li>
          Quantum-safe key exchange keeps a future quantum computer from reading traffic that someone records today.
        </li>
        <li>No known quantum computer can do this today. Traffic recorded now can be opened later.</li>
        <li>
          The threat date is the day from which your site assumes a quantum computer can read traffic recorded today.
          Your site decides it.
        </li>
        <li>
          Certificates are still classical almost everywhere. That is less urgent, because forging one needs a quantum
          computer at the moment of the connection. The exceptions are long-lived root certificates and signed firmware.
        </li>
        <li>
          A server can accept quantum-safe key exchange while some programs that connect to it do not use it. Traffic
          shows what connections really used.
        </li>
        <li>
          TLS protects web and other services. Its test completes a connection. SSH is for remote logins. Its test only
          reads what the server offers, then hangs up.
        </li>
      </ul>
    </details>
  );
}

/**
 * With a threat date: the system whose recorded traffic can be read for the longest time, and what was assumed.
 * Without one: the longest secrecy after a fix, and that COVE cannot say whether it is a problem. `said` leaves out why
 * recorded traffic matters, when the page's first sentence says it already.
 */
function BiggestRisk({
  exposures,
  services,
  said,
}: {
  exposures: Schemas['Exposures'] | undefined;
  /** Those with something to do, for the reason behind the date. */
  services: readonly Schemas['ServiceSummary'][];
  said: boolean;
}) {
  const scoped = useScopedLink();
  const { me, asOf } = useScope();
  if (!exposures || exposures.items.length === 0) return null;
  const why = said ? '' : HARVEST;
  const { items, threatDate, summary } = exposures;
  const card = (title: string, children: ReactNode, action = 'See how long data must stay secret') => (
    <section aria-labelledby="risk">
      <h2 id="risk" className="text-sm font-normal text-muted">
        Biggest risk
      </h2>
      <p className="mt-1 text-xl font-semibold text-balance">{title}</p>
      <div className="mt-1 mb-2 space-y-1.5 text-muted">{children}</div>
      <Link to={scoped('/inventory/exposure')} className="link inline-flex min-h-[24px] items-center">
        {action}
      </Link>
    </section>
  );

  /** What is wrong today, and from when it can be right. */
  const reason = ({ serviceId, subjectName, replacementLeadDays, earliestReplacement }: Schemas['Exposure']) => {
    const seen = services.find(({ id, name }) => id === serviceId || name === subjectName)?.keySelection;
    return (
      <>
        {seen && seen.classical > 0 && (
          <>
            {formatCount(seen.classical)} of {plural(seen.total, 'connection')} {seen.classical === 1 ? 'was' : 'were'} not
            quantum-safe.{' '}
          </>
        )}
        {replacementLeadDays
          ? `Start now: the fix takes ${plural(replacementLeadDays, 'day')}, until ${formatDayOf(earliestReplacement)}.`
          : `Earliest fix: ${formatDayOf(earliestReplacement)}.`}
      </>
    );
  };

  if (!threatDate) {
    const worst = items
      .filter((row) => row.longLivedExposure && row.protectUntil && row.earliestReplacement && row.marginDays !== null)
      .sort((a, b) => (b.marginDays ?? 0) - (a.marginDays ?? 0))[0];
    if (!worst) return null;
    return card(
      `${worst.subjectName}: data must stay secret until ${formatDayOf(worst.protectUntil)}`,
      <>
        <p>
          {reason(worst)} {why}
        </p>
        <p>
          {asOf
            ? `No threat date was set on ${formatMoment(asOf)}`
            : 'No threat date is set'}
          , so it is not known whether this is in time.
        </p>
      </>,
      !asOf && can(me, 'plan.write') ? 'Set a threat date' : undefined,
    );
  }

  const assumed = (
    <p>
      Assumes a quantum computer can read recorded traffic from {threatText(threatDate)}
      {asOf ? `, the threat date that applied on ${formatMoment(asOf)}. The other dates are today’s.` : '.'}
      {summary.cannotSay > 0 && ` ${plural(summary.cannotSay, 'system')} cannot be judged: something is missing.`}
    </p>
  );
  // One threat date applies to every row, so the most days after it is the largest exposure. The API lists it first.
  const worst = items.find((row) => row.threatState === 'exposed');
  if (worst)
    return card(
      `${worst.subjectName}: exposed for ${spanText(worst.exposedMonths, worst.exposedDays)}`,
      <>
        <p>
          Secret until {formatDayOf(worst.protectUntil)}. {reason(worst)} {why}
        </p>
        {assumed}
      </>,
      summary.exposed > 1 ? `See all ${summary.exposed} exposed systems` : 'See the exposure',
    );
  return card(
    summary.safe > 0 ? 'No exposed system found' : 'Cannot say yet',
    <>
      <p>
        {why}
        {summary.safe > 0 && ` ${plural(summary.safe, 'system')} ${summary.safe === 1 ? 'is' : 'are'} safe before that.`}
      </p>
      {assumed}
    </>,
    summary.cannotSay > 0 ? 'See what is missing' : undefined,
  );
}
