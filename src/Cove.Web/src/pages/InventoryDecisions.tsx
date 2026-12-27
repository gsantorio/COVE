import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { applicationsQuery, assetMergesQuery, assetsQuery, exclusionsQuery, siteHeader } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { ExclusionDecision } from '../components/decisions';
import { Form, Refusal, SelectField, startOfDay, TextArea, TextField } from '../components/forms';
import { FormPanel } from '../components/openForm';
import { StatusBadge } from '../components/status';
import { Badge, Notice } from '../components/ui';
import { can } from '../lib/access';
import { formatDay, formatWhen, label, whenHeading } from '../lib/format';
import { useScope } from '../lib/scope';
import { Total } from './Inventory';

type S = Schemas;

// --- scope exclusions ---------------------------------------------------------------------------

export function Exclusions() {
  const { site, me } = useScope();
  const query = useQuery(exclusionsQuery(site));
  const columns: Column<S['Exclusion']>[] = [
    { header: 'System', cell: (row) => <span className="font-medium">{row.systemName}</span> },
    { header: 'Status', cell: (row) => <StatusBadge value={row.status} /> },
    { header: 'Reason', kind: 'wrap', cell: (row) => row.reason },
    {
      header: whenHeading('Requested'),
      kind: 'wrap',
      cell: (row) => `${formatWhen(row.requestedAt)} by ${row.requestedBy}`,
    },
    {
      header: whenHeading('Decided'),
      kind: 'wrap',
      cell: (row) =>
        row.decidedBy
          ? `${formatWhen(row.decidedAt)} by ${row.decidedBy}${row.approvalReference ? `, ${row.approvalReference}` : ''}`
          : 'Not decided',
    },
    {
      header: whenHeading('In effect from'),
      kind: 'tight',
      cell: (row) =>
        row.effectiveFrom ? formatDay(row.effectiveFrom) : row.decidedAt ? 'The beginning' : 'Not decided',
    },
    { header: whenHeading('Expires'), kind: 'tight', cell: (row) => formatDay(row.expiresAt) },
  ];
  return (
    <>
      <p className="mb-4">Systems left out of the coverage figures until a set date.</p>
      <div className="space-y-6">
        <QueryView query={query} subject="exclusions" showOrbit>
          {({ items }) => (
            <>
              {items.length === 0 ? (
                <Notice title="No exclusions">Every system counts toward coverage.</Notice>
              ) : (
                <DataTable name="Exclusions table" columns={columns} rows={items} rowKey={(row) => row.id} />
              )}
              {me.entitlements.approval &&
                items
                  .filter((row) => row.status === 'requested' || row.status === 'approved')
                  .map((row) => (
                    <section key={row.id} className="panel space-y-2 px-4 py-3" aria-label={`Decide ${row.systemName}`}>
                      <h2>
                        {row.systemName} <Badge>{label(row.status)}</Badge>
                      </h2>
                      <ExclusionDecision exclusion={row} />
                    </section>
                  ))}
            </>
          )}
        </QueryView>
        {can(me, 'scope.write') && <RequestExclusion />}
      </div>
    </>
  );
}

function RequestExclusion() {
  const { site } = useScope();
  const systems = useQuery(applicationsQuery(site, {}));
  const request = useSiteMutation((body: S['ExclusionRequest'], target) =>
    unwrap(api.POST('/scope/exclusions', { params: { header: siteHeader(target) }, body })),
  );
  return (
    <section aria-labelledby="request" className="panel space-y-2 px-4 py-3">
      <h2 id="request">Request an exclusion</h2>
      <QueryView query={systems} subject="systems">
        {({ items }) => (
          <Form
            label="Request an exclusion"
            submit="Request exclusion"
            pending={request.isPending}
            onSubmit={(values) => {
              const systemId = values('system');
              const reason = values('reason');
              const expires = values('expires');
              const effective = values('effective');
              if (!systemId || !reason || !expires)
                return {
                  field: !systemId ? 'system' : !expires ? 'expires' : 'reason',
                  message: 'Choose a system, a reason and an expiry date',
                };
              request.mutate({
                systemId,
                reason,
                expiresAt: startOfDay(expires),
                effectiveFrom: effective && startOfDay(effective),
              });
              return undefined;
            }}
          >
            <SelectField
              name="system"
              text="System"
              required
              empty="Choose"
              options={items
                .filter((row) => !row.retiredAt && !row.excluded)
                .map((row) => ({ value: row.id, text: row.name }))}
            />
            <TextField name="effective" text="In effect from (UTC)" type="date" width="w-44" />
            <TextField name="expires" text="Expires at the start of (UTC)" type="date" width="w-44" required />
            <TextArea name="reason" text="Reason" required />
          </Form>
        )}
      </QueryView>
      <Refusal error={request.error} />
    </section>
  );
}

// --- asset merges -------------------------------------------------------------------------------

