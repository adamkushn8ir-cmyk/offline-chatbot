import { HttpErrorResponse } from '@angular/common/http';
import { describe, expect, it } from 'vitest';
import { ApiError, toApiError } from './api-error';

describe('toApiError', () => {
  it('reads the code, message and field errors from the server payload', () => {
    const error = toApiError(
      new HttpErrorResponse({
        status: 400,
        error: {
          code: 'VALIDATION_FAILED',
          message: 'One or more fields are invalid.',
          errors: { Password: ['A password must be at least 12 characters.'] },
          traceId: 'trace-1',
        },
      }),
    );

    expect(error.code).toBe('VALIDATION_FAILED');
    expect(error.message).toBe('One or more fields are invalid.');
    expect(error.traceId).toBe('trace-1');
    expect(error.errorsFor('password')).toEqual(['A password must be at least 12 characters.']);
  });

  it('matches field errors regardless of the casing the server used', () => {
    const error = new ApiError('VALIDATION_FAILED', 'Invalid.', 400, { Email: ['Required.'] }, null);

    expect(error.errorsFor('email')).toEqual(['Required.']);
    expect(error.errorsFor('Email')).toEqual(['Required.']);
    expect(error.errorsFor('missing')).toEqual([]);
  });

  it('turns an unreachable server into a message about the connection', () => {
    // Status 0 is what the browser reports when the request never arrived. The user needs to be
    // told the server is unreachable, not shown a blank error.
    const error = toApiError(new HttpErrorResponse({ status: 0, error: new ProgressEvent('error') }));

    expect(error.isNetworkFailure).toBe(true);
    expect(error.message).toContain('Cannot reach the server');
  });

  it('never surfaces a server error body that is not the documented shape', () => {
    // A reverse proxy can return an HTML error page. Rendering it would be meaningless at best
    // and could disclose infrastructure detail at worst.
    const error = toApiError(
      new HttpErrorResponse({
        status: 502,
        error: '<html><body>Gateway error at 10.0.0.5:5000</body></html>',
      }),
    );

    expect(error.message).not.toContain('10.0.0.5');
    expect(error.message).toBe('The server ran into a problem. Please try again.');
  });

  it('recognises an expired session', () => {
    const error = toApiError(
      new HttpErrorResponse({
        status: 401,
        error: { code: 'UNAUTHENTICATED', message: 'You must sign in.', errors: null, traceId: 't' },
      }),
    );

    expect(error.isUnauthenticated).toBe(true);
  });

  it('describes rate limiting in terms the user can act on', () => {
    const error = toApiError(new HttpErrorResponse({ status: 429 }));

    expect(error.code).toBe('RATE_LIMITED');
    expect(error.message).toContain('wait a moment');
  });

  it('passes an ApiError through unchanged', () => {
    const original = new ApiError('CUSTOM', 'Custom message.', 418, null, null);

    expect(toApiError(original)).toBe(original);
  });
});
