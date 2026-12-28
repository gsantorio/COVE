import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, type ReactNode } from 'react';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import {
  buildDependenciesQuery,
  constraintsQuery,
  factKindsQuery,
  factsQuery,
  installedSoftwareQuery,
  segmentResponsibilitiesQuery,
  serviceQuery,
  trafficGroupsQuery,
} from '../api/queries';
import { FillInventory, Gate } from '../components/access';
import { address, Address } from '../components/address';
import { ConstraintsTable } from '../components/constraints';
import { DataTable, QueryView, Tabs, type Column } from '../components/data';
import {
  attributeColumn,
  attributeText,
  evidenceColumn,
  subjectColumn,
  type EvidenceFact,
} from '../components/facts';
import { UrlFilters } from '../components/forms';
import { SystemMap } from '../components/systemMap';
import { GroupList, Legend } from '../components/traffic';
import { Badge, Notice, PageTitle } from '../components/ui';
import { formatCount, formatWhen, label, whenHeading } from '../lib/format';
import { useSubjects } from '../lib/names';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { List, Total } from './Inventory';

type S = Schemas;

function DependencyTabs() {
  return (
    <Tabs
      name="Dependency views"
      tabs={[
        { path: '/dependencies', text: 'By service' },
        { path: '/dependencies/facts', text: 'All statements' },
      ]}
    />
  );
}

export const Dependencies = () => (
  <Gate title="Dependencies">
    <ByService />
  </Gate>
);

function ByService() {
  const [params, patch] = useUrlState();
  const { services, query } = useSubjects();
  const selected = params.get('service') ?? services[0]?.value;
  return (
    <>
      <PageTitle title="Dependencies">What one service relies on, one service at a time.</PageTitle>
      <DependencyTabs />
      <QueryView query={query} subject="services" showOrbit>
        {() =>
          selected === undefined ? (
            <Notice title="No services yet">
              <FillInventory />
            </Notice>
          ) : (
            <div className="space-y-10">
              <label className="block">
                <span className="field-label">Service</span>
                <select className="field" value={selected} onChange={(event) => patch({ service: event.target.value })}>
                  {!services.some(({ value }) => value === selected) && (
                    <option value={selected}>Unknown service</option>
                  )}
                  {services.map(({ value, text }) => (
                    <option key={value} value={value}>
                      {text}
                    </option>
                  ))}
                </select>
              </label>
              <ServiceDependencies key={selected} id={selected} />
            </div>
          )
        }
      </QueryView>
    </>
  );
}

function ServiceDependencies({ id }: { id: string }) {
  const scope = useScope();
  const scoped = useScopedLink();
  const service = useQuery(serviceQuery(scope, id, undefined));
  return (
    <QueryView query={service} subject="this service" showOrbit>
      {(data) => (
        <>
          <SystemMap service={data} />
          <Segments service={data} />
          <Destinations service={data} />
          <Constraints id={data.id} />
          <Software id={data.id} />
          <p>
            <Link className="link" to={scoped('/dependencies/facts')}>
              All statements
            </Link>{' '}
            lists build dependencies, signing trust, storage protection, module validations, supplier responses, change
            paths and pilot results for the whole site.
          </p>
        </>
      )}
    </QueryView>
  );
}

// --- segments and who is responsible ------------------------------------------------------------

type SegmentRow = S['SegmentResponsibility'] & { path: S['Segment'] | undefined };

const party = (facts: EvidenceFact[]) =>
  facts.length === 0 ? (
    <Badge tone="warn">Not assigned</Badge>
  ) : (
    <ul className="space-y-1">
      {facts.map((fact) => (
        <li key={fact.id}>
          <span className="font-medium">{attributeText(fact, 'organization')}</span>
          <div className="text-xs text-muted">
            {attributeText(fact, 'responsibility')}. Contact: {attributeText(fact, 'contact').toLowerCase()}
          </div>
        </li>
      ))}
    </ul>
  );

