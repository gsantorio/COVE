import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Link, useLocation } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import {
  capabilityQuery,
  certificateAlertsQuery,
  certificatesQuery,
  coverageQuery,
  exposureQuery,
  siteHeader,
} from '../api/queries';
import { Address, Addresses } from '../components/address';
import { CertificateTimeline } from '../components/certificateTimeline';
import { CertificateYears } from '../components/certificateYears';
import { ChainAnswer, ChainDistrust, RootPrograms } from '../components/chainDistrust';
import { Card } from '../components/charts';
import { ROLES } from '../components/data';
import { ConfirmButton, Form, Refusal, TextField, UrlFilters } from '../components/forms';
import { GoalLeft, NothingToOpen, useGoalLeft } from '../components/goalLeft';
import { IdentitySignatures } from '../components/identitySignatures';
import { RenewalsAhead } from '../components/renewalsAhead';
import { Badge, ErrorNotice, Notice, PageTitle, Skeleton, TableRegion } from '../components/ui';
import { can, eitherRole, rolesWith } from '../lib/access';
import {
  addressesOf,
  adviceOn,
  BY_CHAIN,
  BY_ISSUER,
  certificateHash,
  certificateTally,
  declaredOnly,
  distrustText,
  countByIssuer,
  firingOnce,
  inUse,
  isIssuing,
  issuedFor,
  issuerText,
  keyName,
  nameOf,
  partsApart,
  quantumState,
  stopsEarly,
  TIME_LEFT,
  timeLeftOf,
} from '../lib/certificates';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { threatText } from '../lib/threat';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import {
  addressOf,
  contains,
  endText,
  expiryText,
  expiryTone,
  ownersOf,
  standalone,
} from '../lib/systems';

type Alert = Schemas['CertificateAlert'];

