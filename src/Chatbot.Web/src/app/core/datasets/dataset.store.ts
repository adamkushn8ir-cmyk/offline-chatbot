import { Injectable, computed, inject, signal } from '@angular/core';
import { ApiClient } from '../api/api-client';
import { toApiError } from '../api/api-error';
import type { ChatModePreference, Dataset } from '../api/api.models';

/** How often a processing dataset is re-checked. Import is quick, so this stays responsive. */
const POLL_INTERVAL_MS = 1500;

/** Give up polling after this long, so a stuck import cannot poll forever. */
const POLL_TIMEOUT_MS = 10 * 60 * 1000;

/**
 * Owns the user's datasets and the import progress the UI displays.
 *
 * Upload returns as soon as the file is accepted; the dataset then moves through Uploaded ->
 * Processing -> Ready (or Failed) on the server. This store polls only while something is
 * actually in flight, so an idle datasets page makes no requests at all.
 */
@Injectable({ providedIn: 'root' })
export class DatasetStore {
  private readonly api = inject(ApiClient);

  private readonly datasetsSignal = signal<readonly Dataset[]>([]);
  private readonly loadingSignal = signal(false);
  private readonly errorSignal = signal<string | null>(null);
  private readonly selectedIdsSignal = signal<ReadonlySet<string>>(new Set<string>());
  private readonly useMyDataSignal = signal(true);

  /** Datasets in progress. Keyed to stop two uploads from starting two pollers for one id. */
  private readonly pollers = new Map<string, ReturnType<typeof setInterval>>();

  readonly datasets = this.datasetsSignal.asReadonly();
  readonly loading = this.loadingSignal.asReadonly();
  readonly error = this.errorSignal.asReadonly();

  /** Datasets that can actually answer a question. Only these are offered as chat sources. */
  readonly queryable = computed(() => this.datasetsSignal().filter((dataset) => dataset.isQueryable));

  readonly processing = computed(() =>
    this.datasetsSignal().filter(
      (dataset) => dataset.processingStatus === 'Uploaded' || dataset.processingStatus === 'Processing',
    ),
  );

  /**
   * Ids selected as chat sources.
   *
   * Intersected with `queryable` on read, so deleting a selected dataset - or one that later
   * fails - cannot leave a stale id in the next chat request.
   */
  readonly selectedIds = computed<readonly string[]>(() => {
    const selected = this.selectedIdsSignal();
    return this.queryable()
      .filter((dataset) => selected.has(dataset.id))
      .map((dataset) => dataset.id);
  });

  readonly hasSelection = computed(() => this.selectedIds().length > 0);

  /**
   * Whether the user's own data may be searched at all.
   *
   * On by default: the point of the feature is that a user does not have to tell the application
   * where their information lives. Turning it off is how they ask a question that merely happens
   * to share vocabulary with something they imported.
   */
  readonly useMyData = this.useMyDataSignal.asReadonly();

  /**
   * What to ask the server for.
   *
   * Picking datasets by hand is an explicit instruction and outranks the toggle - and it implies
   * the data should be used, so it is not possible to select files and have them ignored.
   */
  readonly chatModePreference = computed<ChatModePreference>(() => {
    if (this.hasSelection()) {
      return 'Dataset';
    }

    return this.useMyDataSignal() ? 'Auto' : 'General';
  });

  async load(): Promise<void> {
    this.loadingSignal.set(true);
    this.errorSignal.set(null);

    try {
      const datasets = await this.api.listDatasets();
      this.datasetsSignal.set(datasets);
      this.resumePollingForUnfinished(datasets);
    } catch (error) {
      this.errorSignal.set(toApiError(error).message);
    } finally {
      this.loadingSignal.set(false);
    }
  }

  /**
   * Uploads a file and starts following its import.
   *
   * Errors are thrown rather than stored, because the caller is a form that needs to keep the
   * user's input and show the message next to the field they were working in.
   */
  async upload(file: File, name: string | null, description: string | null): Promise<string> {
    const result = await this.api.uploadDataset(file, name, description);

    await this.load();
    this.startPolling(result.datasetId);

    return result.datasetId;
  }

