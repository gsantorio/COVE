import { useQuery } from '@tanstack/react-query';
import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import type { Schemas } from '../../api/client';
import { cbomQuery, type CbomKind, type CbomSide } from '../../api/cboms';
import { Gate } from '../../components/access';
import { QueryView } from '../../components/data';
import { Definition, Notice, PageTitle } from '../../components/ui';
import { formatCount, formatDay } from '../../lib/format';
import { useScope, useScopedLink } from '../../lib/scope';
import { AssetTable } from './Assets';
import { Download } from './Download';
import { ByOrigin, Mix } from './Mix';
import {
  compareParams,
  dayText,
  headline,
  isKind,
  LEFT_OUT,
  nameOf,
  partsOf,
  SOURCES,
  SystemLink,
  versionText,
  alsoFrom,
} from './words';

type S = Schemas;

export function Cbom() {
  return (
    <Gate title="CBOM">
      <Page />
    </Gate>
  );
}

export const BackToList = () => {
  const scoped = useScopedLink();
  return (
    <p className="mb-2">
      <Link className="link" to={scoped('/cboms')}>
        Back to CBOMs
      </Link>
    </p>
  );
};

function Page() {
  const { kind, id = '' } = useParams();
  return (
    <>
      <BackToList />
      {isKind(kind) ? (
        <One key={`${kind} ${id}`} kind={kind} id={id} />
      ) : (
        <>
          <PageTitle title="CBOM" />
          <Notice title="No CBOM at this address" />
        </>
      )}
    </>
  );
}

function One({ kind, id }: { kind: CbomKind; id: string }) {
  const scope = useScope();
  const query = useQuery(cbomQuery(scope, kind, id));
  return (
    <QueryView query={query} subject="this CBOM" showOrbit fallback={<PageTitle title="CBOM" />}>
      {(detail) => <Body detail={detail} />}
    </QueryView>
  );
}

function Body({ detail }: { detail: S['CbomDetail'] }) {
  const { summary, assets, cut, leftOut } = detail;
  const parts = partsOf(summary);
  return (
    <div className="space-y-8">
      <div>
        <PageTitle
          title={summary.kind === 'code' ? summary.name : nameOf(summary)}
          aside={
            <div className="flex flex-wrap items-end gap-3">
              <CompareWith detail={detail} />
              <Download cbom={summary} />
            </div>
          }
        >
          A cryptography list (CBOM): the algorithms, certificates and protocols it uses.
        </PageTitle>
        <Facts detail={detail} />
        <section aria-label="Result" className="panel space-y-3 px-4 py-4">
          <h2>{headline(summary)}</h2>
          {parts.length > 0 && <Mix parts={parts} />}
          {summary.kind === 'system' && !cut && <ByOrigin assets={assets} />}
        </section>
      </div>
      {!summary.complete && (
        <Notice tone="warn" title="This list is not complete">
          The code review was cut short, so assets can be missing.
        </Notice>
      )}
      {leftOut.length > 0 && (
        <Notice tone="warn" title="Not everything is in this list">
          {leftOut.map((origin) => (
            <p key={origin}>{LEFT_OUT[origin]}</p>
          ))}
        </Notice>
      )}
      <section aria-labelledby="assets" className="section">
        <h2 id="assets">Cryptographic assets</h2>
        {assets.length === 0 ? (
          <p className="text-muted">
            {summary.kind === 'system'
              ? 'None in this time window. Choose a longer one at the top.'
              : 'None found.'}
          </p>
        ) : (
          <>
            {cut && (
              <p className="mb-2 text-muted">
                This list is long. Showing the first {formatCount(assets.length)}, what needs work first.
                {summary.mayExport && ' The download can hold more.'}
              </p>
            )}
            <AssetTable name="Cryptographic assets table" assets={assets} />
            <p className="mt-2 text-xs text-muted">{NOTES[summary.kind]}</p>
          </>
        )}
      </section>
    </div>
  );
}

/** What the state of the evidence does not prove. */
const NOTES: Record<CbomKind, string> = {
  supplier: 'A supplier declares what a product contains, not what is deployed or used.',
  code: 'A code review shows what the code names, not what runs.',
  system:
    'The same asset can appear more than once: seen, found in the code and declared by a supplier are separate facts.',
};