const SEGMENTS: Column<SegmentRow>[] = [
  {
    header: 'Path step',
    kind: 'wrap',
    cell: (row) => (
      <span className="font-medium">
        {row.sequence}. {row.name}
      </span>
    ),
  },
  {
    header: 'From and to',
    kind: 'wrap',
    cell: ({ path }) =>
      path ? (
        <>
          <Address text={path.initiator.label} /> to{' '}
          <Address text={`${path.target.hostname ?? path.target.assetName}:${path.target.port}`} />
        </>
      ) : (
        'Not known'
      ),
  },
  {
    header: 'Traffic in the window',
    cell: ({ path }) =>
      path?.status === 'observed' ? (
        <Badge tone="good">Traffic seen</Badge>
      ) : (
        <Badge tone="unknown">No traffic seen</Badge>
      ),
  },
  { header: 'Customer', kind: 'wrap', cell: (row) => party(row.customer) },
  { header: 'Provider', kind: 'wrap', cell: (row) => party(row.provider) },
  {
    header: 'Assignment',
    cell: (row) => (row.complete ? <Badge tone="good">Complete</Badge> : <Badge tone="warn">Incomplete</Badge>),
  },
];

function Segments({ service }: { service: S['ServiceDetail'] }) {
  const { site } = useScope();
  const query = useQuery(segmentResponsibilitiesQuery(site, service.id));
  return (
    <Section id="segments" title="Path steps and responsibility">
      <QueryView query={query} subject="who is responsible for each path step">
        {({ complete, segments }) =>
          segments.length === 0 ? (
            <p className="text-muted">No path step is on record for this service, so its path is not known.</p>
          ) : (
            <>
              {!complete && (
                <Notice tone="warn" title="Responsibility is incomplete">
                  The service cannot be closed until every path step has a customer and a provider responsibility.
                  Missing for:{' '}
                  {segments
                    .filter((row) => !row.complete)
                    .map((row) => row.name)
                    .join(', ')}
                  .
                </Notice>
              )}
              <DataTable
                name="Path steps table"
                columns={SEGMENTS}
                rows={segments.map((row) => ({
                  ...row,
                  path: service.segments.find(({ id }) => id === row.segmentId),
                }))}
                rowKey={(row) => row.segmentId}
              />
            </>
          )
        }
      </QueryView>
    </Section>
  );
}

// --- what the machines of the service connect to -------------------------------------------------

function Destinations({ service }: { service: S['ServiceDetail'] }) {
  const scope = useScope();
  const scoped = useScopedLink();
  const query = useQuery(trafficGroupsQuery(scope, service.id));
  return (
    <Section id="destinations" title="What its machines connect to" fold={count(query.data?.destinations.filter(({ serviceId }) => serviceId !== service.id))}>
      <p className="text-muted">
        Connections that the machines on this path made in this time window. A machine that also serves another service
        made them for both.
      </p>
      <QueryView query={query} subject="what its machines connect to">
        {({ destinations, moreDestinations }) => {
          const others = destinations.filter(({ serviceId }) => serviceId !== service.id);
          return others.length === 0 ? (
            <p className="text-muted">No connection to another system was reported.</p>
          ) : (
            <>
              <Legend />
              <GroupList
                label="Connections by destination"
                groups={others}
                more={moreDestinations}
                to={({ serviceId }) => (serviceId ? scoped('/dependencies', { service: serviceId }) : undefined)}
              />
            </>
          );
        }}
      </QueryView>
    </Section>
  );
}

// --- what may hold a change up ------------------------------------------------------------------

function Constraints({ id }: { id: string }) {
  const { site } = useScope();
  const query = useQuery(constraintsQuery(site, id));
  return (
    <Section id="constraints" title="Supplier promises and lead times" fold={count(query.data?.items)}>
      <p className="text-muted">
        What may hold up a change to this service. A supplier’s promise is a claim, not a test.
      </p>
      <QueryView query={query} subject="supplier promises and lead times">
        {({ items }) =>
          items.length === 0 ? (
            <p className="text-muted">
              No statement covers the products that inventory ties to this service. Something may still stand in the way.
            </p>
          ) : (
            <ConstraintsTable rows={items} />
          )
        }
      </QueryView>
    </Section>
  );
}

// --- installed software --------------------------------------------------------------------------

