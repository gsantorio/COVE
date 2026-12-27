import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../../api/client';
import { cbomsQuery, type CbomFilter, type CbomKind } from '../../api/cboms';
import { ConnectionsLink, Gate } from '../../components/access';
import { DataTable, QueryView, type Column } from '../../components/data';
import { UrlFilters } from '../../components/forms';
import { Notice, PageTitle } from '../../components/ui';
import { can } from '../../lib/access';
import { formatCount, formatWhen, plural, whenHeading } from '../../lib/format';
import { useScope, useScopedLink, useUrlState } from '../../lib/scope';
import { Download } from './Download';
import { alsoFrom, compareParams, isKind, MostUrgent, nameOf, SOURCES, SystemLink, versionText, WHAT } from './words';

type S = Schemas;
type Row = S['Cbom'];

const FILTERS = { kind: 'source', serviceId: 'about', search: 'search' };

export const Cboms = () => (
  <Gate title="CBOMs">
    <List />
  </Gate>
);

const keyOf = ({ kind, id }: Row) => `${kind} ${id}`;

function From({ row: { kind, supplierName, origins } }: { row: Row }) {
  const more = kind === 'supplier' ? (supplierName ?? 'Supplier not stated') : kind === 'system' && alsoFrom(origins);
  return (
    <>
      {SOURCES[kind]}
      {more && <div className="text-xs text-muted">{more}</div>}
    </>
  );
}

const COLUMNS = (scoped: ReturnType<typeof useScopedLink>): Column<Row>[] => [
  {
    header: 'What it is about',
    kind: 'wrap',
    lead: true,
    cell: (row) => (
      <>
        <Link className="link font-medium" to={scoped(`/cboms/${row.kind}/${row.id}`)}>
          {row.name}
        </Link>
        {row.version && <div className="text-xs text-muted">{versionText(row.version)}</div>}
      </>
    ),
  },
  { header: 'Where it came from', kind: 'wrap', cell: (row) => <From row={row} /> },
  { header: 'System', kind: 'wrap', cell: (row) => <SystemLink system={row.system} /> },
  {
    header: 'Cryptographic assets',
    cell: (row) => (
      <>
        <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
          <span className="min-w-6 tabular-nums">{row.assets === 0 ? 'None' : formatCount(row.assets)}</span>
          <MostUrgent of={row} />
        </span>
        {!row.complete && <div className="text-xs text-muted">Not complete: the review was cut short</div>}
      </>
    ),
  },
  { header: whenHeading('As of'), cell: (row) => formatWhen(row.asOf) },
];

function List() {
  const scope = useScope();
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const [picked, setPicked] = useState<readonly Row[]>([]);
  const kind = params.get(FILTERS.kind);
  const filter: CbomFilter = {
    kind: isKind(kind) ? kind : undefined,
    serviceId: params.get(FILTERS.serviceId) || undefined,
    search: params.get(FILTERS.search) || undefined,
  };
  // The whole list says what there is to choose from, whatever is chosen.
  const all = useQuery(cbomsQuery(scope, {}));
  const query = useQuery(cbomsQuery(scope, filter));
  const filtered = !!(filter.kind ?? filter.serviceId ?? filter.search);
  const pick = (row: Row, on: boolean) =>
    setPicked((rows) => [...rows.filter((other) => keyOf(other) !== keyOf(row)), ...(on ? [row] : [])]);
  const isPicked = (row: Row) => picked.some((other) => keyOf(other) === keyOf(row));

  // One alone has nothing to be compared with.
  const compares = (query.data?.items.length ?? 0) > 1 || picked.length > 0;
  const tick: Column<Row> = {
    header: 'Compare',
    cell: (row) => (
      <label className="inline-flex min-h-[24px] min-w-[24px] items-center max-md:min-h-11 max-md:min-w-11">
        <input
          type="checkbox"
          checked={isPicked(row)}
          disabled={picked.length === 2 && !isPicked(row)}
          aria-label={`Compare ${nameOf(row)}, ${SOURCES[row.kind].toLowerCase()}`}
          onChange={(event) => pick(row, event.target.checked)}
        />
      </label>
    ),
  };

  const columns: Column<Row>[] = [
    ...(compares ? [tick] : []),
    ...COLUMNS(scoped),
    ...(query.data?.items.some(({ mayExport }) => mayExport)
      ? [{ header: 'File', cell: (row: Row) => <Download cbom={row} short /> }]
      : []),
  ];

  return (
    <>
      <PageTitle title="CBOMs">{WHAT}</PageTitle>
      {all.data && (all.data.total > 0 || filtered) && <Filters data={all.data} chosen={filter.serviceId} />}
      <QueryView query={query} subject="the CBOMs" showOrbit>
        {({ items, total, cut, kinds }) =>
          items.length === 0 ? (
            <Empty filter={filter} kinds={kinds} none={!filtered || all.data?.total === 0} />
          ) : (
            <>
              {compares && <Picked rows={picked} onClear={() => setPicked([])} />}
              <DataTable name="CBOMs table" columns={columns} rows={items} rowKey={keyOf} />
              <div className="mt-2 space-y-1 text-xs text-muted">
                {cut && (
                  <p>
                    Showing the newest {formatCount(items.length)} of {formatCount(total)}. Search to narrow it down.
                  </p>
                )}
                {kinds.includes('system') && (
                  <p>The time window at the top changes only the lists made from what was seen.</p>
                )}
              </div>
            </>
          )
        }
      </QueryView>
    </>
  );
}

