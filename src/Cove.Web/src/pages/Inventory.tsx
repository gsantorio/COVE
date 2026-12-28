import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { Link, Navigate, useParams } from 'react-router';
import type { Schemas } from '../api/client';
import {
  applicationsQuery,
  assetsQuery,
  capabilityQuery,
  certificatesQuery,
  coverageQuery,
  cryptoUsesQuery,
} from '../api/queries';
import { FillInventory, Gate, refused } from '../components/access';
import { address, Address, Addresses, Unbroken } from '../components/address';
import { ClassBadge } from '../components/crypto';
import { DiscoveredBadge, RemoveDiscovered } from '../components/discovered';
import { DataTable, QueryView, Tabs, type Column } from '../components/data';
import { UrlFilters } from '../components/forms';
import { ScopeCaption } from '../components/scopeCaption';
import { StatusBadge } from '../components/status';
import { UnknownPage } from '../components/unknownPage';
import { ASK_FOR_ACCESS, Badge, ErrorNotice, Notice, PageTitle } from '../components/ui';
import { can, peopleWith, rolesWith } from '../lib/access';
import { keyName } from '../lib/certificates';
import { impactKey, impactsOf, impactText, QUANTUM, quantumOf, systemsText } from '../lib/concentration';
import { clockName, formatDay, formatDayOf, formatMoment, formatWhen, label, NONE, plural, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { systemRows } from '../lib/systems';
import { Exclusions, MergedMachines } from './InventoryDecisions';
import { Designations, ExposureView, LifecycleView, TrainingView } from './InventoryFacts';

type S = Schemas;

const TABS = [
  { path: '/inventory/systems', text: 'All systems' },
  { path: '/services', text: 'Services' },
  { path: '/inventory/endpoints', text: 'Server addresses' },
  { path: '/inventory/assets', text: 'Machines', detail: true },
  { path: '/inventory/exclusions', text: 'Exclusions', detail: true },
  { path: '/inventory/merges', text: 'Merged machines', detail: true },
];
/** Asked for less often, so they are one list beside the tabs instead of seven more tabs. */
const MORE = [
  { path: '/inventory/software', text: 'Applications' },
  { path: '/inventory/crypto', text: 'Cryptographic uses' },
  { path: '/inventory/certificates', text: 'Certificates' },
  { path: '/inventory/designations', text: 'Designations' },
  { path: '/inventory/lifecycle', text: 'Lifecycle' },
  { path: '/inventory/exposure', text: 'Exposure', totals: true },
  { path: '/inventory/training', text: 'Training' },
];

export function InventoryTabs() {
  const { me } = useScope();
  const detail = can(me, 'detail.read');
  return <Tabs name="Inventory views" tabs={TABS.filter((tab) => !tab.detail || detail)} more={detail ? MORE : can(me, 'plan.read') ? MORE.filter(({ totals }) => totals) : []} />;
}

const VIEWS: Record<string, () => ReactNode> = {
  systems: Systems,
  endpoints: Endpoints,
  assets: Assets,
  exclusions: Exclusions,
  merges: MergedMachines,
  software: Applications,
  crypto: CryptoUses,
  certificates: Certificates,
  designations: Designations,
  lifecycle: LifecycleView,
  exposure: ExposureView,
  training: TrainingView,
};

export const Inventory = () => (
  <Gate title="Inventory">
    <InventoryView />
  </Gate>
);

/** The views that only some of the readers of Inventory may open, and what each is called in a refusal. */
const closedView = (tab: string) =>
  [...TABS.filter(({ detail }) => detail), ...MORE.filter(({ totals }) => !totals)]
    .find(({ path }) => path === `/inventory/${tab}`)
    ?.text.toLowerCase();

function InventoryView() {
  const { tab = '' } = useParams();
  const { me } = useScope();
  const scoped = useScopedLink();
  const needed = tab === 'exposure' ? 'plan.read' : 'detail.read';
  const closed = can(me, needed) ? undefined : tab === 'exposure' ? 'exposure' : closedView(tab);
  const View = VIEWS[tab];
  if (!tab) return <Navigate to={scoped('/inventory/systems')} replace />;
  if (!View) return <UnknownPage />;
  return (
    <>
      <PageTitle title="Inventory" />
      <InventoryTabs />
      {closed ? (
        <ErrorNotice error={refused(`${peopleWith(rolesWith(needed))} can.`)} subject={`the ${closed}`} />
      ) : (
        <View />
      )}
    </>
  );
}

const codes = (values: readonly string[]) => values.map((value) => ({ value, text: label(value) }));

export const List = ({ items, empty = NONE }: { items: readonly ReactNode[]; empty?: string }) =>
  items.length === 0 ? (
    empty
  ) : (
    <ul>
      {items.map((item, index) => (
        <li key={index}>{item}</li>
      ))}
    </ul>
  );

export const NoMatch = ({ what }: { what: string }) => (
  <Notice title={`No ${what} match these filters`}>Clear or change a filter to see the others in this site.</Notice>
);

/** The API caps these lists, and its total counts only the returned rows, so reaching the cap must be said. */
export const Total = ({ count, cap, one, many }: { count: number; cap?: number; one: string; many?: string }) => (
  <p role="status" className="mb-1.5 text-muted">
    {plural(count, one, many)}
    {cap !== undefined && count >= cap && '. The list stops here; search to narrow it down.'}
  </p>
);

/** Says once what this table leaves out for the reader's role and who sees it, so nothing missing reads as good news. */
function HiddenNote({ what }: { what: string }) {
  const { me } = useScope();
  return (
    <Notice title="Not included in your role">
      This list leaves out {what}. {peopleWith(rolesWith('detail.read'))} can see that.
      {!me.account?.instanceAdministrator && ` ${ASK_FOR_ACCESS}`}
    </Notice>
  );
}

const AREAS: Record<string, string> = { scanner: 'Scan', observation: 'Traffic' };

/** "Scan: current, last Dec 1". A gap inside a current area is written out under "What is missing". */
function areaText({ area, status, latestEvidenceAt }: S['SystemCoverage']['areas'][number]): string {
  const state = !latestEvidenceAt
    ? 'none yet'
    : `${status === 'stale' ? 'out of date' : 'current'}, last ${formatWhen(latestEvidenceAt).replace(/ \S+$/, '')}`;
  return `${AREAS[area] ?? label(area)}: ${state}`;
}

const KEY_EXCHANGE = { unsafe: 'Not quantum-safe', untested: 'Not known if quantum-safe', safe: 'Quantum-safe key exchange' };
const COVERAGE = ['full', 'partial', 'stale', 'unseen'];

function Systems() {
  const scope = useScope();
  const [params] = useUrlState();
  const wanted = params.get('coverage');
  const query = useQuery(coverageQuery(scope));
  const capability = useQuery(capabilityQuery(scope));
  const scoped = useScopedLink();
  const hidden = query.data?.detailHidden ?? false;
  const quantum = quantumOf(capability.data?.endpoints ?? []);
  const known = new Set(systemRows(capability.data?.endpoints ?? [], []).map(({ name }) => name));
  const impact = params.get('impact');
  const status = QUANTUM.find(({ value }) => value === params.get('quantum'))?.value;
  const columns: Column<S['SystemCoverage']>[] = [
    {
      header: 'System',
      cell: (row) => (
        <>
          <div className="font-medium">
            {known.has(row.name) ? (
              <Link to={scoped('/systems', { system: row.name })}>{row.name}</Link>
            ) : (
              row.name
            )}
          </div>
          {capability.data && (
            <div className="text-xs text-muted">{known.has(row.name) ? KEY_EXCHANGE[quantum(row)] : 'No server address known'}</div>
          )}
        </>
      ),
    },
    {
      header: 'Coverage',
      cell: (row) => (
        <>
          <StatusBadge value={row.status} />
          {row.excluded && (
            <div className="mt-0.5">
              <Badge>Excluded</Badge> <span className="text-xs">{row.exclusionReference}</span>
            </div>
          )}
        </>
      ),
    },
    { header: 'Owner', cell: (row) => row.owner?.name ?? 'No owner on record' },
    {
      header: 'Business impact',
      cell: (row) => (
        <>
          {row.impact ? impactText(impactKey(row)) : 'Not known'}
          {row.criticality && <div className="text-xs text-muted">Criticality: {row.criticality}</div>}
        </>
      ),
    },
    ...(hidden
      ? []
      : [
          {
            header: 'Evidence',
            kind: 'wrap',
            cell: (row) => (
              <List
                empty="No requirement is set"
                items={row.areas.map((area) => (
                  <Unbroken text={areaText(area)} />
                ))}
              />
            ),
          } satisfies Column<S['SystemCoverage']>,
          {
            header: 'What is missing',
            kind: 'wrap',
            cell: (row) => <List items={row.gaps} empty="Nothing" />,
          } satisfies Column<S['SystemCoverage']>,
        ]),
  ];
  return (
    <>
      <UrlFilters
        selects={[
          { name: 'quantum', text: 'Key exchange', options: QUANTUM },
          {
            name: 'impact',
            text: 'Business impact',
            options: impactsOf(query.data?.systems ?? []).map((value) => ({ value, text: impactText(value) })),
          },
          { name: 'coverage', text: 'Coverage', options: codes([...COVERAGE, 'excluded']) },
        ]}
      />
      <QueryView query={query} subject="systems" showOrbit>
        {(data) => {
          // A status counts eligible systems only, so these rows add up to the number that was opened.
          const rows = data.systems.filter(
            (row) =>
              (!wanted || (wanted === 'excluded' ? row.excluded : !row.excluded && row.status === wanted)) &&
              (!impact || impactKey(row) === impact) &&
              // Until the tests are read, nothing is left out for them. Exposure counts these and opens them here.
              (!status || (!row.excluded && (!capability.data || quantum(row) === status))),
          );
          return data.systems.length === 0 ? (
            <Notice title="No systems yet">
              <FillInventory />
            </Notice>
          ) : rows.length === 0 ? (
            <NoMatch what="systems" />
          ) : (
            <>
              <p role="status" className="mb-1.5 text-muted">
                {systemsText(rows)}
              </p>
              {hidden && (
                <div className="mb-3">
                  <HiddenNote what="the evidence on each system and what is missing" />
                </div>
              )}
              <DataTable name="Systems table" columns={columns} rows={rows} rowKey={(row) => row.id} />
              <div className="mt-2">
                <ScopeCaption
                  title="How coverage is counted"
                  window={data.window}
                  source="the system inventory, scan results and connections seen"
                  definition={data.definition}
                />
              </div>
            </>
          );
        }}
      </QueryView>
    </>
  );
}

function Endpoints() {
  const scope = useScope();
  const [params] = useUrlState();
  const wanted = params.get('capability');
  const query = useQuery(capabilityQuery(scope));
  const detail = can(scope.me, 'detail.read');
  const columns: Column<S['EndpointCapability']>[] = [
    {
      header: 'Server address',
      kind: 'wrap',
      cell: (row) => (
        <span className="font-medium">
          <Address text={`${row.hostname ?? 'Host name unknown'}:${row.port}`} />
        </span>
      ),
    },
    { header: 'Quantum-safe key exchange', cell: (row) => <StatusBadge value={row.status} /> },
    { header: 'Methods offered', kind: 'wrap', cell: (row) => <List items={row.offeredGroups.map(address)} /> },
    { header: 'Service', cell: (row) => row.serviceName ?? 'No service' },
    ...(detail
      ? [{ header: 'Machine', cell: (row) => <Address text={row.assetName} /> } satisfies Column<S['EndpointCapability']>]
      : []),
    { header: 'Why', kind: 'wrap', cell: (row) => row.reason },
    ...(detail
      ? [
          {
            header: whenHeading('Scan results'),
            kind: 'wrap',
            cell: (row) => (
              <List
                empty="None"
                items={row.evidence.map(
                  (scan) =>
                    `${formatWhen(scan.observedAt)}, ${scan.source}, plugin ${scan.pluginId}, scan ${scan.scanId}: ${label(scan.resultKind).toLowerCase()}`,
                )}
              />
            ),
          } satisfies Column<S['EndpointCapability']>,
        ]
      : []),
  ];
  return (
    <>
      <UrlFilters
        selects={[
          {
            name: 'capability',
            text: 'Quantum-safe key exchange',
            options: codes(['offered', 'negative', 'conflicting', 'untested']),
          },
        ]}
      />
      <QueryView query={query} subject="server addresses" showOrbit>
        {(data) => {
          const rows = data.endpoints.filter((row) => !wanted || row.status === wanted);
          return data.endpoints.length === 0 ? (
            <Notice title="No server addresses yet">
              <FillInventory />
            </Notice>
          ) : rows.length === 0 ? (
            <NoMatch what="server addresses" />
          ) : (
            <>
              <Total count={rows.length} one="server address" many="server addresses" />
              {data.detailHidden && (
                <div className="mb-3">
                  <HiddenNote what="the machines and the single scan results" />
                </div>
              )}
              <DataTable name="Server addresses table" columns={columns} rows={rows} rowKey={(row) => row.endpointId} />
              <div className="mt-2">
                <ScopeCaption
                  title="How server addresses are counted"
                  window={data.window}
                  source="the newest scans of the server addresses people and programs connect to"
                  definition={data.definition}
                />
              </div>
            </>
          );
        }}
      </QueryView>
    </>
  );
}

const ASSET_COLUMNS: Column<S['Asset']>[] = [
  {
    header: 'Machine',
    cell: (row) => (
      <>
        <div className="font-medium">
          <Address text={row.name} />
        </div>
        <div className="text-xs text-muted">{row.assetClass}</div>
        {row.mergedInto && <Badge>Merged into another record</Badge>}
        {row.retiredAt && <Badge>Retired {formatDayOf(row.retiredAt)}</Badge>}
        {row.discovered && !row.retiredAt && (
          <div className="mt-1 space-y-2">
            <DiscoveredBadge />
            <RemoveDiscovered assetId={row.id} what={row.name} />
          </div>
        )}
      </>
    ),
  },
  { header: 'System', cell: (row) => row.systemName ?? 'Not assigned' },
  { header: 'Client group', cell: (row) => row.clientGroup ?? NONE },
  { header: 'Host names', kind: 'wrap', cell: (row) => <List items={row.hostnames.map(address)} /> },
  { header: 'Network addresses', kind: 'wrap', cell: (row) => <List items={row.addresses.map(address)} /> },
  { header: 'Server addresses', kind: 'wrap', cell: (row) => <List items={row.endpoints.map(address)} /> },
  { header: 'Operating system', cell: (row) => row.operatingSystem ?? 'Not recorded' },
  { header: 'Installed software', kind: 'wrap', cell: (row) => <List items={row.software} /> },
  { header: 'Source', cell: (row) => row.source },
];

function Assets() {
  const { site } = useScope();
  const [params] = useUrlState();
  const search = params.get('search') || undefined;
  const includeRetired = params.get('retired') === 'include' || undefined;
  const query = useQuery(assetsQuery(site, { search, includeRetired }));
  return (
    <>
      <UrlFilters
        search={{ name: 'search', text: 'Name, alias or client group' }}
        selects={[
          {
            name: 'retired',
            text: 'Retired machines',
            any: 'Leave out',
            options: [{ value: 'include', text: 'Include' }],
          },
        ]}
      />
      <QueryView query={query} subject="machines" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            search ? (
              <NoMatch what="machines" />
            ) : (
              <Notice title="No machines yet">
                <FillInventory />
              </Notice>
            )
          ) : (
            <>
              <Total count={items.length} cap={1000} one="machine" />
              <DataTable name="Machines table" columns={ASSET_COLUMNS} rows={items} rowKey={(row) => row.id} />
            </>
          )
        }
      </QueryView>
    </>
  );
}

