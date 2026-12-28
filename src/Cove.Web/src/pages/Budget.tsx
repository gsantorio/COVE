import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { budgetQuery, capabilityQuery, scheduleQuery, siteHeader, upgradesQuery } from '../api/queries';
import { BudgetColumns } from '../components/budgetColumns';
import { DataTable, QueryView, type Column } from '../components/data';
import { Form, Refusal, SelectField, TextArea, TextField, UrlFilters } from '../components/forms';
import { FormPanel } from '../components/openForm';
import { KEY_HINT, PlanHeader, ServiceField } from '../components/plan';
import { SidePanel } from '../components/SidePanel';
import { Badge, Definition, Notice } from '../components/ui';
import { can } from '../lib/access';
import { formatCount, formatDayOf, formatMoney, formatMonth, label } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { systemRows } from '../lib/systems';

type S = Schemas;

const MONTH = /^\d{4}-(0[1-9]|1[0-2])$/;
const month = (value: string | null) => (value && MONTH.test(value) ? value : undefined);

const PERIODS: Column<S['BudgetPeriod']>[] = [
  { header: 'Period', kind: 'tight', cell: (row) => <span className="font-medium">{row.period === 'all' ? 'Total' : formatMonth(row.period)}</span> },
  { header: 'Labor hours', kind: 'number', cell: (row) => row.hours.toLocaleString('en-US') },
  { header: 'Labor', kind: 'number', cell: (row) => formatMoney(row.labour, row.currency) },
  { header: 'Purchases', kind: 'number', cell: (row) => formatMoney(row.purchases, row.currency) },
  { header: 'Total', kind: 'number', cell: (row) => <span className="font-medium">{formatMoney(row.total, row.currency)}</span> },
];

const SERVICES: Column<S['BudgetService']>[] = [
  { header: 'Service', cell: (row) => <span className="font-medium">{row.serviceName}</span> },
  { header: 'Direct cost', kind: 'number', cell: (row) => formatMoney(row.direct, row.currency) },
  { header: 'Shared upgrades it uses, not added', kind: 'number', cell: (row) => formatMoney(row.shared, row.currency) },
];

