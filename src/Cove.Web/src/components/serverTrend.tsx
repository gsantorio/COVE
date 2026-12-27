import { useEffect, useState } from 'react';
import type { Schemas } from '../api/client';
import { formatCount, plural } from '../lib/format';
import { isKnown as known } from '../lib/systems';
import { useWidth } from '../lib/width';
import { Crosshair, DayList, DayReader, isoDay, PLOT, shortDay } from './charts';

type History = Schemas['CapabilityHistory'];
type Day = Schemas['CapabilityDay'];
type Counts = Schemas['CapabilityCounts'];

const DAY_MS = 86_400_000;

/** Scans that disagree count as not quantum-safe, as they do on the dial. */
const unsafe = (counts: Counts) => counts.negative + counts.conflicting;
const ofTotal = ({ offered, total }: Counts) => `${formatCount(offered)} of ${formatCount(total)}`;

/** The change in one sentence. It compares counts only when both days counted the same number of addresses. */
export function serverChange({ days, window, recordedSince }: History): string {
  const last = days.at(-1);
  if (!last)
    return recordedSince
      ? `No record for this period. The record starts on ${recordedSince}.`
      : 'No record for this period. The record starts on the first day of use. Earlier days are not guessed.';
  const when = last.day === window.asOf.slice(0, 10) ? 'today' : `on ${shortDay(last.day)}`;
  const first = days.find((day) => known(day.all));
  if (!known(last.all))
    return `Not known ${when}: too few current tests.${first ? ` It was ${ofTotal(first.all)} on ${shortDay(first.day)}.` : ''}`;
  const now = `${ofTotal(last.all)} ${when}`;
  if (!first || first === last)
    return last.day === recordedSince
      ? `${now}, the first day on record.`
      : `${now}, the first day with a result in this period.`;
  const then = shortDay(first.day);
  const more = last.all.total - first.all.total;
  if (more !== 0) {
    const kind = more > 0 ? 'fewer' : 'more';
    return `${now}. It was ${ofTotal(first.all)} on ${then}, with ${plural(Math.abs(more), `${kind} address`, `${kind} addresses`)}.`;
  }
  const gained = last.all.offered - first.all.offered;
  return gained === 0
    ? `${now}, the same as on ${then}.`
    : `${now}, ${gained > 0 ? 'up' : 'down'} from ${formatCount(first.all.offered)} on ${then}.`;
}

const dayText = ({ all, tls, ssh }: Day) =>
  [
    `${ofTotal(all)} quantum-safe${all.nist > 0 ? `, ${formatCount(all.nist)} with ML-KEM` : ''}`,
    unsafe(all) > 0 && `${formatCount(unsafe(all))} not quantum-safe`,
    all.untested > 0 && `${formatCount(all.untested)} not tested`,
    tls.total > 0 && ssh.total > 0 && `TLS ${ofTotal(tls)}, SSH ${ofTotal(ssh)}`,
  ]
    .filter(Boolean)
    .join('. ');

type Place = { day: string; record: Day | undefined };
type Run = { from: number; to: number };

/** Stretches of neighbouring days for which something holds. Nothing is ever drawn from one stretch to the next. */
function runs(all: readonly Place[], holds: (place: Place) => boolean): Run[] {
  const found: Run[] = [];
  all.forEach((place, index) => {
    if (!holds(place)) return;
    const last = found.at(-1);
    if (last && last.to === index) last.to = index + 1;
    else found.push({ from: index, to: index + 1 });
  });
  return found;
}

/** In px at 16px text: the words in a gap lie flat from the first width on, and stand from the second. A narrower gap has none. */
const FLAT = 60;
const UPRIGHT = 14;
/** The name of a line at its right end. Under the plot it has a piece of the line in front of it. */
export const LINE_NAME = 'absolute -translate-y-1/2 @max-[17rem]:static @max-[17rem]:block @max-[17rem]:translate-y-0';
export const LINE_KEY = 'keep-color mr-1.5 hidden w-4 align-middle @max-[17rem]:inline-block';

/**
 * Quantum-safe servers as a step area under a thin line for all servers, both named at their right end, so neither
 * needs a color to be told apart. One step is one day. A day without a record is an empty gap that says so.
 */
