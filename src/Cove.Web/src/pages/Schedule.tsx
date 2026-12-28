import { useQuery } from '@tanstack/react-query';
import { useId, useRef, useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { scheduleQuery, siteHeader, slipQuery } from '../api/queries';
import { DateWarnings } from '../components/constraints';
import { DataTable, QueryView, type Column } from '../components/data';
import {
  ConfirmButton,
  Form,
  MutationRefusal,
  Refusal,
  SelectField,
  TextArea,
  TextField,
  UrlFilters,
} from '../components/forms';
import { delayOf, MilestoneTimeline } from '../components/milestoneTimeline';
import { Goals } from '../components/goals';
import { FormInPlace, FormPanel } from '../components/openForm';
import { KEY_HINT, PlanHeader, ServiceField } from '../components/plan';
import { SidePanel } from '../components/SidePanel';
import { StatusBadge } from '../components/status';
import { ActionButton, Badge, Definition, Notice, type Tone } from '../components/ui';
import { can } from '../lib/access';
import { formatDayOf, label, plural } from '../lib/format';
import { useScope, useScopedLink, useUrlState } from '../lib/scope';
import { List } from './Inventory';

type S = Schemas;
type Milestone = S['Milestone'];

const TRACKS: { track: S['PlanTrack']; title: string }[] = [
  { track: 'tls', title: 'TLS schedule' },
  { track: 'keyEstablishment', title: 'Key exchange schedule' },
  { track: 'signature', title: 'Signature schedule' },
  { track: 'serviceClosure', title: 'Service closure' },
  { track: 'other', title: 'Other milestones' },
];
const kindOf = ({ track }: Milestone) =>
  TRACKS.find((candidate) => candidate.track === track)?.title.replace(/ schedule$/, '') ?? label(track);
/** More milestones than this do not fit on one screen. */
const FILTER_FROM = 10;
const STATUSES: S['MilestoneStatus'][] = ['planned', 'inProgress', 'done', 'cancelled'];

/** The day the server counts the plan from, so "Today" here and what it calls late are one day. */
const useToday = () => useQuery(scheduleQuery(useScope().site)).data?.asOf ?? new Date().toISOString().slice(0, 10);
const days = (count: number) => plural(Math.abs(count), 'day');
const slipText = (slip: number) => (slip === 0 ? 'On time' : `${days(slip)} ${slip > 0 ? 'late' : 'early'}`);
/** A cancelled milestone holds nothing up, and a finished one can no longer slip. */
const isOpen = ({ status }: Milestone) => status !== 'done' && status !== 'cancelled';

type Evidence = S['MilestoneCompletion']['evidence'];
const DONE: Record<Evidence, { text: string; tone: Tone }> = {
  supported: { text: 'Done, evidence agrees', tone: 'good' },
  partial: { text: 'Marked done, partly shown', tone: 'warn' },
  contradicted: { text: 'Marked done, evidence disagrees', tone: 'bad' },
  none: { text: 'Marked done, no evidence', tone: 'warn' },
};

/** Only evidence makes a milestone read as done. A person marking it done reads as exactly that. */
function MilestoneStatus({ row }: { row: Milestone }) {
  if (row.status !== 'done') return <StatusBadge value={row.status} />;
  const { text, tone } = DONE[row.completion?.evidence ?? 'none'];
  // A sentence, unlike the statuses of a word or two: in a table it may take two lines.
  return (
    <span className="[&>.badge]:leading-snug [&>.badge]:whitespace-normal">
      <Badge tone={tone}>{text}</Badge>
    </span>
  );
}

function Slip({ row }: { row: Milestone }) {
  const today = useToday();
  if (row.status === 'cancelled') return 'Not counted';
  if (row.status === 'done')
    return row.slipDays === 0
      ? 'Marked on the target date'
      : `Marked ${days(row.slipDays)} ${row.slipDays > 0 ? 'after' : 'before'} the target`;
  // Past its due date and not done: late whatever the forecast says, in the timeline's own words.
  const { days: gone, counting } = delayOf(row, today);
  if (counting) return <span className="font-semibold text-bad">{days(gone)} late so far</span>;
  return (
    <>
      {(row.slipDays !== 0 || row.warnings.length === 0) && (
        <span className={row.slipDays > 0 ? 'font-semibold text-bad' : undefined}>{slipText(row.slipDays)}</span>
      )}
      {row.warnings.length > 0 && <div className="font-semibold text-warn">Dates do not fit</div>}
    </>
  );
}

export function Schedule() {
  const { site, me } = useScope();
  const [params, patch] = useUrlState();
  const query = useQuery(scheduleQuery(site));
  const today = useToday();
  const status = params.get('status');
  const service = params.get('service');
  const late = params.get('slip') === 'late';
  const selected = params.get('milestone');

  return (
    <>
      <PlanHeader>What is due when, and whether it is on time.</PlanHeader>
      <Goals />
      <QueryView query={query} subject="the schedule" showOrbit>
        {({ milestones }) => {
          const services = [
            ...new Map(milestones.flatMap((row) => (row.serviceId ? [[row.serviceId, row.serviceName]] : []))),
          ];
          const rows = milestones.filter(
            (row) =>
              (!status || row.status === status) &&
              (!service || row.serviceId === service) &&
              (!late || (isOpen(row) && (row.late || row.warnings.length > 0))),
          );
          const inOrder = [...rows].sort((a, b) => a.targetDate.localeCompare(b.targetDate));
          const open = milestones.find((row) => row.key === selected);
          return (
            <div className="space-y-10">
              {/* A plan that fits on one screen needs no filter, unless an address brought one along. */}
              {(milestones.length > FILTER_FROM || rows.length < milestones.length) && (
                <UrlFilters
                  selects={[
                    {
                      name: 'status',
                      text: 'Status',
                      options: STATUSES.map((value) => ({ value, text: label(value) })),
                    },
                    {
                      name: 'service',
                      text: 'Service',
                      options: services.map(([value, name]) => ({
                        value: value ?? '',
                        text: name ?? 'Unnamed service',
                      })),
                    },
                    { name: 'slip', text: 'Late', options: [{ value: 'late', text: 'Late or dates do not fit' }] },
                  ]}
                />
              )}
              <MilestoneTimeline
                lanes={TRACKS.map(({ track, title }) => ({ title, rows: rows.filter((row) => row.track === track) }))}
                today={today}
                filtered={rows.length < milestones.length}
                onOpen={(key) => patch({ milestone: key })}
              />
              {milestones.length === 0 && (
                <Notice title="No plan yet">
                  Add the first milestone: what must be done, for which service, and by when.
                </Notice>
              )}
              {milestones.length > 0 && rows.length === 0 && (
                <Notice title="No milestone matches these filters">Clear or change a filter to see the others.</Notice>
              )}
              {rows.length > 0 && <AllDates rows={inOrder} all={milestones} onOpen={(key) => patch({ milestone: key })} />}
              {can(me, 'plan.write') && <AddMilestone />}
              {selected && (
                <SidePanel
                  key={selected}
                  title={open ? `${open.key}: ${open.title}` : 'Milestone'}
                  returnFocusSelector={`[data-milestone="${CSS.escape(selected)}"]`}
                  onClose={() => patch({ milestone: undefined })}
                >
                  {open ? (
                    <MilestoneDetail milestone={open} all={milestones} />
                  ) : (
                    <Notice title="Not found">This site has no milestone {selected}.</Notice>
                  )}
                </SidePanel>
              )}
            </div>
          );
        }}
      </QueryView>
    </>
  );
}

const titleOf = (all: Milestone[], key: string) => all.find((row) => row.key === key)?.title ?? key;

/** Everything the chart leaves out, in one table for all kinds of work. Closed until somebody asks for it. */
function AllDates({ rows, all, onOpen }: { rows: Milestone[]; all: Milestone[]; onOpen: (key: string) => void }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const columns: Column<Milestone>[] = [
    {
      header: 'Milestone',
      kind: 'wrap',
      cell: (row) => (
        <>
          <button type="button" className="link text-left font-medium" onClick={() => onOpen(row.key)}>
            {row.title}
          </button>
          <div className="text-xs text-muted">
            {kindOf(row)} · {row.key}
          </div>
        </>
      ),
    },
    { header: 'Service', cell: (row) => row.serviceName ?? 'No service' },
    { header: 'Owner', cell: (row) => row.ownerName ?? 'No owner on record' },
    { header: 'Status', cell: (row) => <MilestoneStatus row={row} /> },
    { header: 'Due', kind: 'tight', cell: (row) => formatDayOf(row.targetDate) },
    { header: 'Forecast', kind: 'tight', cell: (row) => formatDayOf(row.forecastDate) },
    { header: 'Earliest', kind: 'tight', cell: (row) => formatDayOf(row.earliestDate) },
    { header: 'Against the due date', cell: (row) => <Slip row={row} /> },
    { header: 'What sets the date', kind: 'wrap', cell: (row) => row.lateBecause ?? (row.drivenBy ? `Waits for ${titleOf(all, row.drivenBy)}` : '–') },
  ];
  return (
    <details>
      <summary>Owners, forecasts and what sets each date</summary>
      <div className="mt-3">
        <DataTable name="Milestones table" columns={columns} rows={rows} rowKey={(row) => row.id} />
        {can(me, 'detail.read') && (
          <p className="mt-2">
            <Link className="link" to={scoped('/boms')}>
              What holds up work, by what each fix frees
            </Link>
          </p>
        )}
      </div>
    </details>
  );
}

function useMilestoneUpdate(milestone: Milestone) {
  return useSiteMutation((changes: Omit<S['MilestoneUpdate'], 'version'>, site) =>
    unwrap(
      api.PATCH('/milestones/{id}', {
        params: { path: { id: milestone.id }, header: siteHeader(site) },
        body: { ...changes, version: milestone.version },
      }),
    ),
  );
}

function MilestoneDetail({ milestone, all }: { milestone: Milestone; all: Milestone[] }) {
  const { me } = useScope();
  const write = can(me, 'plan.write');
  return (
    <div className="space-y-5">
      {milestone.completion && (
        <Notice
          tone={milestone.completion.evidence === 'supported' ? 'info' : 'warn'}
          title={milestone.completion.statement}
        >
          {milestone.completion.gaps.length > 0 && <List items={milestone.completion.gaps} />}
        </Notice>
      )}
      <DateWarnings warnings={milestone.warnings} />
      <dl className="grid grid-cols-2 gap-x-8 gap-y-2 @2xl:grid-cols-3">
        <Definition term="Track">{label(milestone.track)}</Definition>
        <Definition term="Status">
          <MilestoneStatus row={milestone} />
          {milestone.completedOn && ` on ${formatDayOf(milestone.completedOn)}`}
        </Definition>
        <Definition term="Owner">{milestone.ownerName ?? 'No owner on record'}</Definition>
        <Definition term="Target">{formatDayOf(milestone.targetDate)}</Definition>
        <Definition term="Forecast">{formatDayOf(milestone.forecastDate)}</Definition>
        <Definition term="Earliest">
          {formatDayOf(milestone.earliestDate)}
          {isOpen(milestone) &&
            (milestone.slipDays !== 0 || milestone.warnings.length === 0) &&
            `, ${slipText(milestone.slipDays).toLowerCase()}`}
        </Definition>
        <Definition term="Service">{milestone.serviceName ?? 'No service'}</Definition>
        <Definition term="Duration">{plural(milestone.durationDays, 'day')}</Definition>
        <Definition term="Waits for">
          <List
            items={[
              ...milestone.prerequisites.map((key) => titleOf(all, key)),
              // What holds it up when that is no other milestone. A forecast has its own place above.
              ...(milestone.drivenBy || milestone.warnings.length === 0 ? [] : [milestone.lateBecause ?? milestone.warnings[0]]),
            ]}
            empty="Nothing"
          />
        </Definition>
      </dl>
      {isOpen(milestone) && <Forecast milestone={milestone} />}
      {write && (
        <>
          <Status milestone={milestone} />
          <div className="flex flex-wrap gap-2 [&>section]:min-w-0 [&>section]:basis-full">
            <Details milestone={milestone} />
            <Prerequisite milestone={milestone} all={all} />
          </div>
        </>
      )}
    </div>
  );
}

const SLIP: Column<S['SlipEffect']>[] = [
  {
    header: 'Milestone',
    kind: 'wrap',
    cell: (row) => (
      <>
        <div className="font-medium">{row.title}</div>
        <div className="text-xs text-muted">{row.key}</div>
      </>
    ),
  },
  { header: 'Owner', cell: (row) => row.ownerName ?? 'No owner on record' },
  { header: 'Target', kind: 'tight', cell: (row) => formatDayOf(row.targetDate) },
  { header: 'Earliest now', kind: 'tight', cell: (row) => formatDayOf(row.earliestBefore) },
  {
    header: 'Revised earliest',
    kind: 'tight',
    cell: (row) => (
      <>
        <span className="font-medium">{formatDayOf(row.earliestAfter)}</span>
        <div className="text-xs">
          {days(row.movedDays)} {row.movedDays > 0 ? 'later' : 'earlier'}
        </div>
      </>
    ),
  },
  {
    header: 'Against target',
    kind: 'tight',
    cell: (row) => (row.lateAfter ? <span className="font-semibold text-bad">Late</span> : 'Within target'),
  },
];

/** The forecast can be saved only after its effect on everything that waits for the milestone has been shown. */
function Forecast({ milestone }: { milestone: Milestone }) {
  const { site, me } = useScope();
  const [date, setDate] = useState(milestone.forecastDate);
  const [previewed, setPreviewed] = useState<string>();
  const [problem, setProblem] = useState<string>();
  const problemId = useId();
  const dateField = useRef<HTMLInputElement>(null);
  const effect = useQuery({ ...slipQuery(site, milestone.id, previewed ?? ''), enabled: previewed !== undefined });
  const update = useMilestoneUpdate(milestone);
  return (
    <section aria-labelledby="forecast" className="space-y-3">
      <h3 id="forecast">{can(me, 'plan.write') ? 'Change the forecast' : 'Try another forecast'}</h3>
      <form
        aria-label="Preview a forecast"
        className="flex flex-wrap items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          const invalid = !date
            ? 'Enter a date'
            : date === milestone.forecastDate
              ? 'This is already the forecast'
              : undefined;
          setProblem(invalid);
          setPreviewed(invalid ? undefined : date);
          if (invalid) dateField.current?.focus();
          update.reset();
        }}
      >
        <div>
          <label>
            <span className="field-label">New forecast</span>
            <input
              ref={dateField}
              className="field"
              type="date"
              aria-invalid={problem ? true : undefined}
              aria-describedby={problem && problemId}
              value={date}
              onChange={(event) => {
                setDate(event.target.value);
                setPreviewed(undefined);
                setProblem(undefined);
              }}
            />
          </label>
          {problem && (
            <p id={problemId} role="alert" className="field-problem">
              {problem}
            </p>
          )}
        </div>
        <button type="submit" className={`btn ${problem ? 'self-center' : ''}`}>
          Preview the effect
        </button>
      </form>
      {previewed && (
        <QueryView query={effect} subject="the effect of this forecast">
          {({ items }) => (
            <>
              {items.length === 0 ? (
                <Notice title="No earliest date changes">A forecast of {formatDayOf(previewed)} moves nothing.</Notice>
              ) : (
                <>
                  <p role="status" className="font-medium">
                    A forecast of {formatDayOf(previewed)} moves {plural(items.length, 'milestone')}. Nothing is saved yet.
                  </p>
                  <DataTable name="Affected milestones table" columns={SLIP} rows={items} rowKey={(row) => row.key} />
                </>
              )}
              {can(me, 'plan.write') && (
                <Form
                  label="Save the forecast"
                  submit="Save forecast"
                  pending={update.isPending}
                  onSubmit={(values) => {
                    const reason = values('reason');
                    if (!reason) return { field: 'reason', message: 'State the reason for the new forecast' };
                    update.mutate({ forecastDate: previewed, reason }, { onSuccess: () => setPreviewed(undefined) });
                    return undefined;
                  }}
                >
                  <TextArea name="reason" text="Reason" required />
                </Form>
              )}
            </>
          )}
        </QueryView>
      )}
      <MutationRefusal mutation={update} />
      {update.data && !previewed && (
        <Notice alert tone="info" title="Forecast saved">
          {plural(update.data.affected.length, 'earliest date')} changed. The target date stays{' '}
          {formatDayOf(update.data.milestone.targetDate)}.
        </Notice>
      )}
    </section>
  );
}

