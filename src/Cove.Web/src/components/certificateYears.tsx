import type { CSSProperties, ReactNode } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { addressesOf, endings, endsAfter, nameOf, quantumState } from '../lib/certificates';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { threatText } from '../lib/threat';
import { useWidth } from '../lib/width';
import { Address } from './address';
import { useTip } from './tip';

type Certificate = Schemas['Certificate'];
type Threat = Pick<Schemas['ThreatDate'], 'date' | 'yearOnly'>;
type Ending = { certificate: Certificate; end: string };

/** Above this many certificates a dot each no longer reads: one column per year does. */
const DOTS = 40;
/** A dot and the space around it, in px, and how many of them fit on top of each other below the threat date's name. */
const DOT = 14;
const LEVELS = 7;
/** In px: the least a year is wide when it carries a count, and the least between two years on the axis. */
const COLUMN = 22;
const LABEL = 44;
/** Some certificates end in 9999, which means "never". The axis stops this many years from now. */
const REACH = 50;
const farthest = () => new Date().getUTCFullYear() + REACH;

const yearOf = (day: string) => Number(day.slice(0, 4));
const january = (year: number) => Date.UTC(year, 0, 1);
const ends = (count: number) => (count === 1 ? 'ends' : 'end');

/** Certificates that will still be valid after the threat date, by what is known of them. */
function outliving(drawn: readonly Ending[], threat: string) {
  const states = drawn.filter(({ end }) => endsAfter(end, threat)).map(({ certificate }) => quantumState(certificate));
  const count = (state: (typeof states)[number]) => states.filter((candidate) => candidate === state).length;
  return { all: states.length, unsafe: count('classical'), unknown: count('unknown') };
}

/** The picture in one sentence: what outlives the threat date, or from when to when certificates end. */
export function endingsText(drawn: readonly Ending[], threat: string | null): string {
  if (!threat) {
    // One that never ends has no year to name: it is counted apart, as the axis does.
    const limit = farthest();
    const years = drawn.map(({ end }) => yearOf(end)).filter((year) => year <= limit);
    const [first, last, beyond] = [years[0], years.at(-1), drawn.length - years.length];
    if (years.length === 0) return `${plural(beyond, 'certificate')} ${ends(beyond)} after ${limit}.`;
    return `${plural(years.length, 'certificate')} ${ends(years.length)} ${first === last ? `in ${first}` : `between ${first} and ${last}`}${
      beyond > 0 ? `, and ${formatCount(beyond)} after ${limit}` : ''
    }.`;
  }
  const { all, unsafe, unknown } = outliving(drawn, threat);
  if (all === 0) return 'None ends after the threat date.';
  if (unsafe + unknown === 0)
    return all === 1
      ? 'The one that ends after the threat date is quantum-safe.'
      : `All ${formatCount(all)} that end after the threat date are quantum-safe.`;
  const method = unknown === 1 ? 'its method is not known' : 'their methods are not known';
  if (unsafe === 0) return `${formatCount(unknown)} ${ends(unknown)} after the threat date, and ${method}.`;
  return `${formatCount(unsafe)} ${ends(unsafe)} after the threat date and ${unsafe === 1 ? 'is' : 'are'} not quantum-safe.${
    unknown > 0 ? ` ${formatCount(unknown)} more ${ends(unknown)} after it, and ${method}.` : ''
  }`;
}

/** Each dot keeps its own place in time. One that would touch another goes on top of it. */
function levels(places: readonly number[]): number[] {
  const last: number[] = [];
  return places.map((place) => {
    const free = last.findIndex((other) => place - other >= DOT);
    const level = free === -1 ? last.length : free;
    last[level] = place;
    return level;
  });
}

/**
 * When certificates end, on a true axis of years, with the site's threat date on it. Amber is only for one that will
 * still be valid then and is not quantum-safe. The sentence above says the same, and the table below holds each one.
 */
