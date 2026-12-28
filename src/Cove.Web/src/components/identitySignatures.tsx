import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { identityQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatCount, formatDay, formatDayOf, label, NONE, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { ClassBadge } from './crypto';
import { DataTable, type Column } from './data';

type Source = Schemas['IdentitySource'];
type Use = Schemas['IdentityUse'];

const FILES: Record<Source['origin'], string> = {
  samlMetadata: 'SAML metadata',
  openIdConfiguration: 'OpenID configuration',
  jsonWebKeySet: 'Sign-in key set',
  dnssec: 'DNSSEC records',
};

const FOR: Record<string, string> = {
  identityProvider: 'sign-in provider',
  serviceProvider: 'service',
  idToken: 'ID tokens',
  userInfo: 'user details',
  requestObject: 'sign-in requests',
  clientSignIn: 'client sign-in',
  keySigningKey: 'key signing key',
  zoneSigningKey: 'zone signing key',
  revokedKey: 'withdrawn key',
  parentRecord: 'record in the parent zone',
};

const USES: Record<Use['use'], string> = {
  signing: 'Signing',
  encryption: 'Encryption',
  signingAndEncryption: 'Signing and encryption',
  contentEncryption: 'Content encryption',
  digest: 'Digest',
};

const COLUMNS: Column<Use>[] = [
  {
    header: 'Used for',
    kind: 'wrap',
    cell: (row) => (
      <>
        {USES[row.use]}
        {row.for && <div className="text-xs text-muted">{FOR[row.for] ?? label(row.for)}</div>}
      </>
    ),
  },
  {
    header: 'Algorithm or key',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium break-words">{row.name}</div>
        {(row.certificateName ?? row.keyId) && (
          <div className="text-xs break-all text-muted">{row.certificateName ?? `Key ${row.keyId}`}</div>
        )}
        {row.note && <div className="text-xs text-muted">{row.note}</div>}
      </>
    ),
  },
  {
    header: 'Verdict',
    kind: 'wrap',
    cell: (row) => (
      <>
        <ClassBadge value={row.classification} weakness={row.weaknessReason} />
        {(row.weaknessReason ?? row.unknownReason) && (
          <div className="mt-1 text-xs text-muted">{row.weaknessReason ?? row.unknownReason}</div>
        )}
      </>
    ),
  },
  { header: 'Known from', cell: (row) => (row.basis === 'read' ? 'The key itself' : 'Named in the file') },
  { header: 'Expires', cell: (row) => (row.notAfter ? formatDayOf(row.notAfter) : NONE) },
];

function SourceEntry({ source, onSystem }: { source: Source; onSystem: boolean }) {
  const scoped = useScopedLink();
  const { origin, name, system, unresolvedReason, savedAt, uses } = source;
  const open = uses.filter(({ classification }) => classification === 'classical').length;
  return (
    <li className="border-b border-line py-2">
      <details>
        <summary>
          <span className="font-semibold break-all">{name}</span>{' '}
          <span className="text-muted">
            · {FILES[origin]}
            {savedAt && `, saved ${formatDayOf(savedAt)}`} ·{' '}
            {open > 0 ? `${formatCount(open)} of ${plural(uses.length, 'entry', 'entries')} not quantum-safe` : plural(uses.length, 'entry', 'entries')}
          </span>
        </summary>
        <div className="space-y-2 pt-2">
          {!onSystem && system && (
            <p>
              System:{' '}
              <Link className="link" to={scoped(`/services/${system.id}`)}>
                {system.name}
              </Link>
            </p>
          )}
          {!onSystem && unresolvedReason && <p className="text-muted">System: no match. {unresolvedReason}</p>}
          <DataTable name={`${FILES[origin]} of ${name}`} columns={COLUMNS} rows={uses} rowKey={(_, index) => String(index)} />
        </div>
      </details>
    </li>
  );
}

/**
 * What signs outside TLS, from files somebody uploaded. Nothing where there is none, and nothing for a role that cannot read it: it is an
 * addition to a page that is complete without it.
 */
export function IdentitySignatures({ systemId }: { systemId?: string }) {
  const { site, me, asOf } = useScope();
  const query = useQuery({ ...identityQuery(site, systemId, asOf), enabled: can(me, 'detail.read') });
  if (!query.data || query.data.items.length === 0) return null;
  const { items, cut, namesRead } = query.data;
  const all = items.flatMap(({ uses }) => uses);
  const open = all.filter(({ classification }) => classification === 'classical').length;
  const list = (
    <>
      <p className="text-muted">
        What uploaded files state. These are signatures and token encryption, so they do not count toward the key exchange verdict.
      </p>
      <ul className="border-t border-line">
        {items.map((source) => (
          <SourceEntry key={source.id} source={source} onSystem={systemId !== undefined} />
        ))}
      </ul>
      <p className="text-xs text-muted">
        {cut && `The first ${formatCount(items.length)} are listed. `}Names and numbers follow the IANA registries as of {formatDay(namesRead)}.
      </p>
    </>
  );
  // On the page of a system it is the reference at the foot.
  if (systemId)
    return (
      <details>
        <summary>
          <h2 id="identity" className="inline text-base">
            Sign-in and domain signatures
          </h2>
          <span className="font-normal text-muted">
            {' '}
            · {open > 0 ? `${formatCount(open)} of ${plural(all.length, 'entry', 'entries')} not quantum-safe` : plural(all.length, 'entry', 'entries')}
          </span>
        </summary>
        <div className="mt-3 space-y-3">{list}</div>
      </details>
    );
  return (
    <section aria-labelledby="identity" className="section mt-10">
      <h2 id="identity">Sign-in and domain signatures</h2>
      {list}
    </section>
  );
}
