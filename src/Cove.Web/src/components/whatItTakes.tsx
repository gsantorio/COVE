import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { formatCount, formatDayOf } from '../lib/format';
import { useScopedLink } from '../lib/scope';
import { neededBy, TAKES, takesOf } from '../lib/takes';
import { Mark } from './data';

type Endpoint = Schemas['EndpointCapability'];
type Basis = Schemas['TakesBasis'];

const WHERE: Record<Basis['where'], string> = {
  installed: 'Installed software',
  operatingSystem: 'Operating system',
  sshGreeting: 'What the SSH server says of itself',
};

/** From which version, as one sentence. A product whose support ended has none. */
function versions({ canFrom, byDefaultFrom, signaturesFrom }: Basis): string {
  if (!canFrom) return 'No version supports quantum-safe key exchange.';
  return [
    `Supported from ${canFrom}`,
    byDefaultFrom && (byDefaultFrom === canFrom ? 'on by default' : `on by default from ${byDefaultFrom}`),
    signaturesFrom && `quantum-safe signatures from ${signaturesFrom}`,
  ]
    .filter(Boolean)
    .join(', ')
    .concat('.');
}

/** What one server needs, in one piece of advice. Nothing for a server that is quantum-safe or not tested. */
export function WhatItTakes({ endpoint }: { endpoint: Endpoint }) {
  const needed = neededBy(endpoint);
  if (!needed) return null;
  const step = endpoint.takes?.step;
  return (
    <p>
      What it takes: <span className="font-semibold">{TAKES.find(({ value }) => value === needed)?.text}</span>
      {step && <span className="block text-muted">{step}</span>}
    </p>
  );
}

/** The software that decided what a server takes, each with its source. */
export function TakesBasisList({ basis }: { basis: readonly Basis[] }) {
  return (
    <ul className="space-y-2">
      {basis.map((one) => (
        <li key={`${one.product}/${one.found}/${one.where}/${one.source}`} className="[overflow-wrap:anywhere]">
          <span className="font-semibold">{one.found}</span>
          <span className="block text-muted">
            {WHERE[one.where]}
            {one.source && `, from ${one.source}`}
          </span>
          <span className="block text-muted">
            {versions(one)} {one.note}
          </span>
          <a
            href={one.sourceUrl}
            target="_blank"
            rel="noreferrer"
            className="link inline-flex min-h-[24px] items-center"
          >
            {one.product}: source, read {formatDayOf(one.readOn)}
          </a>
        </li>
      ))}
    </ul>
  );
}

/** How much work the servers that are not quantum-safe are. Each count opens its systems. */
export function TakesFigure({ endpoints }: { endpoints: readonly Endpoint[] }) {
  const scoped = useScopedLink();
  const parts = takesOf(endpoints).filter(({ count }) => count > 0);
  if (parts.length === 0) return null;
  const fill = (value: string) => (value === 'notKnown' ? 'fill-unknown' : 'bg-classic');
  return (
    <div className="space-y-1.5">
      <h3 className="text-sm font-normal text-muted">What it takes</h3>
      <div aria-hidden="true" className="keep-color strip h-[9px]">
        {parts.map(({ value, count }) => (
          <div key={value} className={fill(value)} style={{ flexGrow: count, flexBasis: 0 }} />
        ))}
      </div>
      <ul aria-label="What it takes" className="flex flex-wrap gap-x-5 text-sm">
        {parts.map(({ value, short, count }) => (
          <li key={value} className="flex items-center gap-1.5">
            <Mark fill={fill(value)} />
            <Link
              to={scoped('/systems', { takes: value })}
              className="link inline-flex min-h-[24px] items-center max-[711px]:min-h-11"
            >
              {formatCount(count)} {short}
            </Link>
          </li>
        ))}
      </ul>
    </div>
  );
}
