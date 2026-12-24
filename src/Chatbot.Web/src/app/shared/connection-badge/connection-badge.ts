import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { SystemStore } from '../../core/system/system.store';

/**
 * The online/offline indicator.
 *
 * Offline is styled as a neutral state, not a warning: this application is designed to work
 * without a connection, and colouring it red would tell the user something is broken when
 * nothing is.
 */
@Component({
  selector: 'app-connection-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="badge" [class.badge--online]="isOnline()" [title]="detail()">
      <span class="badge__dot" aria-hidden="true"></span>
      {{ label() }}
    </span>
  `,
  styles: `
    .badge {
      display: inline-flex;
      align-items: center;
      gap: 0.4rem;
      padding: 0.2rem 0.6rem;
      border: 1px solid var(--border-subtle);
      border-radius: 999px;
      background: var(--surface-sunken);
      color: var(--text-secondary);
      font-size: 0.8rem;
      font-weight: 600;
      white-space: nowrap;
    }

    .badge--online {
      background: var(--positive-soft);
      border-color: color-mix(in srgb, var(--positive) 35%, transparent);
      color: var(--positive);
    }

    .badge__dot {
      width: 7px;
      height: 7px;
      border-radius: 50%;
      background: currentcolor;
    }
  `,
})
export class ConnectionBadge {
  private readonly system = inject(SystemStore);

  protected readonly isOnline = this.system.isOnline;

  protected readonly label = computed(() => (this.isOnline() ? 'Online' : 'Offline'));

  /**
   * Says why the application is offline, because the two reasons call for different responses:
   * a missing connection is temporary, a missing provider is a configuration decision.
   */
  protected readonly detail = computed(() => {
    if (this.isOnline()) {
      return 'Connected. Answers can use the online model as well as your imported data.';
    }

    if (this.system.isOfflineByConfiguration()) {
      return 'No online AI provider is configured. Your imported data is still fully searchable.';
    }

    return 'No connection. Your imported data is still fully searchable.';
  });
}