export function MergedMachines() {
  const { site, me } = useScope();
  const merges = useQuery(assetMergesQuery(site));
  const assets = useQuery(assetsQuery(site, { includeRetired: true }));
  const decide = can(me, 'matches.decide');
  // The API returns IDs only, so names come from inventory. A record that is not listed keeps its ID.
  const name = (id: string) => assets.data?.items.find((asset) => asset.id === id)?.name ?? `Machine ${id}`;
  const columns: Column<S['AssetMerge']>[] = [
    { header: 'Kept', kind: 'wrap', cell: (row) => <span className="font-medium">{name(row.survivingAssetId)}</span> },
    { header: 'Merged into it', kind: 'wrap', cell: (row) => name(row.mergedAssetId) },
    {
      header: 'Status',
      cell: (row) => <Badge>{label(row.status)}</Badge>,
    },
    {
      header: whenHeading('Decided'),
      kind: 'wrap',
      cell: (row) => `${formatWhen(row.decidedAt)} by ${row.decidedBy}: ${row.reason}`,
    },
    {
      header: whenHeading('Reversed'),
      kind: 'wrap',
      cell: (row) =>
        row.reversedAt
          ? `${formatWhen(row.reversedAt)} by ${row.reversedBy ?? 'unknown'}: ${row.reverseReason ?? 'no reason'}`
          : 'No',
    },
  ];
  return (
    <>
      <p className="mb-4">Pairs of inventory records that a person decided are one machine. Neither record changes.</p>
      <div className="space-y-4">
        <QueryView query={merges} subject="merged machines" showOrbit>
          {({ items }) =>
            items.length === 0 ? (
              <Notice title="No machines are merged">Each inventory record counts as its own machine.</Notice>
            ) : (
              <>
                <Total count={items.length} cap={1000} one="merge" />
                <DataTable name="Merged machines table" columns={columns} rows={items} rowKey={(row) => row.id} />
                {decide && (
                  <div className="flex flex-wrap gap-2">
                    {items
                      .filter((row) => row.status === 'active')
                      .map((row) => (
                        <ReverseMerge
                          key={row.id}
                          id={row.id}
                          title={`${name(row.mergedAssetId)} and ${name(row.survivingAssetId)}`}
                        />
                      ))}
                  </div>
                )}
              </>
            )
          }
        </QueryView>
        {decide && <MergeAssets />}
      </div>
    </>
  );
}

function ReverseMerge({ id, title }: { id: string; title: string }) {
  const reverse = useSiteMutation((reason: string, site) =>
    unwrap(
      api.POST('/asset-merges/{id}/reverse', { params: { path: { id }, header: siteHeader(site) }, body: { reason } }),
    ),
  );
  return (
    <FormPanel title={`Separate ${title}`} onOpen={reverse.reset}>
      <Form
        label={`Separate ${title}`}
        submit="Reverse the merge"
        pending={reverse.isPending}
        onSubmit={(values) => {
          const reason = values('reason');
          if (!reason) return { field: 'reason', message: 'State the reason for reversing the merge' };
          reverse.mutate(reason);
          return undefined;
        }}
      >
        <TextArea name="reason" text="Reason" required />
      </Form>
      <Refusal error={reverse.error} />
    </FormPanel>
  );
}

function MergeAssets() {
  const { site } = useScope();
  const [search, setSearch] = useState('');
  const assets = useQuery(assetsQuery(site, { search: search || undefined }));
  const merge = useSiteMutation(({ keep, ...body }: S['MergeRequest'] & { keep: string }, target) =>
    unwrap(api.POST('/assets/{id}/merge', { params: { path: { id: keep }, header: siteHeader(target) }, body })),
  );
  return (
    <FormPanel title="Merge two machines" onOpen={merge.reset}>
      <form
        role="search"
        className="flex items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          setSearch(String(new FormData(event.currentTarget).get('asset')).trim());
        }}
      >
        <label>
          <span className="field-label">Narrow the choices by name or alias</span>
          <input className="field w-56" type="search" name="asset" maxLength={200} />
        </label>
        <button type="submit" className="btn">
          Find
        </button>
      </form>
      <QueryView query={assets} subject="machines">
        {({ items }) => {
          const options = items
            .filter((asset) => asset.mergedInto === null)
            .map((asset) => ({ value: asset.id, text: `${asset.name} (${asset.source})` }));
          return (
            <Form
              label="Merge two machines"
              submit="Merge machines"
              kind="primary"
              pending={merge.isPending}
              onSubmit={(values) => {
                const keep = values('keep');
                const mergedAssetId = values('merged');
                const reason = values('reason');
                if (!keep || !mergedAssetId || !reason)
                  return {
                    field: !keep ? 'keep' : !mergedAssetId ? 'merged' : 'reason',
                    message: 'Choose both machines and state the reason',
                  };
                merge.mutate({ keep, mergedAssetId, reason });
                return undefined;
              }}
            >
              <SelectField name="keep" text="Keep" required empty="Choose" options={options} />
              <SelectField name="merged" text="Merge into it" required empty="Choose" options={options} />
              <TextArea name="reason" text="Reason" required />
            </Form>
          );
        }}
      </QueryView>
      <Refusal error={merge.error} />
      {merge.isSuccess && <p role="status">Merged.</p>}
    </FormPanel>
  );
}