const INSTALLED: Column<S['InstalledSoftware']>[] = [
  {
    header: 'Machine',
    cell: (row) => (
      <span className="font-medium">
        <Address text={row.device} />
      </span>
    ),
  },
  { header: 'Product', kind: 'wrap', cell: (row) => row.product ?? 'Not stated' },
  { header: 'Release', cell: (row) => row.release ?? 'Not stated' },
  { header: 'Category', cell: (row) => (row.category ? label(row.category) : 'Not stated') },
  { header: 'Provider', cell: (row) => row.provider ?? 'Not stated' },
  {
    get header() {
      return whenHeading('Last inventory');
    },
    kind: 'tight',
    cell: (row) =>
      row.lastInventoryAt
        ? row.lastInventoryAt.includes('T')
          ? formatWhen(row.lastInventoryAt)
          : row.lastInventoryAt
        : 'Not stated',
  },
  { header: 'Evidence', cell: (row) => <Badge>{label(row.evidenceState)}</Badge> },
  { header: 'Use', cell: () => 'Installed. Whether it runs is not known.' },
];

function Software({ id }: { id: string }) {
  const { site } = useScope();
  const query = useQuery(installedSoftwareQuery(site, id));
  return (
    <Section id="installed" title="Installed software" fold={count(query.data?.items)}>
      <p className="text-muted">
        Software that inventory lists on the machines of this service. An inventory never shows what runs.
      </p>
      <QueryView query={query} subject="installed software">
        {({ items }) =>
          items.length === 0 ? (
            <p className="text-muted">No inventory statement covers the machines of this service.</p>
          ) : (
            <DataTable name="Installed software table" columns={INSTALLED} rows={items} rowKey={(row) => row.factId} />
          )
        }
      </QueryView>
    </Section>
  );
}

const count = (rows: readonly unknown[] | undefined) => (rows ? formatCount(rows.length) : '');

/** With `fold`, the map above says the same in short: the table is closed until somebody opens it or follows a node. */
function Section({ id, title, fold, children }: { id: string; title: string; fold?: string; children: ReactNode }) {
  const { hash, key } = useLocation();
  const heading = useRef<HTMLHeadingElement>(null);
  const folded = useRef<HTMLDetailsElement>(null);
  // A node of the map links to its table on the same page: the focus goes there, and the page with it.
  useEffect(() => {
    if (hash !== `#${id}`) return;
    if (folded.current) folded.current.open = true;
    heading.current?.focus();
  }, [hash, key, id]);
  if (fold !== undefined)
    return (
      <section aria-labelledby={id}>
        <details ref={folded}>
          <summary>
            <h2 ref={heading} id={id} tabIndex={-1} className="inline">
              {title}
            </h2>
            {fold && <span className="font-normal text-muted"> · {fold}</span>}
          </summary>
          <div className="mt-3 space-y-3">{children}</div>
        </details>
      </section>
    );
  return (
    <section aria-labelledby={id} className="section">
      <h2 ref={heading} id={id} tabIndex={-1}>
        {title}
      </h2>
      {children}
    </section>
  );
}

// --- every statement by kind --------------------------------------------------------------------

export const FactsPage = () => (
  <Gate title="Dependencies">
    <AllStatements />
  </Gate>
);

/** Codes a source sent, written as words. */
const CODES = new Set(['function', 'response', 'pathKind', 'outcome']);
const stated = (row: EvidenceFact, name: string) => {
  const value = row.attributes[name];
  return value && CODES.has(name) ? label(value) : attributeText(row, name);
};

/** What stands out in a column of its own: a supplier that did not answer, and how a pilot went. */
const TONES: Record<string, Record<string, 'good' | 'warn' | 'bad'>> = {
  response: { noResponse: 'warn' },
  outcome: { passed: 'good', failed: 'bad' },
  fallbackObserved: { true: 'warn' },
};

function statementColumn(name: string): Column<EvidenceFact> {
  const tones = TONES[name];
  // On one line a digest is as wide as the page and pushes what it is about out of sight.
  if (name.endsWith('Digest'))
    return {
      header: label(name),
      kind: 'wrap',
      cell: (row) => <span className="font-mono text-muted">{attributeText(row, name)}</span>,
    };
  if (!tones && !CODES.has(name)) return attributeColumn(name);
  return {
    header: label(name),
    cell: (row) => {
      const tone = tones?.[row.attributes[name] ?? ''];
      return tone ? <Badge tone={tone}>{stated(row, name)}</Badge> : stated(row, name);
    },
  };
}

