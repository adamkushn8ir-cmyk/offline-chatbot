import { inject } from '@angular/core';
import { Router, type CanActivateFn } from '@angular/router';
import { AuthStore } from './auth.store';

/**
 * Blocks the application shell until a session exists.
 *
 * On a cold load with a stored token, the guard waits for `restore()` rather than redirecting
 * immediately - otherwise refreshing the page would bounce a signed-in user to the sign-in form.
 *
 * This is a routing convenience, not a security boundary. The server authorises every request on
 * its own; nothing here decides what data the user can reach.
 */
export const authGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthStore);
  const router = inject(Router);

  if (!auth.isAuthenticated() && auth.hasStoredToken()) {
    await auth.restore();
  }

  if (auth.isAuthenticated()) {
    return true;
  }

  // The attempted URL is preserved so signing in returns the user to where they were going.
  return router.createUrlTree(['/sign-in'], { queryParams: { returnUrl: state.url } });
};

/** Keeps a signed-in user away from the sign-in page. */
export const anonymousOnlyGuard: CanActivateFn = async () => {
  const auth = inject(AuthStore);
  const router = inject(Router);

  if (!auth.isAuthenticated() && auth.hasStoredToken()) {
    await auth.restore();
  }

  return auth.isAuthenticated() ? router.createUrlTree(['/chat']) : true;
};
