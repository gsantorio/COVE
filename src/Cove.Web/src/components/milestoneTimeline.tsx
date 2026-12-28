import type { ReactNode } from 'react';
import type { Schemas } from '../api/client';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { useTip } from './tip';

type Milestone = Schemas['Milestone'];

const DAY = 86_400_000;
const at = (day: string) => Date.parse(day);
const closed = ({ status }: Milestone) => status === 'done' || status === 'cancelled';

/**
 * Days late against the due date, for a milestone that is still open. Work that is not done on its due date is late
 * whatever its forecast says, so then it is the days gone by, and they are still counting.
 */
export function delayOf(row: Milestone, today: string): { days: number; counting: boolean } {
  if (closed(row)) return { days: 0, counting: false };
  const gone = Math.round((at(today) - at(row.targetDate)) / DAY);
  return gone > Math.max(0, row.slipDays)
    ? { days: gone, counting: true }
    : { days: Math.max(0, row.slipDays), counting: false };
}

type Standing = 'late' | 'unclear' | 'onTime' | 'done';
/** Late as the server says it, a policy deadline included. Dates that contradict each other promise nothing. */
function standingOf(row: Milestone, today: string): Standing {
  if (row.status === 'done') return 'done';
  if (row.late || delayOf(row, today).days > 0) return 'late';
  return row.warnings.length > 0 ? 'unclear' : 'onTime';
}

/** A person marking work done is their word. Only evidence makes it done. */
const PROOF: Record<NonNullable<Milestone['completion']>['evidence'], string> = {
  supported: 'done, evidence agrees',
  partial: 'marked done, partly shown',
  contradicted: 'marked done, evidence disagrees',
  none: 'marked done, no evidence',
};

/** What is written beside a milestone: the delay in days, or that there is none. */
function delayText(row: Milestone, today: string): string {
  const { days, counting } = delayOf(row, today);
  if (row.status === 'done' && row.completion) return PROOF[row.completion.evidence];
  const standing = standingOf(row, today);
  if (days > 0) return `${plural(days, 'day')} late${counting ? ' so far' : ''}`;
  return { late: 'after the policy deadline', unclear: 'dates do not fit', onTime: 'on time', done: 'marked done' }[
    standing
  ];
}

/** The answer above the picture, then what it leaves out. Finished and cancelled work is in neither count. */
export function planHeadline(
  all: readonly Milestone[],
  today: string,
  filtered = false,
): { title: string; rest: string } {
  const rows = all.filter((row) => row.status !== 'cancelled');
  const count = (wanted: Standing) => rows.filter((row) => standingOf(row, today) === wanted).length;
  const [late, unclear, onTime, done] = [count('late'), count('unclear'), count('onTime'), count('done')];
  const open = rows.length - done;
  const of = `of ${formatCount(open)}${filtered ? ' shown' : ''}`;
  const title =
    open === 0
      ? done === 1
        ? 'The one milestone is marked done'
        : `All ${formatCount(done)} are marked done`
      : late > 0
        ? `${formatCount(late)} ${of} will be late`
        : unclear > 0
          ? `Not known for ${formatCount(unclear)} ${of}`
          : open === 1
            ? 'The one milestone is on time'
            : `All ${formatCount(open)}${filtered ? ' shown' : ''} are on time`;
  const rest = [
    unclear > 0 &&
      `For ${late > 0 ? `${formatCount(unclear)} more` : unclear === 1 ? 'it' : 'them'} the dates do not fit together, so the outcome is not known.${late === 0 && onTime > 0 ? ` The other ${onTime === 1 ? 'one is' : `${formatCount(onTime)} are`} on time.` : ''}`,
    open > 0 && done > 0 && `${formatCount(done)} more ${done === 1 ? 'is' : 'are'} marked done.`,
  ];
  return { title, rest: rest.filter(Boolean).join(' ') };
}

/** The late milestone that the most others wait for, and what sets its date. */
export function lateCause(rows: readonly Milestone[]): string | undefined {
  const late = new Map(rows.filter((row) => row.lateBecause).map((row) => [row.key, row]));
  const first = (row: Milestone): Milestone => {
    const before = late.get(row.drivenBy ?? '');
    return before ? first(before) : row;
  };
  const [group] = [...Map.groupBy(late.values(), first)].sort(
    ([a, waitA], [b, waitB]) => waitB.length - waitA.length || a.targetDate.localeCompare(b.targetDate),
  );
  if (!group) return undefined;
  const [root, { length }] = group;
  const waiting = length - 1;
  if (late.size === 1) return root.lateBecause ?? undefined;
  return `${waiting === 0 ? `${root.title} comes first` : `${formatCount(waiting)} of them ${waiting === 1 ? 'waits' : 'wait'} for ${root.title}`}. ${root.lateBecause}`;
}