const APPLICATION_COLUMNS: Column<S['Application']>[] = [
  {
    header: 'Application',
    cell: (row) => (
      <>
        <div className="font-medium">{row.name}</div>
        <div className="text-xs text-muted">{row.systemClass}</div>
        {row.excluded && <Badge>Excluded from scope</Badge>}
        {row.retiredAt && <Badge>Retired {formatDayOf(row.retiredAt)}</Badge>}
      </>
    ),
  },
  { header: 'Owner', cell: (row) => row.owner?.name ?? 'No owner on record' },
  { header: 'Environment', cell: (row) => row.environment ?? 'Not recorded' },
  { header: 'Lifecycle', cell: (row) => row.lifecycle ?? 'Not recorded' },
  { header: 'Criticality', cell: (row) => row.criticality ?? 'Not recorded' },
  { header: 'High value', cell: (row) => (row.highValue === null ? 'Not recorded' : row.highValue ? 'Yes' : 'No') },
  {
    header: 'Data sensitive until',
    kind: 'tight',
    cell: (row) => (row.dataSensitivityEndDate ? formatDayOf(row.dataSensitivityEndDate) : 'Not recorded'),
  },
  { header: 'Services', kind: 'number', cell: (row) => row.services },
  { header: 'Machines', kind: 'number', cell: (row) => row.assets },
];

