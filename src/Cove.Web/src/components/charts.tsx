import { useState, type PointerEvent, type ReactNode } from 'react';
import { formatCount, formatShare, formatShareInFull, plural } from '../lib/format';
import { Mark } from './data';

/** A part of a page: a rule, the question it answers, then the picture. No box around it. */
export function Card({ title, aside, children }: { title: string; aside?: ReactNode; children: ReactNode }) {
  return (
    <section className="section">
      <div className="flex flex-wrap items-baseline justify-between gap-x-4">
        <h2>{title}</h2>
        {aside && (
          <span className="text-sm text-muted [&_a]:inline-flex [&_a]:min-h-[24px] [&_a]:items-center">{aside}</span>
        )}
      </div>
      {children}
    </section>
  );
}

export type Day = { day: string; quantumSafe: number; notQuantumSafe: number };

const DAY = 86_400_000;
export const isoDay = (at: number) => new Date(at).toISOString().slice(0, 10);

/** Every day from the first to the last, so a day with nothing seen is an empty place and not a missing one. */
function everyDay(days: readonly Day[], from = days[0]?.day ?? '', to = days.at(-1)?.day ?? ''): Day[] {
  const known = new Map(days.map((row) => [row.day, row]));
  const all: Day[] = [];
  for (let at = Date.parse(from); at <= Date.parse(to) && all.length < 400; at += DAY)
    all.push(known.get(isoDay(at)) ?? { day: isoDay(at), quantumSafe: 0, notQuantumSafe: 0 });
  return all;
}

const totalOf = (row: Day) => row.quantumSafe + row.notQuantumSafe;

/** `Dec 24`, for an axis. The year is on the page already. */
export const shortDay = (day: string) =>
  new Date(`${day}T00:00:00Z`).toLocaleDateString('en-US', { day: 'numeric', month: 'short', timeZone: 'UTC' });

/**
 * Reads a chart day by day, with the pointer or with the arrow keys. It is one invisible slider over the plot, so a
 * chart of a month is one stop for the Tab key and says each day to a screen reader.
 */
export function DayReader({
  label,
  count,
  at,
  text,
  onChange,
}: {
  label: string;
  count: number;
  at: number | undefined;
  text: (index: number) => string;
  onChange: (index: number | undefined) => void;
}) {
  const under = (event: PointerEvent<HTMLInputElement>) => {
    const { left, width } = event.currentTarget.getBoundingClientRect();
    return Math.max(0, Math.min(count - 1, Math.floor(((event.clientX - left) / Math.max(1, width)) * count)));
  };
  const index = at ?? count - 1;
  return (
    <input
      type="range"
      aria-label={label}
      aria-valuetext={text(index)}
      min={0}
      max={count - 1}
      value={index}
      className="absolute inset-0 m-0 h-full w-full cursor-crosshair opacity-0"
      onChange={(event) => onChange(Number(event.target.value))}
      onFocus={() => onChange(index)}
      onBlur={() => onChange(undefined)}
      onPointerMove={(event) => onChange(under(event))}
      onPointerLeave={(event) => {
        if (event.currentTarget !== document.activeElement) onChange(undefined);
      }}
    />
  );
}

export const PLOT = 'relative rounded-mark has-focus-visible:outline-2 has-focus-visible:outline-offset-2';

export function Crosshair({ at, count }: { at: number | undefined; count: number }) {
  if (at === undefined) return null;
  return (
    <span
      aria-hidden="true"
      className="absolute inset-y-0 w-px bg-navy"
      style={{ left: `${((at + 0.5) / count) * 100}%` }}
    />
  );
}

/** The days in words, for a reader who cannot see the plot. */
export const DayList = ({ label, texts }: { label: string; texts: readonly string[] }) => (
  <ol aria-label={label} className="sr-only">
    {texts.map((text) => (
      <li key={text}>{text}</li>
    ))}
  </ol>
);

/** One day in words: the same in the readout, for a screen reader and beside the chart. */
const dayShare = (row: Day) =>
  totalOf(row) === 0
    ? `${row.day}: nothing seen`
    : `${row.day}: ${formatShareInFull(row.quantumSafe, totalOf(row))} quantum-safe`;

