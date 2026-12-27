import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { reportKindsQuery, reportsQuery, siteHeader, snapshotsQuery } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { Refusal } from '../components/forms';
import { StatusBadge } from '../components/status';
import { ActionButton, Definition, Notice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { formatUtc, formatWhen, label, plural, whenHeading } from '../lib/format';
import { save } from '../lib/save';
import { useScope } from '../lib/scope';

type S = Schemas;

export function Reports() {
  const { me } = useScope();
  return (
    <>
      <PageTitle title="Reports" />
      {can(me, 'aggregates.read') ? <Everything /> : <Closed />}
    </>
  );
}

/** One refusal for the page, in the server's words, and nothing else. */
function Closed() {
  const { site } = useScope();
  const kinds = useQuery(reportKindsQuery(site));
  return (
    <QueryView query={kinds} subject="Reports">
      {() => null}
    </QueryView>
  );
}

function Everything() {
  const { site, me } = useScope();
  const kinds = useQuery(reportKindsQuery(site));
  const jobs = useQuery(reportsQuery(site));
  const titleOf = (kind: string) => kinds.data?.items.find((candidate) => candidate.kind === kind)?.title ?? label(kind);
  return (
    <div className="space-y-10">
      <section aria-labelledby="kinds" className="section">
        <h2 id="kinds">Available reports</h2>
        <QueryView query={kinds} subject="report kinds">
          {({ items }) =>
            items.length === 0 ? (
              <Notice title="No reports available" />
            ) : (
              <>
                <DataTable
                  name="Available reports table"
                  rows={items}
                  rowKey={(row) => row.kind}
                  columns={[
                    { header: 'Report', cell: (row) => <span className="font-medium">{row.title}</span> },
                    { header: 'Contents', kind: 'wrap', cell: (row) => row.description },
                    { header: 'For', cell: (row) => row.audience },
                    { header: 'Formats', cell: (row) => row.formats.join(', ').toUpperCase() },
                  ]}
                />
                {me.entitlements.export ? (
                  <RequestReport kinds={items} />
                ) : (
                  <p className="text-muted">
                    Your account cannot request or download reports.
                    {!me.roles.includes('platformAdministrator') &&
                      ' An instance administrator can give your account this right.'}
                  </p>
                )}
              </>
            )
          }
        </QueryView>
      </section>
      <section aria-labelledby="jobs" className="section">
        <h2 id="jobs">Requested reports</h2>
        <QueryView query={jobs} subject="requested reports">
          {({ items }) =>
            items.length === 0 ? (
              <Notice title="No reports requested in this site yet" />
            ) : (
              <Jobs jobs={items} titleOf={titleOf} />
            )
          }
        </QueryView>
      </section>
    </div>
  );
}

function RequestReport({ kinds }: { kinds: S['ReportKind'][] }) {
  const { site, from, to, asOf } = useScope();
  const [kind, setKind] = useState(kinds[0]?.kind ?? '');
  const [format, setFormat] = useState('');
  const [snapshot, setSnapshot] = useState('');
  const [baseline, setBaseline] = useState('');
  const snapshots = useQuery(snapshotsQuery(site));
  const selected = kinds.find((candidate) => candidate.kind === kind) ?? kinds[0];
  const formats = selected?.formats ?? [];
  const chosen = formats.includes(format) ? format : (formats[0] ?? '');
  const frozen = snapshots.data?.items.find(({ publicId }) => publicId === snapshot);
  const window = frozen ? { from: frozen.windowFrom, to: frozen.windowTo } : { from, to };
  const request = useSiteMutation((body: S['ReportRequest'], target) =>
    unwrap(api.POST('/reports', { params: { header: siteHeader(target) }, body })),
  );
  return (
    <div className="panel space-y-3 px-4 py-3">
      <h3>Request a report</h3>
      <form
        aria-label="Request a report"
        className="space-y-3"
        onSubmit={(event) => {
          event.preventDefault();
          if (!selected) return;
          request.mutate({
            kind: selected.kind,
            format: chosen,
            ...window,
            asOf: frozen ? undefined : asOf,
            snapshotId: frozen?.publicId,
            baselineSnapshotId: baseline || undefined,
          });
        }}
      >
        <div className="flex flex-wrap items-end gap-4">
          <label>
            <span className="field-label">Report</span>
            <select className="field" value={selected?.kind} onChange={(event) => setKind(event.target.value)}>
              {kinds.map((option) => (
                <option key={option.kind} value={option.kind}>
                  {option.title}
                </option>
              ))}
            </select>
          </label>
          <label>
            <span className="field-label">Format</span>
            <select className="field" value={chosen} onChange={(event) => setFormat(event.target.value)}>
              {formats.map((option) => (
                <option key={option} value={option}>
                  {option.toUpperCase()}
                </option>
              ))}
            </select>
          </label>
          {[
            { text: 'Evidence', empty: 'Selected window, live', value: snapshot, set: setSnapshot },
            { text: 'Compare with baseline (optional)', empty: 'No baseline', value: baseline, set: setBaseline },
          ].map((field) => (
            <label key={field.text}>
              <span className="field-label">{field.text}</span>
              <select className="field" value={field.value} onChange={(event) => field.set(event.target.value)}>
                <option value="">{field.empty}</option>
                {snapshots.data?.items.map(({ publicId, name }) => (
                  <option key={publicId} value={publicId}>
                    {publicId}: {name}
                  </option>
                ))}
              </select>
            </label>
          ))}
        </div>
        <p className="text-muted">
          Covers {formatUtc(window.from)} to {formatUtc(window.to)} (end excluded).
        </p>
        <ActionButton type="submit" className="btn btn-primary" pending={request.isPending} doing="Requesting…">
          Request report
        </ActionButton>
      </form>
      <Refusal error={request.error} />
      {request.data && <p role="status">Requested {request.data.id}. Follow its progress below.</p>}
    </div>
  );
}

const sizeText = (bytes: number) => (bytes < 1024 ? `${bytes} bytes` : `${(bytes / 1024).toFixed(1)} KiB`);

function Jobs({ jobs, titleOf }: { jobs: S['ReportJob'][]; titleOf: (kind: string) => string }) {
  const { me } = useScope();
  const download = useSiteMutation(async (job: S['ReportJob'], site) => {
    const blob = await unwrap(
      api.GET('/reports/{id}/download', {
        params: { path: { id: job.id }, header: siteHeader(site) },
        parseAs: 'blob',
      }),
    );
    save(blob as Blob, job.fileName ?? `${job.id}.${job.format}`);
  });
  const columns: Column<S['ReportJob']>[] = [
    {
      header: 'Report',
      kind: 'wrap',
      cell: (row) => (
        <>
          <div className="font-medium">{titleOf(row.kind)}</div>
          <div className="text-xs text-muted">
            {row.id}, {row.format.toUpperCase()}
          </div>
        </>
      ),
    },
    {
      header: 'Status',
      cell: (row) => (
        <>
          <StatusBadge value={row.status} />
          {row.failureCode && <div className="text-xs text-bad">Code: {row.failureCode}</div>}
        </>
      ),
    },
    { header: whenHeading('Window'), kind: 'wrap', cell: (row) => `${formatWhen(row.from)} to ${formatWhen(row.to)}` },
    { header: whenHeading('Requested'), kind: 'wrap', cell: (row) => `${formatWhen(row.requestedAt)} by ${row.requestedBy}` },
    {
      header: 'File',
      kind: 'wrap',
      cell: (row) =>
        row.status !== 'succeeded' ? (
          'Not ready'
        ) : (
          <>
            {me.entitlements.export ? (
              <ActionButton
                aria-label={`Download ${row.id}`}
                pending={download.isPending && download.variables?.id === row.id}
                doing="Preparing…"
                disabled={download.isPending}
                onClick={() => download.mutate(row)}
              >
                Download
              </ActionButton>
            ) : (
              'Ready'
            )}
            <dl className="mt-1 text-xs">
              <Definition term="Size and rows">
                {row.sizeBytes === null ? 'Size unknown' : sizeText(row.sizeBytes)}
                {row.rowCount !== null && `, ${plural(row.rowCount, 'row')}`}
              </Definition>
              {row.sha256 && <Definition term="SHA-256">{row.sha256}</Definition>}
            </dl>
          </>
        ),
    },
  ];
  return (
    <>
      <Refusal error={download.error} />
      <DataTable name="Requested reports table" columns={columns} rows={jobs} rowKey={(row) => row.id} />
    </>
  );
}
