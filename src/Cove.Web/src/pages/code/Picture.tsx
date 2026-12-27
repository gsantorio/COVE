import { Fragment, useState } from 'react';
import type { Schemas } from '../../api/client';
import { Crosshair, DayList, DayReader, PLOT } from '../../components/charts';
import { LINE_KEY, LINE_NAME } from '../../components/serverTrend';
import { formatCount, formatDay, formatWhen, plural } from '../../lib/format';
import { useWidth } from '../../lib/width';

type S = Schemas;
type Row = S['CodeFunctionCounts'];
type Point = S['CodeHistoryPoint'];

// --- where it is --------------------------------------------------------------------------------

/** The rows, always in this order, so that two reviews can be compared at a glance. */
const KINDS: [S['CodeFunction'], string][] = [
  ['signature', 'Signatures'],
  ['encryption', 'Encryption'],
  ['keyExchange', 'Key exchange'],
  ['tlsSetting', 'TLS settings'],
  ['keyGeneration', 'Keys made'],
  ['hash', 'Hashes'],
  ['hardCodedKey', 'Keys in the code'],
];

/** What needs work starts at the left edge, where lengths can be compared from row to row. */
const partsOf = (row: Row) =>
  (row.function === 'hardCodedKey'
    ? // Wrong today, whatever its algorithm: red, as its badge.
      [{ count: row.notQuantumSafe, text: 'to replace', fill: 'bg-bad' }]
    : [
        { count: row.notQuantumSafe, text: 'not quantum-safe', fill: 'bg-classic' },
        { count: row.weak, text: 'weak today', fill: 'fill-weak' },
        { count: row.unknown, text: 'not known', fill: 'fill-unknown' },
        { count: row.quantumSafe, text: 'quantum-safe', fill: 'bg-teal' },
        { count: row.notAtRisk, text: 'not at risk', fill: 'fill-rest' },
      ]
  ).filter(({ count }) => count > 0);

const totalOf = (row: Row) => partsOf(row).reduce((sum, { count }) => sum + count, 0);

/**
 * One bar for each kind of use, all on one scale. The counts are written out beside each bar, so the words are the
 * picture for a reader who cannot see it. A row is a button that limits the list below.
 */
