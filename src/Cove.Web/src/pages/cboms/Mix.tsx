import type { Schemas } from '../../api/client';
import { Mark } from '../../components/data';
import { useTip } from '../../components/tip';
import { formatCount } from '../../lib/format';
import { countRows, ORIGINS, partsOf, type Part } from './words';

type S = Schemas;

const partText = ({ count, text }: Part) => `${formatCount(count)} ${text.toLowerCase()}`;

/** One stacked bar. The counts always stand beside it, so it is hidden from a screen reader. */
function Bar({ parts, className, width = '100%' }: { parts: readonly Part[]; className: string; width?: string }) {
  const tip = useTip();
  return (
    <div aria-hidden="true" className="relative min-w-0">
      <div className={`grow keep-color strip ${className}`} style={{ width }}>
        {parts.map((part) => (
          <div
            key={part.text}
            className={`min-w-[3px] ${part.fill}`}
            style={{ flexGrow: part.count, flexBasis: 0 }}
            {...tip.on(partText(part))}
          />
        ))}
      </div>
      {tip.label}
    </div>
  );
}

/** The whole list at a glance: its assets by verdict. */
export function Mix({ parts }: { parts: readonly Part[] }) {
  return (
    <>
      <Bar parts={parts} className="h-[14px]" />
      <ul aria-label="Assets by verdict" className="flex flex-wrap gap-x-5 gap-y-1">
        {parts.map(({ text, count, fill }) => (
          <li key={text} className="flex items-center gap-1.5">
            <Mark fill={fill} />
            {text} <span className="font-semibold tabular-nums">{formatCount(count)}</span>
          </li>
        ))}
      </ul>
    </>
  );
}

/** For a system: the same assets by where they came from. The lengths compare the origins with each other. */
export function ByOrigin({ assets }: { assets: readonly S['CbomAsset'][] }) {
  const origins = (Object.keys(ORIGINS) as S['CbomOrigin'][])
    .map((origin) => ({ origin, rows: assets.filter((row) => row.origin === origin) }))
    .filter(({ rows }) => rows.length > 0);
  if (origins.length < 2) return null;
  const most = Math.max(...origins.map(({ rows }) => rows.length));
  return (
    <div className="border-t border-line pt-3">
      <h3 className="mb-2 text-sm font-medium">Where they came from</h3>
      <ul aria-label="Assets by where they came from" className="space-y-2 @2xl:space-y-1.5">
        {origins.map(({ origin, rows }) => {
          const parts = partsOf(countRows(rows));
          return (
            <li
              key={origin}
              className="grid items-center gap-x-4 gap-y-1 @2xl:grid-cols-[11.5rem_minmax(0,1fr)_minmax(0,1.4fr)]"
            >
              <span>
                {ORIGINS[origin]} <span className="font-semibold tabular-nums">{formatCount(rows.length)}</span>
              </span>
              <Bar parts={parts} className="h-[9px]" width={`${(rows.length / most) * 100}%`} />
              <span className="text-sm text-muted">{parts.map(partText).join(', ')}</span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
