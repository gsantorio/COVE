import { useEffect, useState, type CSSProperties, type ReactNode } from 'react';

const TICKS = 100;

/**
 * Shares `size` places between the counts by largest remainder. A count above zero always gets a place, so one bad
 * server in a thousand is still seen.
 */
export function share(counts: readonly number[], size = TICKS): number[] {
  const total = counts.reduce((sum, count) => sum + count, 0);
  if (total === 0) return counts.map(() => 0);
  const exact = counts.map((count) => (count / total) * size);
  const places = exact.map((value) => (value > 0 ? Math.max(1, Math.floor(value)) : 0));
  const pick = (score: (index: number) => number) =>
    places.reduce((best, _, index) => (score(index) > score(best) ? index : best), 0);
  const used = () => places.reduce((sum, count) => sum + count, 0);
  const add = (index: number, by: number) => (places[index] = (places[index] ?? 0) + by);
  while (used() < size)
    add(
      pick((index) => (exact[index] ?? 0) - (places[index] ?? 0)),
      1,
    );
  while (used() > size)
    add(
      pick((index) => places[index] ?? 0),
      -1,
    );
  return places;
}

/** Up to this many things the dial draws each one, so one server is one block. Above it, 100 ticks share the counts. */
const BLOCKS = 40;

/** Length says the state as well as color: quantum-safe is the longest mark, nothing known the shortest. */
const MARKS = [
  { state: 'safe', tick: 160, block: 160, width: 5, stroke: 'stroke-teal', fill: 'fill-teal' },
  { state: 'unsafe', tick: 172, block: 166, width: 5, stroke: 'stroke-classic', fill: 'fill-classic' },
  // Not tested is an outline: there is no result to fill in.
  { state: 'untested', tick: 186, block: 178, width: 3, stroke: 'stroke-blue', fill: undefined },
] as const;
const EMPTY = { state: 'none', tick: 188, width: 3, stroke: 'stroke-track' } as const;

const OUTER = 196;
const START = 135;
const SWEEP = 270;
const GAP = 2.5;

const at = (radius: number, degrees: number) => {
  const angle = (degrees * Math.PI) / 180;
  return [210 + radius * Math.cos(angle), 210 + radius * Math.sin(angle)] as const;
};

/** One block of the ring, from `from` to `to` degrees. `inset` keeps an outline inside the block's own edge. */
function block(inner: number, from: number, to: number, inset = 0): string {
  const point = (radius: number, degrees: number) =>
    at(radius, degrees)
      .map((value) => value.toFixed(2))
      .join(' ');
  const [low, high] = [inner + inset, OUTER - inset];
  const large = to - from > 180 ? 1 : 0;
  return `M${point(low, from)}A${low} ${low} 0 ${large} 1 ${point(low, to)}L${point(high, to)}A${high} ${high} 0 ${large} 0 ${point(high, from)}Z`;
}

/** The dial is drawn once per visit. A refresh, or coming back to the page, does not play it again. */
let drawn = false;

/**
 * The readiness dial over 270 degrees: one block per thing while they can be counted at a glance, 100 ticks beyond
 * that. The picture is hidden from assistive technology; the words inside it, and the counts every page writes beside
 * it, carry the same facts.
 */
export function Dial({
  safe,
  unsafe,
  untested,
  figure,
  children,
  caption,
  animated = false,
}: {
  safe: number;
  unsafe: number;
  untested: number;
  /** The number in the middle, already in words. */
  figure: string;
  /** What the number counts, directly below it. */
  children: ReactNode;
  /** Set in the opening at the bottom. */
  caption?: string;
  animated?: boolean;
}) {
  const [play] = useState(() => animated && !drawn);
  useEffect(() => {
    if (animated) drawn = true;
  }, [animated]);
  const counts = [safe, unsafe, untested];
  const total = safe + unsafe + untested;
  const blocks = total > 0 && total <= BLOCKS;
  const places = blocks ? counts : share(counts);
  const size = blocks ? total : TICKS;
  const marks = MARKS.flatMap((mark, index) => Array.from({ length: places[index] ?? 0 }, () => mark));
  // The sweep ends on what is not done, and that part alone answers once more: the eye is left on the gap.
  const motion = (state: string, index: number) => ({
    className: play ? (state === 'unsafe' ? 'dial-tick dial-call' : 'dial-tick') : '',
    style: play ? ({ '--d': `${(index * 440) / size}ms` } as CSSProperties) : undefined,
  });
  return (
    <div className="@container relative mx-auto w-full max-w-[300px] @3xl:max-w-none">
      <svg viewBox="0 0 420 370" aria-hidden="true" className="keep-color block w-full">
        {blocks
          ? marks.map(({ state, block: inner, stroke, fill }, index) => {
              const step = SWEEP / total;
              const from = START + index * step + GAP / 2;
              const { className, style } = motion(state, index);
              return (
                <path
                  key={index}
                  data-state={state}
                  className={`${fill ?? stroke} ${className}`}
                  style={style}
                  d={block(inner, from, from + step - GAP, fill ? 0 : 1)}
                  {...(fill ? {} : { fill: 'none', strokeWidth: 2 })}
                />
              );
            })
          : Array.from({ length: TICKS }, (_, index) => {
              const { state, tick, width, stroke } = marks[index] ?? EMPTY;
              const degrees = START + (SWEEP * (index + 0.5)) / TICKS;
              const [x1, y1] = at(OUTER, degrees);
              const [x2, y2] = at(tick, degrees);
              const { className, style } = motion(state, index);
              return (
                <line
                  key={index}
                  data-state={state}
                  className={`${stroke} ${className}`}
                  style={style}
                  strokeWidth={width}
                  {...{ x1, y1, x2, y2 }}
                />
              );
            })}
      </svg>
      {/* Smaller than a page's headline, so the answer is read before its figure. */}
      {/* With very large text the ring has room for the figure only, and the words stand below it. */}
      <div className="absolute inset-x-[16%] top-[31%] text-center @max-[9.5rem]:static @[14rem]:top-[37%]">
        <p className="text-xl font-semibold @max-[9.5rem]:absolute @max-[9.5rem]:inset-x-0 @max-[9.5rem]:top-[24%] @[14rem]:text-3xl">
          {figure}
        </p>
        <p className="mt-1 text-sm text-balance text-muted @[14rem]:mt-1.5">{children}</p>
      </div>
      {caption && <p className="absolute inset-x-[24%] bottom-[2%] text-center text-sm text-muted">{caption}</p>}
    </div>
  );
}