export function ServerTrend({ history, from, to }: { history: History; from: string; to: string }) {
  const { ref, width } = useWidth();
  const [at, setAt] = useState<number>();
  // Escape puts the day's readout away, as it does every small label. The day itself stays chosen.
  const [open, setOpen] = useState(false);
  const choose = (index: number | undefined) => {
    setAt(index);
    setOpen(index !== undefined);
  };
  useEffect(() => {
    if (!open) return;
    const close = (event: KeyboardEvent) => event.key === 'Escape' && setOpen(false);
    document.addEventListener('keydown', close);
    return () => document.removeEventListener('keydown', close);
  }, [open]);
  const { days } = history;
  const caption = (
    <>
      <h2>Server addresses over time</h2>
      <p className="text-balance">{serverChange(history)}</p>
    </>
  );
  const last = days.at(-1);
  if (last && days.every((day) => day.all.total === 0)) return null;
  if (!last || days.length < 2)
    return (
      <div className="space-y-1">
        {caption}
        {last && <p className="text-sm text-muted">The chart starts with the second day.</p>}
      </div>
    );
  const count = Math.round((Date.parse(to) - Date.parse(from)) / DAY_MS) + 1;
  const recorded = new Map(days.map((day) => [day.day, day]));
  const all: Place[] = Array.from({ length: count }, (_, index) => {
    const day = isoDay(Date.parse(from) + index * DAY_MS);
    return { day, record: recorded.get(day) };
  });
  const most = Math.max(...days.map((day) => day.all.total));
  const x = (index: number) => ((index / count) * 100).toFixed(2);
  // From a baseline of zero. The top is kept free, so a line at the most ever counted is drawn whole.
  const y = (value: number) => 100 - (value / most) * 94;
  /** One flat step per day of the run, with an upright between two days that differ. */
  const steps = (run: Run, value: (counts: Counts) => number) =>
    all
      .slice(run.from, run.to)
      .map(({ record }, index) => {
        const height = (record ? y(value(record.all)) : 100).toFixed(2);
        return `${index === 0 ? `M${x(run.from)} ${height}` : `V${height}`}H${x(run.from + index + 1)}`;
      })
      .join('');
  const recordedRuns = runs(all, ({ record }) => record !== undefined);
  const knownRuns = runs(all, ({ record }) => record !== undefined && known(record.all));
  const textScale = (parseFloat(getComputedStyle(document.documentElement).fontSize) || 16) / 16;
  const gaps = [
    ...runs(all, ({ record }) => !record).map((run) => ({
      ...run,
      text: 'no record',
      under: 'Empty: no record of that day.',
    })),
    ...runs(all, ({ record }) => record !== undefined && !known(record.all)).map((run) => ({
      ...run,
      text: 'not known',
      under: 'Gray line alone: too few current tests that day.',
    })),
  ].map((gap) => ({ ...gap, room: (((gap.to - gap.from) / count) * width) / textScale }));
  // What a gap is too narrow to say in itself is said once under the chart.
  const under = new Set(gaps.filter(({ room }) => room < UPRIGHT).map((gap) => gap.under));
  const text = (index: number) => {
    const { day, record } = all[index] ?? { day: to, record: undefined };
    return `${shortDay(day)}: ${record ? dayText(record) : 'no record'}`;
  };
  const allText = plural(last.all.total, 'server address', 'server addresses');
  const safeText = known(last.all) ? `${formatCount(last.all.offered)} quantum-safe` : 'not known';
  // Beside their own lines, and one line of text apart when the lines are closer than that.
  const allAt = Math.min(72, Math.max(8, y(last.all.total)));
  const safeAt = Math.min(92, Math.max(allAt + 19, known(last.all) ? y(last.all.offered) : 0));
  return (
    <figure className="@container space-y-2">
      <figcaption className="space-y-1">{caption}</figcaption>
      {/* With very large text the names stand under the plot, each with its line, so that the plot keeps its width. */}
      <div className="grid grid-cols-[minmax(0,1fr)_auto] gap-x-2 gap-y-1 @max-[17rem]:grid-cols-1">
        <div ref={ref} className={`${PLOT} h-28 border-b border-line-strong`}>
          <svg
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            aria-hidden="true"
            className="keep-color grow-up h-full w-full overflow-visible"
          >
            {knownRuns.map((run) => (
              <g key={run.from}>
                <path
                  d={`${steps(run, (counts) => counts.offered)}V100H${x(run.from)}Z`}
                  className="fill-teal opacity-22"
                />
                <path
                  data-line="safe"
                  d={steps(run, (counts) => counts.offered)}
                  fill="none"
                  strokeWidth="3"
                  className="stroke-teal"
                  vectorEffect="non-scaling-stroke"
                />
              </g>
            ))}
            {recordedRuns.map((run) => (
              <path
                key={run.from}
                data-line="all"
                d={steps(run, (counts) => counts.total)}
                fill="none"
                strokeWidth="1.5"
                className="stroke-quiet"
                vectorEffect="non-scaling-stroke"
              />
            ))}
          </svg>
          {gaps
            .filter(({ room }) => room >= UPRIGHT)
            .map((gap) => (
              <span
                key={`${gap.text}${gap.from}`}
                aria-hidden="true"
                className={`absolute bottom-0 flex h-full items-center justify-center text-xs leading-none whitespace-nowrap text-muted ${gap.room < FLAT ? '[writing-mode:vertical-rl]' : ''}`}
                style={{ left: `${x(gap.from)}%`, width: `${x(gap.to - gap.from)}%` }}
              >
                {gap.text}
              </span>
            ))}
          <Crosshair at={at} count={count} />
          <DayReader label="Server addresses by day" count={count} at={at} text={text} onChange={choose} />
          {open && at !== undefined && (
            <span
              aria-hidden="true"
              data-tip
              className="sheet pointer-events-none absolute top-full z-10 mt-1 w-max max-w-64 rounded-control px-2 py-1 text-sm"
              style={{ left: `clamp(0px, ${x(at)}%, max(0px, calc(100% - 16rem)))` }}
            >
              {text(at)}
            </span>
          )}
        </div>
        <div
          aria-hidden="true"
          className="relative text-sm whitespace-nowrap @max-[17rem]:order-last @max-[17rem]:w-auto! @max-[17rem]:whitespace-normal"
          style={{ width: `${Math.max(allText.length, safeText.length)}ch` }}
        >
          <span className={`${LINE_NAME} text-muted`} style={{ top: `${allAt}%` }}>
            <span className={`${LINE_KEY} border-t-[1.5px] border-quiet`} />
            {allText}
          </span>
          <span className={`${LINE_NAME} font-semibold`} style={{ top: `${safeAt}%` }}>
            <span className={`${LINE_KEY} border-t-3 border-teal`} />
            {safeText}
          </span>
        </div>
        <div aria-hidden="true" className="flex justify-between text-xs text-muted">
          <span>{shortDay(from)}</span>
          <span>{shortDay(to)}</span>
        </div>
      </div>
      {under.size > 0 && <p className="text-xs text-muted">{[...under].join(' ')}</p>}
      <DayList label="Server addresses per day" texts={days.map((record) => `${record.day}: ${dayText(record)}`)} />
    </figure>
  );
}
