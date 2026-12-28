import { DestroyRef, Injectable, inject } from '@angular/core';
import { Session } from '../../core/auth';

export interface SigningHandoffPayload {
  requestId: string;
  accessSecret: string;
  returnUrl: string | null;
}

/**
 * Keeps the one-time signing secret strictly in memory between creating the request on the patient
 * record and opening the isolated /assinar session on the same tablet. Never touches storage or URLs.
 */
@Injectable({ providedIn: 'root' })
export class SigningHandoff {
  private pending: { requestId: string; accessSecret: string } | null = null;
  private returnUrlValue: string | null = null;

  constructor() {
    const unsubscribe = inject(Session).onContextCleared(() => this.clearAll());
    inject(DestroyRef).onDestroy(unsubscribe);
  }

  stage(payload: SigningHandoffPayload): void {
    this.pending = {
      requestId: payload.requestId,
      accessSecret: payload.accessSecret,
    };
    this.returnUrlValue = payload.returnUrl;
  }

  /** Consumes and immediately clears the one-time secret from memory. */
  consume(): { requestId: string; accessSecret: string } | null {
    const current = this.pending;
    this.pending = null;
    return current;
  }

  returnUrl(): string | null {
    return this.returnUrlValue;
  }

  clearAll(): void {
    this.pending = null;
    this.returnUrlValue = null;
  }
}