export function Budget() {
  const { site, me } = useScope();
  const [params, patch] = useUrlState();
  const from = month(params.get('periodFrom'));
  const to = month(params.get('periodTo'));
  const includeWithdrawn = params.get('withdrawn') === 'shown' || undefined;
  const all = useQuery(budgetQuery(site, {}));
  const query = useQuery(budgetQuery(site, { from, to, includeWithdrawn }));
  const months = [...new Set(all.data?.periods.map((row) => row.period))].map((value) => ({ value, text: formatMonth(value) }));
  const upgrades = useQuery(upgradesQuery(site));
  const scoped = useScopedLink();
  const selected = params.get('line');
  const write = can(me, 'plan.write');

  const lines: Column<S['BudgetLine']>[] = [
    {
      header: 'Line',
      kind: 'wrap',
      cell: (row) => (
        <>
          <div className="font-medium">{row.description}</div>
          <div className="text-xs text-muted">{row.key}</div>
          {row.withdrawn && <Badge>Withdrawn, not counted</Badge>}
        </>
      ),
    },
    {
      header: 'Period',
      kind: 'tight',
      cell: (row) => {
        const from = upgrades.data?.items.find(({ key }) => key === row.upgradeKey)?.earliestDate;
        return (
          <>
            {formatMonth(row.period)}
            {!row.withdrawn && from && row.period < from.slice(0, 7) && (
              <div className="text-xs whitespace-normal">
                <span className="font-semibold text-warn">Too early:</span>{' '}
                <Link to={scoped('/plan/upgrades')}>the upgrade fits from {formatDayOf(from)}</Link>
              </div>
            )}
          </>
        );
      },
    },
    { header: 'Kind', cell: (row) => label(row.category) },
    {
      header: 'Hours and rate',
      kind: 'number',
      cell: (row) => (row.hours === null || row.rate === null ? 'Not labor' : `${row.hours} h at ${formatMoney(row.rate, row.currency)}`),
    },
    { header: 'Amount', kind: 'number', cell: (row) => formatMoney(row.amount, row.currency) },
    {
      header: 'Belongs to',
      kind: 'wrap',
      cell: (row) =>
        row.upgradeKey ? `Shared upgrade ${row.upgradeKey}` : row.serviceId ? (row.serviceName ?? 'Unnamed service') : 'The site',
    },
    { header: 'Milestone', cell: (row) => row.milestoneKey ?? 'None' },
    { header: 'Basis', kind: 'wrap', cell: (row) => row.basis ?? 'Not stated' },
    ...(write
      ? [
          {
            header: 'Change',
            cell: (row: S['BudgetLine']) =>
              row.withdrawn ? (
                'Withdrawn'
              ) : (
                <button
                  type="button"
                  className="link"
                  data-line={row.key}
                  aria-label={`Withdraw ${row.key}`}
                  onClick={() => patch({ line: row.key })}
                >
                  Withdraw
                </button>
              ),
          },
        ]
      : []),
  ];

  return (
    <>
      <PlanHeader>Labor and purchases by month. Amounts in different currencies are never added together.</PlanHeader>
      <div className="pb-3">
      <UrlFilters
        selects={[
          { name: 'periodFrom', text: 'From month', any: 'First', options: months },
          { name: 'periodTo', text: 'To month', any: 'Last', options: months },
          { name: 'withdrawn', text: 'Withdrawn lines', any: 'Hidden', options: [{ value: 'shown', text: 'Shown' }] },
        ]}
      />
      </div>
      <QueryView query={query} subject="the budget" showOrbit>
        {(budget) => {
          const open = budget.lines.find((row) => row.key === selected && !row.withdrawn);
          return (
            <div className="space-y-10">
              {budget.lines.length === 0 ? (
                <Notice title={from || to ? 'No budget lines in these months' : 'No budget lines in this site'}>
                  Costs appear once a line is added.
                </Notice>
              ) : (
                <>
                  <BudgetColumns budget={budget}>
                    <NotCounted budget={all.data} />
                  </BudgetColumns>
                  <section aria-labelledby="periods" className="section">
                    <h2 id="periods">By month</h2>
                    <DataTable
                      name="Budget by month table"
                      columns={PERIODS}
                      rows={[...budget.periods, ...budget.totals]}
                      rowKey={(row) => `${row.period} ${row.currency}`}
                    />
                  </section>
                  <section aria-labelledby="by-service" className="section">
                    <h2 id="by-service">By service</h2>
                    <Notice tone="info" title="A shared upgrade is counted once">
                      The site total includes its cost once. The shared column shows what a service relies on and is not
                      added to that service, so do not add the two columns together.
                    </Notice>
                    {budget.services.length === 0 ? (
                      <p className="text-muted">No line belongs to a service or to a shared upgrade that a service uses.</p>
                    ) : (
                      <DataTable
                        name="Budget by service table"
                        columns={SERVICES}
                        rows={budget.services}
                        rowKey={(row) => `${row.serviceId} ${row.currency}`}
                      />
                    )}
                  </section>
                  <section aria-labelledby="lines" className="section">
                    <h2 id="lines">Lines</h2>
                    <DataTable name="Budget lines table" columns={lines} rows={budget.lines} rowKey={(row) => row.id} />
                  </section>
                </>
              )}
              {write && <AddLine />}
              {write && open && (
                <SidePanel
                  key={open.id}
                  title={`Withdraw ${open.key}`}
                  returnFocusSelector={`[data-line="${CSS.escape(open.key)}"]`}
                  onClose={() => patch({ line: undefined })}
                >
                  <Withdraw line={open} onDone={() => patch({ line: undefined })} />
                </SidePanel>
              )}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}

/** What the total leaves out. A line for the whole site may pay for any system, so then nothing is counted. */
function NotCounted({ budget }: { budget: S['Budget'] | undefined }) {
  const scope = useScope();
  // The servers as they are now: a budget has no time window.
  const now = { site: scope.site, from: undefined, to: undefined, asOf: undefined };
  const capability = useQuery({ ...capabilityQuery(now), enabled: can(scope.me, 'aggregates.read') });
  const paid = new Set(budget?.services.map(({ serviceName }) => serviceName));
  const siteWide = budget?.lines.some(({ withdrawn, serviceId, upgradeKey }) => !withdrawn && !serviceId && !upgradeKey);
  const without =
    budget && !siteWide
      ? systemRows(capability.data?.endpoints ?? [], []).filter(
          ({ state, endpoints }) =>
            state === 'unsafe' && !endpoints.some(({ endpoint }) => endpoint.serviceName && paid.has(endpoint.serviceName)),
        ).length
      : 0;
  return (
    <p className="text-muted">
      Covers only what has a budget line.
      {without > 0 && ` ${without === 1 ? '1 system to fix has' : `${formatCount(without)} systems to fix have`} none.`}
    </p>
  );
}

function Withdraw({ line, onDone }: { line: S['BudgetLine']; onDone: () => void }) {
  const withdraw = useSiteMutation((reason: string, site) =>
    unwrap(
      api.POST('/budget/lines/{id}/withdraw', {
        params: { path: { id: line.id }, header: siteHeader(site) },
        body: { reason },
      }),
    ),
  );
  return (
    <div className="space-y-4">
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2">
        <Definition term="Line">{line.description}</Definition>
        <Definition term="Amount">{formatMoney(line.amount, line.currency)}</Definition>
      </dl>
      <p className="text-muted">A withdrawn line stays on record but no longer counts. You cannot restore it.</p>
      <Form
        label={`Withdraw ${line.key}`}
        submit="Withdraw line"
        kind="danger"
        pending={withdraw.isPending}
        onSubmit={(values) => {
          const reason = values('reason');
          if (!reason) return { field: 'reason', message: 'State the reason for withdrawing the line' };
          withdraw.mutate(reason, { onSuccess: onDone });
          return undefined;
        }}
      >
        <TextArea name="reason" text="Reason" required />
      </Form>
      <Refusal error={withdraw.error} />
    </div>
  );
}

function AddLine() {
  const { site } = useScope();
  const [category, setCategory] = useState<S['BudgetCategory']>('labour');
  const upgrades = useQuery(upgradesQuery(site));
  const schedule = useQuery(scheduleQuery(site));
  const create = useSiteMutation((body: S['BudgetLineCreate'], target) =>
    unwrap(api.POST('/budget/lines', { params: { header: siteHeader(target) }, body })),
  );
  return (
    <FormPanel title="Add a budget line" onOpen={create.reset}>
      <Form
        label="Add a budget line"
        submit="Add line"
        kind="primary"
        pending={create.isPending}
        onSubmit={(values) => {
          const key = values('key');
          const description = values('description');
          const period = values('period');
          const currency = values('currency')?.toUpperCase();
          if (!key || !description || !period || !currency)
            return {
              field: !key ? 'key' : !description ? 'description' : !period ? 'period' : 'currency',
              message: 'State the key, description, month and currency',
            };
          if (!MONTH.test(period)) return { field: 'period', message: 'Write the month as 2027-03' };
          const number = (name: string) => (values(name) === undefined ? undefined : Number(values(name)));
          const cost =
            category === 'labour' ? { hours: number('hours'), rate: number('rate') } : { amount: number('amount') };
          const wrong = Object.entries(cost).find(([, value]) => value === undefined || Number.isNaN(value));
          if (wrong)
            return {
              field: wrong[0],
              message: category === 'labour' ? 'A labor line needs hours and a rate' : 'A purchase needs an amount',
            };
          create.mutate({
            key,
            description,
            period,
            currency,
            category,
            ...cost,
            serviceId: values('service'),
            upgradeId: values('upgrade'),
            milestoneId: values('milestone'),
            basis: values('basis'),
          });
          return undefined;
        }}
      >
        <TextField name="key" text="Key" hint={KEY_HINT} required />
        <TextField name="description" text="Description" width="w-80" required />
        <TextField name="period" text="Month" hint="2027-03" width="w-28" required />
        <label>
          <span className="field-label">Kind</span>
          <select className="field" value={category} onChange={(event) => setCategory(event.target.value as S['BudgetCategory'])}>
            <option value="labour">Labor</option>
            <option value="purchase">Purchase</option>
          </select>
        </label>
        {category === 'labour' ? (
          <>
            <TextField name="hours" text="Hours" width="w-28" required />
            <TextField name="rate" text="Rate per hour" width="w-28" required />
          </>
        ) : (
          <TextField name="amount" text="Amount" width="w-36" required />
        )}
        <TextField name="currency" text="Currency code" hint="EUR" width="w-24" required />
        <ServiceField empty="No single service" />
        <SelectField
          name="upgrade"
          text="Shared upgrade"
          empty="None"
          options={(upgrades.data?.items ?? []).map((row) => ({ value: row.id, text: `${row.key}: ${row.title}` }))}
        />
        <SelectField
          name="milestone"
          text="Milestone"
          empty="None"
          options={(schedule.data?.milestones ?? []).map((row) => ({ value: row.id, text: `${row.key}: ${row.title}` }))}
        />
        <TextArea name="basis" text="Basis of the estimate" />
      </Form>
      <Refusal error={create.error} />
      {create.data && <p role="status">Added {create.data.key}.</p>}
    </FormPanel>
  );
}
