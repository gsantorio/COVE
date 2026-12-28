import { useInfiniteQuery, type UseInfiniteQueryResult } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { Schemas } from '../../api/client';
import { codeFindingsQuery } from '../../api/queries';
import { QueryView } from '../../components/data';
import { UrlFilters } from '../../components/forms';
import { Badge, LoadMore, Notice } from '../../components/ui';
import { formatCount, plural } from '../../lib/format';
import { useScope, useUrlState } from '../../lib/scope';
import { ClassWord, External, FUNCTIONS, PathText } from './words';

type S = Schemas;
type Finding = S['CodeFinding'];
type Group = S['CodeGroup'];

const VERDICTS: Record<string, { text: string; group: Group; classes: S['CryptoClass'][] }> = {
  notQuantumSafe: { text: 'Not quantum-safe', group: 'attention', classes: ['classical'] },
  unknown: { text: 'Not known', group: 'attention', classes: ['unknown'] },
  weak: { text: 'Weak today', group: 'attention', classes: ['symmetric', 'hash', 'hybrid', 'postQuantum'] },
  quantumSafe: { text: 'Quantum-safe', group: 'quantumSafe', classes: ['hybrid', 'postQuantum'] },
  notAtRisk: { text: 'Not at risk', group: 'notAtRisk', classes: ['symmetric', 'hash'] },
};
/** Fewer rows than this are read faster than a filter is set. */
const MANY = 10;

const folderOf = (path: string) => path.slice(0, path.lastIndexOf('/') + 1);

const isKey = (row: Finding) => row.function === 'hardCodedKey';

/** What stands here, where there is no problem to say. */
function WhatItIs({ row }: { row: Finding }) {
  return (
    <>
      {FUNCTIONS[row.function]}
      <span className="font-normal text-muted">
        {' · '}
        {row.algorithm ?? 'Not named'}
        {row.keyBits !== null && `, ${row.keyBits} bits`}
      </span>
    </>
  );
}

/** The file and line, and the line of code beside it where there is room. `short` where the folder stands above. */
function Where({ row, short }: { row: Finding; short: boolean }) {
  const place = <PathText>{`${short ? row.path.slice(folderOf(row.path).length) : row.path}:${row.line}`}</PathText>;
  return (
    <div className="mt-0.5 flex flex-wrap items-baseline gap-x-4 text-xs [overflow-wrap:anywhere]">
      <span className="font-mono text-xs">
        {row.link ? (
          <External href={row.link} alone>
            {place}
          </External>
        ) : (
          place
        )}
      </span>
      {row.text !== null ? (
        <code className="min-w-0 text-xs whitespace-pre-wrap text-muted">{row.text}</code>
      ) : (
        <span className="text-muted">
          {isKey(row)
            ? 'This line was not kept.'
            : 'This line was not kept: it holds a key, or could not be cleaned.'}
          {/* The sentence has the short name only, and here no line shows the rest. */}
          {row.problem !== null && row.algorithm && ` It names ${row.algorithm}.`}
        </span>
      )}
    </div>
  );
}

/**
 * One finding, read from top to bottom: what is wrong, how to fix it, where it is. Where nothing is wrong, only what it
 * is and where. `verdict` is left out where the heading over the rows says it.
 */
function Place({ row, short = false, verdict = false }: { row: Finding; short?: boolean; verdict?: boolean }) {
  return (
    <li className="border-b border-line px-3 py-2.5 last:border-b-0 hover:bg-mist [&>p]:max-w-none">
      <p className="font-medium text-wrap">
        {/* The room after the words is theirs, so that a badge on a line of its own starts at the edge. */}
        <span className="mr-2.5">{row.problem ?? <WhatItIs row={row} />}</span>{' '}
        {(verdict || row.isNew) && (
          <span className="inline-flex flex-wrap items-center gap-x-2 align-middle">
            {verdict && <ClassWord value={row.classification} weak={row.weakness !== null} />}
            {row.isNew && <Badge>New</Badge>}
          </span>
        )}
      </p>
      {row.problem === null && row.unknownReason && <p className="text-muted">{row.unknownReason}</p>}
      {row.advice && (
        <p>
          <span className="font-medium">Fix:</span> {row.advice}
          {row.standard && <span className="ml-1 text-xs whitespace-nowrap text-muted"> {row.standard}</span>}
        </p>
      )}
      <Where row={row} short={short} />
    </li>
  );
}

/** Rows of one folder stand together, folders in the order of the list. */
function byFolder(rows: Finding[]) {
  const folders = new Map<string, Finding[]>();
  for (const row of rows) {
    const folder = folderOf(row.path);
    const of = folders.get(folder);
    if (of) of.push(row);
    else folders.set(folder, [row]);
  }
  return folders;
}

type Page = { items: Finding[]; total: number };
type GroupQuery = UseInfiniteQueryResult<{ pages: Page[] }>;
type Filter = Omit<Parameters<typeof codeFindingsQuery>[2], 'group'>;

function useGroup(id: string, group: Group, filter: Filter, enabled: boolean): GroupQuery {
  const { site } = useScope();
  return useInfiniteQuery({ ...codeFindingsQuery(site, id, { group, ...filter }), enabled });
}

