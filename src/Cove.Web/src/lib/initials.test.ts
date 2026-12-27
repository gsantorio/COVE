import { expect, it } from 'vitest';
import { initials } from './initials';

it('takes the first letter of the first and of the last name', () => {
  expect(initials('Avery Lindqvist')).toBe('AL');
  expect(initials('Dana  Marie Whitfield')).toBe('DW');
  expect(initials('Priya')).toBe('P');
});

it('passes over words that are not names', () => {
  expect(initials('Full access (demo)')).toBe('FA');
  expect(initials('(demo)')).toBe('');
});