  async rename(datasetId: string, name: string, description: string | null): Promise<void> {
    const updated = await this.api.updateDataset(datasetId, name, description);
    this.replace(updated);
  }

  async remove(datasetId: string): Promise<void> {
    await this.api.deleteDataset(datasetId);

    this.stopPolling(datasetId);
    this.datasetsSignal.update((datasets) => datasets.filter((dataset) => dataset.id !== datasetId));
    this.selectedIdsSignal.update((selected) => {
      const next = new Set(selected);
      next.delete(datasetId);
      return next;
    });
  }

  toggleSelection(datasetId: string): void {
    this.selectedIdsSignal.update((selected) => {
      const next = new Set(selected);

      if (next.has(datasetId)) {
        next.delete(datasetId);
      } else {
        next.add(datasetId);
      }

      return next;
    });

    // Choosing a file is a statement that the data should be used. Leaving the toggle off while a
    // selection sits on screen doing nothing would be the interface contradicting itself.
    if (this.hasSelection()) {
      this.useMyDataSignal.set(true);
    }
  }

  setUseMyData(useMyData: boolean): void {
    this.useMyDataSignal.set(useMyData);

    // The converse: opting out of using the data means the selection no longer applies, so it is
    // cleared rather than left to reappear the moment the toggle goes back on.
    if (!useMyData) {
      this.clearSelection();
    }
  }

  isSelected(datasetId: string): boolean {
    return this.selectedIdsSignal().has(datasetId);
  }

  clearSelection(): void {
    this.selectedIdsSignal.set(new Set<string>());
  }

  /** Replaces the selection wholesale, used when opening a conversation with saved sources. */
  setSelection(datasetIds: readonly string[]): void {
    this.selectedIdsSignal.set(new Set(datasetIds));
  }

  /** Stops every poller. Called on sign-out so a timer cannot outlive the session. */
  stopAllPolling(): void {
    for (const datasetId of [...this.pollers.keys()]) {
      this.stopPolling(datasetId);
    }
  }

  private resumePollingForUnfinished(datasets: readonly Dataset[]): void {
    for (const dataset of datasets) {
      if (dataset.processingStatus === 'Uploaded' || dataset.processingStatus === 'Processing') {
        this.startPolling(dataset.id);
      }
    }
  }

  private startPolling(datasetId: string): void {
    if (this.pollers.has(datasetId)) {
      return;
    }

    const startedAt = Date.now();

    const timer = setInterval(() => {
      void (async () => {
        if (Date.now() - startedAt > POLL_TIMEOUT_MS) {
          this.stopPolling(datasetId);
          return;
        }

        try {
          const status = await this.api.getDatasetStatus(datasetId);

          this.datasetsSignal.update((datasets) =>
            datasets.map((dataset) =>
              dataset.id === datasetId
                ? {
                    ...dataset,
                    processingStatus: status.processingStatus,
                    recordCount: status.recordCount,
                    documentCount: status.documentCount,
                    chunkCount: status.chunkCount,
                    failureReason: status.failureReason,
                    isQueryable: status.isQueryable,
                    updatedAt: status.updatedAt,
                  }
                : dataset,
            ),
          );

          if (status.processingStatus === 'Ready' || status.processingStatus === 'Failed') {
            this.stopPolling(datasetId);
          }
        } catch {
          // A transient failure - the server restarting, or the network dropping - should not
          // abandon the poll. The timeout above is what eventually stops it.
        }
      })();
    }, POLL_INTERVAL_MS);

    this.pollers.set(datasetId, timer);
  }

  private stopPolling(datasetId: string): void {
    const timer = this.pollers.get(datasetId);

    if (timer !== undefined) {
      clearInterval(timer);
      this.pollers.delete(datasetId);
    }
  }

  private replace(updated: Dataset): void {
    this.datasetsSignal.update((datasets) =>
      datasets.map((dataset) => (dataset.id === updated.id ? updated : dataset)),
    );
  }
}
