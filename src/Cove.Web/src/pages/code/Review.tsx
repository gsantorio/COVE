import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { api, unwrap, type Schemas } from '../../api/client';
import { codeGoneQuery, codeProjectQuery, codeScanQuery, siteHeader } from '../../api/queries';
import { Gate } from '../../components/access';
import { DataTable, QueryView, type Column } from '../../components/data';
import { Refusal } from '../../components/forms';
import { ActionButton, Badge, Notice, PageTitle } from '../../components/ui';
import { can } from '../../lib/access';
import { formatCount, formatDay, formatWhen, label, plural, whenHeading } from '../../lib/format';
import { save } from '../../lib/save';
import { useScope, useScopedLink, useUrlState } from '../../lib/scope';
import { Download as DownloadCbom } from '../cboms/Download';
import { DeleteReview } from './DeleteReview';
import { Findings, NO_FILTERS } from './Findings';
import { OverTime, WhereItIs } from './Picture';
import { ReviewAgain } from './ReviewAgain';
import {
  answer,
  broughtBy,
  ClassWord,
  dayText,
  External,
  FUNCTIONS,
  keysText,
  librariesDecide,
  librariesText,
  LIMITS,
  nextStep,
  PathText,
} from './words';

type S = Schemas;

export function CodeReview() {
  return (
    <Gate title="Code review">
      <Review />
    </Gate>
  );
}

function Review() {
  const { id = '' } = useParams();
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(codeScanQuery(site, id));
  return (
    <>
      <p className="mb-2">
        <Link className="link" to={scoped('/code')}>
          Back to code reviews
        </Link>
      </p>
      <QueryView query={query} subject="this code review" showOrbit fallback={<PageTitle title="Code review" />}>
        {(detail) => <ReviewBody key={detail.summary.id} detail={detail} />}
      </QueryView>
    </>
  );
}

function ReviewBody({ detail }: { detail: S['CodeScanDetail'] }) {
  const { site, me } = useScope();
  const scoped = useScopedLink();
  const navigate = useNavigate();
  const client = useQueryClient();
  const { summary } = detail;
  const { counts } = summary;
  // What this page read of a deleted review is dropped as the page goes, when nothing is left to ask for it again.
  const gone = useRef(false);
  useEffect(
    () => () => {
      if (gone.current)
        client.removeQueries({
          predicate: ({ queryKey }) => queryKey[0] === 'site' && queryKey[1] === site && queryKey.includes(summary.id),
        });
    },
    [client, site, summary.id],
  );
  const remove = useMutation({
    mutationFn: () =>
      unwrap(api.DELETE('/code-scans/{id}', { params: { path: { id: summary.id }, header: siteHeader(site) } })),
    // Only code reviews are read again, for the others of this project compare with it, and not the one that is gone.
    onSuccess: async () => {
      gone.current = true;
      await navigate(scoped('/code'));
      await client.invalidateQueries({
        predicate: ({ queryKey: [root, owner, kind, ...rest] }) =>
          root === 'site' && owner === site && String(kind).startsWith('code-') && !rest.includes(summary.id),
      });
    },
  });
  /** "Show them" was pressed, and the keys are not reached yet. */
  const [toKeys, setToKeys] = useState(false);
  const onKeys = useCallback(() => setToKeys(false), []);
  const [params, patch] = useUrlState();
  const list = useRef<HTMLDivElement>(null);
  const decide = librariesDecide(summary);
  const it = counts.keys === 1 ? 'it' : 'them';
  const libraries = (summary.filesRead > 0 || detail.libraries.length > 0) && <Libraries detail={detail} />;
  return (
    <div className="space-y-8">
      <div>
        <PageTitle
          title={summary.name}
          aside={
            <div className="flex flex-wrap items-center gap-3">
              {(detail.findingsKept > 0 || detail.libraries.length > 0) && (
                <>
                  {me.entitlements.export && (
                    <>
                      <DownloadFindings summary={summary} format="csv" />
                      <DownloadFindings summary={summary} format="sarif" />
                    </>
                  )}
                  <Link className="btn" to={scoped(`/cboms/code/${summary.id}`)}>
                    Open as cryptography list (CBOM)
                  </Link>
                  {/* The same file as on that page, so that a review has one CBOM and not two. */}
                  <DownloadCbom
                    cbom={{
                      kind: 'code',
                      id: summary.id,
                      name: summary.name,
                      version: summary.repository?.ref ?? null,
                      asOf: summary.uploadedAt,
                      mayExport: me.entitlements.export,
                    }}
                  />
                </>
              )}
              {can(me, 'code.scan') && <ReviewAgain scan={summary} />}
            </div>
          }
        >
          {summary.system && `System: ${summary.system.name}. `}
          <Origin summary={summary} />
        </PageTitle>
        <Newer summary={summary} />
        {/* Before the answer: it is wrong today, and on a phone the answer fills the screen. */}
        {counts.keys > 0 && (
          <div className="mb-4">
            <Notice
              tone="bad"
              title={keysText(counts.keys)}
              action={
                <button
                  type="button"
                  className="btn"
                  onClick={() => {
                    // A filter can hide them.
                    patch(NO_FILTERS, { replace: true });
                    setToKeys(true);
                  }}
                >
                  Show {it}
                </button>
              }
            >
              Replace {it}, and keep the new {counts.keys === 1 ? 'one' : 'ones'} out of the code.
            </Notice>
          </div>
        )}
        <Result
          detail={detail}
          chosen={params.get('function')}
          onChoose={(kind) => {
            // Any other filter would leave fewer places than the row counts.
            patch({ ...NO_FILTERS, function: kind }, { replace: true });
            if (kind) list.current?.scrollIntoView({ block: 'start' });
          }}
        />
      </div>
      {summary.cutReason && (
        <Notice tone="warn" title="This review is not complete">
          {summary.cutReason}
        </Notice>
      )}
      {decide && libraries}
      {detail.findingsKept > 0 && (
        // Below the top bar, which covers the first lines of the page once it moves.
        <div ref={list} className="scroll-mt-20">
          <Findings detail={detail} toKeys={toKeys} onKeys={onKeys} />
        </div>
      )}
      {!decide && libraries}
      <div>
        {detail.change && detail.change.gone > 0 && <Gone id={summary.id} count={detail.change.gone} />}
        {detail.earlier > 0 && <Earlier summary={summary} count={detail.earlier} />}
      </div>
      <div className="space-y-3">
        {summary.mayDelete && <DeleteReview pending={remove.isPending} onConfirm={() => remove.mutate()} />}
        <Refusal error={remove.error} />
        <p className="text-xs text-muted">Rules {detail.ruleSetVersion}.</p>
      </div>
    </div>
  );
}

