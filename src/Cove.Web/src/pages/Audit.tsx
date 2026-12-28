import { useInfiniteQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { auditEventsQuery } from '../api/queries';
import { DataTable, type Column } from '../components/data';
import { UrlFilters } from '../components/forms';
import { ASK_FOR_ACCESS, ErrorNotice, LoadMore, Notice, PageTitle, Skeleton } from '../components/ui';
import { can, eitherRole, rolesWith } from '../lib/access';
import { actionText, AUDIT_KINDS, detailText, targetText } from '../lib/audit';
import { formatWhen, NONE, whenHeading } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';

const COLUMNS: Column<Schemas['AuditEvent']>[] = [
  {
    get header() {
      return whenHeading();
    },
    kind: 'tight',
    cell: (row) => formatWhen(row.at),
  },
  {
    header: 'Who',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.actorName}</div>
        {row.actorName !== row.actor && (
          <div className="text-xs text-muted">
            {row.actorKind === 'system' ? `By itself (${row.actor})` : row.actor}
          </div>
        )}
      </>
    ),
  },
  { header: 'What they did', kind: 'wrap', cell: (row) => actionText(row.action) },
  { header: 'To what', kind: 'wrap', cell: targetText },
  { header: 'Details', kind: 'wrap', cell: (row) => row.details.map(detailText).join(', ') || NONE },
];

const KINDS = Object.entries(AUDIT_KINDS).map(([value, text]) => ({ value, text }));
const isKind = (value: string | null): value is Schemas['AuditKind'] => value !== null && value in AUDIT_KINDS;

/** Midnight UTC of a calendar date, moved by whole days. Undefined for anything that is not a date. */
function midnight(date: string | null, days = 0): string | undefined {
  const at = /^\d{4}-\d{2}-\d{2}$/.test(date ?? '') ? Date.parse(`${date}T00:00:00Z`) : NaN;
  return Number.isNaN(at) ? undefined : new Date(at + days * 86_400_000).toISOString();
}

export function Audit() {
  const { me } = useScope();
  return (
    <>
      <PageTitle title="Audit trail">
        What people did in {me.activeSite.name}, and what ran by itself, newest first. Nobody can change it.
      </PageTitle>
      {can(me, 'audit.read') ? (
        <Events />
      ) : (
        <Notice title="Not included in your role" tone="warn">
          Reading the audit trail needs the role {eitherRole(rolesWith('audit.read'))}. {ASK_FOR_ACCESS}
        </Notice>
      )}
    </>
  );
}

function Events() {
  const { site, me } = useScope();
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const kind = params.get('kind');
  const since = params.get('since');
  const until = params.get('until');
  const backwards = !!since && !!until && until < since;
  const filter = {
    who: params.get('who') || undefined,
    kind: isKind(kind) ? kind : undefined,
    from: midnight(since),
    to: midnight(until, 1),
  };
  const query = useInfiniteQuery({ ...auditEventsQuery(site, filter), enabled: !backwards });
  const rows = query.data?.pages.flatMap((page) => page.items) ?? [];
  return (
    <>
      <UrlFilters
        search={{ name: 'who', text: 'Who' }}
        selects={[{ name: 'kind', text: 'Kind of action', options: KINDS }]}
        dates={[
          { name: 'since', text: 'From day (UTC)' },
          { name: 'until', text: 'To day (UTC)' },
        ]}
      />
      <p className="mb-3 text-muted">
        Sign-ins belong to no site, so they are not listed.
        {me.account?.instanceAdministrator && (
          <>
            {' '}
            They are under{' '}
            <Link className="link" to={scoped('/sign-in')}>
              Sign-in
            </Link>
            .
          </>
        )}
      </p>
      {backwards ? (
        <Notice title="The days are in the wrong order">“To day” is earlier than “From day”.</Notice>
      ) : query.isPending ? (
        <Skeleton label="the audit trail" rows={6} showOrbit />
      ) : query.isError && rows.length === 0 ? (
        <ErrorNotice error={query.error} subject="the audit trail" onRetry={() => void query.refetch()} />
      ) : rows.length === 0 ? (
        <Notice title={Object.values(filter).some(Boolean) ? 'No events match these filters' : 'No events yet'}>
          {Object.values(filter).some(Boolean)
            ? 'Clear or change a filter to see others in this site.'
            : 'Nothing recorded in this site.'}
        </Notice>
      ) : (
        <>
          <DataTable name="Audit trail table" columns={COLUMNS} rows={rows} rowKey={(row) => row.id} />
          <LoadMore query={query} />
        </>
      )}
    </>
  );
}
