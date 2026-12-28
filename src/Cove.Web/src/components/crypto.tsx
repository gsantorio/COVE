import type { Schemas } from '../api/client';
import { verdictOf } from '../lib/certificates';
import { formatCount, formatShare, label, plural } from '../lib/format';
import { Badge, type Tone } from './ui';

type CryptoClass = Schemas['CryptoClass'];

/* Quantum-safe or not, as everywhere else. Whether a policy accepts it is decided by an evaluation, not here. */
const CLASS_TONE: Record<CryptoClass, Tone> = {
  hybrid: 'good',
  postQuantum: 'good',
  classical: 'warn',
  symmetric: 'neutral',
  hash: 'neutral',
  unknown: 'unknown',
};

/** The word of the cryptography lists for what a quantum computer does not break, with what it is. */
const NOT_AT_RISK: Partial<Record<CryptoClass, string>> = {
  symmetric: 'Not at risk (symmetric)',
  hash: 'Not at risk (hash)',
};

/** A draft that a standard replaced, or a scheme that was broken, is post-quantum by design and no longer something to rely on. */
export const classText = (value: CryptoClass, weakness?: string | null) =>
  verdictOf(value, weakness) === value ? (NOT_AT_RISK[value] ?? label(value)) : 'Not quantum-safe';

export const ClassBadge = ({ value, weakness }: { value: CryptoClass; weakness?: string | null }) => (
  <Badge tone={CLASS_TONE[verdictOf(value, weakness)]}>{classText(value, weakness)}</Badge>
);

const COMPLETION_TONE: Record<Schemas['HandshakeCompletion'], Tone> = {
  endpointConfirmed: 'good',
  unconfirmed: 'unknown',
  failed: 'bad',
  unknown: 'unknown',
};

export const CompletionBadge = ({ value }: { value: Schemas['HandshakeCompletion'] }) => (
  <Badge tone={COMPLETION_TONE[value]}>{label(value)}</Badge>
);

const MATCH_TONE: Record<Schemas['ObservationSummary']['matchStatus'], Tone> = {
  matched: 'neutral',
  unresolved: 'warn',
  ambiguous: 'warn',
};

export const MatchBadge = ({ value }: { value: Schemas['ObservationSummary']['matchStatus'] }) => (
  <Badge tone={MATCH_TONE[value]}>{label(value)}</Badge>
);

type Counts = Pick<Schemas['KeySelectionCounts'], 'hybrid' | 'postQuantum' | 'classical' | 'unknown' | 'total'>;

/**
 * The connections by what they come to, in the words of Home and Traffic. The two quantum-safe kinds are one answer. A
 * class nobody used is not named.
 */
export const partsOf = ({ hybrid, postQuantum, classical, unknown }: Counts) =>
  (
    [
      { text: 'Quantum-safe', count: hybrid + postQuantum, fill: 'bg-teal', protection: 'quantumSafe' },
      { text: 'Not quantum-safe', count: classical, fill: 'bg-classic', protection: 'notQuantumSafe' },
      { text: 'Method not read', count: unknown, fill: 'fill-unknown', protection: 'unreadable' },
    ] as const
  ).filter(({ count }) => count > 0);

/** Share of each class, unread included. Hidden from assistive technology: the counts are always written beside it. */
export function CountBar({ counts, className = 'h-[9px]' }: { counts: Counts; className?: string }) {
  return (
    <div aria-hidden="true" className={`keep-color strip ${className}`}>
      {counts.total === 0 && <div className="flex-1 bg-track" />}
      {partsOf(counts).map(({ text, count, fill }) => (
        <div key={text} className={fill} style={{ flexGrow: count, flexBasis: 0 }} />
      ))}
    </div>
  );
}

/** `6 quantum-safe, 3 not quantum-safe, 1 method not read`. */
export function countSummary(counts: Counts): string {
  if (counts.total === 0) return 'None seen';
  return partsOf(counts)
    .map(({ text, count }) => `${formatCount(count)} ${text.toLowerCase()}`)
    .join(', ');
}

/**
 * What follows a share: only the noun after "13 of 15", the counts and the noun after a percent. So a percent never
 * stands without its counts, and no count is said twice.
 */
export const shareNoun = (count: number, total: number, one: string, many?: string) =>
  total < 100 ? plural(total, one, many).replace(/^\S+ /, '') : `${formatCount(count)} of ${plural(total, one, many)}`;

/** The words after the share of a set of connections. One whose method was not read stays in the total and is named. */
export function denominatorText(counts: Schemas['KeySelectionCounts'], noun = 'connection'): string {
  const { numerator, denominator } = counts.pqRate;
  if (denominator === 0) return `No ${noun}s in this window`;
  const unread = counts.unknown > 0 ? `, ${formatCount(counts.unknown)} method not read` : '';
  return `${shareNoun(numerator, denominator, noun)}${unread}`;
}

export const rateShare = ({ pqRate }: { pqRate: Schemas['Rate'] }) => formatShare(pqRate.numerator, pqRate.denominator);

export function RateLine({ counts, noun }: { counts: Schemas['KeySelectionCounts']; noun?: string }) {
  return (
    <p>
      <span className="text-xl font-semibold tabular-nums">{rateShare(counts)}</span>{' '}
      <span className="text-muted">{denominatorText(counts, noun)}</span>
    </p>
  );
}
