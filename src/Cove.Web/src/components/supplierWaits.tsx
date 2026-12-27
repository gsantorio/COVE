import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import type { Schemas } from '../api/client';
import { suppliersWaitingQuery } from '../api/queries';
import { formatDayOf, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { DataTable, QueryView, type Column } from './data';
import { CopyButton } from './howTo';
import { FormPanel } from './openForm';
import { Badge } from './ui';

type S = Schemas;
type Wait = S['SupplierWait'];

/** What one supplier said about one product, or since when it says nothing. */
function Answer({ product, asOf }: { product: S['WaitedProduct']; asOf: string }) {
  const { response, targetRelease, promisedDate, noAnswerDays, noAnswerSince } = product;
  if (response === 'noResponse')
    return (
      <>
        <Badge tone="warn">{noAnswerDays ? `No answer for ${plural(noAnswerDays, 'day')}` : 'No answer'}</Badge>
        {noAnswerSince && <span className="text-xs text-muted"> since {formatDayOf(noAnswerSince)}</span>}
      </>
    );
  if (response === 'notSupported') return <Badge tone="bad">Will not support it</Badge>;
  const release = targetRelease ? `Release ${targetRelease}` : 'A newer release';
  if (!promisedDate) return <>{release}, no date given</>;
  return (
    <>
      {release} promised for {formatDayOf(promisedDate)}{' '}
      {promisedDate < asOf && <Badge tone="bad">Date has passed</Badge>}
    </>
  );
}

/** Which suppliers we wait for, since when, what they promised and what waits for them. It stands above the tabs of Suppliers. */
export function SupplierWaits() {
  const { site } = useScope();
  const query = useQuery(suppliersWaitingQuery(site));
  return (
    <section aria-labelledby="waiting" className="mb-8">
      <h2 id="waiting" className="mb-2">
        Suppliers that hold up work
      </h2>
      <QueryView query={query} subject="the suppliers that hold up work">
        {({ items, asOf, withoutService, purchaseClause }) => (
          <>
            {items.length === 0 ? (
              <p className="text-muted">No statement on record says that a supplier holds up a service.</p>
            ) : (
              <DataTable
                name="Suppliers that hold up work table"
                columns={columnsOf(asOf, purchaseClause)}
                rows={items}
                rowKey={({ supplier }) => supplier}
              />
            )}
            {withoutService > 0 && (
              <p className="mt-2 text-xs text-muted">
                {plural(withoutService, 'more statement names', 'more statements name')} a product that no service on
                record uses.
              </p>
            )}
          </>
        )}
      </QueryView>
    </section>
  );
}

const columnsOf = (asOf: string, clause: string): Column<Wait>[] => [
  { header: 'Supplier', kind: 'wrap', cell: ({ supplier }) => <span className="font-medium">{supplier}</span> },
  {
    header: 'What we wait for',
    kind: 'wrap',
    wide: true,
    cell: ({ products }) => (
      <ul className="space-y-2">
        {products.map((product) => (
          <li key={product.id}>
            <div className="font-medium">{[product.product, product.release].filter(Boolean).join(' ')}</div>
            <div>
              <Answer product={product} asOf={asOf} />
            </div>
            {product.noticeDays && (
              <div className="text-xs text-muted">
                The change itself takes {plural(product.noticeDays, 'day')}’ notice.
              </div>
            )}
          </li>
        ))}
      </ul>
    ),
  },
  { header: 'Services held up', kind: 'wrap', cell: ({ products }) => <Services products={products} /> },
  {
    header: 'Follow up',
    kind: 'tight',
    cell: ({ products }) => {
      const next = products.flatMap(({ followUpDate }) => followUpDate ?? []).sort()[0];
      if (!next) return 'Not planned';
      return next < asOf ? <Badge tone="warn">Was due {formatDayOf(next)}</Badge> : formatDayOf(next);
    },
  },
  {
    header: 'Request',
    cell: ({ supplier, request }) => (
      <FormPanel title="Write a request" label={`Write a request to ${supplier}`}>
        <Request supplier={supplier} request={request} clause={clause} />
      </FormPanel>
    ),
  },
];

function Services({ products }: { products: Wait['products'] }) {
  const scoped = useScopedLink();
  const services = new Map(products.flatMap((product) => product.services.map(({ id, name }) => [id, name] as const)));
  return (
    <ul>
      {[...services].map(([id, name]) => (
        <li key={id}>
          <Link className="link" to={scoped(`/services/${id}`)}>
            {name}
          </Link>
        </li>
      ))}
    </ul>
  );
}

function Draft({ label, copy, text: written, rows }: { label: string; copy: string; text: string; rows: number }) {
  const [text, setText] = useState(written);
  return (
    <div className="space-y-2">
      <label className="block">
        <span className="field-label">{label}</span>
        <textarea
          className="field block w-full py-2"
          rows={rows}
          value={text}
          onChange={(event) => setText(event.target.value)}
        />
      </label>
      {/* Drawn anew when the text changes, so that "Copied" never stands beside words that were not. */}
      <CopyButton key={text} text={text}>
        {copy}
      </CopyButton>
    </div>
  );
}

function Request({ supplier, request, clause }: { supplier: string; request: string; clause: string }) {
  return (
    <div className="space-y-6">
      <p className="text-muted">
        Check the text, put in a date and send it to {supplier} yourself. It names your services: take out what the
        supplier need not know.
      </p>
      <Draft label="Request" copy="Copy the request" text={request} rows={24} />
      <details>
        <summary>Purchase clause</summary>
        <div className="mt-2 space-y-2">
          <p className="text-muted">A starting point, not legal advice. Let your purchasing or legal team check it.</p>
          <Draft label="Clause" copy="Copy the clause" text={clause} rows={10} />
        </div>
      </details>
      <p className="text-xs text-muted">
        To record that you asked, put the date you expect an answer in the column nextReviewDate of the{' '}
        <a className="link" href="/files/templates/supplierResponse.csv" download="supplierResponse.csv">
          template for a supplier’s answer
        </a>
        . An integration operator uploads it.
      </p>
    </div>
  );
}