function Status({ milestone }: { milestone: Milestone }) {
  const update = useMilestoneUpdate(milestone);
  const { status } = milestone;
  const set = (next: S['MilestoneStatus']) => () => update.mutate({ status: next });
  const step = (next: S['MilestoneStatus']) => ({
    pending: update.isPending && update.variables?.status === next,
    disabled: update.isPending,
    onClick: set(next),
  });
  return (
    <section aria-labelledby="milestone-status" className="space-y-3">
      <h3 id="milestone-status">Status</h3>
      <div className="flex flex-wrap items-center gap-2">
        {status === 'planned' && (
          <ActionButton {...step('inProgress')} doing="Starting…">
            Start
          </ActionButton>
        )}
        {isOpen(milestone) ? (
          <>
            <ConfirmButton
              text="Mark done"
              question={`Mark ${milestone.key} done? Your name goes on record, and the milestone shows as unproven until evidence agrees.`}
              pending={update.isPending}
              onConfirm={set('done')}
            />
            <ConfirmButton
              text="Cancel milestone"
              question={`Cancel ${milestone.key}? It then holds nothing up.`}
              pending={update.isPending}
              removes
              onConfirm={set('cancelled')}
            />
          </>
        ) : (
          <ActionButton {...step('inProgress')} doing="Reopening…">
            Reopen
          </ActionButton>
        )}
      </div>
      <MutationRefusal mutation={update} />
    </section>
  );
}

