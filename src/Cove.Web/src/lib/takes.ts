import type { Schemas } from '../api/client';
import { stateOf } from './systems';

type Endpoint = Schemas['EndpointCapability'];
type Verdict = Schemas['WhatItTakes']['verdict'];

/** What a server that is not quantum-safe needs, from the least work to the most, with the unknown last. */
export const TAKES = [
  { value: 'settingOnly', text: 'Only a setting', short: 'only a setting', todo: 'Change a setting' },
  { value: 'upgrade', text: 'An upgrade', short: 'an upgrade', todo: 'Upgrade it' },
  { value: 'replace', text: 'A replacement', short: 'a replacement', todo: 'Replace it' },
  { value: 'notKnown', text: 'Not known', short: 'not known', todo: 'Find out what it runs' },
] as const satisfies readonly { value: Verdict; text: string; short: string; todo: string }[];

export type Needed = (typeof TAKES)[number]['value'];

/** The kind of work that fits what a server needs, to start a work item with. */
export const WORK_FOR: Record<Needed, Schemas['WorkType']> = {
  settingOnly: 'configurationChange',
  upgrade: 'upgrade',
  replace: 'replacement',
  notKnown: 'investigation',
};

/** Null for a server that is quantum-safe or has no current test. One without an answer is not known, never fine. */
export function neededBy(endpoint: Endpoint): Needed | null {
  if (stateOf(endpoint) !== 'unsafe') return null;
  return TAKES.find(({ value }) => value === endpoint.takes?.verdict)?.value ?? 'notKnown';
}

/** The four counts. Together they are the servers that Home calls not quantum-safe. */
export const takesOf = (endpoints: readonly Endpoint[]) =>
  TAKES.map((kind) => ({
    ...kind,
    count: endpoints.filter((endpoint) => neededBy(endpoint) === kind.value).length,
  }));

/** The next step for one server, by its words in the list, for the answers that are not simply an upgrade. */
export const NEXT: Partial<Record<string, { verb: string; how: string }>> = {
  'Change a setting': { verb: 'Change a setting on', how: 'The version it runs supports it, so change its settings' },
  'Replace it': { verb: 'Replace', how: 'Support for what it runs has ended, so plan a replacement' },
};

/** What to do about one server, in a few words for a list. */
export const todoFor = (endpoint: Endpoint) => TAKES.find(({ value }) => value === neededBy(endpoint))?.todo ?? '';
