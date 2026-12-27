import { useQuery } from '@tanstack/react-query';
import { ApiProblem, type Schemas } from '../api/client';
import { evidenceQuery, observationQuery } from '../api/queries';
import { formatUtc, label, NONE } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { Address } from './address';
import { ClassBadge, CompletionBadge, MatchBadge } from './crypto';
import { SidePanel } from './SidePanel';
import { PROTECTION } from './traffic';
import { Badge, Definition, ErrorNotice, Notice, Skeleton } from './ui';

/** The drawer's address is the URL, so a shared link asks the server again before showing anything. */
export function EvidenceDrawer() {
  const [params, patch] = useUrlState();
  const id = params.get('observation');
  if (!id) return null;
  return (
    <SidePanel
      key={id}
      title="Evidence"
      returnFocusSelector={`[data-observation-id="${CSS.escape(id)}"]`}
      onClose={() => patch({ observation: undefined, evidence: undefined })}
    >
      <ObservationEvidence id={id} />
    </SidePanel>
  );
}

function ObservationEvidence({ id }: { id: string }) {
  const scope = useScope();
  const query = useQuery(observationQuery(scope, id));
  if (query.isPending) return <Skeleton label="evidence" rows={8} showOrbit />;
  if (query.isError)
    return <ErrorNotice error={query.error} subject="this connection" onRetry={() => void query.refetch()} />;
  return <Detail data={query.data} />;
}

function Detail({ data }: { data: Schemas['ObservationDetail'] }) {
  const [params, patch] = useUrlState();
  const { matched, client, server } = data;
  const evidenceId = params.get('evidence');

  return (
    <div className="space-y-5">
      <div className="space-y-2">
        <p className="text-base font-semibold">
          <Address text={client.name ?? client.computer} /> →{' '}
          <Address
            text={`${server.name ?? server.address ?? 'unknown server'}${server.port == null ? '' : `:${server.port}`}`}
          />
        </p>
        <div className="flex flex-wrap gap-1.5">
          <Badge tone={PROTECTION[data.protection].tone}>{PROTECTION[data.protection].text}</Badge>
          {/* "Unknown" alone, beside the protection, would not say what is unknown. */}
          {data.handshakeCompletion === 'unknown' ? (
            <Badge tone="unknown">Completion not known</Badge>
          ) : (
            <CompletionBadge value={data.handshakeCompletion} />
          )}
          <MatchBadge value={data.matchStatus} />
        </div>
      </div>

      <section aria-labelledby="facts-title">
        <h3 id="facts-title" className="mb-1.5">
          Supporting values
        </h3>
        <ul className="panel divide-y divide-line">
          {data.facts.map((fact, index) => (
            <li key={index} className="px-3 py-2">
              <Fact fact={fact} />
            </li>
          ))}
          {data.facts.length === 0 && <li className="px-3 py-2 text-muted">No values recorded for this connection.</li>}
        </ul>
      </section>

      <section aria-labelledby="source-title">
        <h3 id="source-title" className="mb-1.5">
          Who reported it, and when
        </h3>
        <dl className="grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-2">
          <Definition term="Reported by">
            {data.source.name} ({data.source.code})
          </Definition>
          <Definition term="Rule version">Listed with each assessment on the finding</Definition>
          <Definition term="Seen">{formatUtc(data.observedAt, 'source')}</Definition>
          <Definition term="Received">{formatUtc(data.ingestedAt, 'source')}</Definition>
          {data.firstSeen && <Definition term="First seen">{formatUtc(data.firstSeen, 'source')}</Definition>}
          {data.lastSeen && <Definition term="Last seen">{formatUtc(data.lastSeen, 'source')}</Definition>}
          <Definition term="Program">{client.process ?? 'Not known'}</Definition>
          <Definition term="Client release">{client.release ?? 'Not known'}</Definition>
          <Definition term="Server’s identity checked">{label(data.peerVerification)}</Definition>
          <Definition term="Limits of the recording">{data.captureQuality.map(label).join(', ') || 'None reported'}</Definition>
        </dl>
      </section>

      <section aria-labelledby="match-title">
        <h3 id="match-title" className="mb-1.5">
          What it was matched to
        </h3>
        <dl className="grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-2">
          <Definition term="Service">{matched.serviceName ?? 'Not matched'}</Definition>
          <Definition term="Path step">{matched.segmentName ?? 'Not matched'}</Definition>
          <Definition term="Machine">
            <Address text={matched.assetName ?? 'Not matched'} />
          </Definition>
          <Definition term="Server address">
            <Address text={matched.endpoint ?? 'Not matched'} />
          </Definition>
        </dl>
        <p className="mt-2 text-xs font-medium text-muted">Why it was placed here</p>
        <TextList items={matched.reasons} empty="No reason recorded." />
      </section>

      <section aria-labelledby="uncertainty-title">
        <h3 id="uncertainty-title" className="mb-1">
          What is not certain
        </h3>
        <TextList items={data.uncertainty} empty="Nothing noted." />
      </section>

      <section aria-labelledby="revisions-title">
        <h3 id="revisions-title" className="mb-1.5">
          Revision history
        </h3>
        <ol className="panel divide-y divide-line">
          {data.revisions.map((revision) => (
            <li key={revision.evidenceId} className="space-y-3 px-3 py-2">
              <div className="flex flex-wrap items-start justify-between gap-2">
                <div>
                  <p className="font-medium">
                    Revision {revision.sourceRevision} {revision.evidenceId === data.evidenceId && <Badge>Current</Badge>}
                  </p>
                  <p className="text-xs text-muted">
                    Seen {formatUtc(revision.observedAt, 'source')} · received {formatUtc(revision.ingestedAt, 'source')}
                  </p>
                  <p className="text-xs">
                    {revision.changedFields.length ? `Changed: ${revision.changedFields.join(', ')}` : 'No changed fields'}
                  </p>
                </div>
                <button
                  type="button"
                  className="btn"
                  aria-label={`${revision.evidenceId === evidenceId ? 'Hide' : 'View'} source record for revision ${revision.sourceRevision}`}
                  aria-expanded={revision.evidenceId === evidenceId}
                  onClick={() =>
                    patch(
                      { evidence: revision.evidenceId === evidenceId ? undefined : revision.evidenceId },
                      { replace: true },
                    )
                  }
                >
                  {revision.evidenceId === evidenceId ? 'Hide source record' : 'View source record'}
                </button>
              </div>
              {revision.evidenceId === evidenceId && <SourceRecord id={evidenceId} />}
            </li>
          ))}
        </ol>
      </section>

      {evidenceId && !data.revisions.some((revision) => revision.evidenceId === evidenceId) && (
        <Notice alert title="Source record not found">
          The linked record is not a revision of this connection.
        </Notice>
      )}
    </div>
  );
}