function Details({ milestone }: { milestone: Milestone }) {
  const update = useMilestoneUpdate(milestone);
  return (
    <FormInPlace title="Move the target or change the owner" onOpen={update.reset}>
      <Form
        key={milestone.version}
        label="Change the milestone"
        submit="Save changes"
        wholeNumbers
        pending={update.isPending}
        onSubmit={(values) => {
          const targetDate = values('target');
          const reason = values('reason');
          if (!targetDate) return { field: 'target', message: 'Enter a target date' };
          if (targetDate !== milestone.targetDate && !reason)
            return { field: 'reason', message: 'State the reason for moving the target' };
          const duration = Number(values('duration') ?? 0);
          if (!Number.isInteger(duration)) return { field: 'duration', message: 'Enter a whole number of days' };
          update.mutate({ targetDate, ownerName: values('owner') ?? '', durationDays: duration, reason });
          return undefined;
        }}
      >
        <TextField
          name="target"
          text="Target date"
          type="date"
          width="w-44"
          required
          defaultValue={milestone.targetDate}
        />
        <TextField name="owner" text="Owner" defaultValue={milestone.ownerName ?? ''} />
        <TextField
          name="duration"
          text="Duration in days"
          type="number"
          width="w-28"
          defaultValue={String(milestone.durationDays)}
        />
        <TextArea name="reason" text="Reason, needed to move the target" />
      </Form>
      <MutationRefusal mutation={update} />
      {update.isSuccess && <p role="status">Saved.</p>}
    </FormInPlace>
  );
}

