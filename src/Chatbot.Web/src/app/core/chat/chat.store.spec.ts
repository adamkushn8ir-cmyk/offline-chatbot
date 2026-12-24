import { TestBed } from '@angular/core/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClient } from '../api/api-client';
import { ApiError } from '../api/api-error';
import type { ChatResponse, SendMessageRequest } from '../api/api.models';
import { DatasetStore } from '../datasets/dataset.store';
import { ChatStore } from './chat.store';

/** A minimal successful answer, with the fields each test overrides where it matters. */
function answer(overrides: Partial<ChatResponse> = {}): ChatResponse {
  return {
    conversationId: 'conversation-1',
    conversationTitle: 'A question',
    messageId: 'message-1',
    content: 'An answer.',
    modelUsed: 'local/extractive-v1',
    mode: 'Offline',
    origin: 'GeneralKnowledge',
    isOnline: false,
    citations: [],
    routing: { reason: 'NoRelevantDataset', considered: [] },
    createdAt: '2026-03-14T09:30:00Z',
    suggestions: [],
    ...overrides,
  };
}

describe('ChatStore', () => {
  let api: {
    sendMessage: ReturnType<typeof vi.fn>;
    listConversations: ReturnType<typeof vi.fn>;
    getConversation: ReturnType<typeof vi.fn>;
    deleteConversation: ReturnType<typeof vi.fn>;
    renameConversation: ReturnType<typeof vi.fn>;
  };

  let datasets: {
    selectedIds: ReturnType<typeof vi.fn>;
    setSelection: ReturnType<typeof vi.fn>;
    chatModePreference: ReturnType<typeof vi.fn>;
  };

  /** What the picker currently has ticked, read by both stubbed accessors. */
  let selection: readonly string[];

  beforeEach(() => {
    api = {
      sendMessage: vi.fn().mockResolvedValue(answer()),
      listConversations: vi.fn().mockResolvedValue({ items: [], total: 0, skip: 0, take: 30 }),
      getConversation: vi.fn(),
      deleteConversation: vi.fn().mockResolvedValue(undefined),
      renameConversation: vi.fn(),
    };

    // Mirrors the real store's rule: an explicit selection outranks everything, and with nothing
    // ticked the server is asked to work out where to look.
    selection = [];
    datasets = {
      selectedIds: vi.fn(() => selection),
      setSelection: vi.fn(),
      chatModePreference: vi.fn(() => (selection.length > 0 ? 'Dataset' : 'Auto')),
    };

    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ChatStore,
        { provide: ApiClient, useValue: api },
        { provide: DatasetStore, useValue: datasets },
      ],
    });
  });

  it('shows the question immediately and appends the answer when it arrives', async () => {
    const store = TestBed.inject(ChatStore);

    await store.send('How much did I spend?');

    const messages = store.messages();
    expect(messages).toHaveLength(2);
    expect(messages[0].role).toBe('User');
    expect(messages[0].content).toBe('How much did I spend?');
    expect(messages[1].role).toBe('Assistant');
    expect(messages[1].content).toBe('An answer.');
  });

  it('asks the server to choose when nothing is ticked, and names the files when something is', async () => {
    const store = TestBed.inject(ChatStore);

    // Nothing ticked is the ordinary case and does not mean "use no data" - it means the server
    // works out which files the question is about.
    await store.send('Anything');
    expect((api.sendMessage.mock.calls[0][0] as SendMessageRequest).mode).toBe('Auto');
    expect((api.sendMessage.mock.calls[0][0] as SendMessageRequest).datasetIds).toEqual([]);

    selection = ['dataset-1'];
    await store.send('Anything else');
    expect((api.sendMessage.mock.calls[1][0] as SendMessageRequest).mode).toBe('Dataset');
    expect((api.sendMessage.mock.calls[1][0] as SendMessageRequest).datasetIds).toEqual(['dataset-1']);
  });

  it('keeps the routing decision on the answer it belongs to', async () => {
    api.sendMessage.mockResolvedValue(
      answer({
        routing: {
          reason: 'Matched',
          considered: [
            { datasetId: 'dataset-1', datasetName: 'January expenses', score: 0.6, selected: true, matchedTerms: ['electricity'] },
            { datasetId: 'dataset-2', datasetName: 'Reading log', score: 0, selected: false, matchedTerms: [] },
          ],
        },
      }),
    );

    const store = TestBed.inject(ChatStore);
    await store.send('How much was the electricity bill?');

    const reply = store.messages()[1];
    expect(reply.routing?.reason).toBe('Matched');
    expect(reply.routing?.considered.filter((c) => c.selected).map((c) => c.datasetName)).toEqual([
      'January expenses',
    ]);

    // A routed scope is not written back into the picker: each question is routed on its own
    // terms, and pinning the selection would turn one automatic choice into a permanent filter.
    expect(datasets.setSelection).not.toHaveBeenCalled();
  });

  it('keeps the follow-ups the server offered with the answer they came with', async () => {
    api.sendMessage.mockResolvedValue(answer({ suggestions: ['And by month?', 'And the average?'] }));

    const store = TestBed.inject(ChatStore);
    await store.send('How much did I spend?');

    expect(store.messages()[1]?.suggestions).toEqual(['And by month?', 'And the average?']);
  });

  it('labels the answer with what the server actually did, not what was requested', async () => {
    // The request asked for a dataset answer; the server served it offline from general
    // knowledge. The UI must show the latter.
    selection = ['dataset-1'];
    api.sendMessage.mockResolvedValue(answer({ mode: 'Offline', origin: 'GeneralKnowledge', isOnline: false }));

    const store = TestBed.inject(ChatStore);
    await store.send('Anything');

    const reply = store.messages()[1];
    expect(reply.mode).toBe('Offline');
    expect(reply.origin).toBe('GeneralKnowledge');
  });

  it('renders exactly the citations the server returned', async () => {
    api.sendMessage.mockResolvedValue(
      answer({
        origin: 'ImportedData',
        citations: [
          {
            datasetId: 'dataset-1',
            datasetName: 'Expenses',
            documentId: 'document-1',
            chunkId: 'chunk-1',
            sourceFile: 'expenses.csv',
            rowNumber: 3,
            excerpt: 'Category: Utilities; Amount: 143.55',
            display: 'expenses.csv - Row 3',
          },
        ],
      }),
    );

    const store = TestBed.inject(ChatStore);
    await store.send('Electricity?');

    const reply = store.messages()[1];
    expect(reply.citations).toHaveLength(1);
    expect(reply.citations[0].display).toBe('expenses.csv - Row 3');
  });

  it('keeps the question on screen and marks it unanswered when the request fails', async () => {
    api.sendMessage.mockRejectedValue(new ApiError('CHAT_PROVIDER_FAILED', 'No provider could answer.', 503, null, null));

    const store = TestBed.inject(ChatStore);
    await store.send('Will this fail?');

    const messages = store.messages();
    expect(messages).toHaveLength(1);
    expect(messages[0].content).toBe('Will this fail?');
    expect(messages[0].failed).toBe(true);
    expect(store.error()).toBe('No provider could answer.');
  });

  it('ignores an empty message', async () => {
    const store = TestBed.inject(ChatStore);

    await store.send('   ');

    expect(api.sendMessage).not.toHaveBeenCalled();
    expect(store.messages()).toHaveLength(0);
  });

  it('continues an existing conversation once one has been started', async () => {
    const store = TestBed.inject(ChatStore);

    await store.send('First');
    await store.send('Second');

    expect((api.sendMessage.mock.calls[0][0] as SendMessageRequest).conversationId).toBeUndefined();
    expect((api.sendMessage.mock.calls[1][0] as SendMessageRequest).conversationId).toBe('conversation-1');
  });

  it('restores the datasets a reopened conversation was answered against', async () => {
    api.getConversation.mockResolvedValue({
      id: 'conversation-9',
      title: 'Earlier',
      createdAt: '2026-03-14T09:00:00Z',
      updatedAt: '2026-03-14T09:05:00Z',
      activeDatasetIds: ['dataset-a', 'dataset-b'],
      messages: [],
    });

    const store = TestBed.inject(ChatStore);
    await store.openConversation('conversation-9');

    expect(datasets.setSelection).toHaveBeenCalledWith(['dataset-a', 'dataset-b']);
    expect(store.conversationId()).toBe('conversation-9');
  });

  it('clears everything on reset so one session cannot leak into the next', async () => {
    const store = TestBed.inject(ChatStore);
    await store.send('Something');

    store.reset();

    expect(store.messages()).toHaveLength(0);
    expect(store.conversations()).toHaveLength(0);
    expect(store.conversationId()).toBeNull();
  });
});