function Fact({ fact }: { fact: Schemas['Fact'] }) {
  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="font-medium">{label(fact.function)}</p>
        <ClassBadge value={fact.classification} weakness={fact.weaknessReason} />
      </div>
      <dl className="mt-1.5 grid grid-cols-2 gap-x-6 gap-y-1.5 sm:grid-cols-3">
        <Definition term="Value">
          <span className="font-mono">{fact.value ?? 'Not known'}</span>
        </Definition>
        <Definition term="Number in the protocol">
          <span className="font-mono">{fact.rawId ?? NONE}</span>
        </Definition>
        <Definition term="Kind of method">
          {fact.family ?? NONE}
          {!!fact.components?.length && ` (${fact.components.join(' + ')})`}
        </Definition>
        <Definition term="How it is known">{label(fact.evidenceState)}</Definition>
        <Definition term="Read from">
          {label(fact.method)}, {label(fact.role).toLowerCase()}
        </Definition>
        <Definition term="Method list used">{fact.registryVersion ?? NONE}</Definition>
      </dl>
      {fact.reason && <p className="mt-1.5 text-muted">Reason: {fact.reason}</p>}
      {fact.weaknessReason && <p className="mt-1.5 text-muted">{fact.weaknessReason}</p>}
    </>
  );
}

function TextList({ items, empty }: { items: readonly string[]; empty: string }) {
  if (items.length === 0) return <p className="text-muted">{empty}</p>;
  return (
    <ul className="list-disc pl-5 [overflow-wrap:anywhere]">
      {items.map((item, index) => (
        <li key={index}>{item}</li>
      ))}
    </ul>
  );
}

function SourceRecord({ id }: { id: string }) {
  const { site } = useScope();
  const query = useQuery(evidenceQuery(site, id));
  return (
    <section aria-labelledby="record-title">
      <h3 id="record-title" className="mb-1.5">
        Source record
      </h3>
      {query.isPending ? (
        <Skeleton label="source record" showOrbit />
      ) : query.isError ? (
        <EvidenceError error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <RecordTable data={query.data} />
      )}
    </section>
  );
}

function EvidenceError({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  if (error instanceof ApiProblem && error.status === 403) {
    return (
      <Notice alert tone="warn" title="You are not entitled to view source evidence">
        The values above stay visible. Source records need a separate evidence entitlement in this site.
      </Notice>
    );
  }
  if (error instanceof ApiProblem && error.status === 404) {
    return (
      <Notice alert title="Source record not found">
        It may have passed its retention period, or it does not belong to this site.
      </Notice>
    );
  }
  return <ErrorNotice error={error} subject="the source record" onRetry={onRetry} />;
}

const RETAINED: Record<Schemas['Evidence']['retained'], string> = {
  original: 'Original record',
  extract: 'Permitted extract only',
  locatorOnly: 'Locator only, no content kept',
};

const extractText = (value: unknown): string =>
  value === null || value === undefined ? NONE : typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value);

function RecordTable({ data }: { data: Schemas['Evidence'] }) {
  const entries = Object.entries(data.extract);
  return (
    <div className="space-y-3">
      <dl className="grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-2">
        <Definition term="Record kind">{data.recordKind}</Definition>
        <Definition term="Native key">{data.nativeKey}</Definition>
        <Definition term="Source revision">
          {data.sourceRevision} ({data.revisionMethod === 'source' ? 'given by the source' : 'derived from the digest'})
        </Definition>
        <Definition term="Row locator">{data.rowLocator}</Definition>
        <Definition term="Delivery">
          {data.import.id}, received {formatUtc(data.import.receivedAt, 'source')}
        </Definition>
        <Definition term="Adapter">
          {data.source.adapterKind} {data.source.adapterVersion}
          {data.source.schemaVersion && `, schema ${data.source.schemaVersion}`}
        </Definition>
        <Definition term="Retained">{RETAINED[data.retained]}</Definition>
        <Definition term="Content digest">
          <span className="font-mono">{data.contentDigest}</span>
        </Definition>
      </dl>
      {entries.length === 0 ? (
        <Notice title="No extract was kept">Use the row locator and digest to find the record at its source.</Notice>
      ) : (
        <table className="data-table panel">
          <caption className="mb-1 text-left text-xs font-medium text-muted">Permitted extract, shown as plain text</caption>
          <tbody>
            {entries.map(([key, value]) => (
              <tr key={key}>
                <th scope="row" className="align-top">
                  {key}
                </th>
                <td className="font-mono [overflow-wrap:anywhere] whitespace-pre-wrap">{extractText(value)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
