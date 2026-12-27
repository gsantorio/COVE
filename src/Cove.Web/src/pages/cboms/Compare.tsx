import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import type { Schemas } from '../../api/client';
import { compareCbomsQuery, type CbomSide } from '../../api/cboms';
import { Gate } from '../../components/access';
import { QueryView } from '../../components/data';
import { Notice, PageTitle } from '../../components/ui';
import { formatCount, formatDay, formatWhen } from '../../lib/format';
import { useScope, useScopedLink, useUrlState } from '../../lib/scope';
import { AssetTable } from './Assets';
import { BackToList } from './Detail';
import { assetsText, compareParams, dayText, isKind, MostUrgent, nameOf, SOURCES } from './words';

type S = Schemas;
type Side = { side: CbomSide; cbom: S['Cbom']; window: S['CbomComparison']['leftWindow'] };

export function CompareCboms() {
  return (
    <Gate title="Compare CBOMs">
      <BackToList />
      <PageTitle title="Compare CBOMs">What is new in one cryptography list (CBOM), and what is gone from it.</PageTitle>
      <Sides />
    </Gate>
  );
}

function sideOf(params: URLSearchParams, side: 'left' | 'right'): CbomSide | undefined {
  const [kind, id, asOf] = ['Kind', 'Id', 'AsOf'].map((name) => params.get(side + name) ?? undefined);
  return isKind(kind) && id ? { kind, id, asOf: kind === 'system' ? asOf : undefined } : undefined;
}

function Sides() {
  const scoped = useScopedLink();
  const [params] = useUrlState();
  const [left, right] = [sideOf(params, 'left'), sideOf(params, 'right')];
  if (left && right) return <Comparison left={left} right={right} />;
  return (
    <Notice
      title="Choose two CBOMs to compare"
      action={
        <Link className="link" to={scoped('/cboms')}>
          Tick two in the list
        </Link>
      }
    />
  );
}

function Comparison({ left, right }: { left: CbomSide; right: CbomSide }) {
  const scope = useScope();
  const query = useQuery(compareCbomsQuery(scope, left, right));
  return (
    <QueryView query={query} subject="this comparison" showOrbit>
      {(data) => (
        <Result
          data={data}
          from={{ side: left, cbom: data.left, window: data.leftWindow }}
          to={{ side: right, cbom: data.right, window: data.rightWindow }}
        />
      )}
    </QueryView>
  );
}

/** The date a side stands for: the one that was asked for, else its own. */
const dateOf = ({ side, cbom }: Side) => side.asOf ?? cbom.asOf;

/**
 * What tells the two sides apart in a sentence. The same name twice needs the date as well, and the time on one day.
 * A system and its code can share a name too: then where each list came from tells them apart.
 */
function namesOf(from: Side, to: Side): [string, string] {
  const names = [nameOf(from.cbom), nameOf(to.cbom)] as const;
  if (names[0] !== names[1]) return [names[0], names[1]];
  if (from.cbom.kind !== to.cbom.kind)
    return [from, to].map(({ cbom }) => `${nameOf(cbom)} (${SOURCES[cbom.kind].toLowerCase()})`) as [string, string];
  const days = [dayText(dateOf(from)), dayText(dateOf(to))] as const;
  const [a, b] = days[0] === days[1] ? [formatWhen(dateOf(from)), formatWhen(dateOf(to))] : days;
  return [`${names[0]} on ${a}`, `${names[1]} on ${b}`];
}

