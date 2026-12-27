import { useInfiniteQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { type Schemas } from '../api/client';
import { importsQuery } from '../api/queries';
import { DataTable, type Column } from '../components/data';
import { Gate } from '../components/access';
import { NOT_COVERED } from '../components/applications';
import { AssistantSetup } from '../components/assistant';
import { CodeHosts } from '../components/codeHosts';
import { CreateSource } from '../components/connectorForms';
import { Diagnostics } from '../components/ImportProgress';
import { FormPanel } from '../components/openForm';
import { SidePanel } from '../components/SidePanel';
import { ImportStatus } from '../components/status';
import { ErrorNotice, LoadMore, Notice, PageTitle, Skeleton } from '../components/ui';
import { can } from '../lib/access';
import { formatWhen, plural, whenHeading } from '../lib/format';
import { useScope, useUrlState } from '../lib/scope';
import { Applications } from './Applications';

type S = Schemas;

export function Integrations() {
  const { me } = useScope();
  const [params, patch] = useUrlState();
  const importId = params.get('import');
  return (
    <Gate title="Connections">
      <PageTitle title="Connections">Evidence comes only from what is connected here.</PageTitle>
      <div className="space-y-10">
        <Applications />
        <CodeHosts />
        {(can(me, 'connectors.create') || me.roles.includes('platformAdministrator')) && (
          <div className="flex flex-wrap gap-2">
            {can(me, 'connectors.create') && (
              <FormPanel title="Set up COVE AI">
                <AssistantSetup />
              </FormPanel>
            )}
            {me.roles.includes('platformAdministrator') && (
              <FormPanel title="Advanced setup">
                <p className="text-muted">Register a connection by hand. Most people never need this.</p>
                <CreateSource />
              </FormPanel>
            )}
          </div>
        )}
        {can(me, 'imports.read') && <Imports />}
        <div className="folds">
          <NotCovered />
        </div>
      </div>
      {importId && (
        <SidePanel
          key={importId}
          title={`Row diagnostics for ${importId}`}
          returnFocusSelector={`[data-import-id="${CSS.escape(importId)}"]`}
          onClose={() => patch({ import: undefined })}
        >
          <Diagnostics id={importId} />
        </SidePanel>
      )}
    </Gate>
  );
}

const NOT_COVERED_COUNT = NOT_COVERED.reduce((sum, { items }) => sum + items.length, 0);

/** What no connection reads yet, so nobody takes silence for safety. Closed, with its count always in view. */
function NotCovered() {
  return (
    <details>
      <summary>
        Not covered yet <span className="font-normal text-muted">· {NOT_COVERED_COUNT} things no connection can see</span>
      </summary>
      <p className="mt-2 max-w-3xl text-muted">A good result on other pages says nothing about these.</p>
      {NOT_COVERED.map(({ group, items }) => (
        <div key={group} className="mt-4">
          <h3 className="mb-1 text-sm font-normal text-muted">{group}</h3>
          <dl aria-label={`Not covered: ${group}`} className="border-t border-line">
            {items.map(({ name, gap, today }) => (
              <div key={name} className="grid gap-x-6 gap-y-1 border-b border-line py-3 lg:grid-cols-[1fr_2fr]">
                <dt className="font-semibold">{name}</dt>
                <dd>
                  <p>{gap}</p>
                  <p className="text-muted">
                    <span className="font-semibold">Today: </span>
                    {today ?? 'there is no way to record this yet.'}
                  </p>
                </dd>
              </div>
            ))}
          </dl>
        </div>
      ))}
    </details>
  );
}

const NEWEST = 5;

/** Shown and not folded: whether evidence arrives is what this page is for. The newest first, the others on request. */
function Imports() {
  const { site } = useScope();
  const [, patch] = useUrlState();
  const query = useInfiniteQuery(importsQuery(site));
  const [previews, setPreviews] = useState(false);
  const loaded = query.data?.pages.flatMap((page) => page.items) ?? [];
  const rows = previews ? loaded : loaded.filter((run) => run.mode !== 'preview');
  const [all, setAll] = useState(false);
  const shown = all ? rows : rows.slice(0, NEWEST);
  const columns: Column<S['ImportRun']>[] = [
    { header: 'Delivery', kind: 'tight', cell: (run) => <span className="font-medium">{run.id}</span> },
    { header: 'Connection', cell: (run) => run.source.name },
    {
      header: 'Status',
      cell: (run) => (
        <>
          <ImportStatus value={run.status} />
          {run.mode === 'preview' && <span className="ml-1 text-xs text-muted">Preview only</span>}
          {run.failure && <div className="mt-0.5 text-xs text-bad">{run.failure.message}</div>}
        </>
      ),
    },
    { header: 'Accepted', kind: 'number', cell: (run) => run.counts.accepted },
    { header: 'Rejected', kind: 'number', cell: (run) => run.counts.rejected },
    { header: 'Duplicate', kind: 'number', cell: (run) => run.counts.duplicate },
    { header: 'Unresolved', kind: 'number', cell: (run) => run.counts.unresolved },
    { header: whenHeading('Created'), cell: (run) => formatWhen(run.createdAt) },
    {
      header: whenHeading('Finished'),
      cell: (run) => (run.finishedAt ? formatWhen(run.finishedAt) : 'Not finished'),
    },
    {
      header: 'Rows',
      cell: (run) => (
        <button
          type="button"
          className="link"
          data-import-id={run.id}
          aria-label={`Row diagnostics for ${run.id}`}
          onClick={() => patch({ import: run.id })}
        >
          Row diagnostics
        </button>
      ),
    },
  ];
  return (
    <section aria-labelledby="imports" className="section">
      <h2 id="imports">Deliveries received</h2>
      {query.isPending ? (
        <Skeleton label="deliveries" />
      ) : query.isError && !query.isFetchNextPageError ? (
        <ErrorNotice error={query.error} subject="deliveries" onRetry={() => void query.refetch()} />
      ) : loaded.length === 0 ? (
        <Notice title="No deliveries yet">Nothing has arrived for this site.</Notice>
      ) : (
        <>
          <div className="mb-1.5 flex flex-wrap items-center gap-x-6 gap-y-1">
            <p className="text-muted">
              {shown.length < rows.length
                ? `The newest ${shown.length} deliveries`
                : plural(rows.length, 'delivery', 'deliveries')}
            </p>
            <label className="flex items-center gap-1.5">
              <input type="checkbox" checked={previews} onChange={(event) => setPreviews(event.target.checked)} />
              Show checks that were not saved
            </label>
          </div>
          <DataTable name="Deliveries table" columns={columns} rows={shown} rowKey={(run) => run.id} />
          {all || (rows.length <= NEWEST && !query.hasNextPage) ? (
            <LoadMore query={query} />
          ) : (
            <button type="button" className="btn mt-2" onClick={() => setAll(true)}>
              Show every delivery
            </button>
          )}
        </>
      )}
    </section>
  );
}