// A fetched archive names its commit by the first characters only.
const COMMIT = /^[0-9a-f]{7,40}$/;
const FULL_COMMIT = /^[0-9a-f]{40}$/;

const HOW = { upload: 'Uploaded', repository: 'Fetched', pipeline: 'Sent' };

/** Who brought the code, when, and where it is kept. */
function Origin({ summary }: { summary: S['CodeScan'] }) {
  const { repository, uploadedBy, source } = summary;
  const ref = repository?.ref;
  // Typed by a person, seven letters can also be a branch.
  const fixed = !!ref && (source === 'repository' ? COMMIT : FULL_COMMIT).test(ref);
  return (
    <>
      {HOW[source]} by {source === 'pipeline' ? 'a pipeline' : uploadedBy} on {dayText(summary.uploadedAt)}.
      {repository && (
        <>
          {' '}
          Repository: <External href={repository.url}>{repository.url.replace('https://', '')}</External>
          {ref && ` at ${fixed ? ref.slice(0, 7) : ref}`}.
          {/* A commit stays as it was read. A branch moves on. */}
          {repository.kind && !fixed && ' The code there may have changed since.'}
        </>
      )}
    </>
  );
}

/** Someone who opened an old link has to know that this is not how the code is now. */
function Newer({ summary }: { summary: S['CodeScan'] }) {
  const { site } = useScope();
  const scoped = useScopedLink();
  const newest = useQuery(codeProjectQuery(site, summary.id)).data?.items[0];
  if (!newest || newest.id === summary.id) return null;
  return (
    <div className="mb-4">
      <Notice
        title="A newer review exists"
        action={
          <Link className="link" to={scoped(`/code/${newest.id}`)}>
            Open the one from {formatDay(newest.uploadedAt.slice(0, 10))}
          </Link>
        }
      />
    </div>
  );
}

// --- the answer ---------------------------------------------------------------------------------

const SKIPPED: Record<string, string> = {
  libraries: 'libraries, build output and generated code',
  tests: 'tests',
  minified: 'minified files',
  archives: 'archives inside the zip',
  otherTypes: 'file types a review does not read',
  binary: 'not text',
  tooLarge: 'too large',
  damaged: 'could not be unpacked',
  notReached: 'not reached before the scan stopped',
};

const tally = (rows: S['CodeTally'][], name: (name: string) => string) =>
  rows.map((row) => `${name(row.name)} (${formatCount(row.files)})`).join(', ');

