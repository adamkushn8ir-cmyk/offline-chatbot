import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { ApiClient } from '../api/api-client';
import { ApiError } from '../api/api-error';
import type { CurrentUser, LoginRequest, RegisterRequest } from '../api/api.models';

/** Storage keys. Named so they are recognisable in developer tools rather than opaque. */
const TOKEN_KEY = 'chatbot.accessToken';
const EXPIRY_KEY = 'chatbot.accessTokenExpiresAt';

/**
 * Holds the session.
 *
 * The token lives in `localStorage` so a reload does not sign the user out. That is a deliberate
 * trade-off: it survives a refresh but is readable by any script running on the origin. It is
 * acceptable here because this application serves no third-party script and sets a strict CORS
 * policy - and the token carries only an identity, never authorisation, so a stale one cannot
 * widen access.
 *
 * The token is never logged, and only ever leaves this class through the HTTP interceptor.
 */
@Injectable({ providedIn: 'root' })
export class AuthStore {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);

  private readonly userSignal = signal<CurrentUser | null>(null);
  private readonly tokenSignal = signal<string | null>(readStoredToken());
  private readonly restoringSignal = signal(false);

  /** The signed-in user, or null. */
  readonly user = this.userSignal.asReadonly();

  /** True while a stored token is being exchanged for the user it belongs to. */
  readonly restoring = this.restoringSignal.asReadonly();

  readonly isAuthenticated = computed(() => this.userSignal() !== null);

  /** Read by the HTTP interceptor. Not exposed as a signal to discourage other readers. */
  get accessToken(): string | null {
    return this.tokenSignal();
  }

  /** True when a token is stored, whether or not it has been validated yet. */
  hasStoredToken(): boolean {
    return this.tokenSignal() !== null;
  }

  async register(request: RegisterRequest): Promise<void> {
    const result = await this.api.register(request);
    this.acceptSession(result.accessToken, result.expiresAt, {
      userId: result.userId,
      email: result.email,
      displayName: result.displayName,
    });
  }

  async login(request: LoginRequest): Promise<void> {
    const result = await this.api.login(request);
    this.acceptSession(result.accessToken, result.expiresAt, {
      userId: result.userId,
      email: result.email,
      displayName: result.displayName,
    });
  }

  /**
   * Re-establishes the session from a stored token on application start.
   *
   * The token is validated by asking the server who it belongs to rather than by decoding it
   * here. A client-side expiry check would be advisory at best, and decoding a token to trust
   * its contents is how clients end up believing claims nobody verified.
   */
  async restore(): Promise<void> {
    if (this.tokenSignal() === null || this.userSignal() !== null) {
      return;
    }

    this.restoringSignal.set(true);

    try {
      this.userSignal.set(await this.api.currentUser());
    } catch (error) {
      // An expired or tampered token is the expected failure here, and the correct response is
      // to discard it silently. Anything else - the server being down, for instance - should
      // not destroy a session that may still be valid.
      if (error instanceof ApiError && error.isUnauthenticated) {
        this.clearSession();
      }
    } finally {
      this.restoringSignal.set(false);
    }
  }

  /** Signs the user out locally and returns to the sign-in page. */
  async signOut(): Promise<void> {
    this.clearSession();
    await this.router.navigate(['/sign-in']);
  }

  private acceptSession(token: string, expiresAt: string, user: CurrentUser): void {
    this.tokenSignal.set(token);
    this.userSignal.set(user);

    try {
      localStorage.setItem(TOKEN_KEY, token);
      localStorage.setItem(EXPIRY_KEY, expiresAt);
    } catch {
      // Private browsing modes can refuse to write. The session still works for this tab;
      // it simply will not survive a reload.
    }
  }

  private clearSession(): void {
    this.tokenSignal.set(null);
    this.userSignal.set(null);

    try {
      localStorage.removeItem(TOKEN_KEY);
      localStorage.removeItem(EXPIRY_KEY);
    } catch {
      // Nothing useful to do: the in-memory session is already gone.
    }
  }
}

/**
 * Reads a stored token, discarding one that has already expired.
 *
 * The expiry check saves a guaranteed-to-fail request on start-up. It is not a security control:
 * the server validates the token's signature and lifetime on every request regardless.
 */
function readStoredToken(): string | null {
  try {
    const token = localStorage.getItem(TOKEN_KEY);
    if (token === null) {
      return null;
    }

    const expiresAt = localStorage.getItem(EXPIRY_KEY);
    if (expiresAt !== null && Date.parse(expiresAt) <= Date.now()) {
      localStorage.removeItem(TOKEN_KEY);
      localStorage.removeItem(EXPIRY_KEY);
      return null;
    }

    return token;
  } catch {
    return null;
  }
}
