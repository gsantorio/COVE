import { useQuery } from '@tanstack/react-query';
import { useId, useState } from 'react';
import { Link } from 'react-router';
import { api, unwrap, type Schemas } from '../api/client';
import { useSiteMutation } from '../api/mutations';
import { coverageQuery, goalsQuery, policiesQuery, siteHeader } from '../api/queries';
import { can, peopleWith, rolesWith } from '../lib/access';
import { formatCount, formatDayOf, plural } from '../lib/format';
import { daysText, isLate, noFigure, progressParts, progressText, UNITS } from '../lib/goals';
import { useScope, useScopedLink } from '../lib/scope';
import { RulesLink } from './access';
import { Mark, QueryView } from './data';
import { ConfirmButton, Form, MutationRefusal, TextArea, TextField } from './forms';
import { LEFT_ON } from './goalLeft';
import { FormPanel } from './openForm';
import { SidePanel } from './SidePanel';
import { Notice, Skeleton } from './ui';

type Goal = Schemas['Goal'];
type Measure = Schemas['GoalMeasure'];

/** The three measures in plain sentences, for the form. */
const MEASURES: { value: Measure; text: string }[] = [
  { value: 'servers', text: 'Every server address accepts quantum-safe key exchange' },
  { value: 'rule', text: 'No system has an open finding of one rule' },
  { value: 'certificates', text: 'Every certificate in use is quantum-safe' },
];

/** The first part of the plan: what has to be true by when, and how far it is. */
export function Goals() {
  const { site, me } = useScope();
  const query = useQuery(goalsQuery(site));
  const write = can(me, 'plan.write');
  return (
    <section aria-labelledby="goals" className="mb-10 space-y-3">
      <h2 id="goals">Goals</h2>
      <QueryView query={query} subject="the goals">
        {({ items }) => (
          <div className="space-y-4">
            {items.length > 0 ? (
              <ul className="border-t border-line">
                {items.map((goal) => (
                  <GoalRow key={goal.id} goal={goal} />
                ))}
              </ul>
            ) : (
              <p className="max-w-[var(--cove-measure)] text-muted">
                A goal says what must be quantum-safe by when, and shows how far you are.
                {!write && ` ${peopleWith(rolesWith('plan.write'))} can add one.`}
              </p>
            )}
            {write && <FormPanel title="Add a goal">{(close) => <GoalForm onSaved={close} />}</FormPanel>}
          </div>
        )}
      </QueryView>
    </section>
  );
}