function Prerequisite({ milestone, all }: { milestone: Milestone; all: Milestone[] }) {
  const link = useSiteMutation((body: S['MilestoneLinkRequest'], site) =>
    unwrap(
      api.POST('/milestones/{id}/prerequisites', {
        params: { path: { id: milestone.id }, header: siteHeader(site) },
        body,
      }),
    ),
  );
  const unlink = useSiteMutation((prerequisiteId: string, site) =>
    unwrap(
      api.DELETE('/milestones/{id}/prerequisites/{prerequisiteId}', {
        params: { path: { id: milestone.id, prerequisiteId }, header: siteHeader(site) },
      }),
    ),
  );
  const waitsFor = all.filter((row) => milestone.prerequisites.includes(row.key));
  const options = all
    .filter((row) => row.id !== milestone.id && !milestone.prerequisites.includes(row.key))
    .map((row) => ({ value: row.id, text: `${row.key}: ${row.title}` }));
  return (
    <FormInPlace
      title="Change what it waits for"
      onOpen={() => {
        link.reset();
        unlink.reset();
      }}
    >
      {waitsFor.length > 0 && (
        <ul className="space-y-2">
          {waitsFor.map((row) => (
            <li key={row.id} className="flex flex-wrap items-center gap-2">
              <span>
                {row.key}: {row.title}
              </span>
              <ConfirmButton
                text={`Remove ${row.key}`}
                question={`Stop waiting for ${row.key}?`}
                pending={unlink.isPending}
                removes
                onConfirm={() => unlink.mutate(row.id)}
              />
            </li>
          ))}
        </ul>
      )}
      <Refusal error={unlink.error} />
      <Form
        label="Add a prerequisite"
        submit="Add prerequisite"
        pending={link.isPending}
        onSubmit={(values) => {
          const prerequisiteId = values('prerequisite');
          if (!prerequisiteId) return { field: 'prerequisite', message: 'Choose a milestone' };
          link.mutate({ prerequisiteId, lagDays: Number(values('lag') ?? 0) });
          return undefined;
        }}
      >
        <SelectField name="prerequisite" text="Waits for" required empty="Choose" options={options} />
        <TextField name="lag" text="Days in between" type="number" width="w-28" />
      </Form>
      <Refusal error={link.error} />
    </FormInPlace>
  );
}

