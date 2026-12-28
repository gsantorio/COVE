import { useQuery } from '@tanstack/react-query';
import { Link, useParams } from 'react-router';
import { type Schemas } from '../api/client';
import { bomQuery, bomsQuery, connectorsQuery, suppliersQuery } from '../api/queries';
import { ConnectionsLink, Gate } from '../components/access';
import { classText } from '../components/crypto';
import { DataTable, QueryView, Tabs, type Column } from '../components/data';
import { UrlFilters } from '../components/forms';
import { SupplierWaits } from '../components/supplierWaits';
import { UploadFile } from '../components/upload';
import { Badge, Definition, Notice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { formatCount, formatDayOf, formatMoment, formatWhen, label, NONE, plural, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { List, Total } from './Inventory';

type S = Schemas;

function BomTabs() {
  const { me } = useScope();
  return (
    <Tabs
      name="Supplier views"
      tabs={[
        ...(can(me, 'detail.read')
          ? [
              { path: '/boms', text: 'Bills of materials' },
              { path: '/boms/suppliers', text: 'Supplier statements' },
            ]
          : []),
        ...(can(me, 'imports.write') ? [{ path: '/boms/upload', text: 'Upload' }] : []),
      ]}
    />
  );
}

const bomName = (bom: S['BomSummary']) => [bom.rootName ?? 'Unnamed product', bom.rootVersion].filter(Boolean).join(' ');

export const Boms = () => (
  <Gate title="Suppliers">
    <BomList />
  </Gate>
);

function BomList() {
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(bomsQuery(site));
  const columns: Column<S['BomSummary']>[] = [
    {
      header: 'Product',
      kind: 'wrap',
      cell: (row) => (
        <>
          <Link className="link font-medium" to={scoped(`/boms/${row.id}`)}>
            {bomName(row)}
          </Link>
          <div className="text-xs text-muted">{row.supplierName ?? 'Supplier not stated'}</div>
        </>
      ),
    },
    { header: 'Evidence', cell: (row) => <Badge>{label(row.evidenceState)}</Badge> },
    {
      header: 'Deployed on',
      kind: 'wrap',
      cell: (row) => (row.deployedOn ? `${row.deployedOn} (${label(row.matchMethod).toLowerCase()})` : 'No deployment found'),
    },
    { header: 'Components', kind: 'number', cell: (row) => row.componentCount },
    {
      header: 'Crypto assets',
      kind: 'number',
      cell: (row) =>
        row.cryptoAssets > 0 ? (
          <Link
            className="link"
            to={scoped(`/cboms/supplier/${row.id}`)}
            aria-label={`${row.cryptoAssets}: open the CBOM of ${bomName(row)}`}
          >
            {row.cryptoAssets}
          </Link>
        ) : (
          0
        ),
    },
    { header: 'References not found', kind: 'number', cell: (row) => row.unresolvedReferences.length },
    { header: 'Signature', cell: (row) => (row.hadSignature ? 'Present, not checked' : 'None') },
    { header: whenHeading('Known since'), kind: 'tight', cell: (row) => formatWhen(row.knownAt) },
  ];
  return (
    <>
      <PageTitle title="Suppliers" />
      <SupplierWaits />
      <BomTabs />
      <QueryView query={query} subject="bills of materials" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            <Notice title="No bills of materials yet">
              A platform administrator adds the CycloneDX connection under <ConnectionsLink />. An integration operator
              then uploads the supplier’s file.
            </Notice>
          ) : (
            <>
              <Total count={items.length} one="bill" many="bills" />
              <DataTable name="Bills of materials table" columns={columns} rows={items} rowKey={(row) => row.id} />
              <p className="mt-2 text-xs text-muted">
                A bill declares what a product contains. It does not show what is deployed or used.
              </p>
            </>
          )
        }
      </QueryView>
    </>
  );
}

const COMPONENTS: Column<S['BomComponent']>[] = [
  {
    header: 'Component',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">
          {row.name} {row.version}
        </div>
        <div className="text-xs text-muted">{row.purl ?? row.bomRef}</div>
      </>
    ),
  },
  { header: 'Type', cell: (row) => label(row.componentType) },
  {
    header: 'Cryptography',
    kind: 'wrap',
    cell: (row) =>
      [row.cryptoAssetType, row.primitive, row.parameterSetIdentifier].filter(Boolean).join(', ') || NONE,
  },
  { header: 'Function', cell: (row) => (row.function ? label(row.function) : NONE) },
  { header: 'Classification', cell: (row) => (row.classification ? classText(row.classification as S['CryptoClass'], row.weaknessReason) : NONE) },
  {
    header: 'Observed in use',
    cell: (row) => (row.observedInUse ? <Badge>Observed</Badge> : 'Not observed'),
  },
];

