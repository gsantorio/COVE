import type { Schemas } from '../api/client';
import { formatCount, plural } from './format';
import { systemRows, type State } from './systems';

type Coverage = Schemas['SystemCoverage'];
type Endpoint = Schemas['EndpointCapability'];

/** The columns of the table. "Not known" stands apart, so a system without a current test never reads as safe. */
export const QUANTUM: { value: State; text: string }[] = [
  { value: 'unsafe', text: 'Not quantum-safe' },
  { value: 'untested', text: 'Not known' },
  { value: 'safe', text: 'Quantum-safe' },
];

/** The value of the impact filter for systems whose impact nobody stated. */
export const NO_IMPACT = 'notKnown';

/** Owners write the impact as they like, so spellings that differ only in capitals are one row. */
export const impactKey = ({ impact }: Pick<Coverage, 'impact'>) => impact?.trim().toLowerCase() || NO_IMPACT;
export const impactText = (key: string) =>
  key === NO_IMPACT ? 'Impact not known' : key.charAt(0).toUpperCase() + key.slice(1);

/** The usual words, worst first. Another word stands below them, and "not known" last. */
const WORST = ['critical', 'very high', 'high', 'moderate', 'medium', 'low'];
const rank = (key: string) => (key === NO_IMPACT ? 99 : WORST.includes(key) ? WORST.indexOf(key) : 50);

export const impactsOf = (systems: readonly Coverage[]) =>
  [...new Set(systems.map(impactKey))].sort((a, b) => rank(a) - rank(b) || a.localeCompare(b));

/** "10 systems in the inventory, 1 excluded": the same words wherever the inventory is counted. */
export function systemsText(systems: readonly Pick<Coverage, 'excluded'>[]): string {
  const excluded = systems.filter((system) => system.excluded).length;
  return `${plural(systems.length, 'system')} in the inventory${excluded > 0 ? `, ${formatCount(excluded)} excluded` : ''}`;
}

/** The worst address decides, as on Systems. A system without a known address is not known. */
export function quantumOf(endpoints: readonly Endpoint[]): (system: Pick<Coverage, 'name'>) => State {
  const states = new Map(systemRows(endpoints, []).map(({ name, state }) => [name, state]));
  return ({ name }) => states.get(name) ?? 'untested';
}
