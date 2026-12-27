import { useQuery } from '@tanstack/react-query';
import { Fragment, useEffect, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { capabilityQuery, certificatesQuery, coverageQuery, trafficGroupsQuery } from '../api/queries';
import { Connect } from '../components/access';
import { Address, Unbroken } from '../components/address';
import { CellLegend, SystemCells } from '../components/cells';
import { keyName } from '../lib/certificates';
import { UrlFilters } from '../components/forms';
import { GoalLeft, NothingToOpen, useGoalLeft } from '../components/goalLeft';
import { SystemWork, useOpenWork, WorkBadge } from '../components/openWork';
import { OutsideServices } from '../components/traffic';
import { Badge, ErrorNotice, Notice, PageTitle, Skeleton } from '../components/ui';
import { TakesBasisList, WhatItTakes } from '../components/whatItTakes';
import { can } from '../lib/access';
import { formatCount, formatWhen, plural, whenHeading } from '../lib/format';
import { useSubjects } from '../lib/names';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import {
  contains,
  encryptedOf,
  exchangeText,
  expiring,
  endText,
  expiryText,
  expiryTone,
  isSsh,
  methodText,
  notesOf,
  ownersOf,
  proofLine,
  proofText,
  sshLists,
  staleSince,
  standalone,
  stateOf,
  systemRows,
  trafficBySystem,
  weakSshLine,
  type State,
  type SystemEndpoint,
  type SystemRow,
} from '../lib/systems';
import { neededBy, TAKES } from '../lib/takes';

/** The color of a close end, as on the badge of the same row. */
const ENDS = { bad: 'text-bad', warn: 'text-warn' } as const;
const TONE = { safe: 'good', unsafe: 'warn', untested: 'unknown' } as const;
/** Up to this many systems the ones with something to fix start open. */
const OPEN_UP_TO = 12;
const STEP = 100;

type Endpoint = Schemas['EndpointCapability'];

/** An address, then everything about it, on the first line of columns of the row above. */
const COLUMNS = 'grid gap-y-1 @2xl:grid-cols-[24%_minmax(0,1fr)]';

const rowId = (name: string) => `system-${encodeURIComponent(name)}`;

/** An owner the role may not see, or that is not loaded yet, is not the same as none on record. */
type Context = { owner: string | undefined; seesOwners: boolean; seesCertificates: boolean };

/** Who can have an address tested, and where. */
const ToScan = () => <Connect connect="add its range to a network scan" />;

/** Hidden, absent and not applicable are three different answers, and only one of them asks for action. */
function Identity({ endpoint, certificate, seesCertificates }: SystemEndpoint & Pick<Context, 'seesCertificates'>) {
  const proof = proofText(endpoint);
  if (isSsh(endpoint)) {
    const { hostKeys } = sshLists(endpoint);
    if (!proof) return 'SSH uses its own keys, not a web certificate';
    return `${proof}${hostKeys.length > 0 ? `: ${hostKeys.join(', ')}` : ''}`;
  }
  if (!seesCertificates) return 'Not in your role';
  if (!certificate)
    return (
      <>
        No certificate on record.{' '}
        {/* An address without a test already says this as its next step. */}
        {stateOf(endpoint) !== 'untested' && <ToScan />}
      </>
    );
  return (
    <>
      <Address text={certificate.subjectCommonName ?? 'No name'} />, issued by {certificate.issuerCommonName ?? 'unknown'}
      {certificate.daysToExpiry != null && (
        <span
          className={`block ${expiring(certificate) ? `font-semibold ${ENDS[expiryTone(certificate.daysToExpiry)]}` : ''}`}
        >
          {standalone(endText(certificate))}
        </span>
      )}
      {proof && (
        <span className="block">
          {proof}: {keyName(certificate)}
          {endpoint.authentication?.signature && `, signs with ${endpoint.authentication.signature}`}
        </span>
      )}
    </>
  );
}

/** What there is to do about one address: what it takes, who can test it, and what is weak today. */
function NextStep({ endpoint }: { endpoint: Endpoint }) {
  const weak = weakSshLine(endpoint);
  // What it takes says what to do, so the general advice of the scan does not stand beside it.
  const notes = notesOf(endpoint).filter(
    ({ label, reason }) => !reason && !(neededBy(endpoint) && endpoint.takes?.step && label === 'What to do'),
  );
  return (
    <>
      <WhatItTakes endpoint={endpoint} />
      {stateOf(endpoint) === 'untested' && (
        <p>
          <ToScan />
        </p>
      )}
      {[...(weak ? [{ label: 'Weak today', text: weak }] : []), ...notes].map(({ label, text }) => (
        <p key={label + text} className="[overflow-wrap:anywhere]">
          {label}: <span className="text-muted">{text}</span>
        </p>
      ))}
    </>
  );
}

/** What the verdict and the advice for one address rest on. */
function Facts({ endpoint, address, certificate, seesCertificates }: SystemEndpoint & Pick<Context, 'seesCertificates'>) {
  const { ciphers, macs } = sshLists(endpoint);
  const basis = endpoint.takes?.basis ?? [];
  const facts: [term: string, value: ReactNode][] = [
    [
      isSsh(endpoint) ? 'Host keys' : 'Certificate',
      <Identity key="identity" {...{ endpoint, address, certificate, seesCertificates }} />,
    ],
    ['Test', methodText(endpoint)],
    ...notesOf(endpoint).flatMap(({ label, text, reason }): [string, ReactNode][] => (reason ? [[label, text]] : [])),
    ...(ciphers.length + macs.length > 0
      ? ([
          ['Ciphers', ciphers.join(', ') || 'Not read'],
          ['MACs', macs.join(', ') || 'Not read'],
        ] satisfies [string, ReactNode][])
      : []),
    ['What this rests on', basis.length > 0 && <TakesBasisList basis={basis} />],
  ];
  return (
    <dl className="grid gap-x-4 @lg:grid-cols-[9rem_minmax(0,1fr)] @lg:gap-y-1">
      {facts.map(
        ([term, value], index) =>
          value && (
            <Fragment key={index}>
              <dt className="text-quiet">{term}</dt>
              <dd className="mb-1.5 [overflow-wrap:anywhere] text-muted @lg:mb-0">{value}</dd>
            </Fragment>
          ),
      )}
    </dl>
  );
}

/**
 * What connections used, which is not what the server agreed to in a test: a server can accept quantum-safe key exchange
 * and still have clients that do not use it.
 */
function UseBadge({ used, state }: { used: Schemas['TrafficGroup'] | undefined; state: State }) {
  if (!used) return null;
  const total = encryptedOf(used);
  const unsafe = `${formatCount(used.notQuantumSafe)} of ${plural(total, 'connection')} not quantum-safe`;
  const unread = used.unreadable > 0 && `${formatCount(used.unreadable)} not read`;
  const accepted = state === 'safe' && used.notQuantumSafe > 0;
  return (
    <>
      {used.notQuantumSafe > 0 && (
        <Badge tone="warn">
          <span>
            <Unbroken text={accepted ? 'Server accepts it, some clients do not use it' : unsafe} />
          </span>
        </Badge>
      )}
      {accepted ? (
        <span className="text-sm text-muted">{[unsafe, unread].filter(Boolean).join(', ')}</span>
      ) : (
        unread && (
          <span className="text-sm text-muted">
            {used.notQuantumSafe > 0 ? unread : `${formatCount(used.unreadable)} of ${plural(total, 'connection')} not read`}
          </span>
        )
      )}
      {used.notEncrypted > 0 && <Badge tone="bad">{plural(used.notEncrypted, 'connection')} not encrypted</Badge>}
    </>
  );
}

function summaryText(row: SystemRow): string {
  const { endpoints, safe, state } = row;
  const [only] = endpoints;
  if (endpoints.length === 1 && only) return exchangeText(only.endpoint);
  if (state === 'safe') return 'Quantum-safe key exchange';
  if (endpoints.every(({ endpoint }) => staleSince(endpoint))) return 'Tests out of date';
  if (endpoints.every(({ endpoint }) => stateOf(endpoint) === 'untested')) return 'Not tested';
  return `${safe} of ${endpoints.length} addresses quantum-safe`;
}

function System({
  row,
  used,
  open,
  serviceId,
  work,
  ...context
}: Context & {
  row: SystemRow;
  used: Schemas['TrafficGroup'] | undefined;
  open: boolean;
  serviceId: string | undefined;
  work: ReturnType<typeof useOpenWork>;
}) {
  const scoped = useScopedLink();
  const discovered = row.endpoints.every(({ endpoint }) => endpoint.discovered);
  // The one answer of all its addresses that need work. Several answers stand with their addresses.
  const needs = new Set(row.endpoints.map(({ endpoint }) => neededBy(endpoint)).filter((needed) => needed !== null));
  const takes = needs.size > 1 ? 'See each address' : TAKES.find(({ value }) => needs.has(value))?.text;
  const hint = row.endpoints.find(({ certificate }) => certificate?.subjectCommonName)?.certificate?.subjectCommonName;
  const only = row.endpoints.length === 1;
  /** Who is working on it, and then what is there to look up. */
  const foot = (
    <>
      <SystemWork row={row} all={work} />
      <div className="flex flex-wrap items-center gap-x-5">
        <details className="open:basis-full">
          <summary className="w-fit text-muted">
            Certificate and test details<span className="sr-only"> of {row.name}</span>
          </summary>
          <div className="space-y-4 pb-2 pl-[1.35rem]">
            {row.endpoints.map((one) => (
              <div key={one.endpoint.endpointId} className="space-y-1">
                {!only && (
                  <p className="font-mono">
                    <Address text={one.address} />
                  </p>
                )}
                <Facts {...one} seesCertificates={context.seesCertificates} />
              </div>
            ))}
          </div>
        </details>
        {serviceId && (
          <Link
            to={scoped(`/services/${serviceId}`)}
            className="link inline-flex min-h-[24px] items-center max-[711px]:min-h-11"
          >
            Service page<span className="sr-only"> of {row.name}</span>
          </Link>
        )}
      </div>
    </>
  );
  return (
    <details id={rowId(row.name)} className="border-b border-line py-1" open={open}>
      {/* Where there is room, what opens beneath starts its second column where the row does. */}
      <summary className="flex flex-wrap items-baseline gap-x-4 gap-y-1 @2xl:grid @2xl:grid-cols-[24%_26%_27%_23%] @3xl:grid-cols-[24%_22%_31%_23%] @2xl:gap-x-0 @2xl:pr-0 @2xl:*:not-last:pr-4">
        <span className="min-w-[min(12rem,100%)] text-base font-semibold @2xl:min-w-0">
          <Address text={row.name} />
          {/* No DNS name for this address: the name on its certificate is a hint, not its name. */}
          {/^[0-9.]+$/.test(row.name) && hint && (
            <span className="block text-sm font-normal text-muted">
              certificate says <Address text={hint} />
            </span>
          )}
        </span>
        <span className="*:whitespace-normal @2xl:flex">
          <Badge tone={TONE[row.state]}>
            <span>
              <Unbroken text={summaryText(row)} />
            </span>
          </Badge>
        </span>
        <span className="contents @2xl:flex @2xl:flex-wrap @2xl:gap-x-4 @2xl:gap-y-1 *:whitespace-normal">
          <UseBadge used={used} state={row.state} />
          {/* Opened, the row says both in full. */}
          <span className="contents in-open:hidden">
            {takes && (
              <span className="text-sm">
                What it takes: <span className="font-semibold">{takes}</span>
              </span>
            )}
            {!takes && row.state === 'untested' && <span className="text-sm">Needs a network scan</span>}
            <WorkBadge row={row} all={work} />
          </span>
          {discovered && <Badge>Found in traffic only</Badge>}
          {expiring(row.soonest) && (
            <Badge tone={expiryTone(row.soonest?.daysToExpiry ?? 0)}>
              Certificate {expiryText(row.soonest?.daysToExpiry ?? 0)}
            </Badge>
          )}
        </span>
        <span className="text-sm text-muted">
          {[
            context.seesOwners && (context.owner ? `Owner: ${context.owner}` : 'No owner on record'),
            row.operatingSystem,
          ]
            .filter(Boolean)
            .join(' · ')}
        </span>
      </summary>
      {/* The same order for every system: the verdict, what it takes, who is working on it, and then the facts. */}
      <div className="space-y-2.5 pt-1 pb-3 text-sm @2xl:pl-[1.35rem]">
        <ul className="space-y-2.5">
          {row.endpoints.map(({ endpoint, address }) => {
            // Every role that sees the result sees when it was found; the single scans are for some roles only.
            const tested = endpoint.lastTestedAt ?? endpoint.evidence[0]?.observedAt;
            return (
              <li key={endpoint.endpointId} className={COLUMNS}>
                <div className="@2xl:pr-4">
                  <span className="font-mono">
                    <Address text={address} />
                  </span>
                  <span className="block text-muted">
                    {isSsh(endpoint) && 'SSH login. '}
                    {tested ? `${whenHeading('Last checked')} ${formatWhen(tested)}` : 'Never checked'}
                  </span>
                </div>
                <div className="space-y-2">
                  <div className="max-w-[var(--cove-measure)] space-y-1 empty:hidden">
                    {/* The verdict of an only address is the one on the row above. */}
                    {!only && <Badge tone={TONE[stateOf(endpoint)]}>{exchangeText(endpoint)}</Badge>}
                    <NextStep endpoint={endpoint} />
                  </div>
                  {only && foot}
                </div>
              </li>
            );
          })}
        </ul>
        {!only && (
          <div className={COLUMNS}>
            <div className="space-y-2 @2xl:col-start-2">{foot}</div>
          </div>
        )}
      </div>
    </details>
  );
}

const STATES: { value: State; text: string }[] = [
  { value: 'unsafe', text: 'Not quantum-safe' },
  { value: 'untested', text: 'Not tested, or out of date' },
  { value: 'safe', text: 'Quantum-safe' },
];

/** The estate by what each machine runs, because that is how it gets upgraded. */
function byOperatingSystem(rows: readonly SystemRow[]) {
  const groups = Map.groupBy(rows, (row) => row.operatingSystem ?? '');
  return [...groups].sort(([a, inA], [b, inB]) => Number(!a) - Number(!b) || inB.length - inA.length);
}

/** The addresses that still count against a goal. One that several systems share stands under each system the goal chose. */
function leftOf(endpoints: readonly Schemas['EndpointCapability'][], { items, systems }: Schemas['GoalLeft']) {
  const only = (ids: readonly string[]) => {
    const wanted = new Set(ids);
    return endpoints.filter(({ endpointId }) => wanted.has(endpointId));
  };
  if (systems.length === 0) return only(items);
  return systems.flatMap(({ name, items: own }) =>
    only(own).map((endpoint) =>
      endpoint.systemName === name ? endpoint : { ...endpoint, systemName: name, serviceName: null },
    ),
  );
}

export function Systems() {
  const scope = useScope();
  const scoped = useScopedLink();
  const [params, patch] = useUrlState();
  const [limit, setLimit] = useState(STEP);
  const detail = can(scope.me, 'detail.read');
  const capability = useQuery(capabilityQuery(scope));
  const seesCertificates = can(scope.me, 'certificates.read');
  const certificates = useQuery({ ...certificatesQuery(scope.site, {}), enabled: seesCertificates });
  const coverage = useQuery({ ...coverageQuery(scope), enabled: can(scope.me, 'aggregates.read') });
  const traffic = useQuery({ ...trafficGroupsQuery(scope), enabled: detail });
  const { services } = useSubjects();
  const goal = useGoalLeft('servers');
  const work = useOpenWork();
  const loading = capability.isPending || (seesCertificates && certificates.isPending) || goal.pending;

  // A square, on Home or above the list, leads to its system: open the row and put focus on it.
  const wanted = params.get('system');
  useEffect(() => {
    if (!wanted || loading) return;
    // After the page itself has taken focus, which it does when it opens. The name then leaves the address, so a
    // later search does not jump back here.
    const timer = setTimeout(() => {
      const row = document.getElementById(rowId(wanted));
      if (row instanceof HTMLDetailsElement) {
        row.open = true;
        row.querySelector('summary')?.focus();
      }
      // One further down a long list is found by its name instead.
      patch({ system: undefined, ...(!row && { contains: wanted }) }, { replace: true });
    });
    return () => clearTimeout(timer);
  }, [wanted, loading, patch]);

  const used = trafficBySystem(traffic.data?.destinations ?? []);
  const owners = ownersOf(coverage.data);
  const search = params.get('contains') ?? '';
  const state = STATES.find(({ value }) => value === params.get('state'))?.value;
  const takes = TAKES.find(({ value }) => value === params.get('takes'))?.value;
  const every = capability.data?.endpoints ?? [];
  const proof = proofLine(every);
  const held = certificates.data?.items ?? [];
  const all = systemRows(every, held);
  const left = goal.left && leftOf(every, goal.left);
  const rows = (left ? systemRows(left, held) : all).filter(
    (row) =>
      (!state || row.endpoints.some(({ endpoint }) => stateOf(endpoint) === state)) &&
      (!takes || row.endpoints.some(({ endpoint }) => neededBy(endpoint) === takes)) &&
      contains(
        search,
        row.name,
        owners.get(row.name),
        ...row.endpoints.flatMap(({ address, certificate }) => [address, certificate?.subjectCommonName]),
      ),
  );
  const serviceOf = (row: SystemRow) => {
    const name = row.endpoints.find(({ endpoint }) => endpoint.serviceName)?.endpoint.serviceName;
    return services.find(({ text }) => text === name)?.value ?? used.get(row.name)?.serviceId ?? undefined;
  };
  const groups = byOperatingSystem(rows);
  return (
    <>
      <PageTitle title="Systems">
        <span className="block text-balance">
          Servers that people and programs connect to.
          {can(scope.me, 'aggregates.read') && (
            <>
              {' '}
              Other machines are in <Link to={scoped('/inventory/systems')}>Inventory</Link>.
            </>
          )}
        </span>
      </PageTitle>
      {loading ? (
        <Skeleton label="systems" rows={6} showOrbit />
      ) : capability.isError ? (
        <ErrorNotice error={capability.error} subject="the systems" onRetry={() => void capability.refetch()} />
      ) : all.length === 0 ? (
        <Notice title="No servers checked yet">
          <Connect connect="set up a network scan" then=", and they appear here" />
        </Notice>
      ) : (
        <div className="space-y-10">
          <section aria-label="All systems at a glance" className="space-y-5">
            <GoalLeft
              goal={goal}
              everything="Show every system"
              shown={left && new Set(left.map(({ endpointId }) => endpointId)).size}
            />
            <div>
              <UrlFilters
                search={{ name: 'contains', text: 'Find a name, address or owner', hint: 'payroll' }}
                selects={[
                  { name: 'state', text: 'Key exchange', options: STATES },
                  { name: 'takes', text: 'What it takes', options: TAKES },
                ]}
              />
            </div>
            <div className="flex flex-wrap gap-x-12 gap-y-5">
              {groups.map(([name, own]) => (
                <div key={name} className="space-y-1.5">
                  <h2 className="text-sm font-normal text-muted">
                    {name || 'Operating system not known'} · {formatCount(own.length)}
                  </h2>
                  <SystemCells label={name || 'Operating system not known'} rows={own} of={rows.length} />
                </div>
              ))}
            </div>
            {rows.length > 0 && <CellLegend rows={rows} />}
            {proof && (
              <details>
                <summary className="w-fit font-normal">
                  {proof} <span className="text-muted">Why key exchange comes first</span>
                </summary>
                <p className="max-w-[var(--cove-measure)] pl-[1.35rem] text-muted">
                  Traffic recorded today can be decrypted later, but a forged certificate only helps an attacker during a
                  live connection. Replace certificates once your certificate authority issues quantum-safe ones.
                </p>
              </details>
            )}
          </section>
          <section aria-labelledby="list" className="section">
            <h2 id="list">
              {rows.length === all.length && !left
                ? plural(all.length, 'system')
                : `${formatCount(rows.length)} of ${plural(all.length, 'system')}`}
              , worst first
            </h2>
            {rows.length === 0 && goal.left && ((!state && !takes && !search) || goal.left.items.length === 0) ? (
              <NothingToOpen left={goal.left} />
            ) : rows.length === 0 ? (
              <Notice title="No system matches">Change or clear the search.</Notice>
            ) : (
              <div className="border-t border-line">
                {rows.slice(0, limit).map((row) => (
                  <System
                    key={row.name}
                    row={row}
                    used={used.get(row.name)}
                    open={row.state !== 'safe' && rows.length <= OPEN_UP_TO}
                    owner={owners.get(row.name)}
                    serviceId={serviceOf(row)}
                    work={work}
                    seesOwners={coverage.isSuccess}
                    seesCertificates={seesCertificates}
                  />
                ))}
              </div>
            )}
            {rows.length > limit && (
              <p className="mt-3 flex items-center gap-3">
                <button type="button" className="btn" onClick={() => setLimit(limit + STEP)}>
                  Show {Math.min(STEP, rows.length - limit)} more
                </button>
                <span className="text-muted">
                  Showing {formatCount(limit)} of {formatCount(rows.length)}
                </span>
              </p>
            )}
          </section>
          <OutsideServices />
        </div>
      )}
    </>
  );
}
