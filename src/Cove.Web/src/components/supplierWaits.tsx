import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader, suppliersWaitingQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatDayOf, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import { DataTable, QueryView, type Column } from './data';
import { Form, TextField } from './forms';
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

/** One thing in the way, with what its supplier said where it is a supplier. */
type Row = Omit<S['Blocker'], 'kind'> & { kind: S['Blocker']['kind'] | 'notKnown'; wait?: Wait };

const NOT_KNOWN = 'Not known';

/** What holds systems up, the one that frees the most first. It stands above the tabs of Suppliers, and Plan links to it. */
export function SupplierWaits() {
  const { site } = useScope();
  const query = useQuery(suppliersWaitingQuery(site));
  return (
    <section aria-labelledby="waiting" className="mb-8">
      <h2 id="waiting" className="mb-2">
        What holds up work
      </h2>
      <QueryView query={query} subject="what holds up work">
        {({ items, blockers, notKnown, asOf, withoutService, purchaseClause }) => {
          const waits = new Map(items.map((wait) => [wait.supplier, wait]));
          const rows: Row[] = blockers.map((row) => ({ ...row, wait: row.kind === 'supplier' ? waits.get(row.name) : undefined }));
          // A count with no rank: it stands last, however large it is.
          if (notKnown.addresses > 0)
            rows.push({
              kind: 'notKnown',
              name: NOT_KNOWN,
              addresses: notKnown.addresses,
              steps: [],
              frees: [],
              alsoHeld: notKnown.services.map((service) => ({ ...service, by: [] })),
            });
          return (
            <>
              <Overdue suppliers={items.filter(({ products }) => products.some((product) => overdue(product, asOf)))} />
              {rows.length === 0 ? (
                <p className="text-muted">Nothing on record holds up a system.</p>
              ) : (
                <DataTable
                  name="What holds up work table"
                  columns={columnsOf(asOf, purchaseClause)}
                  rows={rows}
                  rowKey={({ kind, name }) => `${kind} ${name}`}
                />
              )}
              {withoutService > 0 && (
                <p className="mt-2 text-xs text-muted">
                  {plural(withoutService, 'more statement names', 'more statements name')} a product that no service on
                  record uses.
                </p>
              )}
            </>
          );
        }}
      </QueryView>
    </section>
  );
}

/** The day we meant to ask again has passed, and what the supplier said still holds work up. */
const overdue = ({ followUpDate }: { followUpDate: string | null }, asOf: string) =>
  followUpDate !== null && followUpDate < asOf;

function Overdue({ suppliers }: { suppliers: readonly Wait[] }) {
  if (suppliers.length === 0) return null;
  return (
    <p className="mb-2 font-medium text-warn">
      Overdue for an answer: {suppliers.map(({ supplier }) => supplier).join(', ')}.
    </p>
  );
}

const KINDS: Record<Row['kind'], string> = {
  supplier: 'Supplier',
  hardware: 'Hardware',
  library: 'Library',
  product: 'Product',
  notKnown: 'Nothing on record says what these need',
};

/** What one supplier said about each product we wait for. */
const Answers = ({ products, asOf }: { products: Wait['products']; asOf: string }) => (
  <ul className="space-y-2">
    {products.map((product) => (
      <li key={product.id}>
        <div className="font-medium">{[product.product, product.release].filter(Boolean).join(' ')}</div>
        <div>
          <Answer product={product} asOf={asOf} />
        </div>
        {product.noticeDays && (
          <div className="text-xs text-muted">The change itself takes {plural(product.noticeDays, 'day')}’ notice.</div>
        )}
      </li>
    ))}
  </ul>
);

const columnsOf = (asOf: string, clause: string): Column<Row>[] => [
  {
    header: 'In the way',
    kind: 'wrap',
    cell: ({ name, kind }) => (
      <>
        <div className="font-medium">{name}</div>
        <div className="text-xs text-muted">{KINDS[kind]}</div>
      </>
    ),
  },
  {
    header: 'What it needs',
    kind: 'wrap',
    wide: true,
    cell: ({ kind, wait, steps }) => (
      <div className="space-y-2">
        {wait && <Answers products={wait.products} asOf={asOf} />}
        {steps.map(({ step, addresses }) => (
          <p key={step}>
            {step}
            {steps.length > 1 && <span className="text-muted"> ({plural(addresses, 'server address', 'server addresses')})</span>}
          </p>
        ))}
        {kind === 'notKnown' && 'Import the installed software of these servers, or ask the vendor.'}
      </div>
    ),
  },
  { header: 'What fixing it frees', kind: 'wrap', cell: (row) => <Frees row={row} /> },
  {
    header: 'Follow up',
    kind: 'tight',
    cell: ({ wait }) =>
      wait && (
        <div className="space-y-1.5">
          <NextDay day={wait.products.flatMap(({ followUpDate }) => followUpDate ?? []).sort()[0]} asOf={asOf} />
          <SetFollowUp supplier={wait.supplier} products={wait.products} asOf={asOf} />
        </div>
      ),
  },
  {
    header: 'Request',
    cell: ({ wait }) =>
      wait && (
        <FormPanel title="Write a request" label={`Write a request to ${wait.supplier}`}>
          <Request supplier={wait.supplier} request={wait.request} clause={clause} />
        </FormPanel>
      ),
  },
];

