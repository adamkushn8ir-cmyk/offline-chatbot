import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { layOutAnswer } from '../answer-layout';
import { AnswerBars } from './answer-bars';

function render(answer: string): HTMLElement {
  const fixture = TestBed.createComponent(AnswerBars);
  fixture.componentRef.setInput('groups', layOutAnswer(answer)?.groups ?? []);
  fixture.detectChanges();

  return fixture.nativeElement as HTMLElement;
}

describe('AnswerBars', () => {
  it('writes every name, figure and row count out, so no bar has to be read by eye', () => {
    const page = render('Total Amount by Category: 228.36 from 4 rows\n\n- Groceries: 196.96 (3 rows)\n- Dining: 31.40 (1 row)');

    expect([...page.querySelectorAll('.bars__group')].map((group) => group.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Groceries 196.96 3 rows',
      'Dining 31.40 1 row',
    ]);
  });

  it('draws each bar against the longest', () => {
    const page = render('Total A by B: 30 from 2 rows\n- X: 20 (1 row)\n- Y: 10 (1 row)');

    expect([...page.querySelectorAll<HTMLElement>('.bars__bar')].map((bar) => bar.style.width)).toEqual(['100%', '50%']);
  });

  it('picks out only the group the answer names', () => {
    const ranked = render('Highest total A by B: X (20 of 30) from 2 rows\n- X: 20 (1 row)\n- Y: 10 (1 row)');

    expect(ranked.querySelector('.bars')?.classList.contains('bars--ranked')).toBe(true);
    expect(ranked.querySelectorAll('.bars__group--named').length).toBe(1);

    const plain = render('Total A by B: 30 from 2 rows\n- X: 20 (1 row)\n- Y: 10 (1 row)');

    expect(plain.querySelector('.bars')?.classList.contains('bars--ranked')).toBe(false);
  });
});
