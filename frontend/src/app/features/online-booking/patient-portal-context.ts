import { DOCUMENT } from '@angular/common';
import { HttpClient, HttpContext, HttpErrorResponse } from '@angular/common/http';
import { computed, DestroyRef, inject, Signal, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { catchError, map, of, switchMap } from 'rxjs';
import { PUBLIC_ANONYMOUS } from '../../core/auth';
import { OnlineBookingApi } from './online-booking-api';
import { PatientPortalSessionSync } from './patient-portal-session-sync';

export interface PortalPublicContext {
  slug: string;
  clinicName: string | null;
  privacyNotice: string | null;
  bookingAvailable: boolean;
  services: { id: string; name: string }[];
  practitioners: { id: string; name: string }[];
  timeZone: string | null;
}

/**
 * Session shell shared by every Área de cliente use case. Created by the container inside its
 * injection context so effects, HTTP and destroy hooks keep the component's lifetime.
 */
export class PortalContext {
  readonly destroy = inject(DestroyRef);
  readonly window = inject(DOCUMENT).defaultView;
  readonly portalSync = inject(PatientPortalSessionSync);
  readonly api = inject(OnlineBookingApi);
  // The portal has its own cookie and antiforgery identity, so requests opt out of staff auth
  // via PUBLIC_ANONYMOUS while retaining the shared read-timeout and update-protection interceptors.
  readonly http = inject(HttpClient);

  anonymousContext(): HttpContext {
    return new HttpContext().set(PUBLIC_ANONYMOUS, true);
  }

  readonly checking = signal(true);
  readonly sessionCheckFailed = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly session = signal<string | null>(null);
  readonly sessionEmail = signal<string | null>(null);

  readonly endpoint = computed(
    () => `/api/patient-portal/session/${encodeURIComponent(this.slug())}`,
  );

  readonly publicContext: Signal<PortalPublicContext | undefined>;
  readonly clinicName = computed(() => {
    const ctx = this.publicContext();
    return ctx && ctx.slug === this.slug() ? ctx.clinicName : null;
  });
  readonly privacyNotice = computed<string | null | undefined>(() => {
    const ctx = this.publicContext();
    return ctx && ctx.slug === this.slug() ? ctx.privacyNotice : undefined;
  });
  readonly bookingAvailable = computed(() => {
    const ctx = this.publicContext();
    return !!ctx && ctx.slug === this.slug() && ctx.bookingAvailable;
  });

  private sessionGeneration = 0;
  private readonly resetters: (() => void)[] = [];

  constructor(readonly slug: Signal<string>) {
    this.publicContext = toSignal(
      toObservable(this.slug).pipe(switchMap((slug) => this.loadPublicContext(slug))),
    );
  }

  get generation(): number {
    return this.sessionGeneration;
  }

  /** Registers state that must be wiped whenever the session ends or changes. */
  onClear(reset: () => void): void {
    this.resetters.push(reset);
  }

  clearSession(): void {
    this.sessionGeneration++;
    this.session.set(null);
    this.sessionEmail.set(null);
    this.checking.set(false);
    this.sessionCheckFailed.set(false);
    this.error.set('');
    for (const reset of this.resetters) reset();
  }

  /** A 401 on an authenticated call: end the session here and in other tabs. */
  expireSession(): void {
    this.clearSession();
    this.portalSync.broadcastLogout();
    this.error.set('A sessão terminou. Peça um novo link de acesso.');
  }

  isCurrentSession(generation: number, slug: string): boolean {
    return !this.destroy.destroyed && generation === this.sessionGeneration && slug === this.slug();
  }

  private loadPublicContext(slug: string) {
    const unavailable = (privacyNotice: string | null): PortalPublicContext => ({
      slug,
      clinicName: null,
      privacyNotice,
      bookingAvailable: false,
      services: [],
      practitioners: [],
      timeZone: null,
    });
    return this.api.page(slug).pipe(
      map(
        ({
          clinicName,
          privacyNotice,
          services,
          practitioners,
          timeZone,
        }): PortalPublicContext => ({
          slug,
          clinicName,
          privacyNotice: privacyNotice ?? null,
          bookingAvailable: true,
          services: services ?? [],
          practitioners: practitioners ?? [],
          timeZone: timeZone ?? null,
        }),
      ),
      catchError((error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 404) {
          return this.api.privacy(slug).pipe(
            map(({ privacyNotice }) => unavailable(privacyNotice ?? null)),
            catchError(() => of(unavailable(null))),
          );
        }
        return of(unavailable(null));
      }),
    );
  }
}
