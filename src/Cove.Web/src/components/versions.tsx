import type { ReactNode } from 'react';
import { can } from '../lib/access';
import { label } from '../lib/format';
import { useScope } from '../lib/scope';

type Version = { id: string; status: string };

/**
 * What counts now comes first and open. Drafts and what it replaced are one line, which names each. The line is open
 * for those who still have to finish or approve a draft.
 */
export function Versions<T extends Version>({
  versions,
  inForce,
  number,
  children,
}: {
  /** Newest first. */
  versions: readonly T[];
  inForce: string;
  number: (version: T) => number;
  children: (version: T) => ReactNode;
}) {
  const { me } = useScope();
  const first = leading(versions, inForce);
  if (!first) return null;
  const others = versions.filter((version) => version !== first);
  const acts = me.entitlements.approval || can(me, 'policy.write');
  return (
    <>
      {children(first)}
      {others.length > 0 && (
        <details open={acts && others.some(({ status }) => status !== 'retired')}>
          <summary>
            Other versions{' '}
            <span className="font-normal text-muted">
              · {others.map((version) => `version ${number(version)} (${label(version.status).toLowerCase()})`).join(', ')}
            </span>
          </summary>
          <div className="mt-3 space-y-3">{others.map(children)}</div>
        </details>
      )}
    </>
  );
}

/** The version in force, or the newest when none is. */
export const leading = <T extends Version>(versions: readonly T[], inForce: string): T | undefined =>
  versions.find(({ status }) => status === inForce) ?? versions[0];
