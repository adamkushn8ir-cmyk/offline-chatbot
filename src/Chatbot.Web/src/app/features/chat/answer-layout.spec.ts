import { describe, expect, it } from 'vitest';
import { layOutAnswer } from './answer-layout';

const total = [
  'The total Amount is 106.96, from 2 rows in Household expenses.',
  '',
  'Rows counted: those dated January, and mentioning "groceries".',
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
    expect(layout?.text).toBe('Rows counted: those dated January, and mentioning "groceries".');
  });

  it('loses no words of the opening line', () => {
    const layout = layOutAnswer(total);

    expect(`${layout?.before}${layout?.figure}${layout?.after}`).toBe(total.split('\n')[0]);
  });

  it('leaves an ordinary answer alone', () => {
    expect(layOutAnswer('Page 3 says the deposit is returned within 10 days.')).toBeNull();
  });

  it('falls back to the plain text when a value would land in the wrong column', () => {
    expect(layOutAnswer('Total 3.\n- Row 1: Notes: milk; bread; Amount: 1')).toBeNull();
    expect(layOutAnswer('Total 3.\n- Row 1: A: 1; B: 2\n- Row 2: A: 1; C: 2')).toBeNull();
  });
});
