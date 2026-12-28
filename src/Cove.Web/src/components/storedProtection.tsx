import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { Link, useLocation } from 'react-router';
import type { Schemas } from '../api/client';
import { capabilityQuery, storedProtectionQuery } from '../api/queries';
import { formatCount, formatDayOf, label, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { listedAs } from '../lib/systems';
import { DataTable, QueryView, type Column } from './data';
import { Badge, Notice, type Tone } from './ui';

type S = Schemas;
type Item = S['StoredItem'];

const RESULTS: Record<S['StoredResult'], { text: string; tone: Tone }> = {
  notQuantumSafe: { text: 'Not quantum-safe', tone: 'warn' },
  weakToday: { text: 'Weak today', tone: 'warn' },
  notKnown: { text: 'Not known', tone: 'unknown' },
  quantumSafe: { text: 'Quantum-safe', tone: 'good' },
  notAtRisk: { text: 'Not at risk', tone: 'neutral' },
};
const KINDS = [
  { kind: 'storage', text: 'Stored data' },
  { kind: 'signing', text: 'Signers' },
  { kind: 'keys', text: 'Keys in key services' },
] as const;
const PARTS: Record<S['StoredPart']['part'], string> = {
  cipher: 'Data',
  keyWrapping: 'Its key',
  signature: 'Signature',
  trustAnchor: 'Trust anchor',
  key: 'Type',
};
const PROVIDERS: Record<S['StoredKey']['provider'], string> = {
  aws: 'AWS KMS',
  azure: 'Azure Key Vault',
  google: 'Google Cloud KMS',
};

export const STORED_HASH = '#stored';

type Row = { text: string; count: S['StoredCount'] };
/** A result that nothing has says nothing, so it takes no column. */
const countColumns = (rows: readonly Row[]): Column<Row>[] => [
  { header: 'What', cell: ({ text }) => <span className="font-medium">{text}</span> },
  ...(Object.keys(RESULTS) as S['StoredResult'][])
    .filter((result) => rows.some(({ count }) => count[result] > 0))
    .map(
      (result): Column<Row> => ({
        header: RESULTS[result].text,
        kind: 'number',
        cell: ({ count }) => formatCount(count[result]),
      }),
    ),
];

function Counts({ summary }: { summary: S['StoredSummary'] }) {
  const rows = KINDS.map(({ kind, text }) => ({ text, count: summary[kind] })).filter(({ count }) => count.total > 0);
  return (
    <DataTable
      name="Stored data, signing and keys by result"
      columns={countColumns(rows)}
      rows={rows}
      rowKey={({ text }) => text}
    />
  );
}

const TEMPLATE = 'the owner template “How stored data and backups are encrypted, and where the keys are”';

/** What the numbers alone do not say. */
function Notes({ summary, advice = false }: { summary: S['StoredSummary']; advice?: boolean }) {
  const { secretAfterThreat, anchorsFixed, keysNotPlaced, systemsNotStated } = summary;
  const notes = [
    secretAfterThreat > 0 &&
      `${plural(secretAfterThreat, 'data set')} not quantum-safe must stay secret past the threat date.`,
    anchorsFixed > 0 &&
      `${plural(anchorsFixed, 'signer')} not quantum-safe ${anchorsFixed === 1 ? 'has' : 'have'} a trust anchor that cannot be updated.`,
    keysNotPlaced > 0 && `${plural(keysNotPlaced, 'key')} not tied to a system.${advice ? ` To tie one, name it as keyReference in ${TEMPLATE}.` : ''}`,
    !!systemsNotStated && `${plural(systemsNotStated, 'system')} without a statement about stored data: not known.`,
  ].filter((note) => note !== false);
  return notes.length === 0 ? null : (
    <ul className="list-disc space-y-0.5 pl-5">
      {notes.map((note) => (
        <li key={note}>{note}</li>
      ))}
    </ul>
  );
}

const hasAny = ({ storage, signing, keys }: S['StoredSummary']) => storage.total + signing.total + keys.total > 0;

/** Owners' statements are not kept by date, so an earlier one shows the same. */
const TODAYS = 'These are today’s statements.';

/** For All figures: the numbers and the way to the rows behind them. */
export function StoredFigures() {
  const { site, asOf } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(storedProtectionQuery(site));
  return (
    <section aria-labelledby="stored" className="section">
      <h2 id="stored">Stored data, signing and keys</h2>
      <QueryView query={query} subject="stored data">
        {({ summary }) => (
          <div className="space-y-3">
            {asOf && <p className="text-muted">{TODAYS}</p>}
            {hasAny(summary) ? <Counts summary={summary} /> : <p className="text-muted">Not known: nobody stated it yet.</p>}
            <Notes summary={summary} />
            <Link className="link" to={scoped('/inventory/exposure') + STORED_HASH}>
              See them in Exposure
            </Link>
          </div>
        )}
      </QueryView>
    </section>
  );
}

function What({ item }: { item: Item }) {
  const { kind, key, name, about } = item;
  const detail =
    kind === 'key' && key
      ? [PROVIDERS[key.provider], key.state && label(key.state), key.inHsm && 'in an HSM']
      : [about && label(about)];
  return (
    <>
      <div className="font-medium">{name ?? (kind === 'storage' ? 'Data set not stated' : 'No name')}</div>
      <div className="text-xs text-muted">{detail.filter(Boolean).join(', ')}</div>
    </>
  );
}

function Parts({ item }: { item: Item }) {
  return (
    <ul className="space-y-1">
      {item.parts.map(({ part, stated, result, reason }) => (
        <li key={part}>
          {PARTS[part]}: {stated ?? 'not stated'} <Badge tone={RESULTS[result].tone}>{RESULTS[result].text}</Badge>
          {/* "Not stated" and what a quantum computer does not break need no more words. */}
          {stated !== null && result !== 'quantumSafe' && result !== 'notAtRisk' && <div className="text-xs text-muted">{reason}</div>}
        </li>
      ))}
    </ul>
  );
}

const rotationText = ({ rotation }: S['StoredKey']) =>
  rotation === null
    ? 'Rotation not known'
    : rotation === 'off'
      ? 'No automatic rotation'
      : rotation === 'on'
        ? 'Rotates automatically'
        : `Rotates every ${plural(Number(rotation), 'day')}`;

function Change({ item }: { item: Item }) {
  const { kind, key, protectUntil, secretAfterThreat, anchorUpdatable, updatePath, result } = item;
  if (kind === 'key') return key && rotationText(key);
  if (kind === 'storage')
    return (
      <>
        {protectUntil ? `Secret until ${formatDayOf(protectUntil)}` : 'Secrecy date not stated'}
        {secretAfterThreat && result !== 'quantumSafe' && result !== 'notAtRisk' && (
          <div className={result === 'notQuantumSafe' ? 'text-xs font-semibold text-bad' : 'text-xs text-muted'}>
            Past the threat date
          </div>
        )}
      </>
    );
  return (
    <>
      {anchorUpdatable === null
        ? 'Not stated if the anchor can be updated'
        : anchorUpdatable
          ? 'Anchor can be updated'
          : 'Anchor cannot be updated'}
      {updatePath && <div className="text-xs text-muted">{updatePath}</div>}
    </>
  );
}

/** The name of a system or service, with the way to its page. A system without a server address has none. */
export function SubjectLink({ name, systemId, serviceId }: { name: string; systemId: string | null; serviceId: string | null }) {
  const scope = useScope();
  const scoped = useScopedLink();
  const { data } = useQuery(capabilityQuery(scope));
  const to = serviceId
    ? scoped(`/services/${serviceId}`)
    : systemId && data?.endpoints.some((endpoint) => listedAs(endpoint) === name)
      ? scoped('/systems', { system: name })
      : undefined;
  return to ? <Link to={to}>{name}</Link> : name;
}

function Places({ item }: { item: Item }) {
  if (item.places.length === 0) return <Badge tone="unknown">Not placed</Badge>;
  return item.places.map(({ name, subjectType, systemId, serviceId, assetId }) => (
    <div key={`${subjectType} ${name}`}>
      <SubjectLink name={name} systemId={systemId} serviceId={serviceId} />
      {!systemId && !serviceId && !assetId && subjectType !== 'product' && (
        <div className="text-xs text-warn">Not matched to the inventory</div>
      )}
    </div>
  ));
}

const COLUMNS: Column<Item>[] = [
  { header: 'What', kind: 'wrap', cell: (item) => <What item={item} /> },
  { header: 'Belongs to', kind: 'wrap', cell: (item) => <Places item={item} /> },
  { header: 'Protected with', kind: 'wrap', wide: true, cell: (item) => <Parts item={item} /> },
  { header: 'Lifetime and change', kind: 'wrap', cell: (item) => <Change item={item} /> },
];
const HEADINGS: Record<Item['kind'], string> = { storage: 'Stored data', signing: 'Signers', key: 'Keys in key services' };
const ORDER: Item['kind'][] = ['storage', 'signing', 'key'];

/** The worst there is, to stand beside the name of the closed section. Not known is said, not left out. */
function worstOf({ storage, signing, keys }: S['StoredSummary']): string {
  const of = (result: S['StoredResult']) => storage[result] + signing[result] + keys[result];
  const worst = (Object.keys(RESULTS) as S['StoredResult'][]).filter((result) => result !== 'quantumSafe' && result !== 'notAtRisk' && of(result) > 0);
  if (worst.length > 0) return worst.map((result) => `${formatCount(of(result))} ${RESULTS[result].text.toLowerCase()}`).join(', ');
  return storage.total + signing.total + keys.total === 0 ? 'not known' : 'nothing to fix';
}

/** For the page of a system: closed, with its worst in view. */
export function StoredProtectionFold({ serviceId }: { serviceId: string }) {
  const query = useQuery(storedProtectionQuery(useScope().site, serviceId));
  return (
    <details>
      <summary>
        <h2 id="stored" className="inline text-base">
          Stored data and signing
        </h2>
        {query.data && <span className="font-normal text-muted"> · {worstOf(query.data.summary)}</span>}
      </summary>
      <div className="mt-3">
        <StoredList serviceId={serviceId} />
      </div>
    </details>
  );
}

/** Every statement and key of the site with its result. */
export function StoredProtection({ settled }: {
  /** What stands above has its height, so a link to this section stays on it. */
  settled: boolean;
}) {
  const { hash, key } = useLocation();
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (settled && hash === STORED_HASH) heading.current?.focus();
  }, [settled, hash, key]);
  return (
    <section aria-labelledby="stored" className="section">
      <h2 ref={heading} id="stored" tabIndex={-1}>
        Stored data, signing and keys
      </h2>
      <StoredList />
    </section>
  );
}