function Facts({ detail: { summary, window } }: { detail: S['CbomDetail'] }) {
  const scoped = useScopedLink();
  const { kind, id, supplierName, origins } = summary;
  const also = kind === 'system' && alsoFrom(origins);
  return (
    <dl className="mb-5 grid grid-cols-1 gap-x-8 gap-y-2 @lg:grid-cols-2 @4xl:grid-cols-[minmax(0,2fr)_1fr_1fr_minmax(0,1.4fr)]">
      <Definition term="Where it came from">
        {SOURCES[kind]}
        {kind === 'code' && summary.version && ` at ${versionText(summary.version)}`}
        {kind === 'supplier' && `: ${supplierName ?? 'not stated'}`}
        {kind !== 'system' && (
          <div>
            <Link className="link" to={scoped(kind === 'code' ? `/code/${id}` : `/boms/${id}`)}>
              {kind === 'code' ? 'Open the code review' : 'Open the bill of materials'}
            </Link>
          </div>
        )}
        {also && <div className="text-muted">{also}</div>}
      </Definition>
      <Definition term={kind === 'system' ? 'Newest evidence' : kind === 'code' ? 'Reviewed' : 'Known since'}>
        {dayText(summary.asOf)}
      </Definition>
      <Definition term="System">
        <SystemLink system={summary.system} />
      </Definition>
      {window && (
        <Definition term="Time window of what was seen">
          {formatDay(window.from)} to {formatDay(window.to)}
        </Definition>
      )}
    </dl>
  );
}

// --- compare with another version, or with an earlier date --------------------------------------------

const DAY = 86_400_000;
const EARLIER = [30, 90];
const OTHER = 'other';
const iso = (time: number) => new Date(time).toISOString().replace('.000Z', 'Z');

function CompareWith({ detail: { summary, versions } }: { detail: S['CbomDetail'] }) {
  const scope = useScope();
  const scoped = useScopedLink();
  const navigate = useNavigate();
  const { kind, id } = summary;
  // The dates count back from the date this list is for, which on a past window is not today.
  const until = Date.parse(scope.asOf ?? scope.to);
  const options =
    kind === 'system'
      ? [
          ...EARLIER.map((days) => {
            const asOf = iso(until - days * DAY);
            return { value: asOf, text: `${days} days earlier, ${dayText(asOf)}` };
          }),
          { value: OTHER, text: 'Another date…' },
        ]
      : versions.map((other) => ({
          value: other.id,
          text: [versionText(other.version), dayText(other.asOf)].filter(Boolean).join(', '),
        }));
  const [chosen, setChosen] = useState(options[0]?.value ?? '');
  if (options.length === 0) return null;
  // A new window moves the dates, and one that is no longer offered gives way to the first.
  const value = options.some((option) => option.value === chosen) ? chosen : (options[0]?.value ?? '');

  function compare(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const self: CbomSide = { kind, id, asOf: kind === 'system' ? scope.asOf : undefined };
    const version = versions.find((other) => other.id === value);
    if (version) {
      const other = { kind: version.kind, id: version.id };
      // An older version can be the one on this page.
      const [left, right] = Date.parse(version.asOf) <= Date.parse(summary.asOf) ? [other, self] : [self, other];
      return void navigate(scoped('/cboms/compare', compareParams(left, right)));
    }
    // A day means all of it.
    const day = String(new FormData(event.currentTarget).get('day') ?? '');
    const asOf = value === OTHER ? `${day}T23:59:59Z` : value;
    void navigate(scoped('/cboms/compare', compareParams({ kind, id, asOf }, self)));
  }

  return (
    <form aria-label="Compare" className="flex flex-wrap items-end gap-3" onSubmit={compare}>
      <label>
        <span className="field-label">Compare with</span>
        <select className="field max-w-full" value={value} onChange={(event) => setChosen(event.target.value)}>
          {options.map((option) => (
            <option key={option.value} value={option.value}>
              {option.text}
            </option>
          ))}
        </select>
      </label>
      {value === OTHER && (
        <label>
          <span className="field-label">Date (UTC)</span>
          <input className="field" type="date" name="day" required max={iso(until - DAY).slice(0, 10)} />
        </label>
      )}
      <button type="submit" className="btn">
        Compare
      </button>
    </form>
  );
}
