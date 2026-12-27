// Dev and test only. Goals of the plan, all fictional. Progress is read from the same mock answers that fill Systems, Findings
// and Certificates, so a goal and its page cannot disagree here either.
import type { components } from '../src/api/schema.d.ts';
import { plural } from '../src/lib/format.ts';
import { daysText, noFigure, progressText, UNITS } from '../src/lib/goals.ts';
import { can, eitherRole, rolesWith, type Permission } from '../src/lib/access.ts';
import { uuid } from './data.ts';
import { SYSTEM_NAMES, systemId, type G2Context } from './g2.ts';

type S = components['schemas'];
type State = 'done' | 'notDone' | 'notKnown';
type Item = { id: string; name: string; state: State };
/** `silent`: chosen systems without anything to count, which are items as well. */
type Counted = { items: Item[]; findings: string[]; outsideRule: number; silent: string[] };
type Stored = Omit<S['GoalDraft'], 'version' | 'reason'> & { id: string; by: string; at: string; version: number };

const DAY = 86_400_000;
const today = () => new Date().toISOString().slice(0, 10);
const inDays = (days: number) => new Date(Date.now() + days * DAY).toISOString().slice(0, 10);
const RETIRED = 'Old Timekeeping';

/** One on its way and one past its date, whenever the console is opened. */
const samples = (): Stored[] => [
  {
    ...{ id: uuid(9601), name: 'Customer-facing systems quantum-safe', measure: 'servers', wholeSite: false },
    systemIds: ['Payroll', 'HR Portal', 'Benefits West'].map(systemId),
    ...{ targetDate: inDays(-12), ownerName: 'Dana Whitfield' },
    ...{ by: 'Ana Reyes', at: '2026-10-05T09:00:00Z', version: 1 },
  },
  {
    ...{ id: uuid(9602), name: 'Every server address quantum-safe', measure: 'servers', wholeSite: true },
    ...{ targetDate: inDays(200), ownerName: 'Ines Marchetti' },
    ...{ by: 'Ana Reyes', at: '2026-10-05T09:10:00Z', version: 1 },
  },
];

const MEASURED = {
  servers: 'Every server address accepts quantum-safe key exchange',
  rule: 'No system has an open finding of one rule',
  certificates: 'Every certificate in use is quantum-safe',
};
/** A goal in the words of the downloaded plan. */
const inPlan = (goal: S['Goal']): S['PlanGoal'] => ({
  name: goal.name,
  scope: goal.wholeSite
    ? 'Whole site'
    : (goal.systems?.map(({ name }) => name).join(', ') ?? plural(goal.systemCount, 'chosen system')),
  measure: MEASURED[goal.measure],
  ...(goal.rule && { rule: goal.rule.title }),
  progress: noFigure(goal) ?? `${progressText(goal.progress)} ${UNITS[goal.measure]}`,
  done: goal.progress.done,
  notDone: goal.progress.notDone,
  notKnown: goal.progress.notKnown,
  total: goal.progress.total,
  ...{ targetDate: goal.targetDate, daysLeft: goal.daysLeft, due: daysText(goal), met: goal.met },
  ...(goal.ownerName && { owner: goal.ownerName }),
});

type Ask = (context: G2Context) => Response | undefined | Promise<Response | undefined>;