function GoalRow({ goal }: { goal: Goal }) {
  const { me } = useScope();
  const scoped = useScopedLink();
  const [open, setOpen] = useState(false);
  const { progress, leftOut } = goal;
  const parts = progressParts(goal);
  const late = isLate(goal);
  const none = noFigure(goal);
  const servers = goal.measure === 'servers';
  const detail = can(me, 'detail.read');
  // On Systems the count opens its own state. The other lists open everything that is left.
  const stateOf = (fill: string) => (fill === 'bg-classic' ? 'unsafe' : 'untested');
  // A reader of totals may open Systems too, where a goal for the whole site counts exactly what the page lists.
  const opens = detail
    ? (fill: string) => scoped(LEFT_ON[goal.measure], { goal: goal.id, ...(servers && { state: stateOf(fill) }) })
    : servers && goal.wholeSite && leftOut.excluded === 0
      ? (fill: string) => scoped('/systems', { state: stateOf(fill) })
      : undefined;
  // Which systems were chosen is not for this role, so the way on is every server in that state, and says so.
  const elsewhere =
    opens || !servers || progress.done >= progress.total
      ? undefined
      : progress.notDone > 0
        ? { to: scoped('/systems', { state: 'unsafe' }), text: 'See all in this site that are not quantum-safe' }
        : { to: scoped('/systems', { state: 'untested' }), text: 'See all in this site without a current test' };
  const notes = [
    progress.cut && 'Only the certificates closest to their end date are counted.',
    leftOut.removed > 0 && `${plural(leftOut.removed, 'chosen system')} no longer in the inventory and not counted.`,
    leftOut.silent > 0 &&
      `${plural(leftOut.silent, 'chosen system')} ${leftOut.silent === 1 ? 'has' : 'have'} no known ${goal.measure === 'servers' ? 'server address' : 'certificate'}.`,
    leftOut.excluded > 0 && `${plural(leftOut.excluded, 'system')} left out by an approved exclusion.`,
    leftOut.outsideRule > 0 && `${plural(leftOut.outsideRule, 'system')} not covered by this rule.`,
  ].filter((note) => note !== false);
  return (
    <li className="grid gap-x-8 gap-y-3 border-b border-line py-4 @3xl:grid-cols-[minmax(0,5fr)_minmax(0,6fr)_minmax(0,3fr)]">
      <div className="min-w-0">
        <h3 className="[overflow-wrap:anywhere]">{goal.name}</h3>
        <p className="text-sm [overflow-wrap:anywhere] text-muted">
          <Scope goal={goal} />
        </p>
      </div>
      <div className="min-w-0 space-y-2">
        <p>
          {none ? (
            <strong className="text-navy">{none}</strong>
          ) : (
            <>
              <strong className="text-xl text-navy">{progressText(progress)}</strong>{' '}
              <span className="text-muted">{UNITS[goal.measure]}</span>
            </>
          )}
        </p>
        <div aria-hidden="true" className="keep-color strip h-[9px]">
          {progress.total === 0 && <div className="flex-1 bg-track" />}
          {parts.map(({ text, count, fill }) => (
            <div key={text} className={`min-w-1 ${fill}`} style={{ flexGrow: count, flexBasis: 0 }} />
          ))}
        </div>
        {parts.length > 0 && (
          <ul aria-label={`Counts of ${goal.name}`} className="flex flex-wrap gap-x-5 gap-y-1 text-sm">
            {parts.map(({ text, count, fill }) => (
              <li key={text} className="flex items-center gap-1.5">
                <Mark fill={fill} />
                {fill !== 'bg-teal' && opens ? (
                  <Link className="link inline-flex min-h-[24px] items-center" to={opens(fill)} aria-label={`${formatCount(count)} ${text}, ${goal.name}`}>
                    {formatCount(count)} {text}
                  </Link>
                ) : (
                  `${formatCount(count)} ${text}`
                )}
              </li>
            ))}
          </ul>
        )}
        {notes.map((note) => (
          <p key={note} className="text-sm text-muted">
            {note}
          </p>
        ))}
      </div>
      <div className="min-w-0 space-y-1">
        <p>
          <span className={late ? 'font-semibold text-bad' : 'font-semibold'}>{daysText(goal)}</span>
          <span className="block text-sm text-muted">Target {formatDayOf(goal.targetDate)}</span>
        </p>
        <p className="text-sm [overflow-wrap:anywhere] text-muted">
          {goal.ownerName ? `Owner: ${goal.ownerName}` : 'No owner on record'}
        </p>
        <p className="flex flex-wrap items-center gap-x-4 gap-y-1">
          {elsewhere && (
            <Link className="link inline-flex min-h-[24px] items-center" to={elsewhere.to}>
              {elsewhere.text}
            </Link>
          )}
          {can(me, 'plan.write') && (
            <button
              type="button"
              className="link min-h-[24px]"
              data-goal={goal.id}
              aria-haspopup="dialog"
              aria-label={`Change ${goal.name}`}
              onClick={() => setOpen(true)}
            >
              Change
            </button>
          )}
        </p>
      </div>
      {open && (
        <SidePanel
          title="Change the goal"
          returnFocusSelector={`[data-goal="${CSS.escape(goal.id)}"]`}
          onClose={() => setOpen(false)}
        >
          <div className="space-y-6">
            <p className="text-sm text-muted">
              Made by {goal.createdBy} on {formatDayOf(goal.createdAt.slice(0, 10))}.
            </p>
            <GoalForm goal={goal} onSaved={() => setOpen(false)} />
            <DeleteGoal goal={goal} />
          </div>
        </SidePanel>
      )}
    </li>
  );
}

/** What is counted, in one line. Without detail access the systems are a number. */
function Scope({ goal }: { goal: Goal }) {
  const { systems, systemCount, rule, wholeSite } = goal;
  const named = systems?.slice(0, 3).map(({ name }) => name) ?? [];
  const more = systemCount - named.length;
  return (
    <>
      {rule && <span className="block">Rule: {rule.title}</span>}
      {wholeSite
        ? 'Whole site'
        : named.length === 0
          ? plural(systemCount, 'chosen system')
          : named.join(', ') + (more > 0 ? ` and ${formatCount(more)} more` : '')}
    </>
  );
}

