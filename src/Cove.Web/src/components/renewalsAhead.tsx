import type { Schemas } from '../api/client';
import { formatCount, formatDate, plural } from '../lib/format';
import { TableRegion } from './ui';

/** What the falling limit on public TLS certificates means in work: renewals a year for each owner. Folded, as it is planning and no alarm. */
export function RenewalsAhead({ lifetimes }: { lifetimes: Schemas['PublicLifetimes'] }) {
  const { source, steps, owners, certificates, renewalsPerYear } = lifetimes;
  const rows = [
    ...(owners ?? []).map((owner) => ({ ...owner, name: owner.name ?? 'No owner on record' })),
    ...(owners?.length === 1 ? [] : [{ name: 'All', certificates, renewalsPerYear }]),
  ];
  return (
    <details>
      <summary>Public certificates get shorter: renewals a year{owners && ' by owner'}</summary>
      <div className="space-y-3 pt-2">
        <p>
          Automate renewal, with ACME or the tool you have.{' '}
          <span className="text-muted">Certificates already issued stay valid; the limit applies to the next one.</span>
        </p>
        <TableRegion label="Renewals a year">
          <table className="data-table">
            <thead>
              <tr>
                <th scope="col">{owners ? 'Owner' : 'Owners'}</th>
                <th scope="col">Certificates</th>
                {steps.map(({ from, days }) => (
                  <th key={from} scope="col" className="whitespace-nowrap">
                    At most {plural(days, 'day')}
                    <span className="block">from {formatDate(from)}</span>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr key={row.name}>
                  <th scope="row" className="text-left font-semibold">
                    {row.name}
                  </th>
                  <td>{formatCount(row.certificates)}</td>
                  {steps.map(({ from }, index) => (
                    <td key={from}>{formatCount(row.renewalsPerYear[index] ?? 0)}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </TableRegion>
        <p className="text-sm text-muted">
          <a className="link" href={source.url} target="_blank" rel="noreferrer">
            {source.title}
          </a>
          , read {formatDate(source.readOn)}
        </p>
      </div>
    </details>
  );
}