const rowsOf = ({ data }: GroupQuery) => data?.pages.flatMap(({ items }) => items) ?? [];
const totalOf = ({ data }: GroupQuery) => data?.pages[0]?.total ?? 0;
/** All of them, or how many are drawn so far. */
const placesText = (query: GroupQuery) => {
  const [shown, total] = [rowsOf(query).length, totalOf(query)];
  return shown < total ? `${formatCount(shown)} of ${plural(total, 'place')}` : plural(total, 'place');
};

/** What to fix in one folder, or the keys. `short` where the heading is the folder of every row. */
const Rows = ({ heading, rows, short }: { heading: ReactNode; rows: Finding[]; short?: boolean }) => (
  <div className="mt-5 first:mt-0">
    <h3 className="border-b border-line-strong px-3 pb-1.5 [overflow-wrap:anywhere]">{heading}</h3>
    <ul>
      {rows.map((row) => (
        <Place key={row.id} row={row} short={short} verdict />
      ))}
    </ul>
  </div>
);

/** Takes the keyboard, and with it the page, when "Show them" was pressed. */
function KeysHeading({ count, wanted, onShown }: { count: number; wanted: boolean; onShown: () => void }) {
  const place = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (!wanted) return;
    place.current?.focus();
    onShown();
  }, [wanted, onShown]);
  return (
    <span ref={place} tabIndex={-1} className="outline-none">
      Keys in the code <span className="font-normal text-muted">· {formatCount(count)}</span>
    </span>
  );
}

/** Keys first, whatever their folder, then folder by folder. `keys` is false where there are none to ask for. */
function ToFix({
  query,
  keys,
  empty,
  toKeys,
  onKeys,
  children,
}: {
  query: GroupQuery;
  keys: GroupQuery | false;
  /** Said in place of the rows, when a filter leaves none. */
  empty: ReactNode;
  toKeys: boolean;
  onKeys: () => void;
  children: ReactNode;
}) {
  const title = 'What to fix';
  // The rows are drawn once both have come, and more are loaded from the top down.
  const pending = keys && !keys.isSuccess ? keys : query;
  const growing = keys && keys.hasNextPage ? keys : query;
  return (
    <section aria-label={title} className="section">
      <h2>{title}</h2>
      {children}
      {empty ?? (
        <QueryView query={pending} subject="what to fix">
          {() => {
            const total = totalOf(query);
            const folders = byFolder(rowsOf(query).filter((row) => !isKey(row)));
            const found = keys ? rowsOf(keys) : [];
            const drawn = found.length + [...folders.values()].reduce((sum, rows) => sum + rows.length, 0);
            const last = rowsOf(query).at(-1)?.path ?? '';
            // The rows come in the order of their paths, so only the folders around the last one can still grow.
            const more = (folder: string) => query.hasNextPage && last.startsWith(folder);
            return (
              <>
                <p className="mb-2 max-w-none text-muted">
                  {plural(total, 'place')}.
                  {growing.hasNextPage && ` Showing the first ${formatCount(drawn)}.`} The fixes are general, not advice for
                  this system.
                </p>
                {found.length > 0 && (
                  <Rows
                    heading={<KeysHeading count={keys ? totalOf(keys) : 0} wanted={toKeys} onShown={onKeys} />}
                    rows={found}
                  />
                )}
                {[...folders].map(([folder, rows]) => (
                  <Rows
                    key={folder}
                    short
                    rows={rows}
                    heading={
                      <>
                        {folder ? (
                          <span className="font-mono">
                            <PathText>{folder}</PathText>
                          </span>
                        ) : (
                          'The top folder'
                        )}{' '}
                        <span className="font-normal text-muted">
                          · {formatCount(rows.length)}
                          {more(folder) && ' so far'}
                        </span>
                      </>
                    }
                  />
                ))}
                <LoadMore query={growing} />
              </>
            );
          }}
        </QueryView>
      )}
    </section>
  );
}

function GroupSection({ title, query, children }: { title: string; query: GroupQuery; children: () => ReactNode }) {
  // Filters can leave nothing here. What is left elsewhere, or that nothing is, is said by the others.
  if (query.isSuccess && totalOf(query) === 0) return null;
  return (
    <section aria-label={title} className="section">
      <h2>{title}</h2>
      <QueryView query={query} subject={`the findings: ${title.toLowerCase()}`}>
        {() => (
          <>
            {children()}
            <LoadMore query={query} />
          </>
        )}
      </QueryView>
    </section>
  );
}

/** The heading over these rows says their verdict. */
const RestList = ({ name, query }: { name: string; query: GroupQuery }) => (
  <ul aria-label={name} className="border-t border-line-strong">
    {rowsOf(query).map((row) => (
      <Place key={row.id} row={row} />
    ))}
  </ul>
);