/** Adds a goal, or changes one that exists. */
function GoalForm({ goal, onSaved }: { goal?: Goal; onSaved: () => void }) {
  const [measure, setMeasure] = useState<Measure>(goal?.measure ?? 'servers');
  const [whole, setWhole] = useState(goal?.wholeSite ?? true);
  const [chosen, setChosen] = useState<readonly string[]>(goal?.systems?.map(({ id }) => id) ?? []);
  const id = useId();
  const save = useSiteMutation((body: Schemas['GoalDraft'], site) =>
    goal
      ? unwrap(api.PUT('/goals/{id}', { params: { path: { id: goal.id }, header: siteHeader(site) }, body }))
      : unwrap(api.POST('/goals', { params: { header: siteHeader(site) }, body })),
  );
  return (
    <div className="space-y-4">
      <Form
        label={goal ? 'Change the goal' : 'Add a goal'}
        submit={goal ? 'Save the goal' : 'Add the goal'}
        kind="primary"
        pending={save.isPending}
        doing="Saving…"
        onSubmit={(values) => {
          const [name, targetDate, rule] = [values('name'), values('targetDate'), values('rule')];
          if (!name || !targetDate) return 'Give the goal a name and a target date';
          if (!whole && chosen.length === 0) return 'Choose at least one system, or the whole site';
          if (measure === 'rule' && !rule) return 'No rule is active. Choose another measure';
          const reason = values('reason') ?? null;
          if (goal && targetDate !== goal.targetDate && !reason)
            return { field: 'reason', message: 'State the reason for moving the date' };
          const [profileId = null, ruleKey = null] = measure === 'rule' ? (rule ?? '').split(' ') : [];
          save.mutate(
            {
              ...{ name, measure, profileId, ruleKey, wholeSite: whole, targetDate, reason },
              systemIds: whole ? null : [...chosen],
              ownerName: values('ownerName') ?? null,
              ...(goal && { version: goal.version }),
            },
            { onSuccess: onSaved },
          );
          return undefined;
        }}
      >
        <TextField
          name="name"
          text="Name"
          required
          width="w-96"
          hint="Payment systems quantum-safe"
          defaultValue={goal?.name}
        />
        <fieldset className="w-full space-y-1">
          <legend className="field-label">What must be true</legend>
          {MEASURES.map(({ value, text }) => (
            <label key={value} className="flex min-h-[24px] items-start gap-2">
              <input
                type="radio"
                className="mt-1"
                name={`${id}measure`}
                value={value}
                checked={measure === value}
                onChange={() => setMeasure(value)}
              />
              {text}
            </label>
          ))}
        </fieldset>
        {measure === 'rule' && <RuleChoice rule={goal?.rule ?? null} />}
        <fieldset className="w-full space-y-1">
          <legend className="field-label">Where</legend>
          {[true, false].map((value) => (
            <label key={String(value)} className="flex min-h-[24px] items-start gap-2">
              <input
                type="radio"
                className="mt-1"
                name={`${id}scope`}
                value={String(value)}
                checked={whole === value}
                onChange={() => setWhole(value)}
              />
              {value ? 'The whole site' : 'Systems I choose'}
            </label>
          ))}
        </fieldset>
        {!whole && <SystemChoice goal={goal} chosen={chosen} onChange={setChosen} />}
        <TextField
          name="targetDate"
          text="Target date (UTC)"
          type="date"
          required
          width="w-44"
          defaultValue={goal?.targetDate}
        />
        <TextField name="ownerName" text="Owner" defaultValue={goal?.ownerName ?? undefined} />
        {goal && <TextArea name="reason" text="Why, if you move the date" />}
      </Form>
      <MutationRefusal mutation={save} />
    </div>
  );
}

