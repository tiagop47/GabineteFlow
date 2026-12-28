import { HttpClient, HttpContext, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { PUBLIC_ANONYMOUS } from '../../core/auth';
import { OnlineBookingApi, OnlineBookingReceipt } from './online-booking-api';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import { clearAllBookingDrafts, setUnresolvedBookingSubmission } from './public-booking-draft';

export interface BookingSessionContact {
  name: string | null;
  phone: string | null;
  email: string | null;
}

export type BookingSessionState =
  'unknown' | 'checking' | 'authenticated' | 'anonymous' | 'transient';

export class BookingSessionTransientError extends Error {
  constructor() {
    super('Transient portal session failure');
  }
}

export class BookingSubmissionUnknownError extends Error {
  constructor(cause?: HttpErrorResponse) {
    super('Unknown booking submission result', { cause });
  }
}

interface PortalSessionResponse {
  token: string;
  contact?: BookingSessionContact | null;
}

export type BookingRequestBody = Parameters<OnlineBookingApi['request']>[1];

function isBookingReceipt(value: OnlineBookingReceipt | null): value is OnlineBookingReceipt {
  if (!value) return false;
  const { reference, serviceName, practitionerName, startsAt, endsAt } = value;
  return (
    [reference, serviceName, practitionerName].every(
      (field) => typeof field === 'string' && field.trim() !== '',
    ) &&
    typeof startsAt === 'string' &&
    typeof endsAt === 'string' &&
    Date.parse(startsAt) < Date.parse(endsAt)
  );
}

@Injectable()
export class PublicBookingSession {
  private readonly portalHttp = inject(HttpClient);
  private readonly portalSync = inject(PatientPortalSessionSync);
  private readonly destroy = inject(DestroyRef);
  private revision = 0;
  private requestKey = crypto.randomUUID();
  private requestBody = '';

  private anonymousContext(): HttpContext {
    return new HttpContext().set(PUBLIC_ANONYMOUS, true);
  }

  readonly token = signal<string | null>(null);
  readonly contact = signal<BookingSessionContact | null>(null);
  readonly state = signal<BookingSessionState>('unknown');
  readonly loggingOut = signal(false);
  readonly authGateError = signal<string | null>(null);

  clear(state: 'anonymous' | 'unknown'): void {
    this.revision++;
    this.requestKey = crypto.randomUUID();
    this.requestBody = '';
    this.token.set(null);
    this.contact.set(null);
    this.state.set(state);
    this.authGateError.set(null);
  }

  prepareRequestKey(body: BookingRequestBody): string {
    // Preserve the key after an uncertain network response. Only a changed payload starts another attempt.
    const signature = JSON.stringify(body);
    if (this.requestBody && signature !== this.requestBody) {
      this.requestKey = crypto.randomUUID();
    }
    this.requestBody = signature;
    return this.requestKey;
  }

  isCurrentRequest(requestKey: string): boolean {
    return this.requestKey === requestKey;
  }

  async refresh(slug: string, force = false): Promise<'authenticated' | 'anonymous' | 'transient'> {
    const cached = this.cachedStatus(force);
    if (cached) return cached;
    const revision = ++this.revision;
    this.state.set('checking');
    this.authGateError.set(null);
    try {
      const response = await firstValueFrom(
        this.portalHttp
          .get<PortalSessionResponse>(this.sessionEndpoint(slug), {
            context: this.anonymousContext(),
          })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.isStale(revision)) return 'transient';
      return this.applySessionResponse(response);
    } catch (error) {
      if (this.isStale(revision)) return 'transient';
      return this.handleRefreshError(error);
    }
  }

  async submitRequest(
    slug: string,
    body: BookingRequestBody,
    requestKey: string,
    verifiedEmail: string | null,
  ): Promise<OnlineBookingReceipt> {
    const token = await this.confirmSessionForSubmit(slug, requestKey, verifiedEmail);
    try {
      return await this.postBookingRequest(slug, body, token, requestKey);
    } catch (error) {
      if (this.isRetryableAuthError(error, requestKey)) {
        // Both responses reject the request before processing it.
        const refreshedToken = await this.confirmSessionForSubmit(slug, requestKey, verifiedEmail);
        return this.postBookingRequest(slug, body, refreshedToken, requestKey);
      }
      throw error;
    }
  }

  async logout(): Promise<'logged-out' | 'failed' | 'ignored' | 'stale'> {
    const token = this.token();
    if (!token || this.loggingOut()) return 'ignored';
    const revision = this.revision;
    this.loggingOut.set(true);
    try {
      await firstValueFrom(
        this.portalHttp
          .post<void>('/api/patient-portal/session/logout', null, {
            headers: { 'X-CSRF-TOKEN': token },
            context: this.anonymousContext(),
          })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
    } catch (error) {
      if (!(error instanceof HttpErrorResponse && error.status === 401)) {
        return this.isStale(revision) ? 'stale' : 'failed';
      }
    } finally {
      this.loggingOut.set(false);
    }
    clearAllBookingDrafts();
    this.portalSync.broadcastLogout();
    return this.isStale(revision) ? 'stale' : 'logged-out';
  }

  private sessionEndpoint(slug: string): string {
    return `/api/patient-portal/session/${encodeURIComponent(slug)}`;
  }

  private cachedStatus(force: boolean): 'authenticated' | 'anonymous' | null {
    if (force) return null;
    if (this.state() === 'authenticated' && this.token()) return 'authenticated';
    if (this.state() === 'anonymous') return 'anonymous';
    return null;
  }

  private isStale(revision: number): boolean {
    return this.destroy.destroyed || revision !== this.revision;
  }

  private applySessionResponse(
    response: PortalSessionResponse | null | undefined,
  ): 'authenticated' | 'anonymous' {
    const token = response?.token ?? null;
    this.token.set(token);
    this.contact.set(response?.contact ?? null);
    const status = token ? 'authenticated' : 'anonymous';
    this.state.set(status);
    return status;
  }

  private handleRefreshError(error: unknown): 'anonymous' | 'transient' {
    if (error instanceof HttpErrorResponse && error.status === 401) {
      this.token.set(null);
      this.contact.set(null);
      this.state.set('anonymous');
      return 'anonymous';
    }
    this.state.set('transient');
    return 'transient';
  }

  private async confirmSessionForSubmit(
    slug: string,
    requestKey: string,
    verifiedEmail: string | null,
  ): Promise<string> {
    const status = await this.refresh(slug, true);
    if (status === 'transient' || !this.isCurrentRequest(requestKey)) {
      throw new BookingSessionTransientError();
    }
    const token = this.token();
    const currentEmail = this.contact()?.email ?? null;
    if (status !== 'authenticated' || !token || currentEmail !== verifiedEmail) {
      throw new HttpErrorResponse({ status: 401, statusText: 'Unauthorized' });
    }
    return token;
  }

  private async postBookingRequest(
    slug: string,
    body: BookingRequestBody,
    token: string,
    requestKey: string,
  ): Promise<OnlineBookingReceipt> {
    const endpoint = `${this.sessionEndpoint(slug)}/requests`;
    // A navigation can cancel the response after the server has committed the POST.
    setUnresolvedBookingSubmission(slug, true);
    try {
      const receipt = await firstValueFrom(
        this.portalHttp
          .post<OnlineBookingReceipt>(endpoint, body, {
            headers: { 'X-CSRF-TOKEN': token, 'Idempotency-Key': requestKey },
            context: this.anonymousContext(),
          })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!isBookingReceipt(receipt)) throw new BookingSubmissionUnknownError();
      return receipt;
    } catch (error) {
      if (error instanceof HttpErrorResponse) {
        const { status } = error;
        if (status === 0 || status === 408 || status >= 500 || (status >= 200 && status < 300)) {
          throw new BookingSubmissionUnknownError(error);
        }
      }
      throw error;
    }
  }

  private isRetryableAuthError(error: unknown, requestKey: string): boolean {
    if (this.state() !== 'authenticated' || !this.isCurrentRequest(requestKey)) return false;
    if (!(error instanceof HttpErrorResponse)) return false;
    return error.status === 401 || (error.status === 400 && error.error?.code === 'CsrfInvalid');
  }
}
