import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, expect, test, vi } from 'vitest';
import { DataTable, type Column } from './components/data';

type Row = { rank: number; name: string; why: string };
const ROWS: Row[] = [
  { rank: 1, name: 'app-01.example.test', why: 'No owner' },
  { rank: 2, name: 'app-02.example.test', why: 'No test' },
];
const COLUMNS: Column<Row>[] = [
  { header: 'Rank', kind: 'number', cell: (row) => row.rank },
  { header: 'Name', lead: true, cell: (row) => row.name },
  { header: 'Why', kind: 'wrap', cell: (row) => row.why },
];

/** The room there is, and the room the columns need beside each other. Blocks always fit. */
let room = 0;
let needed = 0;
function measured() {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(() => room);
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(function (this: HTMLElement) {
    return this.querySelector('[data-stacked]') ? room : Math.max(room, needed);
  });
}
afterEach(() => vi.restoreAllMocks());

const table = (columns = COLUMNS) => (
  <MemoryRouter>
    <DataTable name="Things" columns={columns} rows={ROWS} rowKey={(row) => row.name} />
  </MemoryRouter>
);

test('the rows are stacked only while a column would start out of view', () => {
  measured();
  [room, needed] = [700, 900];
  const { rerender } = render(table());
  const drawn = screen.getByRole('table');
  expect(drawn).toHaveAttribute('data-stacked');

  room = 1000;
  rerender(table());
  expect(drawn).not.toHaveAttribute('data-stacked');

  needed = 1100;
  rerender(table());
  expect(drawn).toHaveAttribute('data-stacked');
  // Measuring leaves nothing behind that would hold the height of the region.
  expect(screen.getByRole('region', { name: 'Things' }).style.minHeight).toBe('');
});

test('a table that fits only by breaking every word is stacked as well', () => {
  measured();
  [room, needed] = [200, 200];
  render(table());
  expect(screen.getByRole('table')).toHaveAttribute('data-stacked');
});

test('a stacked row is still one record of a table: its name first, every other value under its heading', () => {
  measured();
  [room, needed] = [300, 900];
  render(table());
  const [, first] = screen.getAllByRole('row');
  if (!first) throw new Error('no row');
  expect(screen.getAllByRole('columnheader').map((heading) => heading.textContent)).toEqual(['Rank', 'Name', 'Why']);
  const cells = within(first).getAllByRole('cell');
  expect(cells.map((cell) => cell.dataset.label)).toEqual(['Rank', 'Name', 'Why']);
  expect(cells.map((cell) => cell.hasAttribute('data-lead'))).toEqual([false, true, false]);
});

test('without a column that says so, the first one names the row', () => {
  render(table(COLUMNS.map((column) => ({ ...column, lead: undefined }))));
  const [, first] = screen.getAllByRole('row');
  if (!first) throw new Error('no row');
  expect(
    within(first)
      .getAllByRole('cell')
      .map((cell) => cell.hasAttribute('data-lead')),
  ).toEqual([true, false, false]);
});