function Filters({ data: { items, kinds }, chosen }: { data: { items: Row[]; kinds: CbomKind[] }; chosen?: string }) {
  const systems = new Map(items.flatMap(({ system }) => (system ? [[system.id, system.name] as const] : [])));
  if (chosen && !systems.has(chosen)) systems.set(chosen, 'The chosen system');
  return (
    <UrlFilters
      search={{ name: FILTERS.search, text: 'Name' }}
      selects={[
        ...(kinds.length > 1
          ? [
              {
                name: FILTERS.kind,
                text: 'Where it came from',
                options: kinds.map((value) => ({ value, text: SOURCES[value] })),
              },
            ]
          : []),
        ...(systems.size > 0
          ? [
              {
                name: FILTERS.serviceId,
                text: 'System',
                options: [...systems]
                  .map(([value, text]) => ({ value, text }))
                  .sort((a, b) => a.text.localeCompare(b.text)),
              },
            ]
          : []),
      ]}
    />
  );
}

/** What is picked, and the way on. It keeps its place, so nothing moves under the finger. */
function Picked({ rows, onClear }: { rows: readonly Row[]; onClear: () => void }) {
  const { asOf } = useScope();
  const scoped = useScopedLink();
  // The older one first: what is new in the other is "added".
  const [older, newer] = [...rows]
    .sort((a, b) => Date.parse(a.asOf) - Date.parse(b.asOf))
    .map(({ kind, id }) => ({ kind, id, asOf: kind === 'system' ? asOf : undefined }));
  const names = rows.map((row) => nameOf(row));
  return (
    <div className="mb-1.5 flex min-h-11 flex-wrap items-center gap-x-3 gap-y-1">
      <p role="status" className="text-muted">
        {rows.length === 0 && 'Tick two to compare them.'}
        {rows.length === 1 && `${names[0]}. Tick one more to compare.`}
        {rows.length === 2 && `${names.join(' and ')}.`}
      </p>
      {older && newer && (
        <Link className="btn" to={scoped('/cboms/compare', compareParams(older, newer))}>
          Compare these two
        </Link>
      )}
      {rows.length > 0 && (
        <button type="button" className="btn btn-quiet" onClick={onClear}>
          Clear
        </button>
      )}
    </div>
  );
}

// --- nothing there ----------------------------------------------------------------------------------

/** What brings a list of this kind, for who can do it and for who cannot. */
function Next({ kind }: { kind: CbomKind }): ReactNode {
  const { me } = useScope();
  const scoped = useScopedLink();
  if (kind === 'supplier')
    return (
      <>
        An integration operator uploads the CycloneDX file of a supplier under{' '}
        <Link to={scoped('/boms')}>Suppliers</Link>.
      </>
    );
  if (kind === 'code')
    return can(me, 'code.scan') ? (
      <>
        Upload source code or review a repository under <Link to={scoped('/code')}>Code</Link>.
      </>
    ) : (
      <>
        An analyst, service owner or integration operator reviews source code under{' '}
        <Link to={scoped('/code')}>Code</Link>.
      </>
    );
  return can(me, 'connectors.read') ? (
    <>
      Scan servers or read their traffic under <ConnectionsLink />. Each system then gets one.
    </>
  ) : (
    'Ask a platform administrator to scan servers or read their traffic. Each system then gets one.'
  );
}

const NONE_OF: Record<CbomKind, string> = {
  supplier: 'No CBOM from a supplier yet',
  code: 'No CBOM from a code review yet',
  system: 'No cryptography seen on a system in this time window',
};

function Empty({ filter, kinds, none }: { filter: CbomFilter; kinds: CbomKind[]; none: boolean }) {
  if (none)
    return (
      <Notice title="No CBOMs yet">
        <p>{plural(kinds.length, 'way', 'ways')} to get one:</p>
        <ul className="list-disc space-y-0.5 pl-5">
          {kinds.map((kind) => (
            <li key={kind}>
              <Next kind={kind} />
            </li>
          ))}
        </ul>
      </Notice>
    );
  if (filter.kind && !filter.serviceId && !filter.search)
    return (
      <Notice title={NONE_OF[filter.kind]}>
        {filter.kind === 'system' && 'Choose a longer time window at the top. '}
        <Next kind={filter.kind} />
      </Notice>
    );
  return <Notice title="No CBOM matches these filters">Change or clear the filters.</Notice>;
}
