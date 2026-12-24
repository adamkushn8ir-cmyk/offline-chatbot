import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { AuthStore } from '../../../core/auth/auth.store';
import { DatasetStore } from '../../../core/datasets/dataset.store';
import { SystemStore } from '../../../core/system/system.store';

/**
 * Account details and what the server currently allows.
 *
 * Everything shown here comes from `/api/system/status`, which is deliberately narrow: limits and
 * connectivity, and nothing about how the AI providers are configured. The API key, the model
 * endpoint and the database credentials have no representation in the client at all
 *.
 */
@Component({
  selector: 'app-settings-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './settings-page.html',
  styleUrl: './settings-page.scss',
})
export class SettingsPage {
  private readonly auth = inject(AuthStore);
  private readonly system = inject(SystemStore);
  private readonly datasets = inject(DatasetStore);

  protected readonly user = this.auth.user;
  protected readonly isOnline = this.system.isOnline;
  protected readonly isOfflineByConfiguration = this.system.isOfflineByConfiguration;
  protected readonly supportedExtensions = this.system.supportedFileExtensions;

  protected readonly maxUploadSizeLabel = computed(() => {
    const megabytes = this.system.maxUploadSizeInBytes() / (1024 * 1024);

    return `${megabytes.toFixed(megabytes < 10 ? 1 : 0)} MB`;
  });

  protected readonly maxMessageLength = this.system.maxMessageLength;

  protected readonly datasetCount = computed(() => this.datasets.datasets().length);

  protected readonly chunkCount = computed(() =>
    this.datasets.datasets().reduce((total, dataset) => total + dataset.chunkCount, 0),
  );

  protected readonly connectionSummary = computed(() => {
    if (this.isOnline()) {
      return 'Connected. Answers can use the online model as well as your imported data.';
    }

    if (this.isOfflineByConfiguration()) {
      return 'No online AI provider is configured on the server. This is a normal configuration: your imported data remains fully searchable.';
    }

    return 'No connection. Your imported data remains fully searchable and nothing is queued or lost.';
  });

  protected async refresh(): Promise<void> {
    await this.system.refresh();
  }
}
