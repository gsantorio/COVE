import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { siteHeader, upgradesQuery } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import {
  Form,
  Refusal,
  SelectField,
  TextArea,
  TextField,
  UrlFilters,
  UTC_HINT,
  UTC_PROBLEM,
  utcValue,
} from '../components/forms';
import { FormPanel } from '../components/openForm';
import { KEY_HINT, PlanHeader } from '../components/plan';
import { Badge, Definition, Notice } from '../components/ui';
import { can } from '../lib/access';
import { clockName, formatDay, formatWhen, label, whenHeading } from '../lib/format';
import { useSubjects } from '../lib/names';
import { toScopeText, useScope, useUrlState } from '../lib/scope';

type S = Schemas;
type Upgrade = S['SharedUpgrade'];

const NEEDS: Record<string, (row: Upgrade) => boolean> = {
  dates: (row) => row.warnings.length > 0,
  conflict: (row) => row.conflicts.length > 0,
  window: (row) => row.consumersWithoutWindow.length > 0,
};

export function Upgrades() {
  const { site, me } = useScope();
  const [params] = useUrlState();
  const needs = NEEDS[params.get('needs') ?? ''];
  const query = useQuery(upgradesQuery(site));
  return (
    <>
      <PlanHeader>One upgrade that several services depend on, planned and paid for once.</PlanHeader>
      <QueryView query={query} subject="shared upgrades" showOrbit>
        {({ items }) => {
          const rows = needs ? items.filter(needs) : items;
          return (
            <div className="space-y-5">
              <UrlFilters
                selects={[
                  {
                    name: 'needs',
                    text: 'Needs attention',
                    options: [
                      { value: 'conflict', text: 'Conflicting windows' },
                      { value: 'dates', text: 'Supplier or notice does not fit' },
                      { value: 'window', text: 'A service without a window' },
                    ],
                  },
                ]}
              />
              {items.length === 0 ? (
                <Notice title="No shared upgrades in this site">
                  An upgrade is shared when more than one service waits for it.
                </Notice>
              ) : rows.length === 0 ? (
                <Notice title="No shared upgrades match this filter">Clear the filter to see the others.</Notice>
              ) : (
                rows.map((row) => <UpgradeCard key={row.id} upgrade={row} />)
              )}
              {can(me, 'plan.write') && <AddUpgrade />}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}

const windowText = (start: string | null, end: string | null) => `${formatDay(start)} to ${formatDay(end)} ${clockName()}`;

const CONSUMERS: Column<S['UpgradeConsumer']>[] = [
  { header: 'Service', cell: (row) => <span className="font-medium">{row.serviceName}</span> },
  {
    get header() {
      return whenHeading('Maintenance window');
    },
    kind: 'wrap',
    cell: (row) =>
      row.windowStart ? (
        `${formatWhen(row.windowStart)} to ${formatWhen(row.windowEnd)}`
      ) : (
        <Badge tone="warn">No window</Badge>
      ),
  },
  { header: 'Owner', cell: (row) => row.ownerName ?? 'No owner on record' },
  { header: 'Note', kind: 'wrap', cell: (row) => row.note ?? 'None' },
];

function UpgradeCard({ upgrade }: { upgrade: Upgrade }) {
  const { me } = useScope();
  const heading = `upgrade-${upgrade.id}`;
  return (
    <article aria-labelledby={heading} className="panel space-y-3 px-4 py-3">
      <div className="flex flex-wrap items-center gap-2">
        <h2 id={heading}>{upgrade.title}</h2>
        <Badge>{label(upgrade.status)}</Badge>
      </div>
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-4">
        <Definition term="Key">{upgrade.key}</Definition>
        <Definition term="Product">
          {[upgrade.product ?? 'Not stated', upgrade.targetRelease].filter(Boolean).join(' ')}
        </Definition>
        <Definition term="Owner">{upgrade.ownerName ?? 'No owner on record'}</Definition>
        <Definition term="Common window">
          {upgrade.commonWindowStart
            ? windowText(upgrade.commonWindowStart, upgrade.commonWindowEnd)
            : upgrade.conflicts.length > 0
              ? 'None, windows conflict'
              : 'None stated'}
          {upgrade.commonWindowStart && upgrade.consumersWithoutWindow.length > 0 && ' (stated windows only)'}
        </Definition>
      </dl>
      {upgrade.conflicts.length > 0 && (
        <Notice tone="bad" title="Conflicting maintenance windows">
          <ul>
            {upgrade.conflicts.map((conflict) => (
              <li key={`${conflict.serviceA} ${conflict.serviceB}`}>
                {conflict.serviceA} and {conflict.serviceB}: {conflict.detail}
              </li>
            ))}
          </ul>
        </Notice>
      )}
      {upgrade.warnings.length > 0 && (
        <Notice tone="warn" title="The supplier or the notice period does not fit this plan">
          <ul>
            {upgrade.warnings.map((warning) => (
              <li key={warning}>{warning}</li>
            ))}
          </ul>
        </Notice>
      )}
      {upgrade.consumersWithoutWindow.length > 0 && (
        <Notice tone="warn" title="Services without a maintenance window">
          {upgrade.consumersWithoutWindow.join(', ')}. Whether these conflict is not known.
        </Notice>
      )}
      {upgrade.consumers.length === 0 ? (
        <p className="text-muted">No service is recorded as a consumer.</p>
      ) : (
        <DataTable
          name={`Consumers of ${upgrade.title}`}
          columns={CONSUMERS}
          rows={upgrade.consumers}
          rowKey={(row) => row.serviceId}
        />
      )}
      {can(me, 'plan.write') && <SetConsumer upgrade={upgrade} />}
    </article>
  );
}

function SetConsumer({ upgrade }: { upgrade: Upgrade }) {
  const { services, query } = useSubjects();
  const [serviceId, setServiceId] = useState('');
  const known = upgrade.consumers.find((row) => row.serviceId === serviceId);
  const put = useSiteMutation((body: S['UpgradeConsumerRequest'], site) =>
    unwrap(
      api.PUT('/upgrades/{id}/consumers', { params: { path: { id: upgrade.id }, header: siteHeader(site) }, body }),
    ),
  );
  return (
    <FormPanel title="Add a service or change its window" onOpen={put.reset}>
      <Form
        label={`Set a consumer of ${upgrade.title}`}
        submit="Save service"
        kind="primary"
        pending={put.isPending}
        onSubmit={(values) => {
          const windowStart = utcValue(values('start'));
          const windowEnd = utcValue(values('end'));
          if (!serviceId) return { field: 'service', message: 'Choose a service' };
          if (windowStart === null || windowEnd === null)
            return { field: windowStart === null ? 'start' : 'end', message: UTC_PROBLEM };
          put.mutate({ serviceId, windowStart, windowEnd, ownerName: values('owner'), note: values('note') });
          return undefined;
        }}
      >
        <SelectField
          name="service"
          text="Service"
          required
          empty={query.isError ? 'Services could not be read' : 'Choose'}
          options={services}
          value={serviceId}
          onChange={setServiceId}
        />
        {/* What is saved replaces the earlier entry, so the fields start from it. */}
        <div
          key={`${serviceId} ${known?.windowStart} ${known?.windowEnd}`}
          className="flex flex-wrap items-end gap-x-4 gap-y-2"
        >
          <TextField
            name="start"
            text="Window start (UTC)"
            hint={UTC_HINT}
            defaultValue={toScopeText(known?.windowStart ?? undefined)}
          />
          <TextField
            name="end"
            text="Window end (UTC)"
            hint={UTC_HINT}
            defaultValue={toScopeText(known?.windowEnd ?? undefined)}
          />
          <TextField name="owner" text="Owner" defaultValue={known?.ownerName ?? ''} />
          <TextArea name="note" text="Note" defaultValue={known?.note ?? ''} />
        </div>
      </Form>
      <Refusal error={put.error} />
      {put.isSuccess && <p role="status">Saved.</p>}
    </FormPanel>
  );
}

function AddUpgrade() {
  const create = useSiteMutation((body: S['UpgradeCreate'], site) =>
    unwrap(api.POST('/upgrades', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <FormPanel title="Add a shared upgrade" onOpen={create.reset}>
      <Form
        label="Add a shared upgrade"
        submit="Add upgrade"
        kind="primary"
        pending={create.isPending}
        onSubmit={(values) => {
          const key = values('key');
          const title = values('title');
          if (!key || !title) return { field: key ? 'title' : 'key', message: 'State the key and the title' };
          create.mutate({
            key,
            title,
            product: values('product'),
            targetRelease: values('release'),
            ownerName: values('owner'),
          });
          return undefined;
        }}
      >
        <TextField name="key" text="Key" hint={KEY_HINT} required />
        <TextField name="title" text="Title" width="w-80" required />
        <TextField name="product" text="Product" />
        <TextField name="release" text="Target release" width="w-36" />
        <TextField name="owner" text="Owner" />
      </Form>
      <Refusal error={create.error} />
      {create.data && <p role="status">Added {create.data.key}.</p>}
    </FormPanel>
  );
}
