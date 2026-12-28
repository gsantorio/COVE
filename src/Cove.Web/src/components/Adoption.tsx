import { Fragment } from 'react';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import { can } from '../lib/access';
import { formatCount } from '../lib/format';
import { useScope } from '../lib/scope';
import { CountBar, denominatorText, partsOf, RateLine, rateShare } from './crypto';
import { FigureRow, Mark } from './data';

export type RowFilter = {
  protection?: Schemas['Protection'];
  completion?: Schemas['HandshakeCompletion'];
};
export type FilterLink = (filter: RowFilter) => string;

/** A number that opens the connections behind it, for a role that may open them. The accessible name says what will be shown. */
function CountLink({ count, name, to }: { count: number; name: string; to: string }) {
  const { state } = useLocation() as { state: unknown };
  const { me } = useScope();
  if (!can(me, 'detail.read')) return <strong className="tabular-nums">{formatCount(count)}</strong>;
  return (
    <Link
      to={to}
      state={state}
      className="link font-semibold tabular-nums"
      aria-label={`${formatCount(count)} ${name}, show connections`}
    >
      {formatCount(count)}
    </Link>
  );
}

function CountList({
  counts,
  to,
  completion,
}: {
  counts: Schemas['KeySelectionCounts'];
  to: FilterLink;
  completion?: Schemas['HandshakeCompletion'];
}) {
  const kind = completion ? 'confirmed ' : '';
  if (counts.total === 0) return null;
  return (
    <ul className="flex flex-wrap gap-x-5 gap-y-1">
      {partsOf(counts).map(({ text, count, fill, protection }) => (
        <li
          key={text}
          className="flex min-h-[24px] items-center gap-1.5 @min-[17rem]:whitespace-nowrap [&_a]:inline-flex [&_a]:min-h-[24px] [&_a]:min-w-[24px] [&_a]:items-center [&_a]:justify-center"
        >
          <Mark fill={fill} />
          {text}
          <CountLink
            count={count}
            name={`${kind}${text.toLowerCase()}`}
            to={to({ protection, ...(completion && { completion }) })}
          />
        </li>
      ))}
    </ul>
  );
}

/** Connections the confirmed figure does not count, by why. Nothing left out is not worth a line. */
function LeftOut({ counts, to }: { counts: Schemas['ConfirmedCounts']; to: FilterLink }) {
  const parts = [
    { count: counts.unconfirmed, name: 'unconfirmed', text: 'not confirmed', completion: 'unconfirmed' as const },
    { count: counts.failed, name: 'failed', text: 'failed', completion: 'failed' as const },
  ].filter(({ count }) => count > 0);
  if (parts.length === 0) return null;
  return (
    <p className="text-muted">
      Left out:{' '}
      {parts.map(({ count, name, text, completion }, index) => (
        <Fragment key={name}>
          {index > 0 && ', '}
          <CountLink count={count} name={name} to={to({ completion })} /> {text}
        </Fragment>
      ))}
    </p>
  );
}

export function KeySelectionFigure({ counts, to }: { counts: Schemas['KeySelectionCounts']; to: FilterLink }) {
  return (
    <div className="space-y-1.5">
      <h3>Quantum-safe, as seen</h3>
      <RateLine counts={counts} />
      <CountBar counts={counts} />
      <CountList counts={counts} to={to} />
    </div>
  );
}

export function ConfirmedFigure({ counts, to }: { counts: Schemas['ConfirmedCounts']; to: FilterLink }) {
  return (
    <div className="space-y-1.5">
      <h3>Quantum-safe, confirmed</h3>
      <RateLine counts={counts} noun="confirmed connection" />
      <CountBar counts={counts} />
      <CountList counts={counts} to={to} completion="endpointConfirmed" />
      <LeftOut counts={counts} to={to} />
    </div>
  );
}

type FigureProps<Counts> = { counts: Counts; to: FilterLink };

/** What clients selected, never what an endpoint could offer. The first figure of the page. */
export function SelectionRow({ counts: selection, to }: FigureProps<Schemas['KeySelectionCounts']>) {
  return (
    <FigureRow
      none="No connections seen yet"
      id="selection"
      title="Are connections using quantum-safe key exchange?"
      rate={rateShare(selection)}
      text={denominatorText(selection, 'encrypted connection')}
    >
      <CountBar counts={selection} className="h-[14px]" />
      <CountList counts={selection} to={to} />
    </FigureRow>
  );
}

/** The share of those that the server itself confirmed: stronger evidence, and usually less of it. */
export function ConfirmedRow({ counts: confirmed, to }: FigureProps<Schemas['ConfirmedCounts']>) {
  return (
    <FigureRow
      none="Nothing confirmed yet"
      id="confirmed"
      title="How many confirmed connections were quantum-safe?"
      rate={rateShare(confirmed)}
      text={denominatorText(confirmed, 'confirmed connection')}
    >
      <CountBar counts={confirmed} className="h-[14px]" />
      <CountList counts={confirmed} to={to} completion="endpointConfirmed" />
      <LeftOut counts={confirmed} to={to} />
    </FigureRow>
  );
}
