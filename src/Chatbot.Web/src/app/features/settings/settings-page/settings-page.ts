import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { AuthStore } from '../../../core/auth/auth.store';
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

  protected readonly user = this.auth.user;
  protected readonly isOnline = this.system.isOnline;
  protected readonly isOfflineByConfiguration = this.system.isOfflineByConfiguration;
  protected readonly supportedExtensions = this.system.supportedFileExtensions;

  protected readonly maxUploadSizeLabel = computed(() => {
    const megabytes = this.system.maxUploadSizeInBytes() / (1024 * 1024);

    return `${megabytes.toFixed(megabytes < 10 ? 1 : 0)} MB`;
  });

  protected readonly maxMessageLength = this.system.maxMessageLength;

  protected readonly connectionSummary = computed(() => {
    if (this.isOnline()) {
      return 'Online. The parts of your files that match a question are sent to the AI provider.';
    }

    if (this.isOfflineByConfiguration()) {
      return 'Offline. No AI provider set up.';
    }

    return 'Offline. No connection.';
  });

  protected async refresh(): Promise<void> {
    await this.system.refresh();
  }
}