function NextDay({ day, asOf }: { day: string | undefined; asOf: string }) {
  if (!day) return <div>Not planned</div>;
  return <div>{day < asOf ? <Badge tone="warn">Was due {formatDayOf(day)}</Badge> : formatDayOf(day)}</div>;
}

/** Each product has a day of its own, because one supplier can owe two answers. */
function SetFollowUp({ supplier, products, asOf }: { supplier: string; products: Wait['products']; asOf: string }) {
  const { me } = useScope();
  if (!can(me, 'plan.write')) return null;
  return (
    <FormPanel
      title={products.some(({ followUpDate }) => followUpDate) ? 'Change the date' : 'Set a date'}
      label={`Set when to ask ${supplier} again`}
    >
      {products.map((product) => (
        <FollowUp key={product.id} product={product} asOf={asOf} />
      ))}
    </FormPanel>
  );
}

function FollowUp({ product, asOf }: { product: S['WaitedProduct']; asOf: string }) {
  const set = useSiteMutation((followUpDate: string | null, site) =>
    unwrap(
      api.PUT('/suppliers/{id}/follow-up', {
        params: { path: { id: product.id }, header: siteHeader(site) },
        body: { followUpDate, was: product.followUpDate },
      }),
    ),
  );
  const name = [product.product, product.release].filter(Boolean).join(' ');
  return (
    <div className="space-y-2">
      <Form
        label={`When to ask about ${name} again`}
        submit="Save"
        pending={set.isPending}
        error={set.error}
        onSubmit={(values) => {
          const day = values('day') ?? null;
          if (day && day < asOf) return { field: 'day', message: 'Choose today or a later day' };
          set.mutate(day);
          return undefined;
        }}
      >
        <TextField
          name="day"
          text={`Ask about ${name} again on`}
          type="date"
          width="w-44"
          defaultValue={product.followUpDate ?? ''}
        />
      </Form>
      {set.isSuccess && (
        <p role="status">{product.followUpDate ? `Saved: ${formatDayOf(product.followUpDate)}.` : 'Saved: no date.'}</p>
      )}
    </div>
  );
}

/** More names than this stay folded. */
const SHOWN = 5;

function Systems({
  systems,
  planned,
}: {
  systems: readonly { id: string; name: string; by?: string[] }[];
  planned?: ReadonlySet<string>;
}) {
  const scoped = useScopedLink();
  const list = (some: typeof systems) => (
    <ul>
      {some.map(({ id, name, by }) => (
        <li key={id}>
          <Link className="link" to={scoped(`/services/${id}`)}>
            {name}
          </Link>
          {planned?.has(id) && (
            <span className="text-xs text-muted">, through a shared upgrade in the plan{by && by.length > 0 && ','}</span>
          )}
          {by && by.length > 0 && <span className="text-xs text-muted"> also waits for {by.join('; ')}</span>}
        </li>
      ))}
    </ul>
  );
  if (systems.length <= SHOWN) return list(systems);
  return (
    <>
      {list(systems.slice(0, SHOWN))}
      <details>
        <summary>{systems.length - SHOWN} more</summary>
        {list(systems.slice(SHOWN))}
      </details>
    </>
  );
}

function Frees({ row: { kind, addresses, frees, alsoHeld, wait } }: { row: Row }) {
  // A system that is tied to this supplier only by the plan is said to be: its own page goes by the software installed.
  const ties = wait?.products.flatMap(({ services }) => services) ?? [];
  const installed = new Set(ties.filter(({ linkedBy }) => linkedBy !== 'sharedUpgrade').map(({ id }) => id));
  const planned = new Set(ties.map(({ id }) => id).filter((id) => !installed.has(id)));
  const servers = addresses > 0 && ` (${plural(addresses, 'server address', 'server addresses')})`;
  if (kind === 'notKnown')
    return (
      <>
        <div>Not known{servers}</div>
        <Systems systems={alsoHeld} />
      </>
    );
  return (
    <div className="space-y-2">
      <div>
        <div>
          <span className="font-medium">{plural(frees.length, 'system')}</span>
          {servers}
        </div>
        <Systems systems={frees} planned={planned} />
      </div>
      {alsoHeld.length > 0 && (
        <div>
          <div className="text-xs text-muted">Not free yet</div>
          <Systems systems={alsoHeld} planned={planned} />
        </div>
      )}
    </div>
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
        Once you have asked, set the date you expect an answer under Follow up. To record the answer itself, an
        integration operator uploads the{' '}
        <a className="link" href="/files/templates/supplierResponse.csv" download="supplierResponse.csv">
          template for a supplier’s answer
        </a>
        .
      </p>
    </div>
  );
}