function Applications() {
  const { site } = useScope();
  const [params] = useUrlState();
  const search = params.get('search') || undefined;
  const query = useQuery(applicationsQuery(site, { search }));
  return (
    <>
      <UrlFilters search={{ name: 'search', text: 'Application name' }} />
      <QueryView query={query} subject="applications" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            search ? (
              <NoMatch what="applications" />
            ) : (
              <Notice title="No applications yet">
                <FillInventory />
              </Notice>
            )
          ) : (
            <>
              <Total count={items.length} cap={2000} one="application" />
              <DataTable
                name="Applications table"
                columns={APPLICATION_COLUMNS}
                rows={items}
                rowKey={(row) => row.id}
              />
              <p className="mt-2 text-xs text-muted">
                Software installed on each machine is listed with that machine, under Machines.
              </p>
            </>
          )
        }
      </QueryView>
    </>
  );
}

const FUNCTIONS = [
  'keyEstablishment',
  'handshakeAuthentication',
  'certificateSubjectKey',
  'issuerSignature',
  'identitySignature',
  'identityEncryption',
  'dataProtection',
  'hash',
] as const;
const CLASSES = ['classical', 'hybrid', 'postQuantum', 'symmetric', 'hash', 'unknown'] as const;

const CRYPTO_COLUMNS: Column<S['CryptoUse']>[] = [
  { header: 'Function', cell: (row) => label(row.function) },
  {
    header: 'Algorithm',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.algorithm}</div>
        <div className="text-xs text-muted">
          {[row.rawId, row.family, row.components.join(' + ')].filter(Boolean).join(' · ')}
        </div>
        {row.unknownReason && <div className="text-xs">Reason: {row.unknownReason}</div>}
        {row.weaknessReason && <div className="text-xs">{row.weaknessReason}</div>}
      </>
    ),
  },
  { header: 'Classification', cell: (row) => <ClassBadge value={row.classification} weakness={row.weaknessReason} /> },
  {
    header: 'Evidence',
    cell: (row) => (
      <>
        <Badge>{label(row.evidenceState)}</Badge>
        <div className="text-xs text-muted">{label(row.method)}</div>
      </>
    ),
  },
  { header: 'Where', kind: 'wrap', cell: (row) => <Address text={row.subject} /> },
  { header: 'Provider', kind: 'wrap', cell: (row) => row.provider ?? 'Unknown' },
  { header: 'Peer', kind: 'wrap', cell: (row) => (row.peer ? <Address text={row.peer} /> : NONE) },
  { header: 'Count', kind: 'number', cell: (row) => row.count },
  {
    get header() {
      return whenHeading('Last seen');
    },
    kind: 'tight',
    cell: (row) => (row.lastSeen ? formatWhen(row.lastSeen) : 'Not seen'),
  },
];

