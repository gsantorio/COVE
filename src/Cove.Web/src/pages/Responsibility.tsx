import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { responsibilitiesQuery, siteHeader } from '../api/queries';
import { DataTable, QueryView, type Column } from '../components/data';
import { Form, Refusal, SelectField, TextArea, TextField, UTC_HINT, UTC_PROBLEM, utcValue } from '../components/forms';
import { FormPanel } from '../components/openForm';
import { Badge } from '../components/ui';
import { can } from '../lib/access';
import { formatDay, formatMoment, whenHeading } from '../lib/format';
import { useScope } from '../lib/scope';

type S = Schemas;
type Assignment = S['ResponsibilityAssignment'];

const KINDS: { value: S['Responsibility']; text: string }[] = [
  { value: 'service', text: 'Service owner' },
  { value: 'technical', text: 'Technical owner' },
  { value: 'program', text: 'Program owner' },
];

/** An assignment recorded for a later day is open at once, so whether it is in force is read from its dates. */
function period({ effectiveFrom, effectiveTo }: Assignment, now: number): 'now' | 'later' | 'ended' {
  if (Date.parse(effectiveFrom) > now) return 'later';
  return effectiveTo !== null && Date.parse(effectiveTo) <= now ? 'ended' : 'now';
}

/** Most assignments start and end at midnight. Then the day says it all. */

export function ResponsibilitySection({ serviceId }: { serviceId: string }) {
  const { site, me } = useScope();
  const query = useQuery(responsibilitiesQuery(site, { subjectKind: 'service', subjectId: serviceId }));
  const [now] = useState(() => Date.now());

  const columns: Column<Assignment>[] = [
    {
      header: 'In force',
      cell: (row) => {
        const when = period(row, now);
        return (
          <Badge tone={when === 'now' ? 'good' : when === 'later' ? 'info' : 'neutral'}>
            {when === 'now' ? 'Now' : when === 'later' ? 'Starts later' : 'Ended'}
          </Badge>
        );
      },
    },
    {
      header: 'Owner',
      kind: 'wrap',
      cell: (row) => (
        <>
          <div className="font-medium">{row.ownerName ?? 'No owner on record'}</div>
          {row.supportGroup && <div className="text-xs text-muted">{row.supportGroup}</div>}
        </>
      ),
    },
    { header: 'Escalation contact', kind: 'wrap', cell: (row) => row.escalationContact ?? 'Not stated' },
    {
      header: whenHeading('From and to'),
      kind: 'wrap',
      cell: (row) => `${formatDay(row.effectiveFrom)} to ${row.effectiveTo ? formatDay(row.effectiveTo) : 'no end stated'}`,
    },
    {
      header: 'Assigned by',
      cell: (row) => (row.fromSource ? 'A connection to COVE' : (row.assignedBy ?? 'Not recorded')),
    },
    { header: 'Reason', kind: 'wrap', cell: (row) => row.reason ?? 'None recorded' },
  ];

  return (
    <section aria-labelledby="responsibility" className="section">
      <h2 id="responsibility">Responsibility</h2>
      <QueryView query={query} subject="responsibilities">
        {({ items }) =>
          KINDS.map(({ value, text }) => {
            const rows = items.filter((row) => row.responsibility === value);
            return (
              <div key={value} className="space-y-1.5">
                <h3>{text}</h3>
                {rows.length === 0 ? (
                  <p className="text-muted">Nobody is recorded.</p>
                ) : (
                  <DataTable name={`${text} history`} columns={columns} rows={rows} rowKey={(row) => row.id} />
                )}
              </div>
            );
          })
        }
      </QueryView>
      {can(me, 'plan.write') && <Reassign serviceId={serviceId} />}
    </section>
  );
}

function Reassign({ serviceId }: { serviceId: string }) {
  const reassign = useSiteMutation((body: S['ReassignmentRequest'], site) =>
    unwrap(api.POST('/responsibilities', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <FormPanel title="Reassign responsibility" onOpen={reassign.reset}>
      <p className="text-muted">The current assignment ends when the new one starts. The history stays.</p>
      <Form
        label="Reassign responsibility"
        submit="Reassign"
        kind="primary"
        pending={reassign.isPending}
        onSubmit={(values) => {
          const responsibility = values('responsibility') as S['Responsibility'] | undefined;
          const ownerName = values('owner');
          const reason = values('reason');
          const effectiveFrom = utcValue(values('from'));
          if (!responsibility || !ownerName || !reason)
            return {
              field: !responsibility ? 'responsibility' : !ownerName ? 'owner' : 'reason',
              message: 'State the responsibility, the new owner and the reason',
            };
          if (effectiveFrom === null) return { field: 'from', message: UTC_PROBLEM };
          reassign.mutate({
            subjectKind: 'service',
            subjectId: serviceId,
            responsibility,
            ownerName,
            supportGroup: values('group'),
            escalationContact: values('contact'),
            effectiveFrom,
            reason,
          });
          return undefined;
        }}
      >
        <SelectField name="responsibility" text="Responsibility" required empty="Choose" options={KINDS} />
        <TextField name="owner" text="New owner" required />
        <TextField name="group" text="Support group" />
        <TextField name="contact" text="Escalation contact" />
        <TextField name="from" text="In effect from (UTC), else now" hint={UTC_HINT} />
        <TextArea name="reason" text="Reason" required />
      </Form>
      <Refusal error={reassign.error} />
      {reassign.data && (
        <p role="status">
          {reassign.data.ownerName} is recorded from {formatMoment(reassign.data.effectiveFrom)}.
        </p>
      )}
    </FormPanel>
  );
}
