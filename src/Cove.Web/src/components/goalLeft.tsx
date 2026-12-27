import { useQuery } from '@tanstack/react-query';
import { Link, useLocation } from 'react-router';
import { ApiProblem, type Schemas } from '../api/client';
import { goalLeftQuery } from '../api/queries';
import { can } from '../lib/access';
import { formatCount, plural } from '../lib/format';
import { datesUsedOn, useScope, useScopedLink, useUrlState } from '../lib/scope';
import { RulesLink } from './access';
import { Notice } from './ui';

/** Where each measure keeps what is left of a goal. The address of the page carries the goal. */
export const LEFT_ON: Record<Schemas['GoalMeasure'], string> = {
  servers: '/systems',
  rule: '/findings',
  certificates: '/certificates',
};

/** Limits a list to what still counts against the goal in the address of the page. Without a goal, nothing is left out. */
export function useGoalLeft(measure: Schemas['GoalMeasure']) {
  const { site, me, asOf } = useScope();
  const { pathname } = useLocation();
  const [params, patch] = useUrlState();
  const id = params.get('goal');
  const wanted = id !== null && can(me, 'detail.read');
  // What is left today says nothing about an earlier date.
  const past = wanted && asOf !== undefined && datesUsedOn(pathname).asOf;
  const asks = wanted && !past;
  const query = useQuery({ ...goalLeftQuery(site, id ?? ''), enabled: asks });
  const left = asks && query.data?.measure === measure ? query.data : undefined;
  return {
    left,
    past,
    limits: left !== undefined,
    /** For the list this page asks the server for, which may hold more than it sends. */
    query: left && { goal: left.id },
    pending: asks && query.isPending,
    /** Said when the goal cannot limit the list, which then shows everything. */
    failed:
      asks && query.isError
        ? query.error instanceof ApiProblem && query.error.status === 404
          ? 'gone'
          : 'error'
        : undefined,
    clear: () => patch({ goal: undefined, state: undefined }),
  };
}

type Left = ReturnType<typeof useGoalLeft>;

/** Why systems are left that have nothing to open. */
const SILENT: Record<Schemas['GoalMeasure'], (names: string) => string> = {
  servers: (names) => `No server address known for ${names}.`,
  rule: (names) => `Not checked yet, so there is no finding to open: ${names}.`,
  certificates: (names) => `No certificate known for ${names}.`,
};

const namesOf = ({ notChecked }: Schemas['GoalLeft']) => {
  const more = notChecked.length - 10;
  return notChecked.slice(0, 10).join(', ') + (more > 0 ? ` and ${formatCount(more)} more` : '');
};

/**
 * Says that a list is limited to a goal, and how to see all of it again.
 * `shown` is how many of the things that are left the list holds, when no other filter is set.
 */
export function GoalLeft({ goal, everything, shown }: { goal: Left; everything: string; shown?: number }) {
  const scoped = useScopedLink();
  const { left, past, failed, clear } = goal;
  if (past)
    return (
      <p className="mb-3 max-w-[var(--cove-measure)] text-muted">
        What is left of a goal is known only for today, so this look at the past shows everything.
      </p>
    );
  if (failed)
    return (
      <Notice title={failed === 'gone' ? 'This goal no longer exists' : 'The goal could not be loaded'}>
        This list shows everything.
      </Notice>
    );
  if (!left) return null;
  const { items, notChecked } = left;
  return (
    <div className="mb-3 max-w-[var(--cove-measure)] space-y-1">
      <p>
        What is left of the goal <Link to={scoped('/plan')}>{left.name}</Link>, as it stands now.{' '}
        <button type="button" className="link min-h-[24px]" onClick={clear}>
          {everything}
        </button>
      </p>
      {shown !== undefined && shown < items.length && (
        <p className="text-muted">
          This list shows {formatCount(shown)} of the {formatCount(items.length)} that are left.
        </p>
      )}
      {/* With nothing to open, the notice in place of the list says this. */}
      {items.length > 0 && notChecked.length > 0 && <p className="text-muted">{SILENT[left.measure](namesOf(left))}</p>}
    </div>
  );
}

/** In place of an empty list when no filter could bring anything back: only the goal limits it, or nothing is left to open. */
export function NothingToOpen({ left }: { left: Schemas['GoalLeft'] }) {
  const count = left.notChecked.length;
  if (left.items.length > 0)
    return <Notice title="The list has changed">Load this page again to see what is left.</Notice>;
  if (count === 0) return <Notice title="Nothing is left of this goal">The plan shows how it stands.</Notice>;
  if (left.measure === 'rule')
    return (
      <Notice title={`The rule has not checked ${plural(count, 'system')} yet`} action={<RulesLink />}>
        {namesOf(left)}. A finding can only come from a check.
      </Notice>
    );
  return (
    <Notice
      title={`No ${left.measure === 'servers' ? 'server address' : 'certificate'} known for ${plural(count, 'chosen system')}`}
    >
      {namesOf(left)}. A network scan finds server addresses and their certificates.
    </Notice>
  );
}
