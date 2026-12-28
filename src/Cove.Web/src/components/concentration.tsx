import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { capabilityQuery, coverageQuery } from '../api/queries';
import { impactKey, impactsOf, impactText, NO_IMPACT, quantumOf } from '../lib/concentration';
import { formatCount, plural } from '../lib/format';
import { useScope, useScopedLink } from '../lib/scope';
import type { State } from '../lib/systems';
import { QueryView } from './data';
import { TableRegion } from './ui';

/** What a server accepts, and not "quantum-safe": what its clients use is another matter, judged further down the page. */
const ACCEPTED: { value: State; text: string }[] = [
  { value: 'unsafe', text: 'Not quantum-safe' },
  { value: 'untested', text: 'Not known' },
  { value: 'safe', text: 'Accepts quantum-safe' },
];

/** Where the exposure is: systems by business impact against key exchange. Every count opens the systems behind it. */
export function Concentration() {
  const scope = useScope();
  const scoped = useScopedLink();
  const coverage = useQuery(coverageQuery(scope));
  const capability = useQuery(capabilityQuery(scope));
  return (
    <section aria-labelledby="concentration" className="mb-8 max-w-3xl space-y-2">
      <h2 id="concentration">Where the exposure is</h2>
      <QueryView query={coverage} subject="the systems">
        {({ systems: every }) => (
          <QueryView query={capability} subject="the server tests">
            {({ endpoints }) => {
              if (every.length === 0) return <p className="text-muted">No systems yet.</p>;
              // An excluded system is counted nowhere else, so it is named below and not counted here.
              const systems = every.filter(({ excluded }) => !excluded);
              const leftOut = every.length - systems.length;
              const quantum = quantumOf(endpoints);
              const impacts = impactsOf(systems);
              return (
                <>
                  <p className="text-muted">
                    What the servers of each system accept, by business impact. One address without quantum-safe key
                    exchange counts the whole system. Clients may still not use it.
                  </p>
                  <TableRegion label="Systems by impact and quantum status">
                    {/* Tighter cells on the narrowest phones, so that four columns fit without a sideways scroll. */}
                    <table className="data-table max-[360px]:[&_td]:px-1.5! max-[360px]:[&_th]:px-1.5!">
                      <thead>
                        <tr>
                          <th scope="col">Business impact</th>
                          {ACCEPTED.map(({ value, text }) => (
                            <th key={value} scope="col" className="text-right! whitespace-normal!">
                              {text}
                            </th>
                          ))}
                        </tr>
                      </thead>
                      <tbody>
                        {impacts.map((impact) => {
                          const own = systems.filter((system) => impactKey(system) === impact);
                          return (
                            <tr key={impact}>
                              <th scope="row" className="text-left font-medium whitespace-normal!">
                                {impactText(impact)}
                              </th>
                              {ACCEPTED.map(({ value, text }) => {
                                const count = own.filter((system) => quantum(system) === value).length;
                                return (
                                  <td key={value} className="text-right! tabular-nums">
                                    {count === 0 ? (
                                      <span className="text-quiet">0</span>
                                    ) : (
                                      <Link
                                        className="link inline-flex min-h-[24px] min-w-[24px] items-center justify-end text-lg font-semibold"
                                        to={scoped('/inventory/systems', { impact, quantum: value })}
                                        aria-label={`${formatCount(count)}: ${impactText(impact)}, ${text.toLowerCase()}`}
                                      >
                                        {formatCount(count)}
                                      </Link>
                                    )}
                                  </td>
                                );
                              })}
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </TableRegion>
                  <p className="text-sm text-muted">
                    {plural(systems.length, 'system')}
                    {leftOut > 0 && `, and ${formatCount(leftOut)} more excluded from scope`}.
                    {impacts.includes(NO_IMPACT) && ' Owners state the impact in the owner template “How important a system is”.'}
                  </p>
                </>
              );
            }}
          </QueryView>
        )}
      </QueryView>
    </section>
  );
}
