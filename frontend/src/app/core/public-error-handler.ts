import { HttpErrorResponse } from '@angular/common/http';
import { ErrorHandler, Injectable, inject, signal } from '@angular/core';
import { isPublicPageRoute } from './public-route';
import { isTechnicalId } from './technical-ids';

let errorIdCounter = 0;

function createErrorId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  if (typeof crypto !== 'undefined' && typeof crypto.getRandomValues === 'function') {
    const bytes = new Uint8Array(8);
    crypto.getRandomValues(bytes);
    const suffix = Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
    return `err-${Date.now().toString(36)}-${suffix}`;
  }
  errorIdCounter += 1;
  return `err-${Date.now().toString(36)}-${errorIdCounter.toString(36)}`;
}

function extractTechnicalMetadata(error: unknown): { status?: number; traceId?: string } {
  if (!(error instanceof HttpErrorResponse)) return {};
  const body = error.error as { traceId?: unknown } | null | undefined;
  const traceId = [error.headers?.get('X-Correlation-Id'), body?.traceId].find(isTechnicalId);
  return {
    ...(typeof error.status === 'number' ? { status: error.status } : {}),
    ...(traceId ? { traceId } : {}),
  };
}

@Injectable({ providedIn: 'root' })
export class PublicCrashState {
  readonly crashed = signal(false);

  markCrashed(): void {
    this.crashed.set(true);
  }

  reset(): void {
    this.crashed.set(false);
  }
}

@Injectable({ providedIn: 'root' })
export class InternalCrashState {
  readonly crashed = signal(false);
  readonly reference = signal<string | null>(null);

  markCrashed(reference?: string): string {
    const existing = this.reference();
    if (this.crashed() && existing) return existing;
    const id = reference ?? createErrorId();
    this.reference.set(id);
    this.crashed.set(true);
    return id;
  }
}

@Injectable()
export class PublicErrorHandler implements ErrorHandler {
  private readonly crash = inject(PublicCrashState);
  private readonly internalCrash = inject(InternalCrashState);

  handleError(error: unknown): void {
    const path = typeof window !== 'undefined' ? window.location.pathname : '';
    if (isPublicPageRoute(path)) {
      this.crash.markCrashed();
      // Never expose stack traces or technical text on public pages.
      console.error('Public page error');
      return;
    }
    const meta = extractTechnicalMetadata(error);
    const errorId = this.internalCrash.markCrashed(meta.traceId);
    // Log technical identifiers only: never log error messages, stacks, causes or HTTP bodies.
    console.error('Internal application error', {
      errorId,
      ...(meta.status !== undefined ? { status: meta.status } : {}),
      ...(meta.traceId ? { traceId: meta.traceId } : {}),
    });
  }
}
