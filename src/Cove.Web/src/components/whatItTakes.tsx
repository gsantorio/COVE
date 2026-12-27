import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { formatCount, formatDate } from '../lib/format';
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
  if (!canFrom) return 'No version of it can.';
  return [
    `Can from ${canFrom}`,
    byDefaultFrom && (byDefaultFrom === canFrom ? 'on by default' : `on by default from ${byDefaultFrom}`),
    signaturesFrom && `quantum-safe signatures from ${signaturesFrom}`,
  ]
    .filter(Boolean)
    .join(', ')
    .concat('.');
}

/** What one server needs, and on request what that rests on. Nothing for a server that is quantum-safe or not tested. */
export function WhatItTakes({ endpoint }: { endpoint: Endpoint }) {
  const needed = neededBy(endpoint);
  if (!needed) return null;
  const { step, basis = [] } = endpoint.takes ?? {};
  return (
    <div className="max-w-[var(--cove-measure)] text-sm">
      <p>
        What it takes: <span className="font-semibold">{TAKES.find(({ value }) => value === needed)?.text}</span>
        {step && <span className="block text-muted">{step}</span>}
      </p>
      {basis.length > 0 && (
        <details>
          <summary className="w-fit text-muted">What this rests on</summary>
          <ul className="mb-1 space-y-2 pl-[1.35rem]">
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
                  {one.product}: source, read {formatDate(one.readOn)}
                </a>
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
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
