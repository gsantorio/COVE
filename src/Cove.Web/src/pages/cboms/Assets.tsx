import { Link } from 'react-router';
import type { Schemas } from '../../api/client';
import { Address } from '../../components/address';
import { DataTable, type Column } from '../../components/data';
import { Badge } from '../../components/ui';
import { formatCount, formatWhen, label, NONE, whenHeading } from '../../lib/format';
import { useScopedLink } from '../../lib/scope';
import { PathText } from '../code/words';
import { originOf, typeText, usedFor, Verdict } from './words';

type Asset = Schemas['CbomAsset'];

const PAGES = { code: '/code', supplier: '/boms', system: '/cboms/system' };

/** The state of the evidence as it is, and for a system where it came from. */
function HowKnown({ asset, origins }: { asset: Asset; origins: boolean }) {
  const scoped = useScopedLink();
  const { evidenceState, source } = asset;
  return (
    <>
      <Badge>{label(evidenceState)}</Badge>
      {origins && (
        <div className="mt-1 text-sm text-muted">
          {originOf(asset)}
          {source && (
            <>
              {': '}
              <Link className="link" to={scoped(`${PAGES[source.kind]}/${source.id}`)}>
                {source.name}
              </Link>
            </>
          )}
        </div>
      )}
    </>
  );
}

function Where({ asset: { where, places, origin } }: { asset: Asset }) {
  return (
    <>
      {origin === 'observed' ? (
        <span className="font-mono">
          <Address text={where} />
        </span>
      ) : origin === 'code' ? (
        <span className="font-mono">
          <PathText>{where}</PathText>
        </span>
      ) : (
        where || NONE
      )}
      {places > 1 && <div className="text-xs text-muted">+{formatCount(places - 1)} more</div>}
    </>
  );
}

const NAME: Column<Asset> = {
  header: 'Asset',
  kind: 'wrap',
  cell: (row) => (
    <>
      <div className="font-medium @4xl:min-w-[9.5rem]"><PathText>{row.name}</PathText></div>
      <div className="text-xs text-muted">{typeText(row)}</div>
    </>
  ),
};

/** One shape for the assets of every kind of list, in the order of the server: what needs work first. */
export function AssetTable({ name, assets }: { name: string; assets: readonly Asset[] }) {
  const dated = assets.some(({ firstSeen, lastSeen }) => firstSeen ?? lastSeen);
  // In a supplier's bill or a code review every row has the one origin, which stands at the top of the page.
  const origins = assets.some(({ origin, source }) => origin === 'observed' || source !== null);
  const columns: Column<Asset>[] = [
    NAME,
    { header: 'Used for', cell: (row) => usedFor(row) ?? NONE },
    { header: 'Verdict', cell: (row) => <Verdict asset={row} /> },
    { header: 'How it is known', kind: 'wrap', cell: (row) => <HowKnown asset={row} origins={origins} /> },
    { header: 'Where', kind: 'wrap', cell: (row) => <Where asset={row} /> },
    ...(dated
      ? [
          { header: whenHeading('First seen'), cell: (row: Asset) => formatWhen(row.firstSeen) },
          { header: whenHeading('Last seen'), cell: (row: Asset) => formatWhen(row.lastSeen) },
        ]
      : []),
  ];
  return (
    <DataTable
      name={name}
      columns={columns}
      rows={assets}
      rowKey={(row, index) => `${row.key} ${row.origin} ${index}`}
    />
  );
}
