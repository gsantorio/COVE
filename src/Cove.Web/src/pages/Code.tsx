import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { codeScansQuery } from '../api/queries';
import { Gate } from '../components/access';
import { DataTable, QueryView, type Column } from '../components/data';
import { Badge, Notice, PageTitle } from '../components/ui';
import { can } from '../lib/access';
import { formatCount, formatWhen, NONE, plural, whenHeading } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { NewReview } from './code/DeleteReview';
import { CodeSources } from './code/Sources';
import { Uploaded, UploadForm, UploadPanel, useUpload } from './code/Upload';
import { broughtBy, judged, libraryTotal, weakText } from './code/words';

export { CodeReview } from './code/Review';

type S = Schemas;

const WHAT = 'See where source code uses cryptography, and which uses are not quantum-safe.';

/** Who may upload but not read findings gets the upload alone, as on Suppliers. */
export function Code() {
  const { me } = useScope();
  if (!can(me, 'code.read') && can(me, 'code.scan')) return <UploadOnly />;
  return (
    <Gate title="Code">
      <Reviews />
    </Gate>
  );
}

function librariesCell({ libraries, libraryListVersion }: S['CodeScan']) {
  // A review from before COVE read libraries.
  if (libraryListVersion === null) return <span className="text-muted">Not read</span>;
  if (libraryTotal(libraries) === 0) return NONE;
  return libraries.publicKey > 0 ? `${formatCount(libraries.publicKey)} ${libraries.publicKey === 1 ? 'needs' : 'need'} a look` : 'None need a look';
}

/** A 0 alone would sound like nothing to do, so what is not in this number stands under it. */
function NotSafe({ scan: { counts, filesRead } }: { scan: S['CodeScan'] }) {
  if (filesRead === 0) return 'Not checked';
  const total = judged(counts);
  return (
    <>
      {total > 0 ? `${formatCount(counts.classical)} of ${formatCount(total)}` : 'None'}
      {counts.classical === 0 && counts.unknown > 0 && (
        <div className="text-xs text-muted">{formatCount(counts.unknown)} not known</div>
      )}
      {counts.weak > 0 && <div className="text-xs text-muted">{weakText(counts.weak)}</div>}
    </>
  );
}

const REVIEWS = (scoped: ReturnType<typeof useScopedLink>): Column<S['CodeScan']>[] => [
  {
    header: 'Project',
    kind: 'wrap',
    cell: (row) => (
      <>
        <Link className="link font-medium" to={scoped(`/code/${row.id}`)}>
          {row.name}
        </Link>
        <div className="text-xs text-muted">
          {row.system ? `System: ${row.system.name}` : 'No system chosen'}
          {row.earlier > 0 && ` · ${plural(row.earlier, 'earlier review')}`}
        </div>
      </>
    ),
  },
  {
    header: whenHeading('Reviewed'),
    cell: (row) => (
      <>
        {formatWhen(row.uploadedAt)}
        <div className="text-xs text-muted">{broughtBy(row)}</div>
      </>
    ),
  },
  { header: 'Not quantum-safe', kind: 'number', cell: (row) => <NotSafe scan={row} /> },
  {
    header: 'Keys in the code',
    cell: ({ counts, filesRead }) =>
      counts.keys > 0 ? (
        <Badge tone="bad">{plural(counts.keys, 'key')}</Badge>
      ) : filesRead > 0 ? (
        'None'
      ) : (
        'Not checked'
      ),
  },
  { header: 'Libraries', cell: librariesCell },
];

function Reviews() {
  const { me, site } = useScope();
  const scoped = useScopedLink();
  const query = useQuery(codeScansQuery(site));
  const uploads = can(me, 'code.scan');
  return (
    <>
      <PageTitle
        title="Code"
        aside={
          <div className="flex flex-wrap gap-2">
            {uploads && <UploadPanel key={site} next={query.data?.items.length === 0} />}
            <CodeSources key={`sources ${site}`} result={(scan, close) => <Uploaded scan={scan} onOpen={close} />} />
          </div>
        }
      >
        {WHAT}
      </PageTitle>
      <QueryView query={query} subject="code reviews" showOrbit>
        {({ items, cut }) =>
          items.length === 0 ? (
            <Notice title="No code reviews yet">
              {uploads ? 'Upload' : 'An analyst, service owner or integration operator can upload'} a zip of the source
              code, or review a repository from GitHub or GitLab.
            </Notice>
          ) : (
            <>
              <DataTable name="Code reviews table" columns={REVIEWS(scoped)} rows={items} rowKey={(row) => row.id} />
              {cut && <p className="mt-2 text-xs text-muted">Showing the newest {formatCount(items.length)}.</p>}
            </>
          )
        }
      </QueryView>
    </>
  );
}

function UploadOnly() {
  const { site } = useScope();
  return (
    <>
      <PageTitle
        title="Code"
        aside={
          <div className="flex flex-wrap gap-2">
            <CodeSources key={site} result={(scan) => <Uploaded scan={scan} />} />
          </div>
        }
      >
        {WHAT}
      </PageTitle>
      <UploadHere key={site} />
    </>
  );
}

function UploadHere() {
  const upload = useUpload();
  if (!upload.data)
    return (
      <section aria-label="Upload" className="panel space-y-3 px-4 py-3">
        <UploadForm upload={upload} />
      </section>
    );
  return (
    <div className="space-y-3">
      <NewReview scan={upload.data}>
        <Uploaded scan={upload.data} />
      </NewReview>
      <button type="button" className="btn" onClick={upload.reset}>
        Upload another
      </button>
    </div>
  );
}
