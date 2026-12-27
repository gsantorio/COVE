import type { Schemas } from '../api/client';
import { formatMoney } from '../lib/format';
import { useTip } from './tip';

type Period = Schemas['BudgetPeriod'];

const MONTHS = 36;

/** Every month between the first and the last, so a month without cost is a gap on the axis and not left out. */
function everyMonth(periods: readonly Period[]): string[] {
  const known = periods.map((row) => row.period).sort();
  const [first, last] = [known[0], known.at(-1)];
  if (!first || !last) return [];
  const months: string[] = [];
  for (let at = Date.parse(`${first}-01`); months.length < MONTHS;) {
    const month = new Date(at).toISOString().slice(0, 7);
    if (month > last) break;
    months.push(month);
    at = Date.UTC(Number(month.slice(0, 4)), Number(month.slice(5)), 1);
  }
  // A plan longer than that shows only the months that have a cost.
  return months.at(-1) === last ? months : known;
}

const monthName = (month: string) =>
  new Date(`${month}-01T00:00:00Z`).toLocaleDateString('en-US', { month: 'short', year: 'numeric', timeZone: 'UTC' });

function Columns({ periods, total }: { periods: readonly Period[]; total: Period }) {
  const tip = useTip();
  const byMonth = new Map(periods.map((row) => [row.period, row]));
  const months = everyMonth(periods);
  const most = Math.max(1, ...periods.map((row) => row.total));
  const { currency } = total;
  return (
    <div>
      <p className="text-6xl font-bold">
        {total.total.toLocaleString('en-US', { maximumFractionDigits: 2 })} {currency}
      </p>
      <p className="mt-2 flex flex-wrap items-center gap-x-5 gap-y-1 text-muted">
        <span className="flex items-center gap-1.5">
          <span aria-hidden="true" className="keep-color size-3 bg-quiet" /> labor{' '}
          {formatMoney(total.labour, currency)}
        </span>
        <span className="flex items-center gap-1.5">
          <span aria-hidden="true" className="keep-color size-3 border-2 border-quiet" /> purchases{' '}
          {formatMoney(total.purchases, currency)}
        </span>
      </p>
      <div className="relative mt-4">
        {/* The table below holds the same figures; each column also says its own. */}
        <ol
          aria-label={`Cost by month in ${currency}`}
          className="flex border-b border-line-strong"
          style={{ maxWidth: `${months.length * 4.5}rem` }}
        >
          {months.map((month) => {
            const row = byMonth.get(month);
            const text = row
              ? `${month}: ${formatMoney(row.total, currency)}. Labor ${formatMoney(row.labour, currency)}, purchases ${formatMoney(row.purchases, currency)}`
              : `${month}: no cost`;
            const height = (amount: number) => ({ height: `${Math.max(1.5, (amount / most) * 100)}%` });
            return (
              <li key={month} className="min-w-0 flex-1">
                <button
                  type="button"
                  aria-label={text}
                  className="block w-full cursor-default px-[12%] hover:bg-mist"
                  {...tip.on(text)}
                >
                  <span aria-hidden="true" className="keep-color flex h-40 flex-col justify-end gap-[2px]">
                    {row && row.purchases > 0 && (
                      <span className="block rounded-t-mark border-2 border-quiet" style={height(row.purchases)} />
                    )}
                    {row && row.labour > 0 && <span className="block bg-quiet" style={height(row.labour)} />}
                  </span>
                </button>
              </li>
            );
          })}
        </ol>
        <ol
          aria-hidden="true"
          className="flex pt-1 text-xs text-muted"
          style={{ maxWidth: `${months.length * 4.5}rem` }}
        >
          {months.map((month, index) => (
            <li key={month} className="min-w-0 flex-1 text-center whitespace-nowrap">
              {/* With many months only some names fit. */}
              {index % Math.ceil(months.length / 8) === 0 && monthName(month)}
            </li>
          ))}
        </ol>
        {tip.label}
      </div>
    </div>
  );
}

/** What it costs, first as one number and then month by month. Currencies are never added, so each has its own chart. */
export function BudgetColumns({ budget }: { budget: Schemas['Budget'] }) {
  return (
    <section aria-labelledby="cost" className="section">
      <h2 id="cost">What it will cost</h2>
      <div className="grid gap-x-12 gap-y-8 @4xl:grid-cols-2">
        {budget.totals.map((total) => (
          <Columns
            key={total.currency}
            total={total}
            periods={budget.periods.filter((row) => row.currency === total.currency)}
          />
        ))}
      </div>
    </section>
  );
}