const SEEN_IN = [
  { value: 'servers', text: 'Server tests' },
  { value: 'traffic', text: 'Traffic' },
  { value: 'products', text: 'Bills of materials' },
  { value: 'identity', text: 'Sign-in and domain files' },
] as const;

function CryptoUses() {
  const scope = useScope();
  const [params] = useUrlState();
  const filter = {
    function: FUNCTIONS.find((value) => value === params.get('function')),
    classification: CLASSES.find((value) => value === params.get('classification')),
    algorithm: params.get('algorithm') ?? undefined,
    seenIn: SEEN_IN.find(({ value }) => value === params.get('seenIn'))?.value,
  };
  const query = useQuery(cryptoUsesQuery(scope, filter));
  return (
    <>
      <UrlFilters
        search={{ name: 'algorithm', text: 'Algorithm, curve or key size', hint: 'P-256' }}
        selects={[
          { name: 'function', text: 'Function', options: codes(FUNCTIONS) },
          { name: 'classification', text: 'Classification', options: codes(CLASSES) },
          { name: 'seenIn', text: 'Seen in', options: SEEN_IN },
        ]}
      />
      <QueryView query={query} subject="cryptographic uses" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            Object.values(filter).some(Boolean) ? (
              <NoMatch what="cryptographic uses" />
            ) : (
              <Notice title="No data in this window">
                No connection was seen between the selected times, and no bill of materials declares an algorithm.
              </Notice>
            )
          ) : (
            <>
              <Total count={items.length} one="distinct use" />
              <p className="text-sm text-muted">
                Judged with the current list of methods. Home and Systems keep the verdict of the day a connection
                arrived, so older connections can differ.
              </p>
              <DataTable
                name="Cryptographic uses table"
                columns={CRYPTO_COLUMNS}
                rows={items}
                rowKey={(_, index) => String(index)}
              />
              <p className="mt-2 text-xs text-muted">
                Observed uses cover {formatDay(scope.from)} to {formatDay(scope.to)} ({clockName()}, end excluded).
                Algorithms declared in a bill of materials, or in a sign-in or domain file, are separate rows and do not show use.
              </p>
            </>
          )
        }
      </QueryView>
    </>
  );
}