export function CertificateYears({
  certificates,
  cut = false,
  threat,
  note,
  to,
}: {
  certificates: readonly Certificate[];
  /** The list reached its limit, so the certificates whose end is farthest from today are not in it. */
  cut?: boolean;
  threat: Threat | null;
  /** The row of a certificate in the list below. */
  to: (certificate: Certificate) => string;
  /** Why there is no threat date on the axis, said right after the sentence. */
  note?: ReactNode;
}) {
  const { ref, width: outer } = useWidth();
  const tip = useTip();
  const { drawn, renewing, undated } = endings(certificates);
  const threatDay = threat?.date ?? null;
  const text = drawn.length > 0 ? endingsText(drawn, threatDay) : 'No end date to draw.';
  // "None" or "All" would speak of the whole site, and what is missing is exactly what ends last.
  const sentence = cut
    ? `Of the ${formatCount(certificates.length)} certificates closest to their end date: ${text.charAt(0).toLowerCase()}${text.slice(1)}`
    : text;

  const now = new Date().getUTCFullYear();
  const years = drawn.map(({ end }) => yearOf(end));
  const first = Math.min(now, ...years);
  const limit = Math.max(farthest(), threatDay ? yearOf(threatDay) : 0);
  const final = Math.min(limit, Math.max(now, ...years, threatDay ? yearOf(threatDay) : 0));
  const span = final - first + 1;
  const beyond = years.some((year) => year > limit);

  // The first and the last year on the axis stand half outside the plot, so it keeps a margin on both sides.
  const room = Math.max(1, outer - 32);
  const share = (at: number) =>
    (Math.min(at, january(final + 1)) - january(first)) / (january(final + 1) - january(first));
  const places = drawn.map(({ end }) => share(Date.parse(end)) * room);
  const stacked = levels(places);
  /** Two dots share the room between them, so each can be pressed. A dot is never narrower to press than it looks. */
  const halfWay = (a = -1e4, b = 1e4) => `${Math.max(DOT / 2, (b - a) / 2)}px`;
  const reachOf = (index: number) => ({
    '--left': halfWay(places[index - 1], places[index]),
    '--right': halfWay(places[index], places[index + 1]),
  });
  const columns = drawn.length > DOTS || Math.max(0, ...stacked) >= LEVELS;
  const width = columns ? Math.max(room, span * COLUMN) : room;
  const scrolls = width > room;
  const step = [1, 2, 5, 10, 20].find((years) => (width / span) * years >= LABEL) ?? 50;
  const axis = Array.from({ length: span + (columns ? 0 : 1) }, (_, index) => first + index).filter(
    (year) => year % step === 0,
  );
  const percentOf = (part: number) => `${(part * 100).toFixed(2)}%`;
  const percent = (at: number) => percentOf(share(at));
  const amber = ({ certificate, end }: Ending) =>
    threatDay !== null && endsAfter(end, threatDay) && quantumState(certificate) === 'classical';
  const line = threatDay === null ? undefined : share(Date.parse(threatDay));
  // The name of the date goes on the side of its line with more room.
  const before = line !== undefined && line > 0.5;

  const plot = (
    // An image hides what is in it, and each dot is a link of its own.
    <div role={columns ? 'img' : 'group'} aria-label={sentence} className="isolate mx-4" style={{ width }}>
      <div className="pointer-events-none relative">
        <span className="absolute -inset-x-4 bottom-0 border-b border-line-strong" />
        {line !== undefined && (
          <>
            <span
              className="keep-color absolute inset-y-0 bg-classic/10"
              style={{ left: percentOf(line), right: '-1rem' }}
            />
            <span className="absolute inset-y-0 border-l-[1.5px] border-navy" style={{ left: percentOf(line) }} />
          </>
        )}
        {/* Where even the wider side is too narrow for one line, the date goes under the words. */}
        <p
          className={`relative min-h-[20px] px-2 text-sm leading-tight font-semibold ${before ? 'text-right' : ''}`}
          style={
            line === undefined ? {} : before ? { marginRight: percentOf(1 - line) } : { marginLeft: percentOf(line) }
          }
        >
          {threat && line !== undefined && (
            <>
              Threat date <span className="whitespace-nowrap">{threatText(threat)}</span>
            </>
          )}
        </p>
        {/* The marks stand below the name of the date, however many lines it takes. */}
        <div className="h-[110px]" />
        {columns ? (
          <Columns drawn={drawn} first={first} final={final} amber={amber} />
        ) : (
          drawn.map((ending, index) => (
            // 24px to press, 44 under a finger, all of it behind the dots, so what is pressed is the dot that is seen.
            // Only the dots take a press here, or the parts of the picture would lie over that room.
            <Link
              key={ending.certificate.id}
              to={to(ending.certificate)}
              aria-label={`${certificateName(ending.certificate)} ends ${formatDayOf(ending.end)}, ${STATE[quantumState(ending.certificate)]}`}
              data-dot={amber(ending) ? 'outlives' : ''}
              className={`pointer-events-auto absolute -ml-1.5 size-[12px] rounded-full border-6 [--reach:12px] before:absolute before:-inset-y-(--reach) before:-right-[min(var(--reach),var(--right))] before:-left-[min(var(--reach),var(--left))] before:-z-1 pointer-coarse:[--reach:22px] ${amber(ending) ? 'keep-color border-classic' : 'border-muted'}`}
              style={
                {
                  ...reachOf(index),
                  left: percent(Date.parse(ending.end)),
                  bottom: 3 + (stacked[index] ?? 0) * DOT,
                } as CSSProperties
              }
              {...tip.on(<DotName ending={ending} />)}
            />
          ))
        )}
        {tip.label}
      </div>
      <div className="pointer-events-none relative h-5 text-xs text-muted">
        {axis.map((year) => (
          <span
            key={year}
            className="absolute top-1 -translate-x-1/2 before:absolute before:-top-1 before:left-1/2 before:h-1 before:w-px before:bg-line-strong"
            style={{ left: percent(columns ? (january(year) + january(year + 1)) / 2 : january(year)) }}
          >
            {year}
          </span>
        ))}
      </div>
    </div>
  );
  return (
    <div ref={ref} className="space-y-2">
      <p>
        {sentence} {note}
      </p>
      {drawn.length > 0 &&
        (scrolls ? (
          <div role="region" aria-label="Certificates per year" tabIndex={0} className="overflow-x-auto">
            {plot}
          </div>
        ) : (
          plot
        ))}
      <Muted>
        {[
          renewing > 0 &&
            (renewing === 1
              ? '1 renews itself and is not drawn.'
              : `${formatCount(renewing)} renew themselves and are not drawn.`),
          undated > 0 &&
            `${formatCount(undated)} with no end date on record ${undated === 1 ? 'is' : 'are'} not drawn.`,
          beyond && `Any that ends after ${limit} is drawn at the right edge.`,
        ]
          .filter(Boolean)
          .join(' ')}
      </Muted>
    </div>
  );
}

