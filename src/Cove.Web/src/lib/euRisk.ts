import type { Schemas } from '../api/client';
import { formatCount, plural } from './format';
import { encryptedOf, isSsh, stateOf } from './systems';

type Exposure = Schemas['Exposure'];
type Endpoint = Schemas['EndpointCapability'];
type TrafficGroup = Schemas['TrafficGroup'];

/**
 * The risk level of the EU roadmap: "A Coordinated Implementation Roadmap for the Transition to Post-Quantum
 * Cryptography", part 1, version 1.1 (NIS Cooperation Group, June 2025), section 5. It takes the score of figure 2.7 in
 * "The PQC Migration Handbook", 2nd edition (TNO, CWI, AIVD, 2024): 1 is low, 2 medium, 3 and 4 high.
 */
export const EU_ROADMAP = 'https://ec.europa.eu/newsroom/dae/redirection/document/117507';
export const PQC_HANDBOOK = 'https://publications.tno.nl/publication/34643386/fXcPVHsX/TNO-2024-pqc-en.pdf';

export type RiskLevel = 'high' | 'medium' | 'low';

/** Figure 2.7 for an algorithm that a quantum computer breaks (weakness 2), by impact and effort, both from 1 to 3. */
const LEVEL: Record<1 | 2 | 3, readonly [RiskLevel, RiskLevel, RiskLevel]> = {
  1: ['low', 'low', 'medium'],
  2: ['medium', 'medium', 'high'],
  3: ['high', 'high', 'high'],
};

const YEAR = 365.25;
const later = (day: string, years: number) => `${Number(day.slice(0, 4)) + years}${day.slice(4)}`;

/** The addresses of what the statement is about: a system by its name, a service or its path step by the service. */
const addressesOf = ({ subjectKind, subjectName }: Exposure, endpoints: readonly Endpoint[]) =>
  endpoints.filter(({ systemName, serviceName }) => (subjectKind === 'system' ? systemName : serviceName) === subjectName);

/** "3 of 10 connections not quantum-safe", for what connections to the system or service used. */
function weakUse({ subjectKind, subjectName }: Exposure, traffic: readonly TrafficGroup[]): string | undefined {
  const own = traffic.filter(({ name, systemName }) => (subjectKind === 'system' ? systemName : name) === subjectName);
  const unsafe = own.reduce((sum, group) => sum + group.notQuantumSafe, 0);
  const total = own.reduce((sum, group) => sum + encryptedOf(group), 0);
  return unsafe > 0 ? `${formatCount(unsafe)} of ${plural(total, 'connection')} not quantum-safe` : undefined;
}

/**
 * The level for data that travels, with the inputs it used. Without a level, `missing` says why. The weakest algorithm
 * counts, so a classical certificate is enough. It is named last: recorded traffic is read through its key exchange. That none is weak is never concluded: ciphers are not judged here.
 */
export function euRisk(
  row: Exposure,
  endpoints: readonly Endpoint[],
  today: string,
  traffic: readonly TrafficGroup[] = [],
): { level?: RiskLevel; inputs: string[]; missing: string[] } {
  const own = addressesOf(row, endpoints);
  // Scans that disagree prove neither, so they do not raise the level.
  const settled = own.filter(({ status }) => status !== 'conflicting');
  const keyExchange = settled.some((endpoint) => stateOf(endpoint) === 'unsafe');
  const proof = own.find(({ authentication }) => authentication?.state === 'notQuantumSafe');
  const weak = keyExchange
    ? 'Key exchange not quantum-safe'
    : (weakUse(row, traffic) ??
      (proof && `${isSsh(proof) ? 'Host keys' : 'Certificate'} not quantum-safe, by the roadmap’s rule`));
  const tested = own.length > 0 && settled.length === own.length && own.every((endpoint) => stateOf(endpoint) !== 'untested');

  // A statement that the data cannot be recorded settles the impact, whatever its end of secrecy.
  const closed = row.exposedPath === 'none';
  const pathKnown = closed || !row.missingInputs.includes('exposedPath');
  const long = row.protectUntil !== null && row.protectUntil >= later(today, 10);
  const impact = closed ? 1 : pathKnown && row.protectUntil ? (long ? 3 : 2) : undefined;
  const lead = row.replacementLeadDays;
  const effort = lead === null ? undefined : lead <= 2 * YEAR ? 1 : lead <= 8 * YEAR ? 2 : 3;

  const inputs = [
    weak,
    closed ? 'cannot be recorded' : row.protectUntil && `secret for ${long ? '10 years or more' : 'less than 10 years'}`,
    effort && ['fix within 2 years', 'fix takes 2 to 8 years', 'fix takes over 8 years'][effort - 1],
  ].filter((input) => typeof input === 'string');
  const missing = [
    !weak && (tested ? 'whether its certificates and ciphers are quantum-safe' : 'a current test of its servers'),
    !pathKnown && 'where the data can be recorded',
    !closed && !row.protectUntil && 'how long the data must stay secret',
    !effort && 'how long the fix takes',
  ].filter((input) => typeof input === 'string');
  if (!weak || !impact || !effort) return { inputs, missing };
  return { level: LEVEL[impact][effort - 1], inputs, missing };
}
