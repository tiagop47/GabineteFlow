import {
  HttpContext,
  HttpContextToken,
  HttpErrorResponse,
  HttpInterceptorFn,
} from '@angular/common/http';
import { InjectionToken, inject } from '@angular/core';
import { TimeoutError, catchError, throwError, timeout } from 'rxjs';

export const DEFAULT_HTTP_READ_TIMEOUT_MS = 20_000;

export const HTTP_READ_TIMEOUT_MS = new InjectionToken<number>('HTTP_READ_TIMEOUT_MS', {
  providedIn: 'root',
  factory: () => DEFAULT_HTTP_READ_TIMEOUT_MS,
});

/** Opts a long-running read request out of the global read timeout. */
export const SKIP_HTTP_READ_TIMEOUT = new HttpContextToken(() => false);

export function longReadContext(): HttpContext {
  return new HttpContext().set(SKIP_HTTP_READ_TIMEOUT, true);
}

/**
 * Bounds read-only HTTP requests (GET/HEAD) so hung connections recover with a retryable error.
 * Never applies to mutations (POST/PUT/PATCH/DELETE), where an unknown outcome must not trigger
 * blind retries, nor to binary downloads (`blob`/`arraybuffer`) or progress-tracked transfers.
 */
export const httpReadTimeoutInterceptor: HttpInterceptorFn = (request, next) => {
  if (
    (request.method !== 'GET' && request.method !== 'HEAD') ||
    request.context.get(SKIP_HTTP_READ_TIMEOUT) ||
    request.responseType === 'blob' ||
    request.responseType === 'arraybuffer' ||
    request.reportProgress
  ) {
    return next(request);
  }
  const limitMs = inject(HTTP_READ_TIMEOUT_MS);
  return next(request).pipe(
    // Use `each` (via numeric timeout) because Angular HttpClient emits HttpEventType.Sent
    // synchronously on subscribe; `first` alone would disarm before the server responds.
    timeout(limitMs),
    catchError((error: unknown) => {
      if (error instanceof TimeoutError) {
        return throwError(
          () =>
            new HttpErrorResponse({
              status: 408,
              statusText: 'Request Timeout',
              url: request.urlWithParams,
              error: { code: 'RequestTimeout' },
            }),
        );
      }
      return throwError(() => error);
    }),
  );
};
