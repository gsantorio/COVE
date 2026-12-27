import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { Link } from 'react-router';
import { capabilityQuery, certificatesQuery } from '../api/queries';
import { can } from '../lib/access';
import { certificateTally, cutText } from '../lib/certificates';
import { formatCount, formatShareInFull } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { proofTally, tally } from '../lib/systems';

const share = (count: number, total: number) => (total === 0 ? 'None seen yet' : formatShareInFull(count, total));

const serverShare = ({ known, safe, total }: ReturnType<typeof tally>['tls']) =>
  known ? share(safe, total) : 'Not known';

const methods = ({ nist, other, unnamed }: ReturnType<typeof tally>['tls']) =>
  [
    nist > 0 && `${formatCount(nist)} with ML-KEM (a NIST standard)`,
    other > 0 && `${formatCount(other)} with another hybrid (not a NIST standard)`,
    unnamed > 0 && `${formatCount(unnamed)} not named by the scan`,
  ]
    .filter(Boolean)
    .join(', ');

/**
 * The server figure by kind of server and by method, and the certificates. A server that accepts and a server that
 * only offers are different evidence, and certificates are a separate job.
 */
export function Breakdown() {
  const scope = useScope();
  const scoped = useScopedLink();
  const allowed = can(scope.me, 'certificates.read');
  const capability = useQuery(capabilityQuery(scope));
  const certificates = useQuery({ ...certificatesQuery(scope.site, {}), enabled: allowed });
  // The server figure on the same page says why when it could not be loaded, or when there is nothing to split.
  if (!capability.data || capability.data.endpoints.length === 0) return null;
  const { tls, ssh } = tally(capability.data.endpoints);
  const { unsafe } = proofTally(capability.data.endpoints);
  const certified = certificateTally(certificates.data?.items ?? []);
  const rows: { key: string; term: ReactNode; value: string; note: string }[] = [
    ...(tls.total > 0
      ? [
          {
            key: 'tls',
            term: 'TLS servers that accept quantum-safe',
            value: serverShare(tls),
            note: [
              tls.known && methods(tls),
              unsafe > 0 && `${formatCount(unsafe)} of them with a certificate that is not quantum-safe`,
            ]
              .filter(Boolean)
              .join('. '),
          },
        ]
      : []),
    ...(ssh.total > 0
      ? [
          {
            key: 'ssh',
            term: 'SSH logins that offer quantum-safe',
            value: serverShare(ssh),
            note: ssh.known ? methods(ssh) : '',
          },
        ]
      : []),
    {
      key: 'certificates',
      term: allowed ? (
        <Link to={scoped('/certificates')} className="inline-flex min-h-[24px] items-center">
          Quantum-safe certificates
        </Link>
      ) : (
        'Quantum-safe certificates'
      ),
      value: !allowed
        ? 'Not in your role'
        : certificates.isPending
          ? 'Loading'
          : certificates.isError
            ? 'Could not be loaded'
            : share(certified.safe, certified.total),
      note: [
        certificates.data?.cut && cutText(certificates.data.items.length),
        certified.unknown > 0 && `${formatCount(certified.unknown)} with a method that is not known`,
      ]
        .filter(Boolean)
        .join(' '),
    },
  ];
  return (
    <section aria-labelledby="breakdown" className="section">
      <h2 id="breakdown">TLS, SSH and certificates</h2>
      <dl>
        {rows.map(({ key, term, value, note }) => (
          <div
            key={key}
            className="grid gap-x-4 border-b border-line py-1.5 last:border-b-0 @lg:grid-cols-[minmax(0,1fr)_auto] @4xl:grid-cols-[18rem_11rem_1fr]"
          >
            <dt>{term}</dt>
            <dd className="font-semibold tabular-nums">{value}</dd>
            {note && <dd className="text-muted @lg:col-span-2 @4xl:col-span-1">{note}</dd>}
          </div>
        ))}
      </dl>
    </section>
  );
}