/**
 * One day as a whole sentence, count first. It names what it counts, because the page's own figure also has the
 * connections in it whose method COVE could not read.
 */
function daySentence(row: Day): string {
  const total = totalOf(row);
  const percent = total < 100 ? '' : ` (${formatShare(row.quantumSafe, total)})`;
  return `${formatCount(row.quantumSafe)} of ${plural(total, 'connection')} whose method was read${percent} ${row.quantumSafe === 1 ? 'was' : 'were'} quantum-safe on ${shortDay(row.day)}.`;
}

/**
 * Share of the connections seen that were quantum-safe, day by day, always on the full 0 to 100% scale. A day without traffic
 * breaks the line: nothing is drawn between two days COVE saw nothing.
 */
export function Trend({ days, from, to }: { days: readonly Day[]; from: string; to: string }) {
  const [at, setAt] = useState<number>();
  const seen = days.filter((row) => totalOf(row) > 0);
  const last = seen.at(-1);
  if (!last) return <p className="text-muted">No encrypted traffic seen yet. The trend starts with the first day.</p>;
  if (seen.length === 1)
    return <p className="text-muted">{daySentence(last)} The line starts with the next day of traffic.</p>;
  const all = everyDay(days, from, to);
  const x = (index: number) => ((index + 0.5) / all.length) * 100;
  const y = (row: Day) => 100 - (row.quantumSafe / totalOf(row)) * 100;
  const runs: [number, number][][] = [];
  all.forEach((row, index) => {
    if (totalOf(row) === 0) return;
    const previous = all[index - 1];
    if (!previous || totalOf(previous) === 0) runs.push([]);
    runs.at(-1)?.push([x(index), y(row)]);
  });
  const shown = at === undefined ? undefined : all[at];
  return (
    <figure className="space-y-1">
      <figcaption className="flex flex-wrap justify-between gap-x-4 text-sm text-muted">
        <span>{daySentence(last)}</span>
        {shown && <span className="text-navy">{dayShare(shown)}</span>}
      </figcaption>
      <div className="grid grid-cols-[1fr_auto] gap-x-3">
        <div className={`${PLOT} h-32`}>
          <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true" className="keep-color h-full w-full">
            {[0, 50, 100].map((line) => (
              <line
                key={line}
                x1="0"
                x2="100"
                y1={line}
                y2={line}
                className="stroke-line"
                vectorEffect="non-scaling-stroke"
              />
            ))}
            {runs.map((run) => {
              const line = run.map(([px, py]) => `${px.toFixed(2)},${py.toFixed(2)}`).join(' ');
              const first = run[0]?.[0] ?? 0;
              const end = run.at(-1)?.[0] ?? first;
              return (
                <g key={line}>
                  <polygon points={`${first},100 ${line} ${end},100`} className="fill-teal opacity-15" />
                  {/* A single day between two empty ones is a point; the round cap draws it. */}
                  <polyline
                    points={run.length === 1 ? `${line} ${line}` : line}
                    fill="none"
                    strokeWidth={run.length === 1 ? 7 : 3}
                    strokeLinejoin="round"
                    strokeLinecap="round"
                    className="stroke-teal"
                    vectorEffect="non-scaling-stroke"
                  />
                </g>
              );
            })}
          </svg>
          <Crosshair at={at} count={all.length} />
          <DayReader
            label="Traffic by day"
            count={all.length}
            at={at}
            text={(i) => dayShare(all[i] ?? last)}
            onChange={setAt}
          />
        </div>
        <div aria-hidden="true" className="relative w-26">
          <span
            className="absolute -translate-y-1/2 text-xl font-bold tabular-nums"
            style={{ top: `clamp(1.5rem, ${y(last)}%, calc(100% - 1.5rem))` }}
          >
            {formatShare(last.quantumSafe, totalOf(last))}
            {totalOf(last) >= 100 && (
              <span className="block text-xs font-normal text-muted">
                {formatCount(last.quantumSafe)} of {formatCount(totalOf(last))}
              </span>
            )}
          </span>
        </div>
        <div aria-hidden="true" className="flex justify-between text-xs text-muted">
          <span>{shortDay(all[0]?.day ?? '')}</span>
          <span>{shortDay(all.at(-1)?.day ?? '')}</span>
        </div>
      </div>
      <DayList label="Quantum-safe connections per day" texts={seen.map(dayShare)} />
    </figure>
  );
}

