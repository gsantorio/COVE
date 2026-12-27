import type { UseQueryResult } from '@tanstack/react-query';
import { Fragment, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { NavLink, useLocation, useNavigate } from 'react-router';
import { useScopedLink } from '../lib/scope';
import { useWidth } from '../lib/width';
import { ErrorNotice, Skeleton, TableRegion } from './ui';

export type Column<Row> = {
  header: string;
  cell: (row: Row) => ReactNode;
  /** `tight` keeps the value on one line, `number` also aligns digits, `wrap` breaks long identifiers. */
  kind?: 'tight' | 'number' | 'wrap';
  /** Names the row, where that is not the first column alone: it stands on top when the rows are stacked. */
  lead?: boolean;
  /** Holds sentences: it takes the whole width where the rows are stacked. */
  wide?: boolean;
};

/**
 * Where a narrow page lays the rows of a table out as blocks, CSS takes the table's own meaning away in some browsers.
 * With the roles written out it stays the same table to a screen reader, with a heading for every fact.
 */
export const ROLES = {
  table: { role: 'table' },
  group: { role: 'rowgroup' },
  row: { role: 'row' },
  heading: { role: 'columnheader' },
  cell: { role: 'cell' },
};

const KIND = {
  tight: 'whitespace-nowrap',
  number: 'text-right tabular-nums',
  wrap: 'min-w-32 [overflow-wrap:anywhere]',
};
const STEP = 100;
/** The least room for a column, in ems. With less, a table that still fits is a row of words broken under each other. */
const ROOM = 5.5;

/**
 * Stacks the rows of a table when its columns do not fit beside each other, and sets them out again when they do. It
 * is measured and not guessed from the number of columns: a long host name needs more room than a short one.
 */
function fit(table: HTMLTableElement) {
  const region = table.parentElement;
  if (!region?.clientWidth) return;
  // The page keeps its height while the rows are set out to be measured, so it does not move under the reader.
  region.style.minHeight = `${region.offsetHeight}px`;
  table.removeAttribute('data-stacked');
  const columns = table.tHead?.rows[0]?.cells.length ?? 0;
  const least = columns * ROOM * parseFloat(getComputedStyle(table).fontSize);
  table.toggleAttribute('data-stacked', region.scrollWidth > region.clientWidth + 1 || region.clientWidth < least);
  region.style.minHeight = '';
}

/**
 * A compact table. Long lists are shown in steps so a site with thousands of rows stays usable. No column starts out
 * of view: where they do not fit, each row becomes a block, its name first and every other value under its heading.
 */
export function DataTable<Row>({
  name,
  columns,
  rows,
  rowKey,
  busy,
  group,
  paged = false,
}: {
  name: string;
  columns: readonly Column<Row>[];
  rows: readonly Row[];
  rowKey: (row: Row, index: number) => string;
  busy?: boolean;
  /** Puts a heading over the rows that share a key. The rows come sorted by it. */
  group?: { of: (row: Row) => string; heading: (key: string) => ReactNode };
  /** The caller loads the rows in steps itself, so all it gives are drawn. */
  paged?: boolean;
}) {
  const [step, setLimit] = useState(STEP);
  const limit = paged ? rows.length : step;
  const table = useRef<HTMLTableElement>(null);
  // A new width renders the table again, and so do new rows. Both are measured before they are drawn.
  const { ref: room } = useWidth();
  useLayoutEffect(() => {
    if (table.current) fit(table.current);
  });
  // A typeface that arrives late has other widths than the one it replaces.
  useEffect(() => {
    void document.fonts?.ready.then(() => table.current && fit(table.current));
  }, []);
  const named = columns.some(({ lead }) => lead);
  return (
    <>
      <div ref={room} />
      <TableRegion label={name} busy={busy}>
        <table {...ROLES.table} ref={table} className="data-table" data-many={columns.length > 9 || undefined}>
          <thead {...ROLES.group}>
            <tr {...ROLES.row}>
              {columns.map(({ header, kind }) => (
                <th
                  {...ROLES.heading}
                  key={header}
                  scope="col"
                  className={kind === 'number' ? 'text-right' : undefined}
                >
                  {header}
                </th>
              ))}
            </tr>
          </thead>
          <tbody {...ROLES.group}>
            {rows.slice(0, limit).map((row, index, shown) => {
              const key = group?.of(row);
              const before = shown[index - 1];
              return (
                <Fragment key={rowKey(row, index)}>
                  {key !== undefined && (!before || group?.of(before) !== key) && (
                    <tr {...ROLES.row} data-group>
                      <th role="rowheader" scope="colgroup" colSpan={columns.length}>
                        {group?.heading(key)}
                      </th>
                    </tr>
                  )}
                  <tr {...ROLES.row}>
                    {columns.map(({ header, cell, kind, lead, wide }, at) => (
                      <td
                        {...ROLES.cell}
                        key={header}
                        className={kind && KIND[kind]}
                        data-label={header}
                        data-lead={(named ? lead : at === 0) || undefined}
                        data-wide={wide}
                      >
                        {cell(row)}
                      </td>
                    ))}
                  </tr>
                </Fragment>
              );
            })}
          </tbody>
        </table>
      </TableRegion>
      {rows.length > limit && (
        <p className="mt-2 flex items-center gap-3">
          <button type="button" className="btn" onClick={() => setLimit(limit + STEP)}>
            Show {Math.min(STEP, rows.length - limit)} more
          </button>
          <span className="text-muted">
            Showing {limit} of {rows.length}
          </span>
        </p>
      )}
    </>
  );
}

/** Loading, refused and failed states in one place, so none of them can be mistaken for an empty result. */
export function QueryView<Data>({
  query,
  subject,
  showOrbit = false,
  fallback,
  children,
}: {
  query: UseQueryResult<Data>;
  subject: string;
  /** For the one load that a page or a panel waits for, never for a part of a page that is already drawn. */
  showOrbit?: boolean;
  /** Shown above the loading and failed states, for a heading the loaded content otherwise supplies itself. */
  fallback?: ReactNode;
  children: (data: Data) => ReactNode;
}) {
  if (query.isPending)
    return (
      <>
        {fallback}
        <Skeleton label={subject} showOrbit={showOrbit} />
      </>
    );
  if (query.isError)
    return (
      <>
        {fallback}
        <ErrorNotice error={query.error} subject={subject} onRetry={() => void query.refetch()} />
      </>
    );
  return children(query.data);
}

type Tab = { path: string; text: string };

/** Scrolls a row sideways until `item` is in it whole. The page itself stays where it is. */
function showInRow(row: Element, item: Element) {
  const [box, own] = [row.getBoundingClientRect(), item.getBoundingClientRect()];
  if (own.left < box.left) row.scrollLeft += own.left - box.left;
  else if (own.right > box.right) row.scrollLeft += own.right - box.right;
}

/**
 * A page's own views. Past about five, a row of tabs stops being read, so the less used ones go in `more`: one
 * list beside the tabs, which shows the view you are on.
 */
export function Tabs({ name, tabs, more = [] }: { name: string; tabs: readonly Tab[]; more?: readonly Tab[] }) {
  const scoped = useScopedLink();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const chosen = more.find(({ path }) => path === pathname);
  // On a phone the row is wider than the page: the view that is open starts in sight, and so does what takes the focus.
  // It moves at once and without motion, again when the row gets another width and when a late typeface widens the tabs.
  const row = useRef<HTMLElement>(null);
  const views = [...tabs, ...more].map(({ path }) => path).join(' ');
  useEffect(() => {
    const nav = row.current;
    if (!nav) return;
    const show = () => {
      const current = nav.querySelector('[aria-current], [data-current]');
      if (current) showInRow(nav, current);
    };
    show();
    let left = false;
    void document.fonts?.ready.then(() => left || show());
    const sized = 'ResizeObserver' in window ? new ResizeObserver(show) : undefined;
    sized?.observe(nav);
    return () => {
      left = true;
      sized?.disconnect();
    };
  }, [pathname, views]);
  return (
    <nav
      ref={row}
      aria-label={name}
      onFocus={({ target }) => {
        // Not for a press: the tab would move from under the finger.
        if (row.current && target.matches(':focus-visible')) showInRow(row.current, target);
      }}
      className="mb-4 flex items-end gap-2 overflow-x-auto border-b border-line-strong"
    >
      <ul className="flex gap-1">
        {tabs.map(({ path, text }) => (
          <li key={path}>
            <NavLink
              to={scoped(path)}
              end
              className={({ isActive }) =>
                `tab block border-b-3 px-3 py-1.5 whitespace-nowrap -outline-offset-2 ${isActive ? 'border-navy font-semibold' : 'border-transparent hover:bg-blue-tint'}`
              }
            >
              {text}
            </NavLink>
          </li>
        ))}
      </ul>
      {more.length > 0 && (
        <select
          aria-label={`More ${name.toLowerCase()}`}
          value={chosen?.path ?? ''}
          data-current={chosen ? true : undefined}
          onChange={(event) => event.target.value && void navigate(scoped(event.target.value))}
          className={`tab mb-0 border-0 border-b-3 bg-transparent px-2 py-1.5 -outline-offset-2 ${chosen ? 'border-navy font-semibold' : 'border-transparent text-muted hover:bg-blue-tint'}`}
        >
          <option value="">More…</option>
          {more.map(({ path, text }) => (
            <option key={path} value={path}>
              {text}
            </option>
          ))}
        </select>
      )}
    </nav>
  );
}

/** The small upright stroke that stands for a state in legends: a tick of the dial, with the dial's lengths. */
export const Mark = ({ fill }: { fill: string }) => (
  <span aria-hidden="true" className="keep-color strip mark inline-flex h-4 w-[6px] shrink-0 align-[-2px]">
    <span className={`flex-1 ${fill}`} />
  </span>
);

/**
 * Status totals with a share strip: one segment per item while they can be counted at a glance, a proportional bar
 * beyond that. The strip is decoration for the counts written beside it.
 */
export function StatusCounts({
  items,
}: {
  items: readonly {
    text: string;
    count: number;
    fill: string;
    to: ReactNode;
  }[];
}) {
  const total = items.reduce((sum, { count }) => sum + count, 0);
  return (
    <>
      <div aria-hidden="true" className="grow keep-color strip h-[14px]">
        {total === 0 ? (
          <div className="flex-1 bg-track" />
        ) : total <= 24 ? (
          items.flatMap(({ text, count, fill }) =>
            Array.from({ length: count }, (_, index) => <div key={`${text}${index}`} className={`flex-1 ${fill}`} />),
          )
        ) : (
          items
            .filter(({ count }) => count > 0)
            .map(({ text, count, fill }) => (
              <div key={text} className={fill} style={{ flexGrow: count, flexBasis: 0 }} />
            ))
        )}
      </div>
      <ul className="flex flex-wrap gap-x-5 gap-y-1">
        {items.map(({ text, fill, to }) => (
          <li
            key={text}
            className="flex min-h-[24px] items-center gap-1.5 @min-[17rem]:whitespace-nowrap [&_a]:inline-flex [&_a]:min-h-[24px] [&_a]:min-w-[24px] [&_a]:items-center [&_a]:justify-center"
          >
            <Mark fill={fill} />
            {text} {to}
          </li>
        ))}
      </ul>
    </>
  );
}

/**
 * One figure of the overview: its name, the rate and the fraction it stands for, then the shares, their counts and
 * the source.
 */
export function FigureRow({
  id,
  title,
  rate,
  none = 'Nothing to measure yet',
  text,
  children,
}: {
  id: string;
  /** The question the figure answers. */
  title: string;
  rate: string;
  /** What stands in place of the number when there is nothing to divide by. */
  none?: string;
  /** The answer in one sentence. */
  text: string;
  children: ReactNode;
}) {
  return (
    <div className="space-y-4">
      <div>
        <h2 id={id} className="figure-title @4xl:flex @4xl:min-h-[2.8rem] @4xl:items-end">
          {title}
        </h2>
        {rate === 'N/A' ? (
          <p className="my-2 text-xl font-bold text-muted">{none}</p>
        ) : (
          <p className="mt-1 mb-1.5 text-3xl font-bold">{rate}</p>
        )}
        <p>{text}</p>
      </div>
      <div className="space-y-2.5">{children}</div>
    </div>
  );
}