/** One line until it is opened, and nothing is loaded for it before. A filter that asks for these rows opens it. */
function NotAtRisk({
  id,
  count,
  filter,
  filtered,
}: {
  id: string;
  count: number;
  filter: Filter;
  filtered: boolean;
}) {
  const [open, setOpen] = useState(filtered);
  const query = useGroup(id, 'notAtRisk', filter, open || filtered);
  if (filtered && (!query.isSuccess || totalOf(query) === 0) && !query.isError) return null;
  return (
    <details open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
      <summary>
        Not at risk from a quantum computer{' '}
        <span className="font-normal whitespace-nowrap text-muted">
          · {filtered ? placesText(query) : plural(count, 'place')}
        </span>
      </summary>
      {open && (
        <div className="mt-2">
          <QueryView query={query} subject="the findings: not at risk">
            {() => (
              <>
                <RestList name="Not at risk" query={query} />
                <LoadMore query={query} />
              </>
            )}
          </QueryView>
        </div>
      )}
    </details>
  );
}

const SEARCH = { name: 'path', text: 'File or folder' };
/** Set by a link from "Where it is used". The box of the filters is for the path. */
const ALGORITHM = 'algorithm';
const SELECTS = [
  {
    name: 'verdict',
    text: 'Verdict',
    options: Object.entries(VERDICTS).map(([value, { text }]) => ({ value, text })),
  },
  {
    name: 'function',
    text: 'What it is',
    options: Object.entries(FUNCTIONS).map(([value, text]) => ({ value, text })),
  },
];
export const NO_FILTERS = Object.fromEntries(
  [ALGORITHM, SEARCH.name, ...SELECTS.map(({ name }) => name)].map((name) => [name, undefined]),
);

/** What needs work first, then what is quantum-safe, then one line for the rest. */
export function Findings({
  detail: { summary, groups, findingsKept },
  toKeys,
  onKeys,
}: {
  detail: S['CodeScanDetail'];
  toKeys: boolean;
  onKeys: () => void;
}) {
  const { id, counts } = summary;
  const [params, patch] = useUrlState();
  const verdict = VERDICTS[params.get('verdict') ?? ''];
  const filter: Filter = {
    classification: verdict?.classes,
    function: (params.get('function') as S['CodeFunction'] | null) ?? undefined,
    path: params.get('path') ?? undefined,
    algorithm: params.get(ALGORITHM) ?? undefined,
  };
  const filtered = !!(filter.classification ?? filter.function ?? filter.path ?? filter.algorithm);
  /** Whether a group can have rows: it has some, and no filter asks for another verdict. */
  const has = (group: Group) => groups[group] > 0 && (!verdict || verdict.group === group);
  /** A key has no verdict, so a filter for one leaves the keys out. */
  const hasKeys =
    counts.keys > 0 && has('attention') && !verdict && !filter.algorithm && (filter.function ?? 'hardCodedKey') === 'hardCodedKey';

  const attention = useGroup(id, 'attention', filter, has('attention'));
  const keys = useGroup(id, 'attention', { ...filter, function: 'hardCodedKey' }, hasKeys);
  const safe = useGroup(id, 'quantumSafe', filter, has('quantumSafe'));
  // Shares its answer with the fold. Without a filter only the fold asks for it, when it opens.
  const rest = useGroup(id, 'notAtRisk', filter, filtered && has('notAtRisk'));
  const asked = [has('attention') && attention, has('quantumSafe') && safe, has('notAtRisk') && rest];
  const nothing = filtered && asked.every((query) => !query || (query.isSuccess && totalOf(query) === 0));
  const noMatch = nothing ? (
    <Notice title="Nothing matches these filters">Change or clear the filters.</Notice>
  ) : undefined;
  const noneToFix =
    filtered && (!has('attention') || (attention.isSuccess && totalOf(attention) === 0)) ? (
      <p className="text-muted">Nothing to fix with these filters.</p>
    ) : undefined;
  const filters = (findingsKept > MANY || filtered) && (
    <>
      <UrlFilters search={SEARCH} selects={SELECTS} />
      {filter.algorithm && (
        <p className="mb-3">
          Only uses of <strong>{filter.algorithm}</strong>, and those that do not say which one.{' '}
          <button type="button" className="link" onClick={() => patch({ [ALGORITHM]: undefined })}>
            Show all
          </button>
        </p>
      )}
    </>
  );

  return (
    <div className="space-y-6">
      {groups.attention > 0 ? (
        // Stays while a filter leaves it empty: the filters stand in it, and the keyboard is on one of them.
        <ToFix
          query={attention}
          keys={hasKeys && keys}
          empty={noMatch ?? noneToFix}
          toKeys={toKeys}
          onKeys={onKeys}
        >
          {filters}
        </ToFix>
      ) : (
        <>
          {filters}
          {noMatch}
        </>
      )}
      {has('quantumSafe') && (
        <GroupSection title="Quantum-safe" query={safe}>
          {() => (
            <>
              <p className="mb-2 text-muted">{placesText(safe)}</p>
              <RestList name="Quantum-safe" query={safe} />
            </>
          )}
        </GroupSection>
      )}
      {has('notAtRisk') && (
        <NotAtRisk
          key={JSON.stringify(filter)}
          id={id}
          count={groups.notAtRisk}
          filter={filter}
          filtered={filtered}
        />
      )}
    </div>
  );
}
