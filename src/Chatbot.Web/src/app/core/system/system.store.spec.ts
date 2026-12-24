import { TestBed } from '@angular/core/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClient } from '../api/api-client';
import type { SystemStatus } from '../api/api.models';
import { SystemStore } from './system.store';

function status(overrides: Partial<SystemStatus> = {}): SystemStatus {
  return {
    isOnline: true,
    internetReachable: true,
    supportedFileExtensions: ['.csv', '.pdf'],
    maxUploadSizeInBytes: 26_214_400,
    maxMessageLength: 8000,
    ...overrides,
  };
}

describe('SystemStore', () => {
  let api: { systemStatus: ReturnType<typeof vi.fn> };
  let onlineGetter: ReturnType<typeof vi.spyOn>;
  let browserOnline = true;

  beforeEach(() => {
    browserOnline = true;
    onlineGetter = vi.spyOn(navigator, 'onLine', 'get').mockImplementation(() => browserOnline);

    api = { systemStatus: vi.fn().mockResolvedValue(status()) };

    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        SystemStore,
        { provide: ApiClient, useValue: api },
      ],
    });
  });

  afterEach(() => {
    onlineGetter.mockRestore();
  });

  it('reports online when both the browser and the server agree', async () => {
    const store = TestBed.inject(SystemStore);
    await store.refresh();

    expect(store.isOnline()).toBe(true);
    expect(store.loaded()).toBe(true);
  });

  it('treats the browser being offline as decisive', async () => {
    const store = TestBed.inject(SystemStore);
    await store.refresh();

    // The server's last answer said online, but this machine has no network. No cached answer
    // can override that.
    browserOnline = false;
    window.dispatchEvent(new Event('offline'));

    expect(store.isOnline()).toBe(false);
  });

  it('distinguishes "no provider configured" from "no connection"', async () => {
    api.systemStatus.mockResolvedValue(status({ isOnline: false, internetReachable: true }));

    const store = TestBed.inject(SystemStore);
    await store.refresh();

    expect(store.isOnline()).toBe(false);

    // The network is fine; the deployment simply has no online provider. The UI wording differs,
    // and neither state is an error.
    expect(store.isOfflineByConfiguration()).toBe(true);
  });

  it('keeps the known limits when the status request fails', async () => {
    const store = TestBed.inject(SystemStore);
    await store.refresh();

    const knownLimit = store.maxUploadSizeInBytes();
    expect(knownLimit).toBe(26_214_400);

    api.systemStatus.mockRejectedValue(new Error('unreachable'));
    await store.refresh();

    // Falling back to defaults here would silently change the limits the UI enforces.
    expect(store.maxUploadSizeInBytes()).toBe(knownLimit);
    expect(store.isOnline()).toBe(false);
  });

  it('does not throw when the server is unreachable on the very first call', async () => {
    api.systemStatus.mockRejectedValue(new Error('unreachable'));

    const store = TestBed.inject(SystemStore);
    await expect(store.refresh()).resolves.toBeUndefined();

    expect(store.isOnline()).toBe(false);
    expect(store.maxMessageLength()).toBeGreaterThan(0);
  });

  it('refreshes as soon as the browser regains a connection', async () => {
    const store = TestBed.inject(SystemStore);
    await store.refresh();

    api.systemStatus.mockClear();
    window.dispatchEvent(new Event('online'));

    expect(api.systemStatus).toHaveBeenCalledTimes(1);
    expect(store.isOnline()).toBe(true);
  });
});
