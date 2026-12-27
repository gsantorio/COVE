import type { Schemas } from '../api/client';
import { formatDayOf, plural } from './format';

type Exposure = Schemas['Exposure'];

/** Said once on each page, where the first figure about it stands. */
export const HARVEST =
  'Traffic recorded today can be read once a quantum computer exists: “harvest now, decrypt later”.';

/** The date as it was given: a year alone stays a year. */
export const threatText = ({ date, yearOnly }: Pick<Schemas['ThreatDate'], 'date' | 'yearOnly'>): string =>
  date === null ? 'Not set' : yearOnly ? date.slice(0, 4) : formatDayOf(date);

/** "6 years and 11 months", or days when it is less than a month. */
export function spanText(months: number | null, days: number | null): string {
  if (!months) return plural(days ?? 0, 'day');
  const [years, rest] = [Math.floor(months / 12), months % 12];
  return [years > 0 && plural(years, 'year'), rest > 0 && plural(rest, 'month')].filter(Boolean).join(' and ');
}

const MISSING: Record<Exposure['threatMissing'][number], string> = {
  threatDate: 'a threat date',
  secrecyDate: 'the date until which the data must stay secret',
  fixDate: 'how long the fix takes',
  exposedPath: 'where the data can be recorded',
};

export const missingText = (codes: Exposure['threatMissing']): string => codes.map((code) => MISSING[code]).join(', ');