function Expiry({ certificate }: { certificate: S['Certificate'] }) {
  const { daysToExpiry: days, notAfter } = certificate;
  if (days === null) return 'Not recorded';
  return (
    <>
      {formatDayOf(notAfter)}
      <div
        className={days < 0 ? 'font-semibold text-bad' : days <= 30 ? 'font-semibold text-warn' : 'text-xs text-muted'}
      >
        {days < 0 ? `Expired ${plural(-days, 'day')} ago` : `In ${plural(days, 'day')}`}
      </div>
    </>
  );
}

const CERTIFICATE_COLUMNS: Column<S['Certificate']>[] = [
  {
    header: 'Subject',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">
          <Address text={row.subjectCommonName ?? 'No common name'} />
        </div>
        <div className="text-xs text-muted">
          <Addresses of={row.subjectAlternativeNames} />
        </div>
      </>
    ),
  },
  { header: 'Issuer', kind: 'wrap', cell: (row) => row.issuerCommonName ?? 'Unknown' },
  { header: 'Expires', kind: 'tight', cell: (row) => <Expiry certificate={row} /> },
  {
    header: 'Subject key',
    cell: (row) => (
      <>
        {keyName(row)} <ClassBadge value={row.subjectKeyClassification} weakness={row.subjectKeyWeaknessReason} />
      </>
    ),
  },
  {
    header: 'Issuer signature',
    cell: (row) => (
      <>
        {row.signatureAlgorithm ?? 'Unknown'} <ClassBadge value={row.signatureClassification} weakness={row.signatureWeaknessReason} />
      </>
    ),
  },
  {
    header: 'Observed binding',
    kind: 'wrap',
    cell: (row) =>
      row.observedUses === 0 ? (
        <>
          <Badge tone="unknown">No observed binding</Badge>
          <div className="mt-0.5 text-xs">Issuance does not show that it is deployed.</div>
        </>
      ) : (
        <List
          items={row.uses.map((use) => (
            <>
              <Address text={`${use.hostname ?? 'Unknown host'}${use.port === null ? '' : `:${use.port}`}`} />,{' '}
              {label(use.role).toLowerCase()},{' '}
              {use.evidenceState === 'declared' ? 'declared, not seen in use' : formatMoment(use.observedAt)}
            </>
          ))}
        />
      ),
  },
  { header: 'Source', cell: (row) => `${row.source} (${label(row.evidenceState).toLowerCase()})` },
  { header: 'SHA-256', kind: 'wrap', cell: (row) => <span className="font-mono">{row.sha256}</span> },
];

const EXPIRY = ['0', '30', '90', '365'];

function Certificates() {
  const { site } = useScope();
  const [params] = useUrlState();
  const search = params.get('search') || undefined;
  const within = EXPIRY.find((value) => value === params.get('expiring'));
  const query = useQuery(certificatesQuery(site, { search, expiringWithinDays: within ? Number(within) : undefined }));
  return (
    <>
      <UrlFilters
        search={{ name: 'search', text: 'Subject, issuer or fingerprint' }}
        selects={[
          {
            name: 'expiring',
            text: 'Expiry',
            options: EXPIRY.map((value) => ({
              value,
              text: value === '0' ? 'Already expired' : `Expired or within ${value} days`,
            })),
          },
        ]}
      />
      <QueryView query={query} subject="certificates" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            search || within ? (
              <NoMatch what="certificates" />
            ) : (
              <Notice title="No certificates yet">
                They appear when a connection reports one or a COVE template lists one.
              </Notice>
            )
          ) : (
            <>
              <Total count={items.length} cap={2000} one="certificate" />
              <DataTable
                name="Certificates table"
                columns={CERTIFICATE_COLUMNS}
                rows={items}
                rowKey={(row) => row.id}
              />
            </>
          )
        }
      </QueryView>
    </>
  );
}