function StoredList({ serviceId }: { serviceId?: string }) {
  const { site, asOf } = useScope();
  const query = useQuery(storedProtectionQuery(site, serviceId));
  return (
    <QueryView query={query} subject="stored data">
      {({ items, summary, detailHidden, cut, total }) =>
        !hasAny(summary) ? (
          <Notice title="Not known">
            Nobody stated how data is stored or what signs software. Owners state it in {TEMPLATE} and in “What signs sign-ins, software, firmware and updates”.
          </Notice>
        ) : (
          <div className="space-y-3">
            <p className="text-muted">
              Stated by owners or listed by key services, not seen in use.{asOf && ` ${TODAYS}`}
            </p>
            {!serviceId && <Counts summary={summary} />}
            {!serviceId && <Notes summary={summary} advice={!detailHidden} />}
            {!detailHidden && (
              <DataTable
                name="Stored data and signing table"
                columns={serviceId ? COLUMNS.filter(({ header }) => header !== 'Belongs to') : COLUMNS}
                rows={ORDER.flatMap((kind) => items.filter((item) => item.kind === kind))}
                rowKey={(item) => item.id}
                group={{ of: (item) => item.kind, heading: (kind) => HEADINGS[kind as Item['kind']] }}
              />
            )}
            {cut && <p className="text-muted">The first {formatCount(items.length)} of {formatCount(total)}, worst first.</p>}
          </div>
        )
      }
    </QueryView>
  );
}
