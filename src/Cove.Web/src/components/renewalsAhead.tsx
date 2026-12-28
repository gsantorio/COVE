import type { Schemas } from '../api/client';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { DataTable, type Column } from './data';

/** What the falling limit on public TLS certificates means in work: renewals a year for each owner. Folded, as it is planning and no alarm. */
export function RenewalsAhead({ lifetimes }: { lifetimes: Schemas['PublicLifetimes'] }) {
  const { source, steps, issuerLimits, owners, certificates, renewalsPerYear } = lifetimes;
  const rows = [
    ...(owners ?? []).map((owner) => ({ ...owner, name: owner.name ?? 'No owner on record' })),
    ...(owners?.length === 1 ? [] : [{ name: 'All', certificates, renewalsPerYear }]),
  ];
  // The dates are those of the rules. The last one that has come is the limit of today.
  const today = new Date().toISOString().slice(0, 10);
  const current = steps.findLastIndex(({ from }) => from <= today);
  const columns: Column<(typeof rows)[number]>[] = [
    { header: owners ? 'Owner' : 'Owners', cell: ({ name }) => <span className="font-semibold">{name}</span> },
    { header: 'Certificates', cell: (row) => formatCount(row.certificates) },
    ...steps.map(({ from, days }, index) => ({
      header: `At most ${plural(days, 'day')}, ${index === current ? 'now' : `from ${formatDayOf(from)}`}`,
      cell: (row: (typeof rows)[number]) => formatCount(row.renewalsPerYear[index] ?? 0),
    })),
  ];
  return (
    <details>
      <summary>Public certificates get shorter: renewals a year{owners && ' by owner'}</summary>
      <div className="space-y-3 pt-2">
        <p>
          Automate renewal, with ACME or the tool you have.{' '}
          <span className="text-muted">Certificates already issued stay valid; the limit applies to the next one.</span>
        </p>
        <DataTable name="Renewals a year" columns={columns} rows={rows} rowKey={({ name }) => name} />
        <p className="text-sm text-muted">
          <a className="link" href={source.url} target="_blank" rel="noreferrer">
            {source.title}
          </a>
          , read {formatDayOf(source.readOn)}
        </p>
        {issuerLimits?.map(({ issuer, title, url, readOn, steps: own }) => (
          <p key={issuer} className="text-sm text-muted">
            Counted with {issuer}’s own shorter limits: {own.map(({ from, days }) => `${plural(days, 'day')} from ${formatDayOf(from)}`).join(', ')}.{' '}
            <a className="link" href={url} target="_blank" rel="noreferrer">
              {title}
            </a>
            , read {formatDayOf(readOn)}
          </p>
        ))}
      </div>
    </details>
  );
}
