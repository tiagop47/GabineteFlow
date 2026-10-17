import { computed, inject, Injectable, signal } from '@angular/core';
import {
  HttpBackend,
  HttpClient,
  HttpContext,
  HttpContextToken,
  HttpErrorResponse,
  HttpInterceptorFn,
} from '@angular/common/http';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, switchMap, throwError } from 'rxjs';
import { User } from './models';

const QUIET_AUTH = new HttpContextToken(() => false);
const selectionStorageKey = 'gabineteflow.establishment';
function storedEstablishment(): string | null {
  try {
    return sessionStorage.getItem(selectionStorageKey);
  } catch {
    return null;
  }
}
function needsSelection(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    [
      'EstablishmentSelectionRequired',
      'EstablishmentAccessDenied',
      'SubscriptionRestricted',
      'ModuleNotLicensed',
    ].includes(error.error?.code)
  );
}
export interface EstablishmentChoice {
  id: string;
  organizationId: string;
  organizationName: string;
  name: string;
}
@Injectable({ providedIn: 'root' })
export class Session {
  readonly user = signal<User | null>(null);
  readonly establishmentId = signal<string | null>(storedEstablishment());
  readonly selectionRequired = signal(false);
  selectEstablishment(id: string | null): void {
    this.establishmentId.set(id);
    try {
      if (id) sessionStorage.setItem(selectionStorageKey, id);
      else sessionStorage.removeItem(selectionStorageKey);
    } catch {
      /* Selection still works when browser storage is unavailable. */
    }
  }
  readonly isAdmin = computed(() => this.user()?.roles.includes('Admin') ?? false);
  readonly timeZone = computed(() => this.user()?.timeZone ?? 'Europe/Lisbon');
}
@Injectable({ providedIn: 'root' })
export class Auth {
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  async restore(): Promise<boolean> {
    if (this.session.user()) return true;
    try {
      this.session.user.set(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', { context: new HttpContext().set(QUIET_AUTH, true) }),
        ),
      );
      return true;
    } catch (error) {
      this.session.user.set(null);
      this.session.selectionRequired.set(needsSelection(error));
      return false;
    }
  }
  async login(username: string, password: string): Promise<void> {
    this.clearContext();
    await firstValueFrom(
      this.http.post(
        '/api/auth/login',
        { username, password },
        { context: new HttpContext().set(QUIET_AUTH, true) },
      ),
    );
    try {
      this.session.user.set(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', {
            context: new HttpContext().set(QUIET_AUTH, true),
          }),
        ),
      );
    } catch (error) {
      if (!needsSelection(error)) throw error;
      this.session.selectionRequired.set(true);
    }
  }
  clearContext(): void {
    this.session.user.set(null);
    this.session.selectEstablishment(null);
    this.session.selectionRequired.set(false);
  }
  async establishments(): Promise<EstablishmentChoice[]> {
    return firstValueFrom(this.http.get<EstablishmentChoice[]>('/api/auth/establishments'));
  }
  async selectEstablishment(id: string): Promise<void> {
    this.session.user.set(null);
    this.session.selectEstablishment(id);
    try {
      this.session.user.set(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', {
            context: new HttpContext().set(QUIET_AUTH, true),
          }),
        ),
      );
      this.session.selectionRequired.set(false);
    } catch (error) {
      this.session.selectEstablishment(null);
      throw error;
    }
  }
  async logout(): Promise<void> {
    await firstValueFrom(this.http.post('/api/auth/logout', null));
    this.clearContext();
  }
}
export const apiInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/')) return next(request);
  const direct = new HttpClient(inject(HttpBackend));
  const session = inject(Session);
  const router = inject(Router);
  const establishment = session.establishmentId();
  const discoveryRoute = [
    '/api/auth/login',
    '/api/auth/logout',
    '/api/auth/csrf',
    '/api/auth/establishments',
  ].includes(request.url);
  const secured = request.clone({
    withCredentials: true,
    ...(establishment && !discoveryRoute
      ? { setHeaders: { 'X-Establishment-Id': establishment } }
      : {}),
  });
  // Get a fresh identity-bound token for every mutation. Never blindly retry a write.
  const response = ['GET', 'HEAD', 'OPTIONS'].includes(request.method)
    ? next(secured)
    : direct
        .get<{ token: string }>('/api/auth/csrf', { withCredentials: true })
        .pipe(
          switchMap(({ token }) => next(secured.clone({ setHeaders: { 'X-CSRF-TOKEN': token } }))),
        );
  return response.pipe(
    catchError((error: unknown) => {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 401 &&
        !request.context.get(QUIET_AUTH)
      ) {
        session.user.set(null);
        session.selectEstablishment(null);
        session.selectionRequired.set(false);
        void router.navigate(['/entrar'], { queryParams: { returnUrl: router.url } });
      }
      if (needsSelection(error) && !request.context.get(QUIET_AUTH)) {
        session.user.set(null);
        session.selectionRequired.set(true);
        void router.navigate(['/estabelecimentos']);
      }
      return throwError(() => error);
    }),
  );
};
export const authenticated: CanActivateFn = async (_route, state) => {
  const auth = inject(Auth);
  const router = inject(Router);
  const session = inject(Session);
  return (
    (await auth.restore()) ||
    router.createUrlTree([session.selectionRequired() ? '/estabelecimentos' : '/entrar'], {
      queryParams: { returnUrl: state.url },
    })
  );
};
export const administrator: CanActivateFn = () =>
  inject(Session).isAdmin() || inject(Router).createUrlTree(['/hoje']);
