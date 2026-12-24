import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { AnswerGroup } from '../answer-layout';

/**
 * A figure for each group of rows, as a bar chart that is also a plain list.
 *
 * Every bar has its name, its figure and its row count written beside it, so nothing is carried by
 * the bar alone, and a space is kept between them so a screen reader does not run them together. The bars are the same yellow as the figure above them: both came out of the file.
 */
@Component({
  selector: 'app-answer-bars',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ul class="bars" [class.bars--ranked]="ranked()">
      @for (group of groups(); track $index) {
        <li class="bars__group" [class.bars__group--named]="group.named">
          <span class="bars__label">{{ group.label }}</span>&ngsp;
          <span class="bars__figure">{{ group.figure }}</span>&ngsp;
          <span class="bars__rows">{{ group.rows }}</span>
          <span class="bars__track" aria-hidden="true">
            <span class="bars__bar" [style.width.%]="group.share * 100"></span>
          </span>
        </li>
      }
    </ul>
  `,
  styleUrl: './answer-bars.scss',
})
export class AnswerBars {
  readonly groups = input.required<readonly AnswerGroup[]>();

  /** Whether the answer picks one group out, so the others are drawn to step back. */
  protected readonly ranked = computed(() => this.groups().some((group) => group.named));
}
