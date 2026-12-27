import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { addressesOf, countByTimeLeft, inUse, nameOf, timeLeftOf } from '../lib/certificates';
import { formatCount } from '../lib/format';
import { useScopedLink } from '../lib/scope';
import { endText } from '../lib/systems';
import { Address } from './address';
import { useTip } from './tip';

const DOTS = 24;
const NAMED = 4;

/**
 * Certificates in use on five equal stretches of time, one dot each, a cross once expired, and apart from them the
 * ones that renew themselves, as rings. Red is only for the two stretches that need someone to act. Every stretch
 * opens its certificates in the list.
 */
export function CertificateTimeline({
  certificates,
  selected,
}: {
  certificates: readonly Schemas['Certificate'][];
  selected?: string;
}) {
  const scoped = useScopedLink();
  const tip = useTip();
  return (
    <div className="@container relative">
      <ol
        aria-label="Certificates by time left"
        className="grid gap-x-2 gap-y-1 @lg:grid-cols-[repeat(5,minmax(0,1fr))_minmax(0,1.3fr)]"
      >
        {countByTimeLeft(certificates).map(({ id, name, count, urgent }) => {
          const inBand = inUse(certificates)
            .filter((certificate) => timeLeftOf(certificate) === id)
            .sort((a, b) => (a.daysToExpiry ?? 0) - (b.daysToExpiry ?? 0));
          const names = inBand.slice(0, NAMED).map((certificate) => (
            <span key={certificate.id} className="block">
              <Address
                text={nameOf(
                  certificate.subjectCommonName,
                  certificate.subjectAlternativeNames,
                  addressesOf(certificate),
                )}
              />{' '}
              {endText(certificate)}
            </span>
          ));
          const alarm = urgent && count > 0;
          return (
            <li key={id} className={id === 'renews' ? '@lg:pl-6' : undefined}>
              <Link
                to={scoped('/certificates', { left: id })}
                aria-current={selected === id ? 'true' : undefined}
                className={`grid min-h-11 grid-cols-[8.5rem_3rem_1fr] items-center @max-[14rem]:grid-cols-[minmax(0,1fr)_auto_minmax(1.5rem,auto)] gap-x-3 rounded-control px-1 no-underline hover:bg-mist @lg:h-full @lg:grid-cols-1 @lg:grid-rows-[auto_1fr_auto] @lg:pt-1 ${selected === id ? 'bg-selected' : ''}`}
                {...tip.on(
                  count === 0 ? (
                    'No certificates here'
                  ) : (
                    <>
                      {names}
                      {count > NAMED && `and ${formatCount(count - NAMED)} more`}
                    </>
                  ),
                )}
              >
                <span className="text-sm text-muted @lg:order-3 @lg:min-h-12 @lg:pt-1">{name}</span>
                <span className={`text-xl font-bold ${alarm ? 'text-bad' : count === 0 ? 'text-quiet' : ''}`}>
                  {formatCount(count)}
                  <span className="sr-only">{count === 1 ? ' certificate' : ' certificates'}</span>
                </span>
                <span
                  aria-hidden="true"
                  className={`keep-color flex min-h-6 flex-wrap content-end items-end gap-1 pb-1.5 @lg:border-b-3 ${alarm ? 'border-bad' : 'border-line-strong'}`}
                >
                  {count > DOTS ? (
                    <span className={`h-4 w-full rounded-mark ${urgent ? 'bg-bad' : 'bg-muted'}`} />
                  ) : (
                    inBand.map((certificate) =>
                      id === 'expired' ? (
                        <svg key={certificate.id} viewBox="0 0 10 10" className="size-2.5 stroke-bad" strokeWidth="2.6">
                          <path d="M1 1l8 8M9 1L1 9" />
                        </svg>
                      ) : id === 'renews' ? (
                        <span key={certificate.id} className="size-2.5 rounded-full border-2 border-muted" />
                      ) : (
                        <span
                          key={certificate.id}
                          className={`size-2.5 rounded-full ${urgent ? 'bg-bad' : 'bg-muted'}`}
                        />
                      ),
                    )
                  )}
                </span>
              </Link>
            </li>
          );
        })}
      </ol>
      {tip.label}
    </div>
  );
}