const dates = (row: Milestone, today: string) =>
  row.status === 'done'
    ? `due ${formatDayOf(row.targetDate)}, marked done ${formatDayOf(row.completedOn)}`
    : [
        `due ${formatDayOf(row.targetDate)}`,
        `earliest ${formatDayOf(row.earliestDate)}`,
        delayText(row, today),
        row.warnings.length > 0 && standingOf(row, today) === 'late' && 'dates do not fit',
      ]
        .filter(Boolean)
        .join(', ');

/** Late is red and unclear is amber, in words as well. On time and done need nobody, so they step back. */
const TONE: Record<Standing, string> = {
  late: 'font-semibold text-bad',
  unclear: 'font-semibold text-warn',
  onTime: 'text-muted',
  done: 'text-muted',
};

/** The space right of the last date, so that the words beside a mark stay on the page. */
const WORDS = '11rem';
/** Two names on the axis closer than this share of its width would touch. */
const APART = 7;

/**
 * Every milestone on one time axis, by due date: an upright line where it is due, a dot where it can be done at the
 * earliest, and between them a red bar with the delay in words. On a narrow screen the same milestones are a list.
 */
export function MilestoneTimeline({
  lanes,
  today,
  filtered = false,
  onOpen,
}: {
  lanes: readonly { title: string; rows: readonly Milestone[] }[];
  today: string;
  /** Some milestones are filtered out, so the headline speaks of the ones shown. */
  filtered?: boolean;
  onOpen: (key: string) => void;
}) {
  const tip = useTip();
  const rows = lanes
    .flatMap((lane) => lane.rows.map((row) => ({ row, kind: lane.title.replace(/ schedule$/, '') })))
    .filter(({ row }) => row.status !== 'cancelled')
    .sort((a, b) => a.row.targetDate.localeCompare(b.row.targetDate));
  if (rows.length === 0) return null;
  const headline = planHeadline(
    rows.map(({ row }) => row),
    today,
    filtered,
  );
  const cause = lateCause(rows.map(({ row }) => row));
  /** A finished milestone sits where it was finished. An open one is not done yet, so no earlier than today. */
  const lands = (row: Milestone) =>
    row.completedOn ?? (row.earliestDate < today && !closed(row) ? today : row.earliestDate);
  const days = [today, ...rows.flatMap(({ row }) => [row.targetDate, lands(row)])].map(at);
  const first = Math.min(...days) - 20 * DAY;
  const last = Math.max(...days) + 5 * DAY;
  const share = (day: string) => ((at(day) - first) / (last - first)) * 100;
  const x = (day: string) => `${share(day).toFixed(2)}%`;
  const from = new Date(first).getUTCFullYear();
  const years = Array.from({ length: new Date(last).getUTCFullYear() - from + 1 }, (_, index) => from + index);
  // A short plan is read by quarter, a long one by year.
  const step = years.length <= 3 ? 3 : 12;
  const marks = years
    .flatMap((year) =>
      Array.from({ length: 12 / step }, (_, index) => ({
        day: `${year}-${String(index * step + 1).padStart(2, '0')}-01`,
        text: index === 0 ? String(year) : (['Apr', 'Jul', 'Oct'][index - 1] ?? ''),
      })),
    )
    .filter(({ day }) => at(day) > first && at(day) < last);
  const crowded = marks.some(({ day }) => Math.abs(share(day) - share(today)) < APART);
  return (
    <section aria-labelledby="timeline" className="section">
      <h2 id="timeline">When it will be done</h2>
      <div className="space-y-1">
        <p className="text-3xl font-semibold">{headline.title}</p>
        {cause && <p>{cause}</p>}
        {headline.rest && <p className="text-muted">{headline.rest}</p>}
      </div>
      <ul className="hidden flex-wrap gap-x-5 gap-y-1 text-sm text-muted @2xl:flex">
        <li className="flex items-center gap-2">
          <span aria-hidden="true" className="h-4 border-l-2 border-navy" /> due
        </li>
        <li className="flex items-center gap-2">
          <span aria-hidden="true" className="size-[12px] rounded-full border-6 border-muted" /> earliest it can be done
        </li>
      </ul>
      <ol className="border-t border-line @2xl:hidden" aria-label="Milestones by date">
        {rows.map(({ row, kind }) => (
          <li key={row.id} className="border-b border-line">
            <button type="button" data-milestone={row.key} className="w-full py-2 text-left hover:bg-mist" onClick={() => onOpen(row.key)}>
              <span className="block font-semibold">{row.title}</span>
              <span className="block text-sm text-muted">{kind}</span>
              <span className="block text-sm">
                Due {formatDayOf(row.targetDate)}
                {!closed(row) && lands(row) > row.targetDate && `, earliest ${formatDayOf(lands(row))}`} ·{' '}
                <span className={TONE[standingOf(row, today)]}>{delayText(row, today)}</span>
              </span>
            </button>
          </li>
        ))}
      </ol>
      <div className="relative hidden @2xl:block">
        <div aria-hidden="true" className="ml-[15rem] text-xs text-muted" style={{ paddingRight: WORDS }}>
          <div className={`relative ${crowded ? 'h-11' : 'h-6'}`}>
            <span className="absolute top-0 -translate-x-1/2 font-semibold text-navy" style={{ left: x(today) }}>
              Today
            </span>
            {marks.map(({ day, text }) => (
              <span key={day} className="absolute bottom-1 -translate-x-1/2" style={{ left: x(day) }}>
                {text}
              </span>
            ))}
          </div>
        </div>
        <ul aria-label="Milestones by due date" className="border-t border-line-strong">
          {rows.map(({ row, kind }) => {
            const text = `${row.title}, ${kind}: ${dates(row, today)}`;
            return (
              <li key={row.id} className="border-b border-line">
                <button
                  type="button"
                  data-milestone={row.key}
                  aria-label={text}
                  className="group grid w-full grid-cols-[15rem_minmax(0,1fr)] text-left hover:bg-mist"
                  onClick={() => onOpen(row.key)}
                  {...tip.on(
                    text,
                    `calc(15rem + (100% - 15rem - ${WORDS}) * ${Math.min(share(row.targetDate), share(lands(row))) / 100})`,
                  )}
                >
                  <span className="py-2 pr-4 leading-tight">
                    <span className="block font-semibold [overflow-wrap:anywhere]">{row.title}</span>
                    <span className="mt-0.5 block text-sm text-muted">{kind}</span>
                  </span>
                  <span className="block" style={{ paddingRight: WORDS }}>
                    <Bar
                      due={share(row.targetDate)}
                      end={share(lands(row))}
                      late={standingOf(row, today) === 'late'}
                      delayed={at(lands(row)) > at(row.targetDate) && !closed(row)}
                      today={x(today)}
                      marks={marks.map(({ day }) => x(day))}
                    >
                      <span className={TONE[standingOf(row, today)]}>{delayText(row, today)}</span>
                    </Bar>
                  </span>
                </button>
              </li>
            );
          })}
        </ul>
        {tip.label}
      </div>
    </section>
  );
}

