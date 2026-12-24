import { HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthStore } from './auth.store';

/**
 * Attaches the bearer token and reacts to the session expiring.
 *
 * The header is added only for the application's own API. Adding it unconditionally would send
 * the token to any host a future feature happens to call.
 */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const auth = inject(AuthStore);
  const router = inject(Router);

  const token = auth.accessToken;
  const isApiRequest = request.url.startsWith('/api/');

  const outbound =
    token !== null && isApiRequest
      ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })
      : request;

  return next(outbound).pipe(
    catchError((error: unknown) => {
      // A 401 on a request that carried a token means the session ended while the user was
      // working. Clearing it here - rather than in every component - is what stops the UI from
      // looking signed in while every request fails.
      if (error instanceof HttpErrorResponse && error.status === 401 && token !== null) {
        void auth.signOut();
      } else if (error instanceof HttpErrorResponse && error.status === 401 && isApiRequest) {
        void router.navigate(['/sign-in']);
      }

      return throwError(() => error);
    }),
  );
};
