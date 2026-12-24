import { Injectable, computed, inject, signal } from '@angular/core';
import { ApiClient } from '../api/api-client';
import { toApiError } from '../api/api-error';
import type {
  ConversationListItem,
  ConversationMessage,
  Routing,
} from '../api/api.models';
import { DatasetStore } from '../datasets/dataset.store';

const CONVERSATION_PAGE_SIZE = 30;

/**
 * A message being displayed.
 *
 * `pending` marks the user's message while the answer is in flight, and `failed` marks one whose
 * answer never arrived. Both are client-side display states: the server has already stored the
 * user's message, so a failure shows what was asked rather than discarding it.
 */
export interface DisplayMessage extends ConversationMessage {
  readonly pending?: boolean;
  readonly failed?: boolean;

  /**
   * Where the server decided to look for this answer.
   *
   * Only present on answers received in this session - it describes a decision made for one
   * question and is not stored with the message, so a reloaded conversation shows its citations
   * without claiming to remember the reasoning.
   */
  readonly routing?: Routing;

  /** Follow-up questions offered with this answer. Like the routing, not kept after a reload. */
  readonly suggestions?: readonly string[];
}

/**
 * Owns the active conversation and the conversation list.
 *
 * The user's message is shown immediately and the answer is appended when it arrives, so the
 * interface stays responsive on the offline path where generation can take a few seconds.
 */
@Injectable({ providedIn: 'root' })
export class ChatStore {
  private readonly api = inject(ApiClient);
  private readonly datasets = inject(DatasetStore);

  private readonly conversationsSignal = signal<readonly ConversationListItem[]>([]);
  private readonly messagesSignal = signal<readonly DisplayMessage[]>([]);
  private readonly conversationIdSignal = signal<string | null>(null);
  private readonly titleSignal = signal<string | null>(null);
  private readonly sendingSignal = signal(false);
  private readonly errorSignal = signal<string | null>(null);

  readonly conversations = this.conversationsSignal.asReadonly();
  readonly messages = this.messagesSignal.asReadonly();
  readonly conversationId = this.conversationIdSignal.asReadonly();
  readonly title = this.titleSignal.asReadonly();
  readonly sending = this.sendingSignal.asReadonly();
  readonly error = this.errorSignal.asReadonly();

  readonly isEmpty = computed(() => this.messagesSignal().length === 0);

  async loadConversations(): Promise<void> {
    try {
      const page = await this.api.listConversations(0, CONVERSATION_PAGE_SIZE);
      this.conversationsSignal.set(page.items);
    } catch (error) {
      this.errorSignal.set(toApiError(error).message);
    }
  }

  /**
   * Opens a stored conversation.
   *
   * The datasets it was held against are re-selected, so continuing a thread searches the same
   * sources it was answered from rather than whatever happens to be selected now.
   */
  async openConversation(conversationId: string): Promise<void> {
    this.errorSignal.set(null);

    try {
      const conversation = await this.api.getConversation(conversationId);

      this.conversationIdSignal.set(conversation.id);
      this.titleSignal.set(conversation.title);
      this.messagesSignal.set(conversation.messages);
      this.datasets.setSelection(conversation.activeDatasetIds);
    } catch (error) {
      this.errorSignal.set(toApiError(error).message);
    }
  }

  /** Starts a new thread. The dataset selection is kept - it is usually the same work. */
  startNewConversation(): void {
    this.conversationIdSignal.set(null);
    this.titleSignal.set(null);
    this.messagesSignal.set([]);
    this.errorSignal.set(null);
  }

  async deleteConversation(conversationId: string): Promise<void> {
    await this.api.deleteConversation(conversationId);

    this.conversationsSignal.update((conversations) =>
      conversations.filter((conversation) => conversation.id !== conversationId),
    );

    if (this.conversationIdSignal() === conversationId) {
      this.startNewConversation();
    }
  }

  async renameConversation(conversationId: string, title: string): Promise<void> {
    const updated = await this.api.renameConversation(conversationId, title);

    this.conversationsSignal.update((conversations) =>
      conversations.map((conversation) => (conversation.id === conversationId ? updated : conversation)),
    );

    if (this.conversationIdSignal() === conversationId) {
      this.titleSignal.set(updated.title);
    }
  }

  /**
   * Sends one message and appends the answer.
   *
   * The mode sent is a preference, and with nothing picked by hand it is `Auto`: the server works
   * out which datasets the question is about. What comes back describes what actually happened -
   * the mode, and which datasets were consulted - and that is what the UI labels the answer with,
   * so an online request served offline is displayed as offline.
   */
  async send(message: string): Promise<void> {
    const trimmed = message.trim();
    if (trimmed.length === 0 || this.sendingSignal()) {
      return;
    }

    const datasetIds = this.datasets.selectedIds();
    const mode = this.datasets.chatModePreference();
    const placeholderId = `pending-${Date.now()}`;

    this.errorSignal.set(null);
    this.sendingSignal.set(true);
    this.messagesSignal.update((messages) => [
      ...messages,
      {
        id: placeholderId,
        role: 'User',
        content: trimmed,
        createdAt: new Date().toISOString(),
        citations: [],
        pending: true,
      },
    ]);

    try {
      const conversationId = this.conversationIdSignal();
      const response = await this.api.sendMessage({
        message: trimmed,
        datasetIds,
        ...(conversationId !== null ? { conversationId } : {}),
        mode,
      });

      this.conversationIdSignal.set(response.conversationId);
      this.titleSignal.set(response.conversationTitle);

      this.messagesSignal.update((messages) => [
        ...messages.map((existing) =>
          existing.id === placeholderId ? { ...existing, pending: false } : existing,
        ),
        {
          id: response.messageId,
          role: 'Assistant',
          content: response.content,
          createdAt: response.createdAt,
          modelUsed: response.modelUsed,
          mode: response.mode,
          origin: response.origin,
          citations: response.citations,
          routing: response.routing,
          suggestions: response.suggestions,
        },
      ]);

      // The routed scope is deliberately not written back into the selection. Each question is
      // routed on its own terms, and pinning the picker to what the last one matched would turn
      // one automatic choice into a filter on every question after it.

      await this.loadConversations();
    } catch (error) {
      const apiError = toApiError(error);
      this.errorSignal.set(apiError.message);

      // The question stays on screen, marked as unanswered. Removing it would lose what the
      // user typed and make the failure look like nothing happened.
      this.messagesSignal.update((messages) =>
        messages.map((existing) =>
          existing.id === placeholderId ? { ...existing, pending: false, failed: true } : existing,
        ),
      );
    } finally {
      this.sendingSignal.set(false);
    }
  }

  /** Clears everything. Called on sign-out so one user's history cannot appear for the next. */
  reset(): void {
    this.conversationsSignal.set([]);
    this.startNewConversation();
  }
}
