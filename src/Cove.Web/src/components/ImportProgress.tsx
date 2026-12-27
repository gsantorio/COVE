import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { useEffect, useEffectEvent, type ReactNode } from 'react';
import type { Schemas } from '../api/client';
import { useRefreshSite } from '../api/mutations';
import { importErrorsQuery, importQuery, isActive } from '../api/queries';
import { formatUtc, label, plural } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { CoveMark } from './Brand';
import { DataTable, QueryView } from './data';
import { countsText } from './freshness';
import { ImportStatus } from './status';
import { ErrorNotice, LoadMore, Notice, Skeleton } from './ui';

/** Follows one run to its end: outcome, counts, the reason for a failure, and the rows that were reported. */
export function ImportProgress({ id, action }: { id: string; action?: (run: Schemas['ImportRun']) => ReactNode }) {
  const { site } = useScope();
  const query = useQuery(importQuery(site, id));
  const refresh = useRefreshSite();
  const status = query.data?.status;
  const finished = status !== undefined && !isActive(status);
  const onFinished = useEffectEvent(() => void refresh());
  useEffect(() => {
    if (finished) onFinished();
  }, [finished]);
  return (
    <section aria-label={`Delivery ${id}`} className="space-y-3">
      <QueryView query={query} subject={`delivery ${id}`}>
        {(run) => (
          <>
            <p role="status" className="flex flex-wrap items-center gap-2">
              {isActive(run.status) && <CoveMark loading className="size-6 shrink-0" />}
              <ImportStatus value={run.status} />
              {run.mode === 'preview' && <span>Preview only, nothing is saved yet</span>}
              <span className="text-muted">
                {isActive(run.status) ? 'Checking for the result…' : countsText(run.counts)}
              </span>
            </p>
            {run.failure && (
              <Notice tone="bad" title={run.mode === 'preview' ? 'This file was refused' : 'The delivery failed'}>
                {run.failure.message}
              </Notice>
            )}
            {run.status === 'previewed' && <Outcome run={run} />}
            {finished && action?.(run)}
            {finished && !run.failure && <Diagnostics id={id} />}
            <div className="text-xs text-muted">
              <p>
                Delivery {run.id}, {run.source.name}
                {run.finishedAt && `, finished ${formatUtc(run.finishedAt)}`}
              </p>
              {run.failure && <p>Code: {run.failure.code}</p>}
              {run.contentDigest && <p className="[overflow-wrap:anywhere]">File fingerprint {run.contentDigest}</p>}
            </div>
          </>
        )}
      </QueryView>
    </section>
  );
}

/** What a check would add, by name, before anything is saved. */
function Outcome({ run }: { run: Schemas['ImportRun'] }) {
  const { accepted, duplicate } = run.counts;
  if (accepted === 0)
    return (
      <Notice tone="warn" title="Nothing in this file can be added">
        {duplicate > 0 && run.counts.rejected === 0
          ? 'Every record in it is already stored.'
          : 'No record was accepted. The reasons are below.'}
      </Notice>
    );
  const names = run.sample ?? [];
  const more = accepted - names.length;
  return (
    <div>
      <p className="font-semibold">Saving would add {plural(accepted, 'record')}</p>
      {names.length > 0 && (
        <ul aria-label="Would be added" className="list-disc pl-5">
          {names.map(({ kind, name }, index) => (
            <li key={`${index} ${name}`} className="[overflow-wrap:anywhere]">
              {name} <span className="text-xs text-muted">{label(kind)}</span>
            </li>
          ))}
          {more > 0 && <li className="list-none text-muted">and {more} more</li>}
        </ul>
      )}
    </div>
  );
}

/** Why a connection's last delivery was not taken whole: one reason in a sentence, and the way to all of them. */
export function WhyRefused({ health }: { health: Schemas['ConnectorHealth'] }) {
  const { site } = useScope();
  const [, patch] = useUrlState();
  const id = health.lastRunId ?? '';
  const query = useInfiniteQuery({ ...importErrorsQuery(site, id), enabled: id !== '' });
  const rows = query.data?.pages.flatMap((page) => page.items) ?? [];
  const first = rows.find((row) => row.outcome === 'rejected') ?? rows[0];
  const counts = health.lastRunCounts;
  return (
    <Notice
      tone="bad"
      title={
        counts
          ? `The last delivery was refused: ${counts.rejected} of ${plural(counts.total, 'row')}`
          : 'The last delivery was refused'
      }
      action={
        id && (
          <button
            type="button"
            className="link"
            onClick={() => patch({ import: id, source: undefined, diver: undefined, app: undefined })}
          >
            See the refused rows
          </button>
        )
      }
    >
      {first ? first.message : query.isFetching ? 'Reading the reason…' : 'No row gives a reason.'}
    </Notice>
  );
}

export function Diagnostics({ id }: { id: string }) {
  const { site } = useScope();
  const query = useInfiniteQuery(importErrorsQuery(site, id));
  if (query.isPending) return <Skeleton label="row diagnostics" />;
  if (query.isError && !query.isFetchNextPageError) {
    return <ErrorNotice error={query.error} subject="this delivery" onRetry={() => void query.refetch()} />;
  }
  const rows = query.data?.pages.flatMap((page) => page.items) ?? [];
  if (rows.length === 0)
    return <Notice title="No row diagnostics">This delivery reported no rejected or duplicate rows.</Notice>;
  return (
    <>
      <p className="text-muted">
        {plural(rows.length, 'reported row')}
        {query.hasNextPage && ' so far'}
      </p>
      <DataTable
        name="Row diagnostics table"
        rows={rows}
        rowKey={(_, index) => String(index)}
        columns={[
          { header: 'Row', kind: 'tight', cell: (row) => <span className="font-medium">{row.rowLocator}</span> },
          { header: 'Outcome', cell: (row) => label(row.outcome) },
          { header: 'Code', cell: (row) => <span className="font-mono">{row.code}</span> },
          { header: 'Message', kind: 'wrap', cell: (row) => row.message },
          { header: 'Field', cell: (row) => <span className="font-mono">{row.field ?? 'Not given'}</span> },
        ]}
      />
      <LoadMore query={query} />
    </>
  );
}
