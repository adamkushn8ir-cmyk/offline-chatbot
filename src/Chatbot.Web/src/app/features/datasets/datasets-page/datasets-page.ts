import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiError } from '../../../core/api/api-error';
import type { Dataset } from '../../../core/api/api.models';
import { DatasetStore } from '../../../core/datasets/dataset.store';
import { SystemStore } from '../../../core/system/system.store';

/**
 * Import and manage datasets.
 *
 * The upload form checks size and extension before sending, purely to give a faster answer. Both
 * checks are enforced again on the server, which also inspects the file's actual contents - a
 * client-side check is a convenience and never a control.
 */
@Component({
  selector: 'app-datasets-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  templateUrl: './datasets-page.html',
  styleUrl: './datasets-page.scss',
})
export class DatasetsPage {
  private readonly system = inject(SystemStore);

  protected readonly store = inject(DatasetStore);

  protected readonly selectedFile = signal<File | null>(null);
  protected readonly uploading = signal(false);
  protected readonly uploadError = signal<string | null>(null);
  protected readonly renamingId = signal<string | null>(null);

  protected name = '';
  protected description = '';
  protected renameValue = '';

  protected readonly supportedExtensions = this.system.supportedFileExtensions;
  protected readonly maxUploadSizeInBytes = this.system.maxUploadSizeInBytes;

  protected readonly acceptAttribute = computed(() => this.supportedExtensions().join(','));

  protected readonly maxUploadSizeLabel = computed(() => formatBytes(this.maxUploadSizeInBytes()));

  protected onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;

    this.uploadError.set(null);
    this.selectedFile.set(file);

    if (file === null) {
      return;
    }

    if (file.size > this.maxUploadSizeInBytes()) {
      this.uploadError.set(
        `That file is ${formatBytes(file.size)}. The limit is ${this.maxUploadSizeLabel()}.`,
      );
      return;
    }

    const extension = extensionOf(file.name);
    if (extension === null || !this.supportedExtensions().includes(extension)) {
      this.uploadError.set(
        `Files of type ${extension ?? 'without an extension'} are not supported. ` +
          `Supported formats: ${this.supportedExtensions().join(', ')}.`,
      );
      return;
    }

    // A sensible default name saves the common case of typing the file name back in.
    if (this.name.trim().length === 0) {
      this.name = stripExtension(file.name);
    }
  }

  protected async upload(): Promise<void> {
    const file = this.selectedFile();

    if (file === null || this.uploading() || this.uploadError() !== null) {
      return;
    }

    this.uploading.set(true);

    try {
      await this.store.upload(
        file,
        this.name.trim().length > 0 ? this.name : null,
        this.description.trim().length > 0 ? this.description : null,
      );

      this.selectedFile.set(null);
      this.name = '';
      this.description = '';
    } catch (error) {
      this.uploadError.set(
        error instanceof ApiError ? error.message : 'The upload failed. Please try again.',
      );
    } finally {
      this.uploading.set(false);
    }
  }

  protected startRename(dataset: Dataset): void {
    this.renamingId.set(dataset.id);
    this.renameValue = dataset.name;
  }

  protected cancelRename(): void {
    this.renamingId.set(null);
    this.renameValue = '';
  }

  protected async confirmRename(dataset: Dataset): Promise<void> {
    const trimmed = this.renameValue.trim();

    if (trimmed.length === 0 || trimmed === dataset.name) {
      this.cancelRename();
      return;
    }

    try {
      await this.store.rename(dataset.id, trimmed, dataset.description ?? null);
    } finally {
      this.cancelRename();
    }
  }

  protected async remove(dataset: Dataset): Promise<void> {
    const confirmed = confirm(
      `Delete "${dataset.name}"? Its documents, chunks and embeddings are removed permanently.`,
    );

    if (confirmed) {
      await this.store.remove(dataset.id);
    }
  }

  protected statusLabel(dataset: Dataset): string {
    switch (dataset.processingStatus) {
      case 'Uploaded':
        return 'Queued';
      case 'Processing':
        return 'Importing';
      case 'Ready':
        return 'Ready';
      case 'Failed':
        return 'Failed';
    }
  }

  protected formatSize(bytes: number): string {
    return formatBytes(bytes);
  }
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }

  const units = ['KB', 'MB', 'GB'] as const;
  let value = bytes / 1024;
  let unitIndex = 0;

  while (value >= 1024 && unitIndex < units.length - 1) {
    value /= 1024;
    unitIndex += 1;
  }

  return `${value.toFixed(value < 10 ? 1 : 0)} ${units[unitIndex]}`;
}

function extensionOf(fileName: string): string | null {
  const index = fileName.lastIndexOf('.');

  return index > 0 ? fileName.slice(index).toLowerCase() : null;
}

function stripExtension(fileName: string): string {
  const index = fileName.lastIndexOf('.');

  return index > 0 ? fileName.slice(0, index) : fileName;
}
