import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { can } from '../lib/access';
import { formatAge, formatUtc, label, NONE, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { Badge, type Tone } from './ui';

type Source = Schemas['SourceStatus'];

const STATUS: Record<Source['status'], { tone: Tone; text: string }> = {
  fresh: { tone: 'good', text: 'Connected' },
  stale: { tone: 'warn', text: 'Out of date' },
  failed: { tone: 'bad', text: 'Failing' },
  neverRun: { tone: 'unknown', text: 'Waiting for its first delivery' },
  paused: { tone: 'neutral', text: 'Paused' },
};

const SourceStatusBadge = ({ status }: { status: Source['status'] }) => (
  <Badge tone={STATUS[status].tone}>{STATUS[status].text}</Badge>
);

/** Fixture and live verification are different claims. A missing value is the weakest one. */
export function verificationText(value: Source['verification']): string {
  if (value === 'live') return 'Live verified';
  if (value === 'fixture') return 'Fixture verified only';
  return 'Not verified';
}

const FAILURE: Record<string, string> = {
  delivery_exhausted: 'This delivery failed after several tries. Nothing from it was saved.',
  credential_unavailable: 'The stored credential was not found on the COVE server.',
  login_failed: 'The server refused the sign-in. Check the account and the stored credential.',
  permission_denied: 'The account lacks permission to read everything this connection needs.',
  source_unavailable: 'The server did not answer.',
  interrupted_transfer: 'The connection broke off before everything was read.',
  invalid_configuration: 'The connection settings are incomplete or not valid.',
  no_acceptable_rows: 'No record in the delivery could be accepted.',
  unsupported_schema: 'This version cannot read the layout of the delivery.',
  adapter_changed: 'An update was installed between the check and the save. Check the file again.',
  source_identity_changed: 'The server is not the same one as before.',
  invalid_checkpoint: 'The run could not continue from where the last one stopped. Run the connection in full.',
  malformed_document: 'The file is damaged or is not the kind of file this connection reads.',
  missing_field: 'The file lacks a required field.',
  invalid_value: 'The file holds a value that is not valid.',
  prohibited_content: 'The file holds something that must not be stored here, such as a private key or a password.',
  limit_exceeded: 'The delivery is larger than the limit.',
};
/** Why the last run failed, in words. The API gives a code; one this console does not know is still shown. */
export const failureText = (code: string) => FAILURE[code] ?? `The last run failed: ${label(code).toLowerCase()}.`;

// What is wrong with a connection, inside a sentence, so the dot's color is never the only sign of it.
const PROBLEM: Record<Source['status'], string> = {
  fresh: 'is delivering',
  failed: 'failed',
  stale: 'is out of date',
  neverRun: 'has never delivered',
  paused: 'is paused',
};

/**
 * One sentence that says whether evidence is arriving. It names what is wrong unless `listed`: then the connections
 * that need attention stand right under it.
 */
function headline(sources: readonly Source[], listed: boolean): { mark: string; text: string } {
  if (sources.length === 0) return { mark: 'bg-warn', text: 'No connection reports for this site yet' };
  const off = sources.filter(({ status }) => status !== 'fresh');
  const all = plural(sources.length, 'connection');
  if (off.length === 0) return { mark: 'bg-teal', text: `${all}, all delivering` };
  const named = off
    .slice(0, 2)
    .map(({ name, status }) => `${name} ${PROBLEM[status]}`)
    .join(', ');
  const more = off.length > 2 ? `, and ${off.length - 2} more` : '';
  return {
    mark: off.some(({ status }) => status === 'failed') ? 'bg-bad' : 'bg-warn',
    text: `${off.length} of ${all} ${off.length === 1 ? 'needs' : 'need'} attention${listed ? '' : `: ${named}${more}`}`,
  };
}

/** What each connection last did: its state, its name, its last delivery, and why it failed. */
export const SourceLines = ({ label: name, sources }: { label: string; sources: readonly Source[] }) => (
  <ul className="space-y-1.5" aria-label={name}>
    {sources.map((source) => (
      <li key={source.code} className="flex flex-wrap items-center gap-x-2">
        <SourceStatusBadge status={source.status} />
        <span className="font-medium text-navy">{source.name}</span>
        <span className="text-xs text-muted">
          {source.lastSuccessfulRunAt ? `last delivery ${formatUtc(source.lastSuccessfulRunAt)}` : 'no delivery yet'}
          {' · '}
          {verificationText(source.verification)}
        </span>
        {source.status === 'failed' && source.lastFailure && (
          <span className="text-xs text-bad">{failureText(source.lastFailure)}</span>
        )}
      </li>
    ))}
  </ul>
);

/**
 * Whether evidence is arriving. Without `details` it is the one line: for a page that lists the connections elsewhere.
 */
export function FreshnessBanner({
  freshness: { sources, latestObservationAt, latestIngestAt },
  asOf,
  details = true,
}: {
  freshness: Schemas['Freshness'];
  asOf: string;
  details?: boolean;
}) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const { mark, text } = headline(sources, details);
  const off = sources.filter(({ status }) => status !== 'fresh');
  return (
    <section aria-label="Evidence freshness" className="-mt-2 space-y-1.5">
      <div className="flex flex-wrap items-baseline gap-x-6 gap-y-1">
        <p className="flex items-center gap-2 font-semibold">
          <span aria-hidden="true" className={`keep-color size-2 shrink-0 rounded-full ${mark}`} />
          {text}
        </p>
        <p className="text-muted">
          {latestObservationAt
            ? `Newest traffic seen is ${formatAge(latestObservationAt, asOf)}`
            : 'No traffic seen yet'}
          {latestIngestAt && `. Last delivery is ${formatAge(latestIngestAt, asOf)}`}.
        </p>
      </div>
      {details && off.length > 0 && <SourceLines label="Connections that need attention" sources={off} />}
      {details && sources.length > 0 && can(me, 'connectors.read') && (
        <p>
          <Link className="link" to={scoped('/integrations')}>
            See every connection
          </Link>
        </p>
      )}
    </section>
  );
}

/** "5 h ago", for a sentence about the last delivery. */
export const agoText = (at: string, asOf: string) => formatAge(at, asOf).replace(/ old$/, ' ago');

export function countsText(counts: Schemas['ImportCounts'] | null | undefined): string {
  if (!counts) return NONE;
  return (['accepted', 'rejected', 'duplicate', 'unresolved'] as const)
    .map((key) => `${counts[key]} ${label(key).toLowerCase()}`)
    .join(', ');
}
