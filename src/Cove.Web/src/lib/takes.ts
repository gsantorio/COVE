import type { Schemas } from '../api/client';
import { stateOf } from './systems';

type Endpoint = Schemas['EndpointCapability'];
type Verdict = Schemas['WhatItTakes']['verdict'];

/**
 * What a server that is not quantum-safe needs, from the least work to the most, with the unknown last. `verb` starts the
 * next step on Home; `how` ends it for a reader who may not see the server's own step.
 */
export const TAKES = [
  {
    ...{ value: 'settingOnly', text: 'Only a setting', short: 'only a setting', todo: 'Change a setting' },
    ...{ verb: 'Change a setting on', how: 'The version it runs supports it, so change its settings.' },
  },
  {
    ...{ value: 'upgrade', text: 'An upgrade', short: 'an upgrade', todo: 'Upgrade it' },
    ...{ verb: 'Upgrade', how: 'Update its encryption software.' },
  },
  {
    ...{ value: 'replace', text: 'A replacement', short: 'a replacement', todo: 'Replace it' },
    ...{ verb: 'Replace', how: 'Support for what it runs has ended, so plan a replacement.' },
  },
  {
    ...{ value: 'notKnown', text: 'Not known', short: 'not known', todo: 'Find out what it runs' },
    ...{ verb: 'Find out what runs', how: 'The software on record does not say what it takes.' },
  },
] as const satisfies readonly (Record<'text' | 'short' | 'todo' | 'verb' | 'how', string> & { value: Verdict })[];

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

/** What to do about one server: in a few words for a list, and as the next step, with the sentence Systems shows. */
export function todoFor(endpoint: Endpoint) {
  const kind = TAKES.find(({ value }) => value === neededBy(endpoint));
  const how = endpoint.takes?.step ?? kind?.how;
  return {
    todo: kind?.todo ?? '',
    // Finding out what a server runs changes nothing on it, so a new scan would say the same.
    next: kind && { verb: kind.verb, how: kind.value === 'notKnown' ? `${how}` : `${how} Then scan again.` },
  };
}
