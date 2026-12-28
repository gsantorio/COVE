import { NOT_COVERED } from './applications';

const NOT_COVERED_COUNT = NOT_COVERED.reduce((sum, { items }) => sum + items.length, 0);

/** What no connection reads yet, or only in part, so nobody takes silence for safety. Closed, with its count always in view. */
export function NotCovered() {
  return (
    <details>
      <summary>
        Not covered yet <span className="font-normal text-muted">· {NOT_COVERED_COUNT} things, or parts of them</span>
      </summary>
      <p className="mt-2 max-w-3xl text-muted">A good result on other pages says nothing about these.</p>
      {NOT_COVERED.map(({ group, items }) => (
        <div key={group} className="mt-4">
          <h3 className="mb-1 text-sm font-normal text-muted">{group}</h3>
          <dl aria-label={`Not covered: ${group}`} className="border-t border-line">
            {items.map(({ name, gap, today }) => (
              <div key={name} className="grid gap-x-6 gap-y-1 border-b border-line py-3 lg:grid-cols-[1fr_2fr]">
                <dt className="font-semibold">{name}</dt>
                <dd>
                  <p>{gap}</p>
                  <p className="text-muted">
                    <span className="font-semibold">Today: </span>
                    {today ?? 'there is no way to record this yet.'}
                  </p>
                </dd>
              </div>
            ))}
          </dl>
        </div>
      ))}
    </details>
  );
}