function AddMilestone() {
  const create = useSiteMutation((body: S['MilestoneCreate'], site) =>
    unwrap(api.POST('/milestones', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <FormPanel title="Add a milestone" onOpen={create.reset}>
      <Form
        label="Add a milestone"
        submit="Add milestone"
        kind="primary"
        pending={create.isPending}
        onSubmit={(values) => {
          const key = values('key');
          const title = values('title');
          const track = values('track') as S['PlanTrack'] | undefined;
          const targetDate = values('target');
          if (!key || !title || !track || !targetDate)
            return {
              field: !key ? 'key' : !title ? 'title' : !track ? 'track' : 'target',
              message: 'State the key, title, track and target date',
            };
          const serviceId = values('service');
          if (track === 'serviceClosure' && !serviceId)
            return { field: 'service', message: 'Choose the service that this milestone closes' };
          create.mutate({
            key,
            title,
            track,
            targetDate,
            serviceId,
            ownerName: values('owner'),
            durationDays: Number(values('duration') ?? 0),
          });
          return undefined;
        }}
      >
        <TextField name="key" text="Key" hint={KEY_HINT} required />
        <TextField name="title" text="Title" width="w-80" required />
        <SelectField
          name="track"
          text="Track"
          required
          empty="Choose"
          options={TRACKS.map(({ track }) => ({ value: track, text: label(track) }))}
        />
        <ServiceField empty="No service" />
        <TextField name="owner" text="Owner" />
        <TextField name="target" text="Target date" type="date" width="w-44" required />
        <TextField name="duration" text="Duration in days" type="number" width="w-28" />
      </Form>
      <Refusal error={create.error} />
      {create.data && <p role="status">Added {create.data.key}.</p>}
    </FormPanel>
  );
}