export function BomDetail() {
  const { id = '' } = useParams();
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(bomQuery(site, id));
  return (
    <>
      <p className="mb-2">
        <Link className="link" to={scoped('/boms')}>
          Back to bills of materials
        </Link>
      </p>
      {!query.data && <PageTitle title="Bill of materials" />}
      <QueryView query={query} subject="this bill of materials" showOrbit>
        {({ summary, components, dependencies, note }) => (
          <div className="space-y-10">
            <div>
              <PageTitle title={bomName(summary)}>
                <Badge>{label(summary.evidenceState)}</Badge>
              </PageTitle>
              <Notice tone="info" title="What this bill shows">
                {note}
              </Notice>
              <dl className="mt-3 grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-4">
                <Definition term="Supplier">{summary.supplierName ?? 'Not stated'}</Definition>
                <Definition term="Deployed on">{summary.deployedOn ?? 'No deployment found'}</Definition>
                <Definition term="CycloneDX version">{summary.specVersion}</Definition>
                <Definition term="Document version">{summary.documentVersion ?? 'Not stated'}</Definition>
                <Definition term="Created">{formatMoment(summary.createdAt)}</Definition>
                <Definition term="Connection">{summary.source}</Definition>
                <Definition term="Signature">{summary.hadSignature ? 'Present, not checked' : 'None'}</Definition>
                <Definition term="Serial number">{summary.serialNumber ?? 'Not stated'}</Definition>
                <Definition term="References not found">
                  <List items={summary.unresolvedReferences} empty="None" />
                </Definition>
              </dl>
              {summary.cryptoAssets > 0 && (
                <p className="mt-3">
                  <Link className="link" to={scoped(`/cboms/supplier/${summary.id}`)}>
                    Cryptography list (CBOM)
                  </Link>
                </p>
              )}
            </div>
            <section aria-labelledby="components" className="section">
              <h2 id="components">
                Components
              </h2>
              <DataTable name="Components table" columns={COMPONENTS} rows={components} rowKey={(row) => row.id} />
            </section>
            <section aria-labelledby="dependencies" className="section">
              <h2 id="dependencies">
                Declared dependencies
              </h2>
              {dependencies.length === 0 ? (
                <Notice title="No dependencies are declared" />
              ) : (
                <DataTable
                  name="Declared dependencies table"
                  rows={dependencies}
                  rowKey={(row) => row.ref}
                  columns={[
                    { header: 'Reference', kind: 'wrap', cell: (row) => row.ref },
                    { header: 'Depends on', kind: 'wrap', cell: (row) => <List items={row.dependsOn} /> },
                    { header: 'Provides', kind: 'wrap', cell: (row) => <List items={row.provides} /> },
                  ]}
                />
              )}
            </section>
          </div>
        )}
      </QueryView>
    </>
  );
}

const SUPPLIERS: Column<S['SupplierStatement']>[] = [
  {
    header: 'Product',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">
          {row.product} {row.release}
        </div>
        <div className="text-xs text-muted">{row.supplier}</div>
      </>
    ),
  },
  { header: 'Statement', cell: (row) => label(row.statementKind) },
  { header: 'Evidence', cell: (row) => <Badge>{label(row.evidenceState)}</Badge> },
  { header: 'Capability', kind: 'wrap', cell: (row) => row.capability ?? 'Not stated' },
  { header: 'Target release', cell: (row) => row.targetRelease ?? 'Not stated' },
  {
    header: 'Committed date',
    kind: 'tight',
    cell: (row) => (row.committedDate ? formatDayOf(row.committedDate) : 'None given'),
  },
  {
    header: 'Follow up',
    kind: 'tight',
    cell: (row) => (row.followUpDate ? formatDayOf(row.followUpDate) : 'Not planned'),
  },
  {
    header: 'Installed on',
    cell: (row) => (row.deployedOn === 0 ? 'No machine found' : plural(row.deployedOn, 'machine')),
  },
  { header: 'Reference', kind: 'wrap', cell: (row) => row.reference ?? 'None' },
];

export const Suppliers = () => (
  <Gate title="Suppliers">
    <StatementList />
  </Gate>
);

function StatementList() {
  const { site } = useScope();
  const [params] = useUrlState();
  const search = params.get('search') || undefined;
  const query = useQuery(suppliersQuery(site, { search }));
  return (
    <>
      <PageTitle title="Suppliers" />
      <SupplierWaits />
      <BomTabs />
      <UrlFilters search={{ name: 'search', text: 'Supplier or product' }} />
      <QueryView query={query} subject="supplier statements" showOrbit>
        {({ items }) =>
          items.length === 0 ? (
            search ? (
              <Notice title="No supplier statements match this search">Change or clear the search.</Notice>
            ) : (
              <Notice title="No supplier statements yet">
                They come with the COVE templates connection, under <ConnectionsLink />.
              </Notice>
            )
          ) : (
            <>
              {/* The table above says the same in short, so this is the reference. A search opens it. */}
              <details open={search !== undefined}>
                <summary>
                  All statements <span className="font-normal text-muted">· {formatCount(items.length)}</span>
                </summary>
                <DataTable name="Supplier statements table" columns={SUPPLIERS} rows={items} rowKey={(row) => row.id} />
                {[...new Set(items.map(({ note }) => note))].map((note) => (
                  <p key={note} className="mt-2 text-xs text-muted">
                    {note}
                  </p>
                ))}
              </details>
            </>
          )
        }
      </QueryView>
    </>
  );
}

const UPLOADS = ['cyclonedx.json', 'cove.context', 'cove.facts', 'adcs.export', 'sccm.inventory-export', 'osquery.results', 'defender.vulnerability-export'];

export const Upload = () => (
  <Gate title="Suppliers">
    <UploadFiles />
  </Gate>
);

function UploadFiles() {
  const { site } = useScope();
  const query = useQuery(connectorsQuery(site));
  return (
    <>
      <PageTitle title="Suppliers" />
      <BomTabs />
      <QueryView query={query} subject="connections" showOrbit>
        {({ items }) => {
          const sources = items.filter((source) => UPLOADS.includes(source.adapterKind));
          return sources.length === 0 ? (
            <Notice title="No connection accepts these files">
              Add a connection for bills of materials, COVE templates or inventory exports under <ConnectionsLink /> first.
            </Notice>
          ) : (
            <UploadFile key={site} sources={sources} />
          );
        }}
      </QueryView>
    </>
  );
}