/**
 * Where one milestone is due, where it lands, and the delay between them, with the words beside the later one. Lines
 * and gray dots are borders and not fills: with forced colors a border takes the reader's own ink, a fill is lost.
 */
function Bar({
  due,
  end,
  late,
  delayed,
  today,
  marks,
  children,
}: {
  due: number;
  end: number;
  late: boolean;
  delayed: boolean;
  today: string;
  marks: readonly string[];
  children: ReactNode;
}) {
  return (
    <span className="relative block h-full min-h-12">
      {marks.map((mark) => (
        <span key={mark} className="absolute inset-y-0 w-px bg-line" style={{ left: mark }} />
      ))}
      <span className="absolute inset-y-0 border-l border-navy" style={{ left: today }} />
      {delayed && (
        <span
          className="keep-color absolute top-1/2 h-[6px] -translate-y-1/2 bg-bad"
          style={{ left: `${due}%`, width: `${end - due}%` }}
        />
      )}
      <span
        className={`absolute top-1/2 size-[12px] -translate-x-1/2 -translate-y-1/2 rounded-full ${late ? 'keep-color bg-bad' : 'border-6 border-muted'}`}
        style={{ left: `${end}%` }}
      />
      <span
        className="absolute top-1/2 h-[24px] -translate-x-1/2 -translate-y-1/2 border-l-2 border-navy ring-1 ring-canvas"
        style={{ left: `${due}%` }}
      />
      {/* On the row's own ground, hovered or not, so that a line behind the words does not cross them. */}
      <span
        className="absolute top-1/2 ml-2.5 -translate-y-1/2 bg-canvas px-1 text-sm group-hover:bg-[linear-gradient(var(--color-mist),var(--color-mist))] whitespace-nowrap"
        style={{ left: `${Math.max(due, end)}%` }}
      >
        {children}
      </span>
    </span>
  );
}
