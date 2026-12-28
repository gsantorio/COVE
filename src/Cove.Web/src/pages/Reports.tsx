import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { reportKindsQuery, reportsQuery, siteHeader, snapshotsQuery } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { Refusal } from '../components/forms';
import { StatusBadge } from '../components/status';
import { ActionButton, Badge, Definition, Notice, PageTitle } from '../components/ui';
import { can, eitherRole } from '../lib/access';
import { clockName, formatDay, formatPeriod, formatWhen, label, plural, whenHeading } from '../lib/format';
import { save } from '../lib/save';
import { useScope } from '../lib/scope';

type S = Schemas;

export function Reports() {
  const { me } = useScope();
  return (
    <>
      <PageTitle title="Reports" />
      {!can(me, 'aggregates.read') ? (
        <Closed />
      ) : !me.entitlements.export && can(me, 'reports.leadership') ? (
        <ForLeaders />
      ) : (
        <Everything />
      )}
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

/** The reports for leaders that are ready, for a reader who may fetch them and not request one. */
function ForLeaders() {
  const { site } = useScope();
  const kinds = useQuery(reportKindsQuery(site));
  const jobs = useQuery(reportsQuery(site));
  const download = useDownload();
  const titleOf = titles(kinds.data?.items);
  return (
    <QueryView query={jobs} subject="reports" showOrbit>
      {({ items, makers = [] }) => {
        const ready = items.filter(({ status }) => status === 'succeeded');
        const making = items.some(({ status }) => status === 'queued' || status === 'running');
        const who =
          makers.length > 0
            ? `Ask ${withArticle(eitherRole(makers))} in this site who has the right to create reports.`
            : 'Nobody in this site has the right to create reports yet. An instance administrator gives it.';
        return ready.length === 0 ? (
          <Notice title={making ? 'A report is being made' : 'No finished report yet'}>
            {making ? 'It appears here when it is ready.' : who}
          </Notice>
        ) : (
          <div className="space-y-3">
            <Refusal error={download.error} />
            <DataTable
              name="Finished reports table"
              rows={ready}
              rowKey={(row) => row.id}
              columns={[
                {
                  header: 'Report',
                  kind: 'wrap',
                  cell: (row) => (
                    <>
                      <div className="font-medium">{titleOf(row.kind)}</div>
                      <div className="text-muted">
                        {kinds.data?.items.find(({ kind }) => kind === row.kind)?.description}
                      </div>
                    </>
                  ),
                },
                { header: 'Finished', kind: 'tight', cell: (row) => formatWhen(row.finishedAt ?? row.requestedAt) },
                {
                  header: 'Covers',
                  kind: 'wrap',
                  cell: (row) => formatPeriod(row.from, row.to),
                },
                { header: 'File', cell: (row) => <Download job={row} download={download} text={row.format} /> },
              ]}
            />
            <p className="text-muted">Need a newer one? {who}</p>
          </div>
        );
      }}
    </QueryView>
  );
}

const withArticle = (text: string) => `${/^[aeiou]/.test(text) ? 'an' : 'a'} ${text}`;

/** What the API calls the readers of a report, in words. */
const AUDIENCE: Record<string, string> = { aggregate: 'Leaders', detail: 'Working teams' };

const titles =
  (kinds: readonly S['ReportKind'][] | undefined) =>
  (kind: string): string =>
    kinds?.find((candidate) => candidate.kind === kind)?.title ?? label(kind);

function Everything() {
  const { site, me } = useScope();
  const kinds = useQuery(reportKindsQuery(site));
  const jobs = useQuery(reportsQuery(site));
  const titleOf = titles(kinds.data?.items);
  return (
    <div className="space-y-10">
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
                    { header: 'For', cell: (row) => AUDIENCE[row.audience] ?? row.audience },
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
      {me.entitlements.export && can(me, 'detail.read') && can(me, 'findings.read') && <Events />}
    </div>
  );
}

/** As many answers as one file takes: 100,000 lines. */
const PAGES = 100;

/** The lines a SIEM or a data lake would fetch by itself, as one file. The server hands them out in pages. */
function Events() {
  const { site, from } = useScope();
  const download = useSiteMutation(async (since: string, target) => {
    const parts: string[] = [];
    let after: string | undefined;
    let more = true;
    while (more && parts.length < PAGES) {
      const answer = api.GET('/events', {
        params: { header: siteHeader(target), query: after ? { after } : { since } },
        parseAs: 'text',
      });
      parts.push((await unwrap(answer)) as unknown as string);
      const { response } = await answer;
      after = response.headers.get('X-Cove-Cursor') ?? undefined;
      more = response.headers.get('X-Cove-More') === 'true' && after !== undefined;
    }
    const text = parts.join('');
    if (text) save(new Blob([text], { type: 'application/x-ndjson' }), `cove-events-${target}.jsonl`);
    return { lines: text.split('\n').length - 1, more };
  });
  const { data } = download;
  return (
    <section aria-labelledby="events" className="section">
      <h2 id="events">Findings and changes for a SIEM or data lake</h2>
      <p className="text-muted">One JSON object per line: what was recorded since {formatDay(from)}.</p>
      <ActionButton className="btn" pending={download.isPending} doing="Preparing…" onClick={() => download.mutate(from)}>
        Download JSON lines
      </ActionButton>
      <Refusal error={download.error} />
      {data && (
        <p role="status">
          {data.lines === 0
            ? 'Nothing was recorded in that time, so there is no file.'
            : `Saved ${plural(data.lines, 'line')} as cove-events-${site}.jsonl.`}
          {data.more && ' There are more. Choose a later start of the time window for the rest.'}
        </p>
      )}
    </section>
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
          Covers {formatPeriod(window.from, window.to)} ({clockName()}
          {formatPeriod(window.from, window.to).includes(' to ') && ', end excluded'}).
        </p>
        <ActionButton type="submit" className="btn btn-primary" pending={request.isPending} doing="Requesting…">
          Request report
        </ActionButton>
      </form>
      <Refusal error={request.error} />
      {request.data && <p role="status">Requested {request.data.id}. Follow its progress above.</p>}
    </div>
  );
}

const sizeText = (bytes: number) => (bytes < 1024 ? `${bytes} bytes` : `${(bytes / 1024).toFixed(1)} KiB`);

/** Fetches one finished report. The server decides again on every call. */
const useDownload = () =>
  useSiteMutation(async (job: S['ReportJob'], site) => {
    const blob = await unwrap(
      api.GET('/reports/{id}/download', {
        params: { path: { id: job.id }, header: siteHeader(site) },
        parseAs: 'blob',
      }),
    );
    save(blob as Blob, job.fileName ?? `${job.id}.${job.format}`);
  });

function Download({
  job,
  download,
  text,
}: {
  job: S['ReportJob'];
  download: ReturnType<typeof useDownload>;
  text?: string;
}) {
  return (
    <ActionButton
      aria-label={`Download ${job.id}`}
      pending={download.isPending && download.variables?.id === job.id}
      doing="Preparing…"
      disabled={download.isPending}
      onClick={() => download.mutate(job)}
    >
      Download{text && ` ${text.toUpperCase()}`}
    </ActionButton>
  );
}

function Jobs({ jobs, titleOf }: { jobs: S['ReportJob'][]; titleOf: (kind: string) => string }) {
  const { me } = useScope();
  const download = useDownload();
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
          {row.status === 'succeeded' ? <Badge tone="good">Ready</Badge> : <StatusBadge value={row.status} />}
          {row.failureCode && <div className="text-xs text-bad">Code: {row.failureCode}</div>}
        </>
      ),
    },
    { header: whenHeading('Window'), kind: 'wrap', cell: (row) => formatPeriod(row.from, row.to) },
    { header: whenHeading('Requested'), kind: 'wrap', cell: (row) => `${formatWhen(row.requestedAt)} by ${row.requestedBy}` },
    {
      header: 'File',
      kind: 'wrap',
      cell: (row) =>
        row.status !== 'succeeded' ? (
          'Not ready'
        ) : (
          <>
            {me.entitlements.export && <Download job={row} download={download} />}
            <details className="mt-1 text-xs">
              <summary>Size and checksum</summary>
              <dl>
                <Definition term="Size and rows">
                  {row.sizeBytes === null ? 'Size unknown' : sizeText(row.sizeBytes)}
                  {row.rowCount !== null && `, ${plural(row.rowCount, 'row')}`}
                </Definition>
                {row.sha256 && <Definition term="SHA-256">{row.sha256}</Definition>}
              </dl>
            </details>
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
