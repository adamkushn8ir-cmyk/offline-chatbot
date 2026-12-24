import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { AnswerOrigin, ChatMode, Routing } from '../../../core/api/api.models';
import { ChatStore } from '../../../core/chat/chat.store';
import { DatasetStore } from '../../../core/datasets/dataset.store';
import { SystemStore } from '../../../core/system/system.store';
import { CitationList } from '../citation-list/citation-list';
import { DatasetPicker } from '../dataset-picker/dataset-picker';
import { AnswerBars } from '../answer-bars/answer-bars';
import { layOutAnswer } from '../answer-layout';

/** "expenses", "expenses and lease", "expenses, lease and training log". */
function formatNames(names: readonly string[]): string {
  if (names.length <= 1) {
    return names[0] ?? 'nothing';
  }

  return `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`;
}

/**
 * The conversation view.
 *
 * Each answer is labelled with how it was produced - online or offline, from imported data or
 * from general knowledge - because a user cannot judge an answer without knowing where it came
 * from.
 */
@Component({
  selector: 'app-chat-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, AnswerBars, CitationList, DatasetPicker],
  templateUrl: './chat-page.html',
  styleUrl: './chat-page.scss',
})
export class ChatPage {
  private readonly system = inject(SystemStore);
  private readonly datasets = inject(DatasetStore);
  private readonly transcript = viewChild<ElementRef<HTMLElement>>('transcript');

  protected readonly chat = inject(ChatStore);

  protected readonly layOut = layOutAnswer;
  protected draft = signal('');

  protected readonly maxMessageLength = this.system.maxMessageLength;
  protected readonly isOnline = this.system.isOnline;
  protected readonly hasSelection = this.datasets.hasSelection;
  protected readonly useMyData = this.datasets.useMyData;

  protected readonly remainingCharacters = computed(
    () => this.maxMessageLength() - this.draft().length,
  );

  protected readonly canSend = computed(
    () =>
      this.draft().trim().length > 0 &&
      this.draft().length <= this.maxMessageLength() &&
      !this.chat.sending(),
  );

  constructor() {
    // Keeps the newest question at the top as the thread grows, so a long answer is read from its
    // first line and the question stays beside it.
    effect(() => {
      this.chat.messages();

      queueMicrotask(() => {
        const element = this.transcript()?.nativeElement;

        if (element !== undefined) {
          const questions = element.querySelectorAll<HTMLElement>('.message--user');
          const newest = questions.item(questions.length - 1);

          if (newest !== null) {
            element.scrollTop += newest.getBoundingClientRect().top - element.getBoundingClientRect().top;
          }
        }
      });
    });
  }

  protected async send(): Promise<void> {
    if (!this.canSend()) {
      return;
    }

    const message = this.draft();
    this.draft.set('');

    await this.chat.send(message);
  }

  /** Enter sends; Shift+Enter inserts a newline, which is what a chat interface should do. */
  protected async onKeydown(event: KeyboardEvent): Promise<void> {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      await this.send();
    }
  }

  /** How an answer was produced, in words rather than an enum name. */
  protected describeOrigin(origin: AnswerOrigin | undefined, mode: ChatMode | undefined): string {
    if (origin === 'ImportedData') {
      return mode === 'Offline' ? 'From your data · offline' : 'From your data';
    }

    if (origin === 'Both') {
      return mode === 'Offline' ? 'Your data and general knowledge · offline' : 'Your data and general knowledge';
    }

    if (mode === 'Offline') {
      return 'General knowledge · offline';
    }

    return 'General knowledge';
  }

  /**
   * True when an answer used no imported data. The UI marks these so the absence of citations
   * reads as a deliberate statement rather than as missing information.
   */
  protected isUngrounded(origin: AnswerOrigin | undefined): boolean {
    return origin === undefined || origin === 'GeneralKnowledge';
  }

  /**
   * Where the answer was looked for, in words.
   *
   * Shown on answers that searched nothing as well as on the ones that did, because "I looked at
   * your four files and none of them seemed to be about this" is a different and far more useful
   * statement than silence - it tells the user the guess was wrong rather than that the feature
   * is broken.
   */
  /** Sends a suggested follow-up as if it had been typed. */
  protected ask(question: string): void {
    void this.chat.send(question);
  }

  protected describeRouting(routing: Routing | undefined): string | null {
    if (routing === undefined) {
      return null;
    }

    const searched = routing.considered.filter((candidate) => candidate.selected);

    switch (routing.reason) {
      case 'Matched':
      case 'Continued':
        return `Searched ${formatNames(searched.map((candidate) => candidate.datasetName))}`;
      case 'NoRelevantDataset':
        return routing.considered.length === 1 ? 'Your file doesn’t match' : `None of your ${routing.considered.length} files match`;
      case 'NoDatasetsAvailable':
        return 'No files imported';
      case 'UserSelected':
      case 'GeneralRequested':
        // Nothing to explain: the user made this choice themselves and can see it in the picker.
        return null;
    }
  }
}