/** The answer, what to do next, where it is and how it moves, and folded how much of the code all that stands on. */
function Result({
  detail,
  chosen,
  onChoose,
}: {
  detail: S['CodeScanDetail'];
  chosen: string | null;
  onChoose: (kind: S['CodeFunction'] | undefined) => void;
}) {
  const { summary, languages, skipped, byFunction, history } = detail;
  const { filesRead, filesSkipped } = summary;
  const read = filesRead > 0;
  return (
    <section aria-label="Result" className="panel space-y-4 px-4 py-4">
      <div className="space-y-1">
        <h2>{answer(summary)}</h2>
        <p className="max-w-none">{nextStep(summary, detail.findingsKept)}</p>
      </div>
      {byFunction.length > 0 && (
        <div
          className={`grid gap-x-10 gap-y-5 ${history.length > 1 ? '@4xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]' : ''}`}
        >
          <WhereItIs
            rows={byFunction}
            missing={summary.counts.total - detail.findingsKept}
            chosen={chosen}
            onChoose={onChoose}
          />
          <OverTime points={history} change={changeText(detail)} />
        </div>
      )}
      <Fold
        title="What was read"
        note={`${plural(filesRead, 'file')}, ${formatCount(filesSkipped)} skipped`}
        // With nothing read, why is the first question.
        start={!read}
      >
        {() => (
          <div className="space-y-1 px-1 text-muted">
            {read && (
              <p>
                <span className="font-medium text-navy">Read:</span> {tally(languages, (name) => name)}.
              </p>
            )}
            {filesSkipped > 0 && (
              <p>
                <span className="font-medium text-navy">Skipped:</span>{' '}
                {tally(skipped, (name) => SKIPPED[name] ?? label(name))}.
              </p>
            )}
            {read && <p>{LIMITS}</p>}
          </div>
        )}
      </Fold>
    </section>
  );
}

/** What the picture cannot show: places that came and went leave the same count. */
function changeText({ previous, change }: S['CodeScanDetail']): string | undefined {
  if (!previous || !change) return undefined;
  const since = `the review on ${formatDay(previous.uploadedAt.slice(0, 10))}`;
  const { attention: added, quantumSafe, notAtRisk } = change.newGroups;
  const same = change.new === 0 && change.gone === 0 && change.notQuantumSafe === 0;
  const text = same
    ? `Nothing changed since ${since}.`
    : `Since ${since}: ${[
        added > 0 && `${formatCount(added)} new to fix`,
        quantumSafe > 0 && `${formatCount(quantumSafe)} new quantum-safe`,
        notAtRisk > 0 && `${formatCount(notAtRisk)} new not at risk`,
        change.new === 0 && 'nothing new',
        `${formatCount(change.gone)} gone`,
      ]
        .filter(Boolean)
        .join(', ')}.`;
  return change.inexact
    ? `${text} The two reviews did not read the code the same way, so the comparison is not exact.`
    : text;
}

// --- libraries ----------------------------------------------------------------------------------

/** What COVE knows of a library is what it is for, not what the project does with it: so no verdict on the code. */
const KINDS: Record<S['CodeLibrary']['kind'], ReactNode> = {
  publicKey: <Badge tone="unknown">Needs a look</Badge>,
  postQuantum: <Badge>Offers quantum-safe</Badge>,
  notAtRisk: <Badge>Not at risk</Badge>,
};
const ORDER = Object.keys(KINDS);

const LIBRARIES: Column<S['CodeLibrary']>[] = [
  {
    header: 'Library',
    kind: 'wrap',
    cell: (row) => (
      <>
        <span className="font-mono font-medium">{row.name}</span>
        <div className="text-muted">{row.version ?? 'No version given'}</div>
      </>
    ),
  },
  { header: 'What it is for', kind: 'wrap', cell: (row) => row.purpose },
  { header: 'Declared in', kind: 'wrap', cell: (row) => <PathText>{row.declaredIn}</PathText> },
  { header: 'What to know', cell: (row) => KINDS[row.kind] },
];

function Libraries({ detail: { summary, libraries, libraryListVersion } }: { detail: S['CodeScanDetail'] }) {
  return (
    <section aria-label="Libraries that do cryptography" className="section">
      <h2>Libraries that do cryptography</h2>
      {libraries.length > 0 ? (
        <>
          <p className="mb-2 text-muted">
            {/* When they are what to do next, the box at the top has said how many. */}
            {summary.libraries.publicKey > 0 && !librariesDecide(summary) && `${librariesText(summary.libraries)} `}
            A review does not look inside a library. Ask its maker, or review its source.
          </p>
          <DataTable
            name="Libraries table"
            columns={LIBRARIES}
            rows={[...libraries].sort((a, b) => ORDER.indexOf(a.kind) - ORDER.indexOf(b.kind))}
            rowKey={(row, index) => `${row.declaredIn} ${row.name} ${index}`}
          />
        </>
      ) : (
        <p className="text-muted">
          {libraryListVersion
            ? 'No known cryptography library in files such as package.json or pom.xml.'
            : 'This review did not check libraries. Review the code again to see them.'}
        </p>
      )}
    </section>
  );
}