const COLUMNS = 14;

/**
 * Connections per day, quantum-safe at the bottom and the rest above it: columns for up to two weeks, a stacked area
 * beyond that. Columns keep one width, so two days are two columns and not two walls.
 */
export function DailyColumns({ days }: { days: readonly Day[] }) {
  const [at, setAt] = useState<number>();
  const all = everyDay(days);
  const most = Math.max(1, ...all.map(totalOf));
  const text = (row: Day | undefined) => (row ? dayShare(row) : '');
  const area = all.length > COLUMNS;
  const x = (index: number) => ((index + 0.5) / all.length) * 100;
  const top = (value: (row: Day) => number) =>
    all.map((row, index) => `${x(index).toFixed(2)},${(100 - (value(row) / most) * 100).toFixed(2)}`);
  const safe = top((row) => row.quantumSafe);
  const both = top(totalOf);
  return (
    <figure className="space-y-2">
      <figcaption className="flex flex-wrap items-center gap-x-5 gap-y-1 text-sm text-muted">
        <span>Per day (UTC). The busiest day had {plural(most, 'connection')}.</span>
        <span className="flex items-center gap-1.5">
          <Mark fill="bg-classic" /> top: not quantum-safe
        </span>
        <span className="flex items-center gap-1.5">
          <Mark fill="bg-teal" /> bottom: quantum-safe
        </span>
        <span className="text-navy">{at !== undefined && text(all[at])}</span>
      </figcaption>
      <div style={{ maxWidth: area ? undefined : `${all.length * 2.9}rem` }} className="space-y-1">
        <div className={`${PLOT} h-40 border-b border-line-strong`}>
          {area ? (
            <svg
              viewBox="0 0 100 100"
              preserveAspectRatio="none"
              aria-hidden="true"
              className="keep-color h-full w-full"
            >
              <polygon points={[...both, ...[...safe].reverse()].join(' ')} className="fill-classic" />
              <polygon points={`${x(0)},100 ${safe.join(' ')} ${x(all.length - 1)},100`} className="fill-teal" />
              <polyline
                points={safe.join(' ')}
                fill="none"
                strokeWidth="2"
                className="stroke-canvas"
                vectorEffect="non-scaling-stroke"
              />
            </svg>
          ) : (
            <div aria-hidden="true" className="keep-color flex h-full items-end gap-1.5">
              {all.map((row, index) => (
                <span
                  key={row.day}
                  className={`grow-up flex h-full flex-1 flex-col justify-end gap-[2px] ${at === index ? 'bg-mist' : ''}`}
                  style={{ animationDelay: `${index * 14}ms` }}
                >
                  {row.notQuantumSafe > 0 && (
                    <span
                      className="mx-[18%] block rounded-t-mark bg-classic"
                      style={{ height: `${Math.max(2, (row.notQuantumSafe / most) * 100)}%` }}
                    />
                  )}
                  {row.quantumSafe > 0 && (
                    <span
                      className="block rounded-t-mark bg-teal"
                      style={{ height: `${Math.max(2, (row.quantumSafe / most) * 100)}%` }}
                    />
                  )}
                </span>
              ))}
            </div>
          )}
          {area && <Crosshair at={at} count={all.length} />}
          <DayReader
            label="Connections by day"
            count={all.length}
            at={at}
            text={(i) => text(all[i])}
            onChange={setAt}
          />
        </div>
        <div aria-hidden="true" className="flex justify-between text-xs text-muted">
          <span>{shortDay(all[0]?.day ?? '')}</span>
          {all.length > 1 && <span>{shortDay(all.at(-1)?.day ?? '')}</span>}
        </div>
      </div>
      <DayList label="Connections per day" texts={all.map(text)} />
    </figure>
  );
}
