import type { KeyboardEvent } from 'react';
import { Link } from 'react-router';
import { formatCount, plural } from '../lib/format';
import { useScopedLink } from '../lib/scope';
import { stateOf, type State, type SystemRow } from '../lib/systems';
import { share } from './dial';
import { useTip } from './tip';

const LARGE = 60;
const MOST = 360;
export const STATE: Record<State, string> = {
  safe: 'quantum-safe',
  unsafe: 'not quantum-safe',
  untested: 'not tested',
};
/** A system is gray as soon as one of its addresses has no current test, so it can be tested in part. */
const untestedText = (rows: readonly SystemRow[]) =>
  rows.some((row) => row.state === 'untested' && row.endpoints.some(({ endpoint }) => stateOf(endpoint) !== 'untested'))
    ? 'not fully tested'
    : STATE.untested;
const CELL: Record<State, string> = { safe: 'cell-safe', unsafe: 'cell-unsafe', untested: 'cell-untested' };

function cellText(row: SystemRow): string {
  const all = row.endpoints.length;
  return `${row.name}: ${all === 1 ? STATE[row.state] : `${row.safe} of ${all} addresses quantum-safe`}`;
}

/** Moves between the squares with the arrow keys, so a grid of hundreds is one stop for the Tab key. */
function move(event: KeyboardEvent<HTMLElement>) {
  const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
  if (!step) return;
  event.preventDefault();
  const cells = [...(event.currentTarget.closest('ul')?.querySelectorAll<HTMLElement>('a') ?? [])];
  cells[cells.indexOf(event.currentTarget) + step]?.focus();
}

/**
 * One square per system, worst first. Above 360 systems a square stands for several, shared out so that every state
 * that exists still has one. `of` is the size of the whole estate when this is only one group of it.
 */
export function SystemCells({
  label,
  rows,
  of = rows.length,
}: {
  label: string;
  rows: readonly SystemRow[];
  of?: number;
}) {
  const scoped = useScopedLink();
  const tip = useTip();
  const each = of > MOST ? of / MOST : 1;
  // Under a finger a large square takes 44px of height, and rows of them stand that far apart. The small ones of a
  // bigger estate do not: every system is also a full row in the list beneath.
  const large = of <= LARGE;
  const size = large
    ? "relative size-[26px] pointer-coarse:after:absolute pointer-coarse:after:-inset-x-[2px] pointer-coarse:after:-inset-y-[11px] pointer-coarse:after:content-['']"
    : 'size-6 @2xl:size-3.5';
  const states = (['unsafe', 'untested', 'safe'] as const).map(
    (state) => rows.filter((row) => row.state === state).length,
  );
  const cells =
    each === 1
      ? rows.map((row) => ({
          key: row.name,
          state: row.state,
          text: cellText(row),
          to: scoped('/systems', { system: row.name }),
        }))
      : share(states, Math.max(states.filter(Boolean).length, Math.round(rows.length / each))).flatMap(
          (count, index) => {
            const state = (['unsafe', 'untested', 'safe'] as const)[index] ?? 'untested';
            const text = `About ${plural(Math.round(each), 'system')}, ${state === 'untested' ? untestedText(rows) : STATE[state]}`;
            return Array.from({ length: count }, (_, at) => ({
              key: `${state}${at}`,
              state,
              text,
              to: scoped('/systems', { state }),
            }));
          },
        );
  return (
    <div className="relative">
      <ul
        aria-label={label}
        className={`keep-color flex flex-wrap gap-1 ${large ? 'pointer-coarse:gap-y-[18px]' : ''}`}
      >
        {cells.map(({ key, state, text, to }, index) => {
          const { onKeyDown, ...show } = tip.on(text);
          return (
            <li key={key}>
              <Link
                to={to}
                aria-label={text}
                tabIndex={index === 0 ? 0 : -1}
                className={`cell ${CELL[state]} ${size} hover:outline-2 hover:outline-offset-1 hover:outline-navy`}
                {...show}
                onKeyDown={(event) => {
                  onKeyDown(event);
                  move(event);
                }}
              />
            </li>
          );
        })}
      </ul>
      {tip.label}
    </div>
  );
}

/** What the squares mean, once for all grids of a page, and how many systems each kind holds. */
export function CellLegend({ rows }: { rows: readonly SystemRow[] }) {
  const count = (state: State) => rows.filter((row) => row.state === state).length;
  return (
    <div className="space-y-1 text-sm text-muted">
      <ul className="flex flex-wrap gap-x-5 gap-y-1">
        {(['unsafe', 'untested', 'safe'] as const)
          .filter((state) => count(state) > 0)
          .map((state) => (
            <li key={state} className="flex items-center gap-1.5">
              <span aria-hidden="true" className={`keep-color cell size-3.5 ${CELL[state]}`} />
              {formatCount(count(state))} {state === 'untested' ? untestedText(rows) : STATE[state]}
            </li>
          ))}
      </ul>
      {rows.length > MOST && <p>One square is about {plural(Math.round(rows.length / MOST), 'system')}.</p>}
    </div>
  );
}
