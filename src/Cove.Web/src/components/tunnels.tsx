import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import { tunnelsQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { useScope } from '../lib/scope';
import { Address } from './address';
import { Card } from './charts';
import { DataTable, type Column } from './data';
import { Badge, ErrorNotice, Notice } from './ui';

type Tunnel = Schemas['Tunnel'];

const EXCHANGE = {
  quantumSafe: { tone: 'good', text: 'Quantum-safe' },
  notQuantumSafe: { tone: 'warn', text: 'Not quantum-safe' },
  unknown: { tone: 'unknown', text: 'Not known' },
} as const;

const METHOD: Record<string, string> = {
  presharedKey: 'Preshared key',
  rsa: 'RSA',
  ecdsa: 'ECDSA',
  eddsa: 'EdDSA',
  mlDsa: 'ML-DSA',
  slhDsa: 'SLH-DSA',
  publicKey: 'Certificate or public key',
  eap: 'EAP sign-in',
  other: 'Another or a mixed method',
};
const PROOF = {
  quantumSafe: 'Quantum-safe',
  notQuantumSafe: 'Not quantum-safe',
  sharedKey: 'Holds if the key is long, random and secret',
  unknown: 'Signature algorithm not stated',
} as const;

/** A gateway's own list, its settings and a person's word are three different things, so they are never one number. */
const KNOWN = [
  { text: 'In use', states: ['observed'] },
  { text: 'Configured', states: ['configured'] },
  { text: 'Stated', states: ['declared', 'claimed'] },
];
const knownAs = ({ evidenceState }: Tunnel) =>
  KNOWN.find(({ states }) => states.includes(evidenceState))?.text ?? 'Not known';

/** What a post-quantum preshared key does, said apart: it is not a quantum-safe key exchange. */
function presharedText({ postQuantumPresharedKey: used, keyExchangeState: state }: Tunnel) {
  const also = state === 'quantumSafe' ? '' : ' The key exchange stays as it is.';
  if (used === 'yes')
    return `Its post-quantum preshared key protects recorded traffic if it is long, random and secret.${also}`;
  if (used === 'optional') return 'Its post-quantum preshared key is optional: the tunnel can come up without it.';
  return null;
}

function Exchange({ tunnel }: { tunnel: Tunnel }) {
  const { tone, text } = EXCHANGE[tunnel.keyExchangeState];
  const names = [tunnel.keyExchange.join(' or '), ...tunnel.additionalKeyExchanges].filter(Boolean).join(' + ');
  const said = [tunnel.keyExchangeReason, presharedText(tunnel), ...tunnel.weak.map((weak) => `Weak today: ${weak}`)];
  return (
    <div className="space-y-1">
      <Badge tone={tone}>{text}</Badge>
      {names && <p className="[overflow-wrap:anywhere]">{names}</p>}
      {said.map(
        (line) =>
          line && (
            <p key={line} className="text-sm text-muted">
              {line}
            </p>
          ),
      )}
    </div>
  );
}

const COLUMNS: Column<Tunnel>[] = [
  {
    header: 'Tunnel',
    lead: true,
    kind: 'wrap',
    cell: (tunnel) => (
      <>
        <span className="font-semibold">{tunnel.name}</span>
        <span className="block text-sm text-muted">
          <Address text={tunnel.subject} />
          {tunnel.remoteGateway && (
            <>
              {' to '}
              <Address text={tunnel.remoteGateway} />
            </>
          )}
        </span>
        {tunnel.systemName && tunnel.systemName !== tunnel.subject && (
          <span className="block text-sm text-muted">System: {tunnel.systemName}</span>
        )}
        {tunnel.unresolvedReason && <span className="block text-sm text-muted">{tunnel.unresolvedReason}</span>}
      </>
    ),
  },
  { header: 'Key exchange', wide: true, cell: (tunnel) => <Exchange tunnel={tunnel} /> },
  {
    header: 'Proof of identity',
    cell: ({ authentication, authenticationState }) =>
      authentication ? (
        <>
          {METHOD[authentication] ?? authentication}
          <span className="block text-sm text-muted">{PROOF[authenticationState]}</span>
        </>
      ) : (
        'Not stated'
      ),
  },
  {
    header: 'Known from',
    cell: (tunnel) => (
      <>
        {knownAs(tunnel)}
        <span className="block text-sm text-muted">
          {tunnel.source}
          {tunnel.observedAt && (
            <>
              , <span className="whitespace-nowrap">{formatDayOf(tunnel.observedAt)}</span>
            </>
          )}
        </span>
      </>
    ),
  },
];

const WORST = { notQuantumSafe: 0, unknown: 1, quantumSafe: 2 };

/** Today's tunnels only: an earlier date shows none, because the lists are not kept by date. */
export const useTunnels = () => {
  const { me, site, asOf } = useScope();
  return useQuery({ ...tunnelsQuery(site), enabled: can(me, 'detail.read') && !asOf });
};

/** How many tunnels end at a system. One that is in use and configured is one tunnel. */
export const tunnelsOf = (tunnels: readonly Tunnel[] | undefined, system: string) =>
  new Set(tunnels?.filter(({ systemName }) => systemName === system).map(({ subject, name }) => `${subject}\n${name}`)).size;

export const TUNNELS_ID = 'vpn-tunnels';

/** More than this many are a list to open. The counts above it say what is in it. */
const SHOWN = 4;

export function Tunnels() {
  const query = useTunnels();
  const { hash, key } = useLocation();
  const section = useRef<HTMLDivElement>(null);
  const loaded = query.isSuccess;
  // A system links to its tunnels here: the list opens, and the focus goes there with the page.
  useEffect(() => {
    if (!loaded || hash !== `#${TUNNELS_ID}` || !section.current) return;
    const list = section.current.querySelector('details');
    if (list) list.open = true;
    section.current.focus();
  }, [loaded, hash, key]);
  if (query.isError)
    return <ErrorNotice error={query.error} subject="the VPN tunnels" onRetry={() => void query.refetch()} />;
  if (!query.data || (query.data.items.length === 0 && query.data.earlier === 0)) return null;
  const { items, earlier, cut } = query.data;
  const counts = KNOWN.flatMap(({ text, states }) => {
    const own = items.filter(({ evidenceState }) => states.includes(evidenceState));
    const of = (state: Tunnel['keyExchangeState']) => own.filter((tunnel) => tunnel.keyExchangeState === state).length;
    const parts = [
      [of('notQuantumSafe'), 'not quantum-safe'],
      [of('unknown'), 'not known'],
      [of('quantumSafe'), 'quantum-safe'],
    ] as const;
    if (own.length === 0) return [];
    return [`${text}: ${parts.flatMap(([count, what]) => (count > 0 ? [`${formatCount(count)} ${what}`] : [])).join(', ')}`];
  });
  const table = (
    <DataTable
      name="VPN tunnels table"
      columns={COLUMNS}
      rows={[...items].sort((a, b) => WORST[a.keyExchangeState] - WORST[b.keyExchangeState])}
      rowKey={({ factId }) => factId}
    />
  );
  return (
    <div ref={section} id={TUNNELS_ID} tabIndex={-1} className="scroll-mt-24">
      <Card title="VPN tunnels">
        <p className="text-muted">Not in the numbers above.</p>
        {counts.length > 0 && (
          <ul className="flex flex-wrap gap-x-8 gap-y-1">
            {counts.map((line) => (
              <li key={line}>{line}</li>
            ))}
          </ul>
        )}
        {cut && <Notice title="Not every tunnel is shown">There are more on record than this page reads.</Notice>}
        {items.length > SHOWN ? (
          <details>
            <summary>All {formatCount(items.length)} tunnels</summary>
            {table}
          </details>
        ) : (
          items.length > 0 && table
        )}
        {earlier > 0 && (
          <p className="text-sm text-muted">
            {plural(earlier, 'more tunnel')} only in an older list. They may be down or gone.
          </p>
        )}
      </Card>
    </div>
  );
}
