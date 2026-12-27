import type { Schemas } from '../api/client';
import { formatDayOf, formatShareInFull, plural } from './format.ts';

type Goal = Schemas['Goal'];

/** "9 of 14", a percent with its counts from 100, or that it is not known. */
export function progressText({ done, total, known }: Goal['progress']): string {
  if (total === 0) return 'Nothing to count';
  return known ? formatShareInFull(done, total) : 'Not known';
}

/** What the count is of. The parts beside the bar say which of them are done. */
export const UNITS: Record<Goal['measure'], string> = {
  servers: 'server addresses quantum-safe',
  rule: 'systems without an open finding',
  certificates: 'certificates quantum-safe',
};

const NOTHING: Record<Goal['measure'], string> = {
  servers: 'No server address to count yet.',
  rule: 'No system to count yet.',
  certificates: 'No certificate to count yet.',
};
const UNKNOWN: Record<Goal['measure'], string> = {
  servers: 'Not known: too few server addresses have a test that is up to date.',
  rule: 'Not known: the rule has no result for any system yet.',
  certificates: 'Not known: no certificate can be judged yet.',
};

/** One whole sentence in place of a figure, saying why there is none. Undefined when there is one. */
export function noFigure({ measure, rule, progress }: Goal): string | undefined {
  if (rule && !rule.active) return 'Not known: the rule is no longer active.';
  if (progress.total === 0) return NOTHING[measure];
  return progress.known ? undefined : UNKNOWN[measure];
}

const WORDS: Record<Goal['measure'], [done: string, notDone: string, notKnown: string]> = {
  servers: ['quantum-safe', 'not quantum-safe', 'not tested, or out of date'],
  rule: ['without an open finding', 'with an open finding', 'not checked'],
  certificates: ['quantum-safe', 'not quantum-safe', 'with a method that is not known'],
};

/** The parts of the bar with the words beside it. A part with nothing in it is not named. */
export function progressParts({ measure, progress, leftOut }: Goal) {
  const [done, notDone, notKnown] = WORDS[measure];
  return [
    { text: done, count: progress.done, fill: 'bg-teal' },
    { text: notDone, count: progress.notDone, fill: 'bg-classic' },
    // A system without anything to count was neither tested nor read, so the wider word covers it as well.
    { text: leftOut.silent > 0 ? 'not known' : notKnown, count: progress.notKnown, fill: 'fill-none' },
  ].filter(({ count }) => count > 0);
}

export const isLate = ({ met, daysLeft }: Goal) => !met && daysLeft < 0;

export function daysText({ met, metOn, daysLeft }: Goal): string {
  if (met) return metOn ? `Met on ${formatDayOf(metOn)}` : 'Met';
  if (daysLeft === 0) return 'Due today';
  return daysLeft > 0 ? `${plural(daysLeft, 'day')} left` : `${plural(-daysLeft, 'day')} over`;
}

/** "is due in 12 days: 9 of 14." after the name of the goal. */
export function pressingText({ daysLeft, progress }: Goal): string {
  const when =
    daysLeft > 0
      ? `is due in ${plural(daysLeft, 'day')}`
      : daysLeft === 0
        ? 'is due today'
        : `is ${plural(-daysLeft, 'day')} past its date`;
  return `${when}: ${progressText(progress).replace(/^N/, 'n')}.`;
}
