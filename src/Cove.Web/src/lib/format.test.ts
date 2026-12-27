import { describe, expect, it } from 'vitest';
import { setAppearance } from './appearance';
import { formatAge, formatDate, formatDayOf, formatShare, formatShareInFull, formatUtc, label } from './format';
import { parseScopeText, toScopeText, windowFromUrl } from './scope';

describe('formatShare', () => {
  it.each([
    [13, 15, '13 of 15'],
    [0, 5, '0 of 5'],
    [99, 99, '99 of 99'],
    [0, 0, 'N/A'],
    [789, 2083, '38%'],
    [50, 100, '50%'],
    [100, 100, '100%'],
    [0, 450, '0%'],
  ])('%i of %i is %s', (count, total, expected) => {
    expect(formatShare(count, total)).toBe(expected);
  });

  it('never says all while one is missing, nor none while one is there', () => {
    expect(formatShare(9_999, 10_000)).toBe('>99%');
    expect(formatShare(1, 10_000)).toBe('<1%');
    expect(formatShare(995, 1_000)).toBe('>99%');
    expect(formatShare(994, 1_000)).toBe('99%');
  });

  it('puts the counts beside a percent', () => {
    expect(formatShareInFull(13, 15)).toBe('13 of 15');
    expect(formatShareInFull(789, 2083)).toBe('38% (789 of 2,083)');
    expect(formatShareInFull(1, 10_000)).toBe('<1% (1 of 10,000)');
    expect(formatShareInFull(0, 0)).toBe('N/A');
  });
});

describe('times', () => {
  it('writes a date month first, with the year only when it is another one, and never moves it with the clock', () => {
    const year = new Date().getUTCFullYear();
    expect(formatDayOf(`${year}-07-01`)).toBe('Jul 1');
    expect(formatDayOf(`${year + 1}-01-01`)).toBe(`Jan 1, ${year + 1}`);
    expect(formatDayOf(null)).toBe('—');
    setAppearance({ time: 'local' });
    expect(formatDayOf(`${year + 1}-01-01`)).toBe(`Jan 1, ${year + 1}`);
    setAppearance({ time: 'utc' });
  });

  it('keeps source precision when asked', () => {
    expect(formatUtc('2026-12-01T09:02:11.4171234Z', 'source')).toBe('2026-12-01 09:02:11.4171234 UTC');
    expect(formatUtc('2026-12-01T09:02:11.417Z')).toBe('2026-12-01 09:02:11 UTC');
  });

  it('converts offsets to UTC', () => {
    expect(formatUtc('2026-12-01T10:00:00+02:00')).toBe('2026-12-01 08:00:00 UTC');
    expect(formatUtc('2026-12-01T10:00:00+00:00')).toBe('2026-12-01 10:00:00 UTC');
  });

  it('shows the reader’s own time when they chose it, with the zone, and keeps calendar dates', () => {
    expect(formatDate('2026-12-01T02:00:00Z')).toBe('2026-12-01');
    setAppearance({ time: 'local' });
    try {
      expect(formatUtc('2026-12-01T02:02:11.4171234Z', 'source')).toBe('2026-11-30 21:02:11.4171234 EST');
      expect(formatUtc('2026-07-01T04:00:00Z')).toBe('2026-07-01 00:00:00 EDT');
      expect(formatDate('2026-12-01T02:00:00Z')).toBe('2026-11-30');
      expect(formatDate('2026-12-01')).toBe('2026-12-01');
    } finally {
      setAppearance({ time: 'utc' });
    }
  });

  it('measures age against the cutoff', () => {
    expect(formatAge('2026-12-01T00:00:00Z', '2026-12-01T05:30:00Z')).toBe('5 h old');
    expect(formatAge(null, '2026-12-01T05:30:00Z')).toBe('No evidence');
  });

  it('parses only real UTC times', () => {
    expect(parseScopeText('2026-12-01 00:00')).toBe('2026-12-01T00:00:00Z');
    expect(parseScopeText('2026-02-30 00:00')).toBeUndefined();
    expect(parseScopeText('yesterday')).toBeUndefined();
    expect(toScopeText('2026-12-01T00:00:00Z')).toBe('2026-12-01 00:00');
    expect(parseScopeText(toScopeText('2026-12-01T08:00:05Z'))).toBe('2026-12-01T08:00:05Z');
  });

  it('ignores an unusable window in the URL', () => {
    expect(windowFromUrl(new URLSearchParams('from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z'))).toBeUndefined();
    expect(windowFromUrl(new URLSearchParams('window=last7d'))).toBe('last7d');
  });
});

it('shows an unlisted code instead of dropping it', () => {
  expect(label('someNew_flag')).toBe('Some new flag');
});
