import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import type { Schemas } from '../api/client';
import { timeLeftOf } from './certificates';

type Case = { name: string; daysLeft: number | null; issuedForDays: number | null; seen: string; step: string | null };

const DAY = 86_400_000;
const NOW = Date.parse('2026-12-27T12:00:00Z');
const at = (days: number) => new Date(NOW + days * DAY).toISOString();

describe('time left', () => {
  // The server's test reads the same list, so COVE AI counts in the steps of this page: ReadSideTests.cs.
  it('puts each certificate in the step the shared list names', () => {
    const cases = JSON.parse(readFileSync('../../fixtures/certificates/time-left.json', 'utf8')) as Case[];
    const steps = cases.map(({ name, daysLeft, issuedForDays, seen }) => {
      const end = daysLeft === null ? null : daysLeft + 0.5;
      const certificate = {
        daysToExpiry: daysLeft,
        notAfter: end === null ? null : at(end),
        notBefore: end === null || issuedForDays === null ? null : at(end - issuedForDays),
        uses:
          seen === 'no'
            ? []
            : [
                {
                  evidenceState: seen === 'exportedAfterItsEnd' ? 'declared' : 'observed',
                  observedAt: seen === 'before' ? at((end ?? 0) - 4) : at(-0.1),
                },
              ],
      } as unknown as Schemas['Certificate'];
      return [name, timeLeftOf(certificate) ?? null];
    });
    expect(steps).toEqual(cases.map(({ name, step }) => [name, step]));
  });
});
