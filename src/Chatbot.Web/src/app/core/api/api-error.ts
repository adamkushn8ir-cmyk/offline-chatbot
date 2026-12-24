import { HttpErrorResponse } from '@angular/common/http';
import type { ApiErrorResponse } from './api.models';

/**
 * A failed request, normalised into something a component can render without inspecting HTTP.
 *
 * Every error path in the UI ends here. Components read `message` and, where they show a form,
 * `fieldErrors`; nothing branches on a status code directly.
 */
export class ApiError extends Error {
  constructor(
    readonly code: string,
    message: string,
    readonly status: number,
    readonly fieldErrors: Readonly<Record<string, readonly string[]>> | null,
    readonly traceId: string | null,
  ) {
    super(message);
    this.name = 'ApiError';
  }

  /** True when the request failed because the browser could not reach the server at all. */
  get isNetworkFailure(): boolean {
    return this.status === 0;
  }

  /** True when the session is missing or expired and the user has to sign in again. */
  get isUnauthenticated(): boolean {
    return this.status === 401;
  }

  /** Messages for one form field, in the order the server reported them. */
  errorsFor(field: string): readonly string[] {
    if (this.fieldErrors === null) {
      return [];
    }

    // The server capitalises property names; forms use camelCase. Both are checked so a caller
    // does not have to know which convention produced the failure.
    const capitalised = field.charAt(0).toUpperCase() + field.slice(1);

    return this.fieldErrors[field] ?? this.fieldErrors[capitalised] ?? [];
  }
}

/** Recognises the server's error body without trusting that a response has one. */
function isApiErrorResponse(value: unknown): value is ApiErrorResponse {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Partial<ApiErrorResponse>;

  return typeof candidate.code === 'string' && typeof candidate.message === 'string';
}

/**
 * Converts anything Angular's HTTP client can throw into an {@link ApiError}.
 *
 * A response that is not the documented error shape - a proxy error page, a gateway timeout,
 * a dropped connection - still has to produce something the UI can show, so each of those gets
 * a message written for a person rather than the raw status text.
 */
export function toApiError(error: unknown): ApiError {
  if (error instanceof ApiError) {
    return error;
  }

  if (!(error instanceof HttpErrorResponse)) {
    return new ApiError('UNEXPECTED_ERROR', 'Something went wrong. Please try again.', 0, null, null);
  }

  if (isApiErrorResponse(error.error)) {
    return new ApiError(
      error.error.code,
      error.error.message,
      error.status,
      error.error.errors,
      error.error.traceId,
    );
  }

  if (error.status === 0) {
    return new ApiError(
      'NETWORK_UNAVAILABLE',
      'Cannot reach the server. Check that it is running, then try again.',
      0,
      null,
      null,
    );
  }

  if (error.status === 429) {
    return new ApiError(
      'RATE_LIMITED',
      'Too many requests. Please wait a moment and try again.',
      429,
      null,
      null,
    );
  }

  if (error.status >= 500) {
    return new ApiError(
      'UNEXPECTED_ERROR',
      'The server ran into a problem. Please try again.',
      error.status,
      null,
      null,
    );
  }

  return new ApiError(
    'UNEXPECTED_ERROR',
    'Something went wrong. Please try again.',
    error.status,
    null,
    null,
  );
}