const Muted = ({ children }: { children: ReactNode }) =>
  children ? <p className="text-sm text-muted">{children}</p> : null;

const STATE = { safe: 'quantum-safe', classical: 'not quantum-safe', unknown: 'not known if quantum-safe' };

const certificateName = (certificate: Certificate) =>
  nameOf(certificate.subjectCommonName, certificate.subjectAlternativeNames, addressesOf(certificate));

function DotName({ ending: { certificate, end } }: { ending: Ending }) {
  return (
    <>
      <span className="block font-semibold">
        <Address text={certificateName(certificate)} />
      </span>
      ends {formatDayOf(end)}, {STATE[quantumState(certificate)]}
    </>
  );
}

/** One column per year with its count. The amber part is what outlives the threat date and is not quantum-safe. */
function Columns({
  drawn,
  first,
  final,
  amber,
}: {
  drawn: readonly Ending[];
  first: number;
  final: number;
  amber: (ending: Ending) => boolean;
}) {
  const years = Array.from({ length: final - first + 1 }, (_, index) => {
    const own = drawn.filter(({ end }) => Math.min(final, yearOf(end)) === first + index);
    return { year: first + index, count: own.length, outlive: own.filter(amber).length };
  });
  const most = Math.max(...years.map(({ count }) => count));
  return (
    <div className="absolute inset-x-0 bottom-0 flex h-[110px] items-end">
      {years.map(({ year, count, outlive }) => (
        <span key={year} data-year={year} className="flex h-full min-w-0 flex-1 flex-col items-center justify-end">
          {count > 0 && (
            <>
              <span className="text-xs leading-tight">{formatCount(count)}</span>
              {/* 1.2rem is the count above the tallest column. */}
              <span
                className="grow-up keep-color flex w-3/5 max-w-7 flex-col gap-px"
                style={{ height: `max(3px, calc((100% - 1.2rem) * ${count / most}))` }}
              >
                {outlive > 0 && <span className="min-h-[2px] basis-0 bg-classic" style={{ flexGrow: outlive }} />}
                {count > outlive && (
                  <span className="min-h-[2px] basis-0 bg-muted" style={{ flexGrow: count - outlive }} />
                )}
              </span>
            </>
          )}
        </span>
      ))}
    </div>
  );
}