/** The active rules by title. The value holds the policy and the key of the rule, neither of which has a space. */
function RuleChoice({ rule }: { rule: Goal['rule'] }) {
  const { site } = useScope();
  const query = useQuery(policiesQuery(site));
  const active = (query.data?.items ?? []).flatMap((profile) =>
    profile.versions
      .filter(({ status }) => status === 'active')
      .flatMap(({ rules }) => rules.rules.map(({ key, title }) => ({ value: `${profile.id} ${key}`, text: title }))),
  );
  const own = rule && { value: `${rule.profileId} ${rule.key}`, text: `${rule.title} (no longer active)` };
  const options = own && !active.some(({ value }) => value === own.value) ? [own, ...active] : active;
  if (query.isPending) return <Skeleton label="the rules" />;
  if (options.length === 0)
    return (
      <div className="w-full">
        <Notice title={query.isError ? 'The rules could not be loaded' : 'No rule is active'} action={<RulesLink />}>
          {query.isError ? 'Close this form and open it again.' : 'Only an active rule can be a goal.'}
        </Notice>
      </div>
    );
  return (
    <div className="field-box w-full">
      <label>
        <span className="field-label">Rule</span>
        <select className="field max-w-full" name="rule" defaultValue={own?.value}>
          {options.map(({ value, text }) => (
            <option key={value} value={value}>
              {text}
            </option>
          ))}
        </select>
      </label>
    </div>
  );
}

/** The systems of the inventory with a box each. One that has left the inventory stays in the list until its box is cleared. */
function SystemChoice({
  goal,
  chosen,
  onChange,
}: {
  goal: Goal | undefined;
  chosen: readonly string[];
  onChange: (chosen: readonly string[]) => void;
}) {
  const query = useQuery(coverageQuery(useScope()));
  const [search, setSearch] = useState('');
  if (query.isPending) return <Skeleton label="the systems" />;
  const known = (query.data?.systems ?? []).map(({ id, name, excluded }) => ({
    id,
    text: excluded ? `${name} (left out by an exclusion)` : name,
  }));
  const gone = (goal?.systems ?? [])
    .filter(({ id }) => !known.some((system) => system.id === id))
    .map(({ id, name, state }) => ({ id, text: state === 'removed' ? `${name} (no longer in the inventory)` : name }));
  const options = [...gone, ...known.sort((a, b) => a.text.localeCompare(b.text))];
  const shown = options.filter(({ text }) => text.toLowerCase().includes(search.trim().toLowerCase()));
  if (options.length === 0)
    return (
      <p className="w-full text-muted">
        {query.isError
          ? 'The systems could not be loaded. Close this form and open it again.'
          : 'The inventory has no systems yet.'}
      </p>
    );
  return (
    <fieldset className="w-full space-y-2">
      <legend className="field-label">Systems · {formatCount(chosen.length)} chosen</legend>
      {options.length > 8 && (
        <input
          type="search"
          className="field w-56 max-w-full"
          aria-label="Find a system"
          placeholder="Find a system"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          // Enter looks for a system. It does not send the form.
          onKeyDown={(event) => event.key === 'Enter' && event.preventDefault()}
        />
      )}
      <ul className="max-h-60 overflow-y-auto border-y border-line py-1">
        {shown.map(({ id, text }) => (
          <li key={id}>
            <label className="flex min-h-[28px] items-start gap-2 py-0.5">
              <input
                type="checkbox"
                className="mt-1"
                checked={chosen.includes(id)}
                onChange={(event) =>
                  onChange(event.target.checked ? [...chosen, id] : chosen.filter((other) => other !== id))
                }
              />
              <span className="min-w-0 [overflow-wrap:anywhere]">{text}</span>
            </label>
          </li>
        ))}
        {shown.length === 0 && <li className="text-muted">No system matches.</li>}
      </ul>
    </fieldset>
  );
}

function DeleteGoal({ goal }: { goal: Goal }) {
  const remove = useSiteMutation((version: string, site) =>
    unwrap(
      api.DELETE('/goals/{id}', { params: { path: { id: goal.id }, query: { version }, header: siteHeader(site) } }),
    ),
  );
  return (
    <div className="space-y-3 border-t border-line pt-4">
      <ConfirmButton
        text="Delete the goal"
        question={`Delete the goal “${goal.name}”?`}
        pending={remove.isPending}
        doing="Deleting…"
        removes
        onConfirm={() => remove.mutate(goal.version)}
      />
      <MutationRefusal mutation={remove} />
    </div>
  );
}
