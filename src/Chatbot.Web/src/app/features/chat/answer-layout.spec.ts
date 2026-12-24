import { describe, expect, it } from 'vitest';
import { layOutAnswer } from './answer-layout';

const total = [
  'Total Amount: 106.96 from 2 rows',
  '',
  'Counted: January, "groceries"',
  '',
  '- Row 1: Date: 2026-01-04; Merchant: Hill Street Grocer; Amount: 84.21',
  '- Row 5: Date: 2026-01-19; Merchant: Corner Market; Amount: 22.75',
].join('\n');

describe('layOutAnswer', () => {
  it('puts the counted rows into columns and picks out the figure', () => {
    const layout = layOutAnswer(total);

    expect(layout?.columns).toEqual(['Date', 'Merchant', 'Amount']);
    expect(layout?.rows).toEqual([
      { number: '1', cells: ['2026-01-04', 'Hill Street Grocer', '84.21'] },
      { number: '5', cells: ['2026-01-19', 'Corner Market', '22.75'] },
    ]);
    expect(layout?.figure).toBe('106.96');
    expect(layout?.text).toBe('Counted: January, "groceries"');
  });

  it('loses no words of the opening line', () => {
    const layout = layOutAnswer(total);

    expect(`${layout?.before}${layout?.figure}${layout?.after}`).toBe(total.split('\n')[0]);
  });

  it('marks the figure, not a number in the column name', () => {
    expect(layOutAnswer('Total Q1 sales: -£1,500.50 from 1 row\n- Row 1: Q1 sales: -1500.50')?.figure).toBe('-£1,500.50');
    expect(layOutAnswer('4 matching rows\n- Row 1: Session: Run')?.figure).toBe('4');
  });

  it('says how many rows are missing straight after the rows', () => {
    expect(layOutAnswer('Total A: 9 from 2 rows\n\nCounted: every row\n\n- Row 1: A: 4\n1 more row not shown')?.text).toBe(
      '1 more row not shown\nCounted: every row',
    );
  });

  it('leaves an ordinary answer alone', () => {
    expect(layOutAnswer('Page 3 says the deposit is returned within 10 days.')).toBeNull();
  });

  it('falls back to the plain text when a value would land in the wrong column', () => {
    expect(layOutAnswer('Total 3.\n- Row 1: Notes: milk; bread; Amount: 1')).toBeNull();
    expect(layOutAnswer('Total 3.\n- Row 1: A: 1; B: 2\n- Row 2: A: 1; C: 2')).toBeNull();
  });

  const breakdown = [
    'Total Amount by Category: £486.91 from 8 rows',
    '',
    '- Groceries: £196.96 (3 rows)',
    '- Utilities: £191.65 (2 rows)',
    '- Dining: £31.40 (1 row)',
    '',
    'Counted: every row',
  ].join('\n');

  it('draws a figure for each group, with bars measured against the longest', () => {
    const layout = layOutAnswer(breakdown);

    expect(layout?.groups.map((group) => [group.label, group.figure, group.rows])).toEqual([
      ['Groceries', '£196.96', '3 rows'],
      ['Utilities', '£191.65', '2 rows'],
      ['Dining', '£31.40', '1 row'],
    ]);
    expect(layout?.groups[0]?.share).toBe(1);
    expect(layout?.groups[2]?.share).toBeCloseTo(31.4 / 196.96);
    expect(layout?.rows).toEqual([]);
    expect(layout?.figure).toBe('£486.91');
    expect(layout?.text).toBe('Counted: every row');
  });

  it('marks the group a ranking names, and no other', () => {
    const layout = layOutAnswer(
      'Highest total Amount by Category: Groceries (196.96 of 486.91) from 8 rows\n\n- Groceries: 196.96 (3 rows)\n- Dining: 31.40 (1 row)',
    );

    expect(layout?.figure).toBe('Groceries');
    expect(layout?.groups.map((group) => group.named)).toEqual([true, false]);
  });

  it('marks the whole conclusion of a comparison', () => {
    const lead = 'Total Amount, February against January: 234.71 lower (-80.4%)';
    const layout = layOutAnswer(`${lead}\n\n- January: 291.76 (3 rows)\n- February: 57.05 (3 rows)`);

    expect(layout?.figure).toBe('234.71 lower');
    expect(`${layout?.before}${layout?.figure}${layout?.after}`).toBe(lead);
    expect(layout?.groups.map((group) => group.named)).toEqual([false, false]);
  });

  it('gives a group of noughts no bar instead of dividing by nothing', () => {
    expect(layOutAnswer('Total A by B: 0 from 2 rows\n- X: 0 (1 row)\n- Y: 0 (1 row)')?.groups.map((group) => group.share)).toEqual([0, 0]);
  });

  it('measures a negative figure by its size', () => {
    expect(layOutAnswer('Total A by B: -30 from 2 rows\n- X: -20 (1 row)\n- Y: -10 (1 row)')?.groups.map((group) => group.share)).toEqual([1, 0.5]);
  });

  it('keeps a list of rows a list of rows, even when a cell ends like a group', () => {
    const layout = layOutAnswer('Total A: 4 from 1 row\n- Row 1: A: 4; Notes: 12 (3 rows)');

    expect(layout?.groups).toEqual([]);
    expect(layout?.rows).toEqual([{ number: '1', cells: ['4', '12 (3 rows)'] }]);
  });
});