const NOTES: Partial<Record<S['FactKind'], string>> = {
  storageProtection: 'References only. They contain no key or key material.',
  supplierResponse: 'What a supplier says. It is a claim, not a test.',
};

function AllStatements() {
  const { site } = useScope();
  const [params] = useUrlState();
  const kinds = useQuery(factKindsQuery(site));
  const kind = kinds.data?.find((candidate) => candidate.kind === params.get('kind'));
  const unresolved = params.get('unresolved') === 'true' || undefined;
  const isBuild = kind?.kind === 'buildDependency';
  const builds = useQuery({ ...buildDependenciesQuery(site), enabled: isBuild });
  const facts = useQuery({ ...factsQuery(site, { kind: kind?.kind, unresolved }), enabled: kinds.isSuccess });

  const columns: Column<EvidenceFact>[] = [
    ...(kind ? [] : [{ header: 'Kind', cell: (row: EvidenceFact) => label(row.kind) }]),
    subjectColumn,
    {
      header: 'Tied to inventory',
      kind: 'wrap',
      cell: (row) =>
        row.unresolvedReason ? (
          <>
            <Badge tone="warn">No match</Badge>
            <div className="mt-0.5 text-xs">{row.unresolvedReason}</div>
          </>
        ) : (row.systemId ?? row.serviceId ?? row.segmentId ?? row.assetId) ? (
          <Badge tone="good">Matched</Badge>
        ) : (
          'Not an inventory record'
        ),
    },
    { header: 'Product', kind: 'wrap', cell: (row) => (row.product ? `${row.product} ${row.release ?? ''}` : 'None') },
    ...(kind
      ? kind.attributes.map(statementColumn)
      : [
          {
            header: 'Statement',
            kind: 'wrap' as const,
            cell: (row: EvidenceFact) => (
              <List
                empty="No attribute stated"
                items={Object.keys(row.attributes).map((name) => `${label(name)}: ${stated(row, name)}`)}
              />
            ),
          },
        ]),
    ...(isBuild
      ? [
          {
            header: 'Deployed release with this digest',
            kind: 'wrap' as const,
            cell: (row: EvidenceFact) => {
              const build = builds.data?.items.find(({ factId }) => factId === row.id);
              if (!build) return builds.isPending ? 'Loading…' : 'Not known';
              return build.unmatchedReason ?? <List items={build.assets.map(address)} />;
            },
          },
        ]
      : []),
    evidenceColumn,
    { header: whenHeading('Stated'), kind: 'tight', cell: (row) => formatWhen(row.observedAt) },
  ];

  return (
    <>
      <PageTitle title="Dependencies">Everything owners and inventories stated, by kind.</PageTitle>
      <DependencyTabs />
      <UrlFilters
        selects={[
          {
            name: 'kind',
            text: 'Kind',
            any: 'Every kind',
            options: (kinds.data ?? []).map((row) => ({ value: row.kind, text: label(row.kind) })),
          },
          { name: 'unresolved', text: 'Tied to inventory', options: [{ value: 'true', text: 'No match only' }] },
        ]}
      />
      {kind && NOTES[kind.kind] && <p className="mb-3 text-muted">{NOTES[kind.kind]}</p>}
      <QueryView query={kinds} subject="statement kinds" showOrbit>
        {() => (
          <QueryView query={facts} subject="statements" showOrbit>
            {({ items }) =>
              items.length === 0 ? (
                <Notice title={kind || unresolved ? 'No statements match these filters' : 'No statements in this site'}>
                  They come in COVE templates and inventory exports. Upload them on the Suppliers page.
                </Notice>
              ) : (
                <>
                  <Total count={items.length} cap={2000} one="statement" />
                  <DataTable name="Statements table" columns={columns} rows={items} rowKey={(row) => row.id} />
                </>
              )
            }
          </QueryView>
        )}
      </QueryView>
    </>
  );
}