function Result({ data, from, to }: { data: S['CbomComparison']; from: Side; to: Side }) {
  const { added, gone, same, cut, readDifferently } = data;
  const [, patch] = useUrlState();
  const [fromName, toName] = namesOf(from, to);
  const differs = added.length + gone.length > 0;
  // The server compares all and then cuts each part at one length, so the longer part is the one that was cut.
  const wasCut = (assets: readonly unknown[]) => cut && assets.length >= Math.max(added.length, gone.length);
  const count = (assets: readonly unknown[]) => `${wasCut(assets) ? 'at least ' : ''}${formatCount(assets.length)}`;
  return (
    <div className="space-y-8">
      <section aria-label="Result" className="panel space-y-4 px-4 py-4">
        <h2>
          {differs
            ? `${count(added)} added, ${count(gone)} gone, ${formatCount(same)} the same`.replace(/^a/, 'A')
            : 'Nothing differs'}
        </h2>
        <div className="grid items-center gap-x-6 gap-y-3 border-t border-line pt-4 @2xl:grid-cols-[minmax(0,1fr)_auto_minmax(0,1fr)]">
          <OneSide term="From" of={from} />
          <button
            type="button"
            className="btn justify-self-start"
            onClick={() => patch(compareParams(to.side, from.side), { replace: true })}
          >
            Swap sides
          </button>
          <OneSide term="To" of={to} />
        </div>
        {/* Nothing in it for two complete lists of one kind, and then it takes no room. */}
        <div className="space-y-1 text-sm text-muted empty:hidden">
          {differs && from.cbom.assets === 0 && (
            <p>The list for {fromName} is empty, so everything counts as added.</p>
          )}
          {differs && to.cbom.assets === 0 && <p>The list for {toName} is empty, so everything counts as gone.</p>}
          {from.side.kind !== to.side.kind && (
            <p>These lists come from different sources. A difference can come from the source, not from a change.</p>
          )}
          {readDifferently && (
            <p>
              The rules for reading code changed between these two. A difference in what was found in code can come from
              the rules, not from a change in the code.
            </p>
          )}
        </div>
      </section>
      {differs ? (
        <>
          <Assets
            title="Added"
            what={`In ${toName}, and not in ${fromName}.`}
            none={`Nothing in ${toName} is new.`}
            assets={added}
            cut={wasCut(added)}
          />
          <Assets
            title="Gone"
            what={`In ${fromName}, and not in ${toName}.`}
            none={`Everything in ${fromName} is still in ${toName}.`}
            assets={gone}
            cut={wasCut(gone)}
          />
        </>
      ) : (
        <p className="text-muted">
          {same === 0 ? 'Both lists are empty.' : 'Every asset in one list is also in the other.'}
        </p>
      )}
    </div>
  );
}

function OneSide({ term, of: { side, cbom, window } }: { term: string; of: Side }) {
  const scoped = useScopedLink();
  return (
    <section aria-label={term} className="min-w-0 space-y-1">
      <h3 className="text-sm font-normal text-muted">{term}</h3>
      <p className="text-base font-semibold [overflow-wrap:anywhere]">
        {/* The dates of the top bar hold for a system's page, so the date of this side goes with the link. */}
        <Link className="link" to={scoped(`/cboms/${side.kind}/${side.id}`, { asOf: side.asOf })}>
          {nameOf(cbom)}
        </Link>
      </p>
      <p className="text-muted">
        {side.asOf ? `As known on ${dayText(side.asOf)}` : dayText(cbom.asOf)}
        {' · '}
        {SOURCES[cbom.kind]}
      </p>
      {window && (
        <p className="text-sm text-muted">
          Seen {formatDay(window.from)} to {formatDay(window.to)}
        </p>
      )}
      <p className="flex flex-wrap items-center gap-x-3 gap-y-1">
        {assetsText(cbom.assets)} <MostUrgent of={cbom} />
      </p>
    </section>
  );
}

function Assets({
  title,
  what,
  none,
  assets,
  cut,
}: {
  title: string;
  what: string;
  none: string;
  assets: S['CbomAsset'][];
  cut: boolean;
}) {
  return (
    <section aria-label={title} className="section">
      <h2>
        {title} <span className="font-normal text-muted">· {cut && 'at least '}{formatCount(assets.length)}</span>
      </h2>
      <p className="mb-2 text-muted">{assets.length > 0 ? what : none}{cut && ` Only the first ${formatCount(assets.length)} are shown.`}</p>
      {assets.length > 0 && <AssetTable name={`${title} table`} assets={assets} />}
    </section>
  );
}
