import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';
import type { Citation } from '../../../core/api/api.models';

/**
 * The sources under an answer.
 *
 * Every entry is a passage the retrieval stage actually returned - the client neither invents nor
 * infers one, and an answer with no retrieved context renders nothing at all rather than a
 * plausible-looking source.
 *
 * The excerpt is shown on demand so the user can check the claim against the original text
 * instead of taking the answer's word for it.
 */
@Component({
  selector: 'app-citation-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (citations().length > 0) {
      <section class="citations">
        <h3 class="citations__heading">
          From your data
          <span class="muted">({{ citations().length }})</span>
        </h3>

        <ul class="citations__list">
          @for (citation of citations(); track citation.chunkId) {
            <li class="citation">
              <button
                class="citation__toggle"
                type="button"
                [attr.aria-expanded]="isExpanded(citation.chunkId)"
                (click)="toggle(citation.chunkId)"
              >
                <span class="citation__source">{{ citation.display }}</span>
                <span class="citation__dataset muted">{{ citation.datasetName }}</span>
              </button>

              @if (isExpanded(citation.chunkId)) {
                <blockquote class="citation__excerpt">{{ citation.excerpt }}</blockquote>
              }
            </li>
          }
        </ul>
      </section>
    }
  `,
  styles: `
    .citations {
      display: flex;
      flex-direction: column;
      gap: 0.4rem;
      margin-top: 0.75rem;
      padding-top: 0.65rem;
      border-top: 1px dashed var(--border-subtle);
    }

    .citations__heading {
      font-size: 0.75rem;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--text-secondary);
    }

    .citations__list {
      list-style: none;
      margin: 0;
      padding: 0;
      display: flex;
      flex-direction: column;
      gap: 0.3rem;
    }

    .citation__toggle {
      display: flex;
      align-items: baseline;
      gap: 0.5rem;
      width: 100%;
      padding: 0.3rem 0.5rem;
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-sm);
      background: var(--surface-page);
      text-align: left;

      &:hover {
        border-color: var(--border-strong);
      }
    }

    .citation__source {
      font-family: var(--font-mono);
      font-size: 0.8rem;
      font-weight: 600;
    }

    .citation__dataset {
      font-size: 0.78rem;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .citation__excerpt {
      margin: 0.3rem 0 0;
      padding: 0.5rem 0.65rem;
      border-left: 3px solid var(--accent);
      background: var(--surface-sunken);
      border-radius: 0 var(--radius-sm) var(--radius-sm) 0;
      font-size: 0.85rem;
      white-space: pre-wrap;
    }
  `,
})
export class CitationList {
  readonly citations = input.required<readonly Citation[]>();

  private readonly expanded = signal<ReadonlySet<string>>(new Set<string>());

  protected isExpanded(chunkId: string): boolean {
    return this.expanded().has(chunkId);
  }

  protected toggle(chunkId: string): void {
    this.expanded.update((current) => {
      const next = new Set(current);

      if (next.has(chunkId)) {
        next.delete(chunkId);
      } else {
        next.add(chunkId);
      }

      return next;
    });
  }
}