function Alerts({ alerts, sentOut }: { alerts: readonly Alert[]; sentOut: boolean }) {
  const { me } = useScope();
  const mayEdit = can(me, 'policy.write');
  const create = useSiteMutation((body: Schemas['CertificateAlertRequest'], site) =>
    unwrap(api.POST('/certificate-alerts', { params: { header: siteHeader(site) }, body })),
  );
  const remove = useSiteMutation((id: string, site) =>
    unwrap(api.DELETE('/certificate-alerts/{id}', { params: { path: { id }, header: siteHeader(site) } })),
  );
  const due = firingOnce(alerts);
  return (
    <Card
      title="Alerts"
      aside={
        <>
          {sentOut
            ? 'Shown here and on Home, and sent once to the address set for this console.'
            : 'Shown here and on Home. Whoever runs this console can add an address to send them to.'}{' '}
          A certificate that expired more than 30 days ago counts only if it was seen on a server, or an export puts it on one.
        </>
      }
    >
      {alerts.length === 0 ? (
        <p className="text-muted">
          No alerts set. An alert warns before a certificate expires or stops being trusted.
          {!mayEdit && ` A ${eitherRole(rolesWith('policy.write', 'detail.read'))} can add one.`}
        </p>
      ) : (
        <ul>
          {alerts.map((alert) => (
            <li key={alert.id} className="border-b border-line py-3">
              <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
                <span className="font-semibold">{alert.name}</span>
                <span className="text-muted">
                  {plural(alert.daysBefore, 'day')} before expiry
                  {alert.subjectContains && `, names containing “${alert.subjectContains}”`}
                </span>
                {alert.firing.length > 0 ? (
                  <Badge tone="warn">{alert.firing.length} firing</Badge>
                ) : (
                  <Badge>Quiet</Badge>
                )}
                {mayEdit && (
                  <span className="ml-auto">
                    <ConfirmButton
                      text="Delete"
                      question={`Delete the alert “${alert.name}”?`}
                      pending={remove.isPending}
                      removes
                      onConfirm={() => remove.mutate(alert.id)}
                    />
                  </span>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
      {due.length > 0 && (
        <div>
          <h3>Due now, each certificate once</h3>
          <ul className="mt-1 space-y-1">
            {due.map((hit) => (
              <li key={hit.certificateId}>
                <span className="font-semibold">
                  <Address text={nameOf(hit.subject, [], hit.addresses)} />
                </span>{' '}
                {hit.stopsBeingTrustedOn ? distrustText({ date: hit.stopsBeingTrustedOn, days: hit.daysToDistrust }) : expiryText(hit.daysToExpiry)}
                <span className="text-muted">
                  {hit.addresses.length > 0 && (
                    <>
                      {' '}
                      · on <Addresses of={hit.addresses} />
                    </>
                  )}{' '}
                  · {hit.alerts.join(', ')}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}
      {!mayEdit && alerts.length > 0 && (
        <p className="text-muted">A {eitherRole(rolesWith('policy.write', 'detail.read'))} can add or delete alerts.</p>
      )}
      {mayEdit && (
        <>
          <Form
            label="Add an alert"
            submit="Add alert"
            wholeNumbers
            pending={create.isPending}
            onSubmit={(values) => {
              const days = Number(values('daysBefore'));
              const name = values('name');
              if (!name) return { field: 'name', message: 'Give the alert a name' };
              if (!values('daysBefore') || !Number.isInteger(days) || days < 0 || days > 3650)
                return { field: 'daysBefore', message: 'Give a whole number of days from 0 to 3650' };
              create.mutate({ name, daysBefore: days, subjectContains: values('subjectContains') ?? null });
              return undefined;
            }}
          >
            <TextField name="name" text="Name" required width="w-56" hint="Expiring soon" />
            <TextField
              name="daysBefore"
              text="Days before expiry"
              type="number"
              required
              width="w-36"
              defaultValue="30"
            />
            <TextField name="subjectContains" text="Only names containing" width="w-56" />
          </Form>
          <Refusal error={create.error ?? remove.error} />
        </>
      )}
    </Card>
  );
}

/** In place of the line: a way to set the date, or that there is none. */
function NoThreatDate() {
  const { me, asOf } = useScope();
  const scoped = useScopedLink();
  if (asOf) return `No threat date was set on ${formatDayOf(asOf)}.`;
  return (
    <>
      Your site has not set a threat date, the day from which it assumes a quantum computer can read recorded traffic.
      {can(me, 'plan.write') && (
        <>
          {' '}
          <Link to={scoped('/inventory/exposure')}>Set a threat date</Link>
        </>
      )}
    </>
  );
}

/** The certificates on a year axis, against the threat date that "Biggest risk" on Home uses. */
function WhenTheyEnd({ certificates, cut }: { certificates: readonly Schemas['Certificate'][]; cut: boolean }) {
  const scoped = useScopedLink();
  const { site, me, asOf } = useScope();
  const mayRead = can(me, 'detail.read');
  const exposure = useQuery({ ...exposureQuery(site, undefined, asOf), enabled: mayRead });
  const threat = exposure.data?.threatDate ?? null;
  return (
    <Card title="When certificates end">
      {mayRead && exposure.isPending ? (
        <Skeleton label="the threat date" />
      ) : (
        <CertificateYears
          certificates={certificates}
          cut={cut}
          to={({ id }) => scoped('/certificates') + certificateHash(id)}
          threat={threat}
          note={
            <span className="text-muted">
              {!mayRead ? (
                'Your role cannot see the threat date.'
              ) : exposure.isError ? (
                <>
                  The threat date could not be loaded.{' '}
                  <button type="button" className="link min-h-[24px]" onClick={() => void exposure.refetch()}>
                    Try again
                  </button>
                </>
              ) : (
                !threat && <NoThreatDate />
              )}
            </span>
          }
        />
      )}
    </Card>
  );
}

/** Authorities that are trusted past the threat date with a key a quantum computer breaks. They take longest to replace. */
function Outliving({ authorities, held }: { authorities: Schemas['OutlivingAuthorities']; held: ReadonlySet<string> }) {
  const scoped = useScopedLink();
  const { items, total } = authorities;
  const date = threatText({ date: authorities.threatDate, yearOnly: authorities.yearOnly });
  const [verb, their] = total === 1 ? ['is', 'its name'] : ['are', 'their names'];
  const anyOwn = items.some(({ issuer }) => issuer?.kind !== 'public');
  const unread = items.some((authority) => authority.subjectKeyClassification === 'unknown');
  return (
    <Card title="Authorities that outlive the threat date">
      <p>
        {plural(total, 'certificate authority', 'certificate authorities')} {verb} still valid when the threat date ({date}) comes, with{' '}
        {total === 1 ? 'a key' : 'keys'} that {verb} not quantum-safe{unread && ', or not known'}. From then on, someone
        with a quantum computer could sign certificates in {their}.
      </p>
      <ul className="border-t border-line">
        {items.map((authority) => {
          const name = nameOf(authority.subjectCommonName, authority.subjectAlternativeNames, addressesOf(authority));
          return (
            <li key={authority.id} className="flex flex-wrap items-baseline justify-between gap-x-6 border-b border-line py-2">
              <span className="min-w-0">
                <span className="font-semibold">
                  {held.has(authority.id) ? (
                    <Link to={scoped('/certificates') + certificateHash(authority.id)}>
                      <Address text={name} />
                    </Link>
                  ) : (
                    <Address text={name} />
                  )}
                </span>
                <span className="block text-sm text-muted">
                  {authority.subjectCommonName !== null && authority.subjectCommonName === authority.issuerCommonName
                    ? 'Root'
                    : `Issued by ${authority.issuerCommonName ?? 'unknown'}`}{' '}
                  · {keyName(authority)}
                  {authority.issuer?.kind === 'public' && ` · ${issuerText(authority)}`}
                </span>
              </span>
              <span>Expires {formatDayOf(authority.notAfter)}</span>
            </li>
          );
        })}
      </ul>
      {total > items.length && (
        <p className="text-sm text-muted">The {formatCount(items.length)} that end last are listed.</p>
      )}
      <p className="text-muted">
        {anyOwn
          ? 'Plan a quantum-safe hierarchy now: a new root and new issuing authorities, trusted by your devices before that date.'
          : 'They are public: whoever runs them has to replace them.'}{' '}
        There is nothing to re-key today.
      </p>
    </Card>
  );
}

/** Certificates in a store of a machine that the list does not have. The tools give no SHA-256, which is what the list goes by. */
function OnMachines({ certificates, total }: { certificates: readonly Schemas['InstalledCertificate'][]; total: number }) {
  return (
    <section aria-labelledby="on-machines" className="section">
      <h2 id="on-machines">Installed only · {formatCount(certificates.length)}</h2>
      <p className="text-sm text-muted">
        Found in a store on a machine. No scan or log shows them in use, so the counts above leave them out.
      </p>
      <ul className="border-t border-line">
        {certificates.map((certificate) => (
          <li
            key={certificate.sha1}
            className="flex flex-wrap items-baseline justify-between gap-x-6 border-b border-line py-2"
          >
            <span className="min-w-0">
              <span className="font-semibold">
                {certificate.subjectCommonName ? (
                  <Address text={certificate.subjectCommonName} />
                ) : (
                  `Serial number ${certificate.serialNumber ?? 'unknown'}`
                )}
              </span>
              <span className="block text-sm text-muted">
                On <Machines of={certificate} /> · Issued by {certificate.issuerCommonName ?? 'unknown'} · Key:{' '}
                {installedKey(certificate)}
              </span>
            </span>
            <span>{certificate.notAfter ? `Expires ${formatDayOf(certificate.notAfter)}` : 'Expiry not known'}</span>
          </li>
        ))}
      </ul>
      {total > 500 && <p className="text-sm text-muted">Only the 500 that end first are checked here.</p>}
    </section>
  );
}

const installedKey = ({ keyAlgorithm, keySize, keyClassification }: Schemas['InstalledCertificate']) =>
  keyName({
    subjectKeyAlgorithm: keyAlgorithm,
    subjectKeyBits: keySize !== null && /^\d+$/.test(keySize) ? Number(keySize) : null,
    subjectKeyClassification: keyClassification,
  }).replace(/^Unknown$/, 'not known');

/** Three by name, and how many more. */
const Machines = ({ of: { on, machines } }: { of: Schemas['InstalledCertificate'] }) => (
  <>
    <span className="font-mono">
      <Addresses of={on.slice(0, 3)} />
    </span>
    {machines > 3 && ` and ${formatCount(machines - 3)} more`}
  </>
);

/** Who issued the servers' own certificates. Each count opens its certificates in the list. */
function Issuers({ certificates, selected }: { certificates: readonly Schemas['Certificate'][]; selected?: string }) {
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const [shared, own, unknown, shorter] = countByIssuer(certificates).map(({ id, count }) => {
    const text = {
      public: `${formatCount(count)} public`,
      own: `${formatCount(count)} your own or not public`,
      unknown: `${formatCount(count)} not known`,
      shorter: `${plural(count, 'public certificate')} must be shorter when renewed`,
    }[id];
    return (
      <span key={id} className={count === 0 ? 'text-muted' : undefined}>
        {count === 0 ? (
          text
        ) : (
          <Link
            to={scoped('/certificates', { issuer: id, contains: params.get('contains') ?? '' })}
            aria-current={selected === id ? 'true' : undefined}
            className="link"
          >
            {text}
          </Link>
        )}
      </span>
    );
  });
  // An authority's own certificate is not one of these, so it is counted beside them: together they are the whole list.
  const authorities = inUse(certificates).filter(isIssuing).length;
  return (
    <p className="max-w-none">
      Issued by: {shared} · {own} · {unknown}
      {authorities > 0 && ` · ${authorities === 1 ? '1 is an authority' : `${formatCount(authorities)} are authorities`}`}.{' '}
      {certificates.some(({ renewalLimitDays, replaced }) => renewalLimitDays != null && !replaced) && <>{shorter}.</>}
    </p>
  );
}

/** What is known of the next certificate, the one thing to do, and what that rests on. */
function NextStep({
  certificate,
  name,
  programs,
  open,
}: {
  certificate: Schemas['Certificate'];
  name: string;
  /** It is the only one listed, or the one a link leads to. */
  open: boolean;
  programs: Schemas['RootPrograms'] | undefined;
}) {
  const advice = adviceOn(certificate);
  const limit = certificate.renewalLimitDays;
  const chain = certificate.chainDistrust;
  if (!advice && limit == null && !chain) return null;
  return (
    <details className="pt-1 text-sm font-normal" open={open}>
      <summary>
        {stopsEarly(certificate) ? 'Replace it early' : 'When you renew'}
        <span className="sr-only"> for {name}</span>
      </summary>
      <div className="space-y-1.5 pt-1">
        <ChainAnswer certificate={certificate} programs={programs} />
        {limit != null && (
          <p>
            Issued for {plural(Math.ceil(issuedFor(certificate) ?? 0), 'day')}. The next one may last at most{' '}
            {plural(limit, 'day')}
            {certificate.renewalLimitBy && `, the limit ${certificate.renewalLimitBy} announced for its own`}.{!advice && ' Automate renewal.'}
          </p>
        )}
        {advice && <p>{advice}</p>}
        {certificate.issuer && !chain?.basis.startsWith(certificate.issuer.basis) && (
          <p className="text-muted">{certificate.issuer.basis}</p>
        )}
      </div>
    </details>
  );
}

const QUANTUM = {
  safe: 'Quantum-safe',
  classical: 'Not quantum-safe',
  unknown: 'Not known if quantum-safe',
};

const HEADINGS = ['Name', 'Presented on', 'Owner', 'Issued by', 'Expires', 'Key'];

/** Below 56rem each row is a block: one column on a phone, name and end side by side where there is room for two. */
const BLOCK = {
  table: '@max-4xl:block',
  head: '@max-4xl:sr-only',
  body: '@max-4xl:block',
  row: '@max-4xl:grid @max-4xl:gap-x-6 @max-4xl:gap-y-1 @max-4xl:border-b @max-4xl:border-line @max-4xl:py-3 @max-4xl:last:border-b-0 @lg:@max-4xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]',
  cell: '@max-4xl:min-w-0 @max-4xl:border-0 @max-4xl:p-0',
};

/** What the heading says in the table. A screen reader still hears the heading. */
const Said = ({ children }: { children: string }) => (
  <span aria-hidden="true" className="text-muted @4xl:hidden">
    {children}
  </span>
);

export function Certificates() {
  const scope = useScope();
  const { site } = scope;
  const { hash, key } = useLocation();
  // Owners are part of the coverage figures, which the help desk does not read. A blank would say there are none.
  const seesOwners = can(scope.me, 'aggregates.read');
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const left = TIME_LEFT.find((bucket) => bucket.id === params.get('left'));
  const issued = BY_ISSUER.find((group) => group.id === params.get('issuer'));
  const chained = BY_CHAIN.find((group) => group.id === params.get('chain'));
  const chosen = left ?? issued ?? chained;
  const search = params.get('contains') ?? '';
  const certificates = useQuery(certificatesQuery(site, {}));
  const goal = useGoalLeft('certificates');
  // The charts above are of every certificate. The list asks for its own, because the long one is cut.
  const uses = params.get('uses') ?? undefined;
  const limits = goal.limits || uses !== undefined;
  const ofGoal = useQuery({ ...certificatesQuery(site, { ...goal.query, uses }), enabled: limits && !goal.pending });
  const listed = limits ? (ofGoal.data?.items ?? []) : inUse(certificates.data?.items ?? []);
  const alerts = useQuery(certificateAlertsQuery(site));
  const capability = useQuery(capabilityQuery(scope));
  const coverage = useQuery({ ...coverageQuery(scope), enabled: seesOwners });
  // A certificate has no owner of its own: it is the owner of the system that presents it.
  const bySystem = ownersOf(coverage.data);
  const byAddress = new Map(
    (capability.data?.endpoints ?? []).map((endpoint) => [
      addressOf(endpoint).toLowerCase(),
      bySystem.get(endpoint.systemName ?? endpoint.assetName),
    ]),
  );
  const ownersFor = (addresses: readonly string[]) => [
    ...new Set(addresses.map((address) => byAddress.get(address.toLowerCase())).filter((owner) => owner !== undefined)),
  ];
  // A dot of "When certificates end" links to its row: the focus goes there, and the page with it.
  const loaded = certificates.data !== undefined;
  useEffect(() => {
    if (loaded && hash) document.getElementById(hash.slice(1))?.focus();
  }, [loaded, hash, key]);
  const cut = certificates.data?.cut ?? false;
  const outliving = certificates.data?.outlivingAuthorities;
  const outlives = new Set(outliving?.items.map(({ id }) => id));
  const onMachines = certificates.data?.onMachines;
  const installed = new Map(onMachines?.items.map((item) => [item.certificateId, item]));
  const installedOnly = onMachines?.items.filter(({ certificateId }) => certificateId === null) ?? [];
  const machines = installedOnly.length > 0 && onMachines && (
    <OnMachines certificates={installedOnly} total={onMachines.total} />
  );
  const tally = certificateTally(certificates.data?.items ?? []);
  const replaced = (certificates.data?.items ?? []).filter((certificate) => certificate.replaced);
  const rows = listed
    .map((certificate) => {
      const addresses = addressesOf(certificate);
      return { certificate, addresses, owners: ownersFor(addresses) };
    })
    .filter(
      ({ certificate, addresses, owners }) =>
        (!left || timeLeftOf(certificate) === left.id) &&
        (!issued || (!isIssuing(certificate) && issued.has(certificate))) &&
        (!chained || chained.has(certificate)) &&
        contains(
          search,
          certificate.subjectCommonName,
          ...certificate.subjectAlternativeNames,
          certificate.issuerCommonName,
          ...addresses,
          ...owners,
        ),
    )
    .sort((a, b) => (a.certificate.daysToExpiry ?? Infinity) - (b.certificate.daysToExpiry ?? Infinity));
  return (
    <>
      <PageTitle title="Certificates">
        {cut
          ? `The ${formatCount(certificates.data?.items.length ?? 0)} certificates closest to their end date. More certificates are on record.`
          : 'Every known certificate, soonest to end first.'}
      </PageTitle>
      {certificates.isPending || goal.pending || (limits && ofGoal.isPending) ? (
        <Skeleton label="certificates" rows={6} showOrbit />
      ) : certificates.isError ? (
        <ErrorNotice
          error={certificates.error}
          subject="the certificates"
          onRetry={() => void certificates.refetch()}
        />
      ) : certificates.data.items.length === 0 ? (
        <div className="space-y-10">
          <Notice title="No certificates seen yet">
            A network scan records the certificate each server presents.
          </Notice>
          {machines}
        </div>
      ) : (
        <div className="space-y-10">
          <Card title="Time left" aside={left ? undefined : 'Select a stretch of time to filter the list'}>
            <CertificateTimeline certificates={certificates.data.items} selected={left?.id} />
            <div className="space-y-1">
              <p className="max-w-none">
                Quantum-safe certificates:{' '}
                <strong>
                  {formatCount(tally.safe)} of {formatCount(tally.total)}
                </strong>
                {tally.unknown > 0 && `, ${formatCount(tally.unknown)} with a method that is not known`}.
              </p>
              <Issuers certificates={certificates.data.items} selected={issued?.id} />
              <ChainDistrust
                certificates={certificates.data.items}
                selected={chained?.id}
                search={search}
              />
            </div>
          </Card>
          <section aria-labelledby="list" className="section">
            <h2 id="list">
              {[
                left?.name ?? issued?.name ?? chained?.name,
                (chosen ?? (search || limits)) && !ofGoal.isError && `${formatCount(rows.length)} of ${plural(tally.total, 'certificate')}`,
              ]
                .filter(Boolean)
                .join(' · ') || 'All certificates'}
              {chosen && (
                <Link to={scoped('/certificates', { contains: search })} className="ml-3 text-sm font-normal">
                  Show all
                </Link>
              )}
            </h2>
            <UrlFilters
              search={{
                name: 'contains',
                text: seesOwners ? 'Find a name, address or owner' : 'Find a name or address',
                hint: 'payroll',
              }}
            />
            {uses && (
              <p className="mb-3">
                Only certificates for <strong>{uses}</strong>, and those that do not say which one they use.{' '}
                <Link to={scoped('/certificates')}>Show every certificate</Link>
              </p>
            )}
            <GoalLeft
              goal={goal}
              everything="Show every certificate"
              shown={chosen || search || uses || ofGoal.isError ? undefined : rows.length}
            />
            {ofGoal.isError ? (
              <ErrorNotice
                error={ofGoal.error}
                subject={uses ? 'these certificates' : 'the certificates of the goal'}
                onRetry={() => void ofGoal.refetch()}
              />
            ) : rows.length === 0 && goal.left && ((!chosen && !search) || goal.left.items.length === 0) ? (
              <NothingToOpen left={goal.left} />
            ) : rows.length === 0 ? (
              <Notice title="No certificate matches">Change or clear the search.</Notice>
            ) : (
              <TableRegion label="Certificates">
                <table {...ROLES.table} className={`data-table ${BLOCK.table}`}>
                  <thead {...ROLES.group} className={BLOCK.head}>
                    <tr {...ROLES.row}>
                      {HEADINGS.filter((heading) => seesOwners || heading !== 'Owner').map((heading) => (
                        <th key={heading} {...ROLES.heading} scope="col">
                          {heading}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody {...ROLES.group} className={BLOCK.body}>
                    {rows.map(({ certificate, addresses, owners }) => {
                      const days = certificate.daysToExpiry;
                      const name = nameOf(
                        certificate.subjectCommonName,
                        certificate.subjectAlternativeNames,
                        addresses,
                      );
                      const declared = declaredOnly(certificate);
                      const inStore = installed.get(certificate.id);
                      const seen = addresses.filter((address) => !declared.has(address));
                      return (
                        <tr
                          key={certificate.id}
                          id={certificateHash(certificate.id).slice(1)}
                          tabIndex={-1}
                          {...ROLES.row}
                          className={`scroll-my-24 -outline-offset-3 ${BLOCK.row} ${hash === certificateHash(certificate.id) ? 'bg-selected @max-4xl:px-2' : ''}`}
                        >
                          <td {...ROLES.cell} className={`font-semibold ${BLOCK.cell} @max-4xl:order-1`}>
                            <Address text={name} />
                            {isIssuing(certificate) && (
                              <span className="block pt-0.5 text-xs font-normal text-muted">
                                Certificate authority
                                {seen.length > 0 && ', sent by the servers it signed for'}
                              </span>
                            )}
                            {outlives.has(certificate.id) && (
                              <span className="block pt-0.5 text-xs font-normal text-muted">
                                Still valid after the threat date.{' '}
                                {certificate.issuer?.kind === 'public'
                                  ? 'Whoever runs it has to replace it.'
                                  : 'Plan a quantum-safe successor.'}
                              </span>
                            )}
                            <NextStep
                              certificate={certificate}
                              name={name}
                              programs={certificates.data.rootPrograms}
                              open={rows.length === 1 || hash === certificateHash(certificate.id)}
                            />
                          </td>
                          <td {...ROLES.cell} className={`${BLOCK.cell} @max-4xl:order-3`}>
                            {seen.length > 0 && (
                              <>
                                <Said>On </Said>
                                <span className="font-mono">
                                  <Addresses of={seen} />
                                </span>
                              </>
                            )}
                            {declared.size > 0 && (
                              <span className="block text-sm text-muted">
                                Declared on{' '}
                                <span className="font-mono">
                                  <Addresses of={[...declared]} />
                                </span>
                              </span>
                            )}
                            {seen.length === 0 && (
                              <span className="block text-sm text-muted">Not seen in use</span>
                            )}
                            {inStore && (
                              <span className="block text-sm text-muted">
                                Installed on <Machines of={inStore} />
                              </span>
                            )}
                          </td>
                          {seesOwners && (
                            <td {...ROLES.cell} className={`${BLOCK.cell} @max-4xl:order-5`}>
                              {owners.length > 0 ? (
                                <>
                                  <Said>Owner: </Said>
                                  {owners.join(', ')}
                                </>
                              ) : (
                                <span className="text-muted">No owner on record</span>
                              )}
                            </td>
                          )}
                          <td {...ROLES.cell} className={`${BLOCK.cell} @max-4xl:order-6`}>
                            <Said>Issued by </Said>
                            {certificate.issuerCommonName ?? 'Unknown'}
                            {(!isIssuing(certificate) || certificate.issuer?.kind === 'public') && (
                              <span className="block text-sm text-muted">{issuerText(certificate)}</span>
                            )}
                          </td>
                          <td
                            {...ROLES.cell}
                            className={`${BLOCK.cell} @max-4xl:order-2 @max-4xl:flex @max-4xl:flex-wrap @max-4xl:items-baseline @max-4xl:gap-x-3 @4xl:whitespace-nowrap`}
                          >
                            {formatDayOf(certificate.notAfter)}
                            {stopsEarly(certificate) && certificate.chainDistrust && (
                              <span className="block @4xl:pt-0.5">
                                <Badge tone="warn">{standalone(distrustText(certificate.chainDistrust))}</Badge>
                              </span>
                            )}
                            {/* A date far away is not a status, and neither is the last day of one that renews itself. */}
                            {days != null &&
                              (timeLeftOf(certificate) === 'renews' || days > 90 ? (
                                <span className="block text-sm text-muted @4xl:pt-0.5">
                                  {standalone(endText(certificate))}
                                </span>
                              ) : (
                                <span className="block @4xl:pt-0.5">
                                  <Badge tone={expiryTone(days)}>{standalone(expiryText(days))}</Badge>
                                </span>
                              ))}
                          </td>
                          <td {...ROLES.cell} className={`${BLOCK.cell} @max-4xl:order-4`}>
                            {keyName(certificate)}
                            <span className="block text-sm text-muted">
                              {partsApart(certificate) ?? QUANTUM[quantumState(certificate)]}
                            </span>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </TableRegion>
            )}
          </section>
          {!chosen && !search && !goal.limits && machines}
          {replaced.length > 0 && !chosen && !search && !goal.limits && (
            <section aria-labelledby="replaced" className="section text-muted">
              <h2 id="replaced">Replaced · {formatCount(replaced.length)}</h2>
              <p className="text-sm">
                Others were seen in their place more than eight days after these, so the counts above leave these out.
              </p>
              <ul className="text-sm">
                {replaced.map((certificate) => (
                  <li key={certificate.id} className="border-b border-line py-1.5">
                    <Address
                      text={nameOf(
                        certificate.subjectCommonName,
                        certificate.subjectAlternativeNames,
                        addressesOf(certificate),
                      )}
                    />
                    {addressesOf(certificate).length > 0 && (
                      <>
                        {' '}
                        · was on <Addresses of={addressesOf(certificate)} />
                      </>
                    )}
                    {certificate.notAfter && ` · ended ${formatDayOf(certificate.notAfter)}`}
                  </li>
                ))}
              </ul>
            </section>
          )}
          <WhenTheyEnd certificates={certificates.data.items} cut={cut} />
          {outliving && outliving.total > 0 && (
            <Outliving authorities={outliving} held={new Set(listed.map(({ id }) => id))} />
          )}
          <div className="folds empty:hidden">
            {certificates.data.publicLifetimes && certificates.data.publicLifetimes.certificates > 0 && (
              <RenewalsAhead lifetimes={certificates.data.publicLifetimes} />
            )}
            {certificates.data.rootPrograms && inUse(certificates.data.items).some(({ chainDistrust }) => chainDistrust) && (
              <RootPrograms programs={certificates.data.rootPrograms} />
            )}
          </div>
          {alerts.data && <Alerts alerts={alerts.data.items} sentOut={alerts.data.sentOut} />}
        </div>
      )}
      <IdentitySignatures />
    </>
  );
}