// --- the rest, folded ---------------------------------------------------------------------------

/** One line, and what is under it is only drawn, and asked for, once it is open. */
function Fold({
  title,
  note,
  start = false,
  children,
}: {
  title: string;
  note: string;
  start?: boolean;
  children: () => ReactNode;
}) {
  const [open, setOpen] = useState(start);
  return (
    <details open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
      <summary>
        {title} <span className="font-normal text-muted">· {note}</span>
      </summary>
      {open && <div className="mt-1 mb-4">{children()}</div>}
    </details>
  );
}

const GONE: Column<S['CodeGonePage']['items'][number]>[] = [
  {
    header: 'Where',
    kind: 'wrap',
    cell: (row) => (
      <span className="font-mono">
        <PathText>{row.path}</PathText>
      </span>
    ),
  },
  { header: 'What it was', cell: (row) => FUNCTIONS[row.function] },
  { header: 'Algorithm', kind: 'wrap', cell: (row) => row.algorithm ?? 'Not named' },
  { header: 'Verdict', cell: (row) => row.classification && <ClassWord value={row.classification} weak={row.weak} /> },
];

const Gone = ({ id, count }: { id: string; count: number }) => (
  <Fold title="Gone since the review before" note={plural(count, 'place')}>
    {() => <GoneTable id={id} />}
  </Fold>
);

function GoneTable({ id }: { id: string }) {
  const { site } = useScope();
  const query = useQuery(codeGoneQuery(site, id));
  return (
    <QueryView query={query} subject="what is gone">
      {({ items, total }) => (
        <>
          <DataTable name="Gone table" columns={GONE} rows={items} rowKey={(_, index) => String(index)} />
          {items.length < total && (
            <p className="mt-2 text-xs text-muted">
              Showing the first {formatCount(items.length)} of {formatCount(total)}.
            </p>
          )}
        </>
      )}
    </QueryView>
  );
}

const Earlier = ({ summary, count }: { summary: S['CodeScan']; count: number }) => (
  <Fold title="Earlier reviews" note={formatCount(count)}>
    {() => <EarlierTable summary={summary} />}
  </Fold>
);

function EarlierTable({ summary }: { summary: S['CodeScan'] }) {
  const { site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(codeProjectQuery(site, summary.id));
  return (
    <QueryView query={query} subject="the earlier reviews">
      {({ items }) => (
        <DataTable
          name="Earlier reviews table"
          rows={items.slice(items.findIndex(({ id }) => id === summary.id) + 1)}
          rowKey={(row) => row.id}
          columns={[
            {
              header: whenHeading('Reviewed'),
              cell: (row) => (
                <Link className="link" to={scoped(`/code/${row.id}`)}>
                  {formatWhen(row.uploadedAt)}
                </Link>
              ),
            },
            { header: 'By', kind: 'wrap', cell: broughtBy },
            { header: 'Found', kind: 'number', cell: (row) => formatCount(row.counts.total) },
            { header: 'Not quantum-safe', kind: 'number', cell: (row) => formatCount(row.counts.classical) },
            { header: 'Keys in the code', kind: 'number', cell: (row) => formatCount(row.counts.keys) },
          ]}
        />
      )}
    </QueryView>
  );
}

// --- files --------------------------------------------------------------------------------------

function DownloadFindings({ summary, format }: { summary: S['CodeScan']; format: 'csv' | 'sarif' }) {
  const { site } = useScope();
  const download = useMutation({
    mutationFn: async () => {
      const blob = await unwrap(
        api.GET('/code-scans/{id}/export', {
          params: { path: { id: summary.id }, header: siteHeader(site), query: { format } },
          parseAs: 'blob',
        }),
      );
      const words = summary.name.toLowerCase().match(/[a-z0-9]+/g) ?? ['review'];
      save(blob as unknown as Blob, `cove-code-${words.join('-')}-${summary.uploadedAt.slice(0, 10)}.${format}`);
    },
  });
  return (
    <>
      <ActionButton pending={download.isPending} doing="Preparing…" onClick={() => download.mutate()}>
        Download {format.toUpperCase()}
      </ActionButton>
      <Refusal error={download.error} />
    </>
  );
}