export function createGoals(ask: Ask, plan: Ask) {
  const kept: Record<string, Stored[]> = { west: samples() };
  let made = 0;

  /** Answers the goal routes. Undefined means the route belongs to someone else. */
  return async (context: G2Context): Promise<Response | undefined> => {
    const { request, user, site, segments, params, json, fail } = context;
    const [resource, id, child] = segments;
    const measured = ({ findings: 'rule', certificates: 'certificates' } as const)[resource ?? ''];
    const limit = params.get('goal');
    const limits = measured && !id && limit && request.method === 'GET';
    const download = resource === 'plan' && id === 'export';
    if (resource !== 'goals' && !limits && !download) return undefined;
    const goals = (kept[site.ref.code] ??= []);
    const needs: Permission = request.method !== 'GET' ? 'plan.write' : child ? 'detail.read' : 'plan.read';
    if (!limits && !download && !can(user, needs))
      return fail(403, 'forbidden', 'Forbidden', `This needs the role ${eitherRole(rolesWith(needs))}.`);

    /** What another page of the mock answers to somebody who sees everything. */
    const read = async <T>(route: string): Promise<T> => {
      const answer = await ask({
        ...context,
        request: new Request('http://mock/', { method: 'GET' }),
        user: { ...user, roles: ['analyst'] },
        segments: [route],
        params: new URLSearchParams(),
      });
      return (await answer?.json()) as T;
    };
    const policies = async () => (await read<{ items: S['PolicyProfile'][] }>('policies')).items;
    const ruleOf = async ({ profileId, ruleKey }: Pick<Stored, 'profileId' | 'ruleKey'>) => {
      const profile = (await policies()).find((candidate) => candidate.id === profileId);
      const active = profile?.versions.find((version) => version.status === 'active');
      return active?.rules.rules.find((rule) => rule.key === ruleKey);
    };

    async function count(goal: Stored): Promise<Counted> {
      const names = goal.wholeSite
        ? SYSTEM_NAMES
        : SYSTEM_NAMES.filter((name) => goal.systemIds?.includes(systemId(name)));
      if (goal.measure === 'rule') {
        const { items: all } = await read<{ items: S['FindingSummary'][] }>('findings');
        const open = all.filter((row) => row.ruleKey === goal.ruleKey && row.status !== 'verifiedClosed');
        const services = (await ruleOf(goal))?.scope?.services;
        const covered = names.filter((name) => !services || services.includes(name));
        return {
          findings: open.filter((row) => covered.includes(row.serviceName ?? '')).map((row) => row.id),
          items: covered.map((name) => ({
            ...{ id: systemId(name), name },
            state: open.some((row) => row.serviceName === name) ? 'notDone' : 'notKnown',
          })),
          outsideRule: names.length - covered.length,
          silent: [],
        };
      }
      const { endpoints } = await read<S['Capability']>('capability');
      const own = endpoints.filter((row) => goal.wholeSite || names.includes(row.systemName ?? ''));
      const without = (known: (name: string) => boolean) => {
        const silent = goal.wholeSite ? [] : names.filter((name) => !known(name));
        const items = silent.map((name): Item => ({ id: systemId(name), name, state: 'notKnown' }));
        return { silent, items };
      };
      if (goal.measure === 'servers') {
        const { silent, items } = without((name) => own.some((row) => row.systemName === name));
        const tested = own.map((row): Item => ({
          ...{ id: row.endpointId, name: row.hostname ?? '' },
          state: row.status === 'offered' ? 'done' : row.status === 'untested' ? 'notKnown' : 'notDone',
        }));
        return { ...{ findings: [], outsideRule: 0, silent }, items: [...tested, ...items] };
      }
      const { items: held } = await read<{ items: S['Certificate'][] }>('certificates');
      const safe = (kind: string) => kind === 'hybrid' || kind === 'postQuantum';
      const on = (at: (typeof own)[number], row: S['Certificate']) =>
        row.uses.some((use) => use.hostname === at.hostname);
      const { silent, items } = without((name) =>
        own.some((at) => at.systemName === name && held.some((row) => on(at, row))),
      );
      const presented = held
        .filter((row) => !row.replaced)
        .filter((row) => goal.wholeSite || own.some((at) => on(at, row)))
        .map((row): Item => {
          const kinds = [row.subjectKeyClassification, row.signatureClassification];
          const state = kinds.every(safe) ? 'done' : kinds.includes('classical') ? 'notDone' : 'notKnown';
          return { id: row.id, name: row.subjectCommonName ?? '', state };
        });
      return { ...{ findings: [], outsideRule: 0, silent }, items: [...presented, ...items] };
    }

    async function view(goal: Stored): Promise<S['Goal']> {
      const { items, outsideRule, silent } = await count(goal);
      const of = (state: State) => items.filter((item) => item.state === state).length;
      const [done, notKnown, total] = [of('done'), of('notKnown'), items.length];
      const chosen = goal.wholeSite ? [] : (goal.systemIds ?? []);
      const systems = chosen.map((system): S['GoalSystem'] => {
        const name = SYSTEM_NAMES.find((candidate) => systemId(candidate) === system);
        return { id: system, name: name ?? RETIRED, state: name ? 'counted' : 'removed' };
      });
      const rule = await ruleOf(goal);
      return {
        ...{ id: goal.id, name: goal.name, measure: goal.measure, wholeSite: goal.wholeSite },
        rule:
          goal.measure === 'rule'
            ? {
                profileId: can(user, 'detail.read') ? (goal.profileId ?? null) : null,
                key: can(user, 'detail.read') ? (goal.ruleKey ?? null) : null,
                ...{ title: rule?.title ?? goal.ruleKey ?? '', active: rule !== undefined },
              }
            : null,
        systemCount: chosen.length,
        systems: goal.wholeSite || !can(user, 'detail.read') ? null : systems,
        ownerName: goal.ownerName ?? null,
        targetDate: goal.targetDate,
        daysLeft: Math.round((Date.parse(goal.targetDate) - Date.parse(today())) / DAY),
        progress: { done, notDone: of('notDone'), notKnown, total, known: total > notKnown, cut: false },
        met: total > 0 && done === total,
        metOn: null,
        leftOut: {
          removed: systems.filter(({ state }) => state === 'removed').length,
          ...{ excluded: 0, outsideRule, silent: silent.length },
        },
        ...{ createdBy: goal.by, createdAt: goal.at, version: String(goal.version) },
      };
    }

    // A list limited to what is left of a goal: the same list, and of it only that.
    if (limits) {
      if (!can(user, 'detail.read')) return fail(403, 'forbidden', 'Forbidden', 'This needs a role that sees detail.');
      const goal = goals.find((candidate) => candidate.id === limit);
      if (goal?.measure !== measured) return fail(404, 'not_found', 'Not found');
      const { items, findings } = await count(goal);
      const left =
        measured === 'rule' ? findings : items.filter(({ state }) => state !== 'done').map((item) => item.id);
      const rest = new URLSearchParams(params);
      rest.delete('goal');
      const list = (await (await ask({ ...context, params: rest }))?.json()) as { items: { id: string }[] };
      const rows = list.items.filter((row) => left.includes(row.id));
      return json({ items: rows, total: rows.length, cut: false });
    }

    // The plan as a file starts with its goals. Who may take it is decided where the rest of the plan is.
    if (download) {
      const answer = await plan(context);
      if (!answer?.ok) return answer;
      const file = (await answer.json()) as S['PlanDocument'];
      return json({ ...file, goals: (await Promise.all(goals.map(view))).map(inPlan) } satisfies S['PlanDocument']);
    }

    const invalid = (code: string, detail: string) => fail(422, code, 'Invalid', detail);
    const stale = () =>
      fail(409, 'stale_version', 'Conflict', 'The goal changed after you read it. Read it again and retry.');
    async function refusal(draft: S['GoalDraft'], before?: Stored) {
      if (!draft.name) return invalid('name_required', 'Give the goal a name.');
      if (draft.name.length > 200) return invalid('name_too_long', 'The name of a goal has at most 200 characters.');
      if (!draft.wholeSite && !draft.systemIds?.length)
        return invalid('systems_required', 'Choose at least one system, or the whole site.');
      if (draft.targetDate !== before?.targetDate && draft.targetDate < today())
        return invalid('invalid_target_date', 'The target date must be today or later, and not after 2100.');
      if (before && draft.targetDate !== before.targetDate && !draft.reason)
        return invalid('reason_required', 'Moving a target date needs a reason.');
      if (draft.measure === 'rule' && draft.ruleKey !== before?.ruleKey && !(await ruleOf(draft)))
        return invalid('rule_not_active', 'This rule is not active. Choose one that is.');
      return undefined;
    }

    if (id === 'pressing') {
      const near = goals.filter(({ targetDate }) => targetDate <= inDays(30));
      const open = (await Promise.all(near.map(view))).filter(({ met }) => !met);
      open.sort((a, b) => a.targetDate.localeCompare(b.targetDate));
      return json({ goal: open[0] ?? null, total: goals.length } satisfies S['PressingGoal']);
    }

    const goal = goals.find((candidate) => candidate.id === id);
    if (id && !goal) return fail(404, 'not_found', 'Not found');
    if (goal && request.method === 'DELETE') {
      if (params.get('version') !== String(goal.version)) return stale();
      goals.splice(goals.indexOf(goal), 1);
      return new Response(null, { status: 204 });
    }
    if (request.method !== 'GET') {
      const draft = (await request.json()) as S['GoalDraft'];
      if (goal && draft.version !== String(goal.version)) return stale();
      const refused = await refusal(draft, goal);
      if (refused) return refused;
      const { name, measure, profileId, ruleKey, wholeSite, systemIds, targetDate, ownerName } = draft;
      const said = { name, measure, profileId, ruleKey, wholeSite, systemIds, targetDate, ownerName };
      if (goal) {
        Object.assign(goal, said, { version: goal.version + 1 });
        return json(await view(goal));
      }
      if (goals.length >= 50)
        return invalid('too_many_goals', 'This site has 50 goals. Delete one before adding another.');
      made += 1;
      const at = new Date().toISOString();
      const created: Stored = { ...said, id: uuid(9610 + made), by: user.displayName, at, version: 1 };
      goals.push(created);
      return json(await view(created), 201);
    }
    if (goal) {
      const { items, findings, silent } = await count(goal);
      const left = items.filter(({ id, state }) => state !== 'done' && !silent.some((name) => systemId(name) === id));
      const { endpoints } = await read<S['Capability']>('capability');
      const byRule = goal.measure === 'rule';
      return json({
        ...{ id: goal.id, name: goal.name, measure: goal.measure },
        items: byRule ? findings : left.map((item) => item.id),
        notChecked: byRule ? left.filter(({ state }) => state === 'notKnown').map(({ name }) => name) : silent,
        systems:
          goal.measure === 'servers' && !goal.wholeSite
            ? SYSTEM_NAMES.filter((name) => goal.systemIds?.includes(systemId(name)))
                .map((name) => ({
                  name,
                  items: endpoints
                    .filter((row) => row.systemName === name && left.some((item) => item.id === row.endpointId))
                    .map((row) => row.endpointId),
                }))
                .filter((group) => group.items.length > 0)
            : [],
      } satisfies S['GoalLeft']);
    }
    const items = await Promise.all(goals.map(view));
    return json({ items: items.sort((a, b) => a.targetDate.localeCompare(b.targetDate)), total: items.length });
  };
}