export function WhereItIs({
  rows,
  missing,
  chosen,
  onChoose,
}: {
  rows: readonly Row[];
  /** Findings that COVE counted and did not keep. */
  missing: number;
  chosen: string | null;
  /** Undefined when the chosen row is chosen again. */
  onChoose: (kind: S['CodeFunction'] | undefined) => void;
}) {
  const most = Math.max(1, ...rows.map(totalOf));
  const shown = KINDS.flatMap(([kind, name]) => {
    const row = rows.find((candidate) => candidate.function === kind);
    return row && totalOf(row) > 0 ? [{ kind, name, row }] : [];
  });
  return (
    <div className="@container min-w-0">
      <h3>Where it is</h3>
      <p className="text-sm text-muted">Choose a row to see only those places.</p>
      {missing > 0 && (
        <p className="text-sm text-muted">
          The review found more than it can keep. The picture and the list leave out {plural(missing, 'finding')}.
        </p>
      )}
      <ul aria-label="Where it is" className="-mx-2 mt-1.5">
        {shown.map(({ kind, name, row }) => {
          const parts = partsOf(row);
          return (
            <li key={kind}>
              <button
                type="button"
                aria-pressed={chosen === kind}
                onClick={() => onChoose(chosen === kind ? undefined : kind)}
                className="grid w-full grid-cols-[auto_minmax(0,1fr)] items-center gap-x-3 gap-y-1 rounded-control px-2 py-1 text-left hover:bg-mist aria-pressed:bg-selected aria-pressed:font-semibold @lg:grid-cols-[8.5rem_minmax(0,1fr)_minmax(0,20rem)]"
              >
                <span>
                  {name}
                  <span className="sr-only">: </span>
                </span>
                <span
                  aria-hidden="true"
                  className="grow keep-color strip order-last col-span-2 h-[14px] @lg:order-none @lg:col-span-1"
                >
                  <span className="strip" style={{ width: `${(totalOf(row) / most) * 100}%` }}>
                    {parts.map(({ text, count, fill }) => (
                      <span key={text} className={`min-w-1 ${fill}`} style={{ flexGrow: count, flexBasis: 0 }} />
                    ))}
                  </span>
                </span>
                <span className="text-right text-sm text-muted tabular-nums @lg:text-left">
                  {parts.map(({ text, count }, index) => (
                    <Fragment key={text}>
                      {index > 0 && ' '}
                      <span className="whitespace-nowrap">
                        {formatCount(count)} {text}
                        {index < parts.length - 1 && ','}
                      </span>
                    </Fragment>
                  ))}
                </span>
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

// --- over time ----------------------------------------------------------------------------------

/** Two lines of text need this much of the height between them, in percent. */
const APART = 19;
/** In px: the least room for a date under each point, and for a count over it. */
const DATE_ROOM = 56;
const COUNT_ROOM = 34;

const lower = ({ complete }: Point, count: number) => `${complete ? '' : 'at least '}${formatCount(count)}`;

/**
 * What a quantum computer breaks, and the keys in the code, from review to review. One place for each review and not
 * for each day: the project did not change by itself between two of them. The last is the one on the page.
 */
export function OverTime({ points, change }: { points: readonly Point[]; change?: string }) {
  const [at, setAt] = useState<number>();
  const { ref, width } = useWidth();
  const last = points.at(-1);
  if (!last || points.length < 2) return null;
  const count = points.length;
  const withKeys = points.some(({ keys }) => keys > 0);
  const most = Math.max(1, ...points.map(({ notQuantumSafe, keys }) => Math.max(notQuantumSafe, keys)));
  const x = (index: number) => ((index + 0.5) / count) * 100;
  // From zero. The top is kept free for the count over the highest point.
  const y = (value: number) => 100 - (value / most) * 78;
  // Reviews of one day are told apart by their time.
  const oneDay = new Set(points.map(({ uploadedAt }) => uploadedAt.slice(0, 10))).size < count;
  const day = ({ uploadedAt }: Point) => formatDay(uploadedAt.slice(0, 10));
  const when = (point: Point) => (oneDay ? formatWhen(point.uploadedAt).replace(/:\d\d$/, '') : day(point));
  const keysOf = ({ keys }: Point) => `${formatCount(keys)} ${keys === 1 ? 'key' : 'keys'}`;
  const text = (point: Point | undefined) =>
    point
      ? `${when(point)}: ${lower(point, point.notQuantumSafe)} not quantum-safe${withKeys ? `, ${keysOf(point)} in the code` : ''}`
      : '';
  const line = (value: (point: Point) => number) =>
    points.map((point, index) => `${x(index).toFixed(2)},${y(value(point)).toFixed(2)}`).join(' ');
  const amber = line(({ notQuantumSafe }) => notQuantumSafe);

  // The two names stand beside the ends of their lines, one line of text apart when those are closer than that.
  const [amberEnd, redEnd] = [y(last.notQuantumSafe), y(last.keys)];
  const top = Math.min(90 - APART, Math.max(9, Math.min(amberEnd, redEnd)));
  const under = Math.min(90, Math.max(top + APART, amberEnd, redEnd));
  const amberFirst = amberEnd <= redEnd;
  const amberAt = !withKeys ? Math.min(90, amberEnd) : amberFirst ? top : under;
  const amberName = `${lower(last, last.notQuantumSafe)} not quantum-safe`;
  const room = width / count;
  return (
    <figure className="@container min-w-0 space-y-1">
      <figcaption>
        <h3>Over time</h3>
        {/* The readout takes the place of the sentence and not its height, so the plot stays under the pointer. */}
        <p className="relative min-h-[1lh] text-sm text-muted">
          <span className={at === undefined ? '' : 'invisible'}>{change}</span>
          {at !== undefined && (
            <span aria-hidden="true" className="absolute inset-x-0 top-0 text-navy">
              {text(points[at]).replace(' in the code', '')}
            </span>
          )}
        </p>
      </figcaption>
      <div className="grid grid-cols-[minmax(0,1fr)_auto] gap-x-2 gap-y-1 pt-1 @max-[17rem]:grid-cols-1">
        <div ref={ref} className={`${PLOT} h-32 border-b border-line-strong`}>
          <svg
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            aria-hidden="true"
            className="keep-color h-full w-full overflow-visible"
          >
            <polygon points={`${x(0)},100 ${amber} ${x(count - 1)},100`} className="fill-classic opacity-15" />
            <polyline
              data-line="notQuantumSafe"
              points={amber}
              fill="none"
              strokeWidth="3"
              className="stroke-classic"
              vectorEffect="non-scaling-stroke"
            />
            {withKeys && (
              <polyline
                data-line="keys"
                points={line(({ keys }) => keys)}
                fill="none"
                strokeWidth="1.5"
                className="stroke-bad"
                vectorEffect="non-scaling-stroke"
              />
            )}
          </svg>
          <Crosshair at={at} count={count} />
          <div aria-hidden="true">
            {points.map((point, index) => {
              const now = index === count - 1;
              const place = (value: number) => ({ left: `${x(index)}%`, top: `${y(value)}%` });
              const dot = `keep-color absolute -translate-1/2 rounded-full border-2 ${now ? 'size-3' : 'size-2'}`;
              return (
                <span key={point.id}>
                  {withKeys && (
                    <span
                      className={`${dot} border-bad ${point.complete ? 'bg-bad' : 'bg-sheet'}`}
                      style={place(point.keys)}
                    />
                  )}
                  <span
                    data-point={point.complete ? 'complete' : 'lower bound'}
                    className={`${dot} border-classic ${point.complete ? 'bg-classic' : 'bg-sheet'}`}
                    style={place(point.notQuantumSafe)}
                  />
                  {!now && (room >= COUNT_ROOM || index === 0) && (
                    <span
                      className="absolute -translate-x-1/2 -translate-y-[calc(100%+0.4rem)] text-xs tabular-nums"
                      style={place(point.notQuantumSafe)}
                    >
                      {formatCount(point.notQuantumSafe)}
                      {!point.complete && '+'}
                    </span>
                  )}
                </span>
              );
            })}
          </div>
          <DayReader
            label="Reviews, oldest to newest"
            count={count}
            at={at}
            text={(index) => text(points[index])}
            onChange={setAt}
          />
        </div>
        <div
          aria-hidden="true"
          className="relative text-sm whitespace-nowrap @max-[17rem]:order-last @max-[17rem]:w-auto! @max-[17rem]:whitespace-normal"
          style={{ width: `${amberName.length}ch` }}
        >
          <span className={`${LINE_NAME} font-semibold`} style={{ top: `${amberAt}%` }}>
            <span className={`${LINE_KEY} border-t-3 border-classic`} />
            {amberName}
          </span>
          {withKeys && (
            <span className={LINE_NAME} style={{ top: `${amberFirst ? under : top}%` }}>
              <span className={`${LINE_KEY} border-t-[1.5px] border-bad`} />
              {keysOf(last)}
            </span>
          )}
        </div>
        <div aria-hidden="true" className="relative h-[1lh] text-xs text-muted">
          {points.map(
            (point, index) =>
              (index === 0 || index === count - 1 || room >= DATE_ROOM * (oneDay ? 2 : 1)) && (
                <span
                  key={point.id}
                  className={`absolute -translate-x-1/2 whitespace-nowrap ${index === count - 1 ? 'font-semibold text-navy' : ''}`}
                  style={{ left: `${x(index)}%` }}
                >
                  {when(point)}
                </span>
              ),
          )}
        </div>
      </div>
      {points.some(({ complete }) => !complete) && (
        <p className="text-xs text-muted">Open dot: not everything was read or kept in that review, so there can be more.</p>
      )}
      {points.some((point, index) => index > 0 && point.ruleSetVersion !== points[index - 1]?.ruleSetVersion) && (
        <p className="text-xs text-muted">
          The rules for reading code changed between these reviews, so a step in the numbers can come from the rules and
          not from the code.
        </p>
      )}
      <DayList
        label="Reviews of this project, oldest to newest"
        texts={points.map((point, index) => `${text(point)}${index === count - 1 ? ' (this review)' : ''}`)}
      />
    </figure>
  );
}
