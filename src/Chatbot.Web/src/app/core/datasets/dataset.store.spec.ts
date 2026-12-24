import { TestBed } from '@angular/core/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClient } from '../api/api-client';
import type { Dataset } from '../api/api.models';
import { DatasetStore } from './dataset.store';

function dataset(overrides: Partial<Dataset> = {}): Dataset {
  return {
    id: 'dataset-1',
    name: 'Expenses',
    originalFileName: 'expenses.csv',
    fileType: 'Csv',
    fileSizeBytes: 428,
    contentKind: 'Records',
    processingStatus: 'Ready',
    recordCount: 7,
    documentCount: 1,
    chunkCount: 7,
    isQueryable: true,
    createdAt: '2026-03-14T09:00:00Z',
    updatedAt: '2026-03-14T09:00:05Z',
    ...overrides,
  };
}

describe('DatasetStore', () => {
  let api: {
    listDatasets: ReturnType<typeof vi.fn>;
    getDatasetStatus: ReturnType<typeof vi.fn>;
    uploadDataset: ReturnType<typeof vi.fn>;
    updateDataset: ReturnType<typeof vi.fn>;
    deleteDataset: ReturnType<typeof vi.fn>;
  };

  beforeEach(() => {
    vi.useFakeTimers();

    api = {
      listDatasets: vi.fn().mockResolvedValue([]),
      getDatasetStatus: vi.fn(),
      uploadDataset: vi.fn(),
      updateDataset: vi.fn(),
      deleteDataset: vi.fn().mockResolvedValue(undefined),
    };

    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        DatasetStore,
        { provide: ApiClient, useValue: api },
      ],
    });
  });

  afterEach(() => {
    TestBed.inject(DatasetStore).stopAllPolling();
    vi.useRealTimers();
  });

  it('offers only datasets that finished importing as chat sources', async () => {
    api.listDatasets.mockResolvedValue([
      dataset({ id: 'ready', processingStatus: 'Ready', isQueryable: true }),
      dataset({ id: 'processing', processingStatus: 'Processing', isQueryable: false }),
      dataset({ id: 'failed', processingStatus: 'Failed', isQueryable: false }),
    ]);

    const store = TestBed.inject(DatasetStore);
    await store.load();

    expect(store.datasets()).toHaveLength(3);
    expect(store.queryable().map((entry) => entry.id)).toEqual(['ready']);
  });

  it('drops a selected dataset from the selection once it is no longer queryable', async () => {
    api.listDatasets.mockResolvedValue([dataset({ id: 'ready' })]);

    const store = TestBed.inject(DatasetStore);
    await store.load();
    store.toggleSelection('ready');

    expect(store.selectedIds()).toEqual(['ready']);

    // The dataset fails on a re-import. A stale id must not reach the next chat request.
    api.listDatasets.mockResolvedValue([
      dataset({ id: 'ready', processingStatus: 'Failed', isQueryable: false }),
    ]);
    await store.load();

    expect(store.selectedIds()).toEqual([]);
    expect(store.hasSelection()).toBe(false);
  });

  it('ignores a selected id that does not correspond to a dataset the user has', async () => {
    api.listDatasets.mockResolvedValue([dataset({ id: 'mine' })]);

    const store = TestBed.inject(DatasetStore);
    await store.load();
    store.setSelection(['mine', 'someone-elses']);

    // The server would reject the foreign id anyway; not sending it is the honest behaviour.
    expect(store.selectedIds()).toEqual(['mine']);
  });

  it('polls a processing dataset until it is ready, then stops', async () => {
    api.listDatasets.mockResolvedValue([
      dataset({ id: 'dataset-1', processingStatus: 'Processing', isQueryable: false, chunkCount: 0 }),
    ]);

    api.getDatasetStatus
      .mockResolvedValueOnce({
        id: 'dataset-1',
        processingStatus: 'Processing',
        recordCount: 0,
        documentCount: 0,
        chunkCount: 0,
        isQueryable: false,
        updatedAt: '2026-03-14T09:00:01Z',
      })
      .mockResolvedValueOnce({
        id: 'dataset-1',
        processingStatus: 'Ready',
        recordCount: 7,
        documentCount: 1,
        chunkCount: 7,
        isQueryable: true,
        updatedAt: '2026-03-14T09:00:05Z',
      });

    const store = TestBed.inject(DatasetStore);
    await store.load();

    await vi.advanceTimersByTimeAsync(1600);
    expect(store.datasets()[0].processingStatus).toBe('Processing');

    await vi.advanceTimersByTimeAsync(1600);
    expect(store.datasets()[0].processingStatus).toBe('Ready');
    expect(store.datasets()[0].chunkCount).toBe(7);

    // No further requests once it settled: an idle page must not poll forever.
    api.getDatasetStatus.mockClear();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(api.getDatasetStatus).not.toHaveBeenCalled();
  });

  it('does not poll when everything is already imported', async () => {
    api.listDatasets.mockResolvedValue([dataset()]);

    const store = TestBed.inject(DatasetStore);
    await store.load();

    await vi.advanceTimersByTimeAsync(10_000);
    expect(api.getDatasetStatus).not.toHaveBeenCalled();
  });

  it('removes a deleted dataset from the list and from the selection', async () => {
    api.listDatasets.mockResolvedValue([dataset({ id: 'doomed' })]);

    const store = TestBed.inject(DatasetStore);
    await store.load();
    store.toggleSelection('doomed');

    await store.remove('doomed');

    expect(store.datasets()).toHaveLength(0);
    expect(store.selectedIds()).toEqual([]);
  });

  it('asks the server to choose by default, and stops asking once files are ticked', async () => {
    api.listDatasets.mockResolvedValue([dataset(), dataset({ id: 'dataset-2', name: 'Reading log' })]);

    const store = TestBed.inject(DatasetStore);
    await store.load();

    // Nothing ticked is the ordinary case: the user should not have to say where their own
    // information lives.
    expect(store.chatModePreference()).toBe('Auto');

    store.toggleSelection('dataset-1');
    expect(store.chatModePreference()).toBe('Dataset');

    store.toggleSelection('dataset-1');
    expect(store.chatModePreference()).toBe('Auto');
  });

  it('treats opting out of the data as its own choice, not as an empty selection', async () => {
    api.listDatasets.mockResolvedValue([dataset()]);

    const store = TestBed.inject(DatasetStore);
    await store.load();
    store.toggleSelection('dataset-1');

    store.setUseMyData(false);

    // Two different intentions that both leave nothing to search, kept apart: "you decide" and
    // "leave my data out of this". The stale selection goes with it rather than lying in wait.
    expect(store.chatModePreference()).toBe('General');
    expect(store.selectedIds()).toEqual([]);
  });

  it('turns the data back on when a file is ticked, rather than ignoring the tick', async () => {
    api.listDatasets.mockResolvedValue([dataset()]);

    const store = TestBed.inject(DatasetStore);
    await store.load();
    store.setUseMyData(false);

    store.toggleSelection('dataset-1');

    expect(store.useMyData()).toBe(true);
    expect(store.chatModePreference()).toBe('Dataset');
  });

  it('records a load failure as a message rather than throwing', async () => {
    api.listDatasets.mockRejectedValue(new Error('unreachable'));

    const store = TestBed.inject(DatasetStore);
    await store.load();

    expect(store.error()).not.toBeNull();
    expect(store.loading()).toBe(false);
  });
});
