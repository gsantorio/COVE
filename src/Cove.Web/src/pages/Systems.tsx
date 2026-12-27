import { useQuery } from '@tanstack/react-query';
import { Fragment, useEffect, useState } from 'react';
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
import { WhatItTakes } from '../components/whatItTakes';
import { can } from '../lib/access';
import { formatCount, formatWhen, plural, whenHeading } from '../lib/format';
import { useSubjects } from '../lib/names';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import {
  contains,
  exchangeText,
  expiring,
  endText,
  expiryText,
  expiryTone,
  isSsh,
  keyExchangeText,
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

const rowId = (name: string) => `system-${encodeURIComponent(name)}`;

/** An owner the role may not see, or that is not loaded yet, is not the same as none on record. */
type Context = { owner: string | undefined; seesOwners: boolean; seesCertificates: boolean };

/** Hidden, absent and not applicable are three different answers, and only one of them asks for action. */
function CertificateCell({ endpoint, certificate, owner, seesCertificates }: SystemEndpoint & Context) {
  const proof = proofText(endpoint);
  if (isSsh(endpoint)) {
    const { hostKeys } = sshLists(endpoint);
    if (!proof) return <span className="text-muted">SSH uses its own keys, not a web certificate</span>;
    return (
      <>
        Host keys: {proof.toLowerCase()}
        {hostKeys.length > 0 && (
          <span className="block text-sm [overflow-wrap:anywhere] text-muted">{hostKeys.join(', ')}</span>
        )}
      </>
    );
  }
  if (!seesCertificates) return <span className="text-muted">Not in your role</span>;
  if (!certificate)
    return (
      <span className="text-muted">No certificate on record. Scan it again{owner ? `, or ask ${owner}` : ''}.</span>
    );
  return (
    <>
      <Address text={certificate.subjectCommonName ?? 'No name'} />
      <span className="text-muted"> · issued by {certificate.issuerCommonName ?? 'unknown'}</span>
      {certificate.daysToExpiry != null && (
        <span
          className={`block ${expiring(certificate) ? `font-semibold ${ENDS[expiryTone(certificate.daysToExpiry)]}` : 'text-muted'}`}
        >
          {standalone(endText(certificate))}
        </span>
      )}
      {proof && (
        <span className="block text-sm [overflow-wrap:anywhere] text-muted">
          {proof}: {keyName(certificate)}
          {endpoint.authentication?.signature && `, signs with ${endpoint.authentication.signature}`}
        </span>
      )}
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
  const hint = row.endpoints.find(({ certificate }) => certificate?.subjectCommonName)?.certificate?.subjectCommonName;
  return (
    <details id={rowId(row.name)} className="border-b border-line py-1" open={open}>
      {/* Where there is room, the row and the table beneath it share their four columns: the widths here are the
          table's, and the table is set in by the room the row keeps for its chevron. */}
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
          {/* What the server agreed to in a test is not what connections did: when traffic was seen, say what it used. */}
          {used && used.notQuantumSafe > 0 && (
            <Badge tone="warn">
              <span>
                <Unbroken
                  text={`${used.notQuantumSafe} of ${used.quantumSafe + used.notQuantumSafe} connections not quantum-safe`}
                />
              </span>
            </Badge>
          )}
          {used && used.notEncrypted > 0 && (
            <Badge tone="bad">{plural(used.notEncrypted, 'connection')} not encrypted</Badge>
          )}
          <WorkBadge row={row} all={work} />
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
      {/* On a phone the table becomes one block per address: address and result, method, certificate, last test. With
          very large text the result stands below the address. */}
      <div className="@2xl:pl-[1.35rem]">
        <table className="mb-2 w-full text-left @max-2xl:block @2xl:table-fixed">
          <colgroup>
            <col className="w-[24%]" />
            <col className="w-[26%] @3xl:w-[22%]" />
            <col className="w-[27%] @3xl:w-[31%]" />
            <col className="w-[23%]" />
          </colgroup>
          <thead className="@max-2xl:sr-only">
            <tr className="text-xs text-quiet">
              <th className="py-1 pr-4 font-normal">Address</th>
              <th className="py-1 pr-4 font-normal">Key exchange</th>
              <th className="py-1 pr-4 font-normal">Certificate or host keys</th>
              <th className="py-1 font-normal">{whenHeading('Last checked')}</th>
            </tr>
          </thead>
          <tbody className="@max-2xl:block">
            {row.endpoints.map(({ endpoint, address, certificate }) => {
              const method = methodText(endpoint);
              const { ciphers, macs } = sshLists(endpoint);
              // Every role that sees the result sees when it was found; the single scans are for some roles only.
              const tested = endpoint.lastTestedAt ?? endpoint.evidence[0]?.observedAt;
              // What it takes says what to do, so the general advice of the scan does not stand beside it.
              const notes = notesOf(endpoint).filter(
                ({ label }) => !neededBy(endpoint) || !endpoint.takes?.step || label !== 'What to do',
              );
              return (
                <Fragment key={endpoint.endpointId}>
                  <tr
                    className="align-top @max-2xl:grid @max-2xl:grid-cols-[minmax(0,1fr)_auto] @max-2xl:gap-x-3 @max-2xl:gap-y-1 @max-2xl:border-t @max-2xl:border-line @max-2xl:py-2.5"
                  >
                    <td className="font-mono @max-[17rem]:col-span-2 @2xl:py-1.5 @2xl:pr-4">
                      <Address text={address} />
                      {isSsh(endpoint) && <span className="block font-sans text-sm text-muted">SSH login</span>}
                    </td>
                    <td className="@max-2xl:contents @2xl:py-1.5 @2xl:pr-4">
                      <span className="@max-[17rem]:col-span-2 @max-2xl:*:whitespace-normal">
                        <Badge tone={TONE[stateOf(endpoint)]}>{keyExchangeText(endpoint)}</Badge>
                      </span>
                      {method && (
                        <span className="block text-sm [overflow-wrap:anywhere] text-muted @max-2xl:col-span-2 @2xl:mt-0.5">
                          {method}
                        </span>
                      )}
                      {notes.length > 0 && (
                        <ul className="mt-1 space-y-1 text-sm @max-2xl:col-span-2">
                          {notes.map((note) => (
                            <li key={note.label + note.text}>
                              <span className="font-semibold">{note.label}: </span>
                              <span className="text-muted">{note.text}</span>
                            </li>
                          ))}
                        </ul>
                      )}
                      {ciphers.length + macs.length > 0 && (
                        <details className="mt-1 text-sm [overflow-wrap:anywhere] text-muted @max-2xl:col-span-2">
                          <summary>Ciphers and MACs offered</summary>
                          <p>Ciphers: {ciphers.join(', ') || 'not read'}</p>
                          <p>MACs: {macs.join(', ') || 'not read'}</p>
                        </details>
                      )}
                    </td>
                    <td className="@max-2xl:col-span-2 @2xl:py-1.5 @2xl:pr-4">
                      <CertificateCell {...{ endpoint, address, certificate }} {...context} />
                    </td>
                    <td className="text-muted @max-2xl:col-span-2 @2xl:py-1.5">
                      {/* Out of sight the heading cannot name the clock, so the line does. */}
                      <span className="@2xl:hidden">{whenHeading('Last checked')} </span>
                      {tested ? formatWhen(tested) : 'Never'}
                    </td>
                  </tr>
                  {neededBy(endpoint) && (
                    <tr className="@max-2xl:block">
                      <td colSpan={4} className="pb-2.5 @max-2xl:block">
                        <WhatItTakes endpoint={endpoint} />
                      </td>
                    </tr>
                  )}
                </Fragment>
              );
            })}
          </tbody>
        </table>
        <SystemWork row={row} all={work} />
        {serviceId && (
          <p className="mb-2 text-sm">
            <Link to={scoped(`/services/${serviceId}`)} className="link inline-flex min-h-[24px] items-center">
              Open the service page of {row.name}
            </Link>
          </p>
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

  const used = new Map(
    (traffic.data?.destinations ?? []).flatMap((group) =>
      group.systemName ? [[group.systemName, group] as const] : [],
    ),
  );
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
              <p className="max-w-[var(--cove-measure)]">
                {proof}{' '}
                <span className="text-muted">
                  Key exchange comes first: traffic recorded today can be decrypted later, but a forged certificate only
                  helps an attacker during a live connection. Replace certificates once your certificate authority
                  issues quantum-safe ones.
                </span>
              </p>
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
