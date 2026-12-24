import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { ApiClient } from '../api/api-client';
import type { SystemStatus } from '../api/api.models';

/** How often the server is asked about connectivity while the tab is visible. */
const POLL_INTERVAL_MS = 20_000;

/** Limits used before the first status response arrives; the server remains the authority. */
const FALLBACK_STATUS: SystemStatus = {
  isOnline: false,
  internetReachable: false,
  supportedFileExtensions: ['.csv', '.docx', '.json', '.md', '.pdf', '.txt', '.xlsx'],
  maxUploadSizeInBytes: 25 * 1024 * 1024,
  maxMessageLength: 8000,
};

/**
 * Tracks whether the application is online, and the limits the UI should respect.
 *
 * Two independent signals are combined. The browser's own `navigator.onLine` changes instantly
 * when a cable is pulled but says nothing about whether the AI provider is reachable; the server
 * knows the latter but only when asked. So the browser's events drive an immediate refresh, and
 * a poll covers the cases the browser cannot see - an expired key, a provider outage, a captive
 * portal that keeps the interface "up".
 *
 * Offline is a state, never an error. Nothing here surfaces a failure to the user
 *.
 */
@Injectable({ providedIn: 'root' })
export class SystemStore {
  private readonly api = inject(ApiClient);

  private readonly statusSignal = signal<SystemStatus>(FALLBACK_STATUS);
  private readonly browserOnlineSignal = signal(navigator.onLine);
  private readonly loadedSignal = signal(false);

  private timer: ReturnType<typeof setInterval> | null = null;

  /** Server-reported limits and connectivity. */
  readonly status = this.statusSignal.asReadonly();

  /** True once a real status has been received, so the UI can avoid asserting anything early. */
  readonly loaded = this.loadedSignal.asReadonly();

  /**
   * Whether the online path is usable.
   *
   * The browser's offline state is authoritative in the negative direction: if the machine has no
   * network, no cached server answer can make the application online.
   */
  readonly isOnline = computed(() => this.browserOnlineSignal() && this.statusSignal().isOnline);

  /**
   * True when the machine has a network but the online provider is unavailable - typically
   * because none is configured. The UI wording differs from "no connection".
   */
  readonly isOfflineByConfiguration = computed(
    () => this.browserOnlineSignal() && this.statusSignal().internetReachable && !this.statusSignal().isOnline,
  );

  readonly maxMessageLength = computed(() => this.statusSignal().maxMessageLength);

  readonly maxUploadSizeInBytes = computed(() => this.statusSignal().maxUploadSizeInBytes);

  readonly supportedFileExtensions = computed(() => this.statusSignal().supportedFileExtensions);

  constructor() {
    const destroyRef = inject(DestroyRef);

    const onBrowserOnline = (): void => {
      this.browserOnlineSignal.set(true);
      void this.refresh();
    };

    const onBrowserOffline = (): void => {
      this.browserOnlineSignal.set(false);
    };

    // A tab that has been in the background for hours holds a stale answer; checking on return
    // is cheaper and more accurate than polling faster.
    const onVisibilityChange = (): void => {
      if (document.visibilityState === 'visible') {
        void this.refresh();
      }
    };

    window.addEventListener('online', onBrowserOnline);
    window.addEventListener('offline', onBrowserOffline);
    document.addEventListener('visibilitychange', onVisibilityChange);

    destroyRef.onDestroy(() => {
      window.removeEventListener('online', onBrowserOnline);
      window.removeEventListener('offline', onBrowserOffline);
      document.removeEventListener('visibilitychange', onVisibilityChange);
      this.stopPolling();
    });
  }

  /** Starts polling. Called once the user is signed in, because the endpoint requires a session. */
  startPolling(): void {
    if (this.timer !== null) {
      return;
    }

    void this.refresh();
    this.timer = setInterval(() => {
      if (document.visibilityState === 'visible') {
        void this.refresh();
      }
    }, POLL_INTERVAL_MS);
  }

  stopPolling(): void {
    if (this.timer !== null) {
      clearInterval(this.timer);
      this.timer = null;
    }
  }

  /** Asks the server for the current status. Failure leaves the previous answer in place. */
  async refresh(): Promise<void> {
    try {
      this.statusSignal.set(await this.api.systemStatus());
      this.loadedSignal.set(true);
    } catch {
      // Unreachable server means offline, which is exactly what the UI should already show.
      // Overwriting the known limits with defaults would be worse than keeping the last answer.
      this.statusSignal.update((current) => ({ ...current, isOnline: false, internetReachable: false }));
    }
  }
}
