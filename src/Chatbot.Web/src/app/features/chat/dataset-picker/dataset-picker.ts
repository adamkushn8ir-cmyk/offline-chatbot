import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DatasetStore } from '../../../core/datasets/dataset.store';

/**
 * Chooses which datasets a question is answered from.
 *
 * Only datasets that finished importing are offered. Showing one that is still processing would
 * invite a question it cannot answer yet, and a failed one can never answer at all.
 *
 * Selecting nothing is the ordinary case, not an opt-out: the server works out which files a
 * question is about. Ticking boxes narrows that to an explicit choice, and the toggle at the top
 * is how a user says their data should be left out of this question entirely - which is a
 * different intention and needs its own control rather than being inferred from an empty list.
 */
@Component({
  selector: 'app-dataset-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="picker">
      <header class="picker__header">
        <h2 class="picker__heading">Answer from</h2>
        @if (store.hasSelection()) {
          <button class="button button--ghost picker__clear" type="button" (click)="store.clearSelection()">
            Clear
          </button>
        }
      </header>

      @if (store.queryable().length === 0) {
        <p class="muted picker__empty">
          No data imported yet.
          <a routerLink="/datasets">Import a file</a> to ask questions about it.
        </p>
      } @else {
        <label class="picker__toggle">
          <input
            type="checkbox"
            [checked]="store.useMyData()"
            (change)="store.setUseMyData(!store.useMyData())"
          />
          <span>Use my data</span>
        </label>

        <ul class="picker__list" [class.picker__list--muted]="!store.useMyData()">
          @for (dataset of store.queryable(); track dataset.id) {
            <li>
              <label class="picker__item">
                <input
                  type="checkbox"
                  [disabled]="!store.useMyData()"
                  [checked]="store.isSelected(dataset.id)"
                  (change)="store.toggleSelection(dataset.id)"
                />
                <span class="picker__name">{{ dataset.name }}</span>
                <span class="picker__count muted">{{ dataset.chunkCount }}</span>
              </label>
            </li>
          }
        </ul>
      }

      <p class="picker__note muted">
        @if (!store.useMyData()) {
          Your data will not be searched — answers will come from general knowledge.
        } @else if (store.hasSelection()) {
          Only the ticked files will be searched, with sources shown.
        } @else {
          Nothing ticked — each question is matched to whichever of your files it is about.
        }
      </p>
    </section>
  `,
  styles: `
    .picker {
      display: flex;
      flex-direction: column;
      gap: 0.5rem;
      padding: 0.85rem;
      background: var(--surface-raised);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-md);
    }

    .picker__header {
      display: flex;
      align-items: center;
      justify-content: space-between;
    }

    .picker__heading {
      font-size: 0.75rem;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--text-secondary);
    }

    .picker__clear {
      padding: 0.1rem 0.4rem;
      font-size: 0.78rem;
    }

    .picker__empty,
    .picker__note {
      font-size: 0.82rem;
    }

    .picker__toggle {
      display: flex;
      align-items: center;
      gap: 0.5rem;
      font-size: 0.88rem;
      cursor: pointer;
    }

    .picker__list {
      list-style: none;
      margin: 0;
      padding: 0;
      display: flex;
      flex-direction: column;
      gap: 0.1rem;
      max-height: 220px;
      overflow-y: auto;
    }

    .picker__list--muted {
      opacity: 0.45;
    }

    .picker__item {
      display: flex;
      align-items: center;
      gap: 0.5rem;
      padding: 0.3rem 0.4rem;
      border-radius: var(--radius-sm);
      cursor: pointer;

      &:hover {
        background: var(--surface-sunken);
      }
    }

    .picker__name {
      flex: 1;
      font-size: 0.88rem;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .picker__count {
      font-size: 0.75rem;
      font-family: var(--font-mono);
    }
  `,
})
export class DatasetPicker {
  protected readonly store = inject(DatasetStore);
}
