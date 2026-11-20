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
export const PUBLIC_ANONYMOUS = new HttpContextToken(() => false);
const selectionStorageKey = 'gabineteflow.establishment';
const defaultStorageKey = 'gabineteflow.default_establishment';
function storedEstablishment(): string | null {
  try {
    return sessionStorage.getItem(selectionStorageKey) || localStorage.getItem(defaultStorageKey);
  } catch {
    return null;
  }
}
function storedDefaultEstablishment(): string | null {
  try {
    return localStorage.getItem(defaultStorageKey);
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
    ].includes(error.error?.code)
  );
}
export interface EstablishmentChoice {
  id: string;
  organizationId: string;
  organizationName: string;
  name: string;
  operational?: boolean;
}
@Injectable({ providedIn: 'root' })
export class Session {
  readonly user = signal<User | null>(null);
  readonly establishmentId = signal<string | null>(storedEstablishment());
  readonly defaultEstablishmentId = signal<string | null>(storedDefaultEstablishment());
  readonly selectionRequired = signal(false);
  readonly reauthenticationRequired = signal(false);
  operatorName(actorId: string): string {
    const user = this.user();
    if (user?.id === actorId) return user.name || 'Operador';
    return /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(actorId)
      ? 'Operador não identificado'
      : actorId || 'Operador';
  }
  setDefaultEstablishment(id: string): void {
    this.defaultEstablishmentId.set(id);
    try {
      localStorage.setItem(defaultStorageKey, id);
    } catch {
      /* Selection works when browser storage is unavailable. */
    }
  }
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
  can(capability: string): boolean {
    const user = this.user();
    if (!user) return false;
    if (user.capabilities !== undefined) return user.capabilities.includes(capability);
    // Compatibility for legacy sessions only; an explicit server list always wins.
    if (user.roles.includes('Admin'))
      return [
        'Agenda.ReadTeam',
        'Appointments.Manage',
        'Patients.Manage',
        'Finance.Read',
        'Availability.Manage',
        'Clinical.Manage',
        'Slots.Search',
        'Communications.Manage',
      ].includes(capability);
    return (
      user.roles.includes('Reception') &&
      [
        'Agenda.ReadTeam',
        'Appointments.Manage',
        'Patients.Manage',
        'Finance.Read',
        'Slots.Search',
      ].includes(capability)
    );
  }
  readonly ownAgendaOnly = computed(() => !this.can('Agenda.ReadTeam'));
  readonly canReadAgenda = computed(
    () =>
      this.can('Agenda.ReadTeam') ||
      this.can('Agenda.ReadOwn') ||
      !!this.user()?.staffProfileRequired,
  );
  readonly canManageTeam = computed(
    () =>
      this.user()?.organizationRole === 'Leader' &&
      (this.user()?.capabilities?.includes('Team.Manage') ?? false),
  );
  readonly timeZone = computed(() => this.user()?.timeZone ?? 'Europe/Lisbon');
  readonly activeModules = computed<string[]>(() => this.user()?.activeModules ?? []);

  hasModule(moduleCode: string): boolean {
    return this.activeModules().some((m) => m.toLowerCase() === moduleCode.toLowerCase());
  }
}
@Injectable({ providedIn: 'root' })
export class Auth {
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private acceptSession(user: User): void {
    this.session.selectEstablishment(user.clinicId);
    if (!this.session.defaultEstablishmentId()) {
      this.session.setDefaultEstablishment(user.clinicId);
    }
    this.session.user.set(user);
    this.session.selectionRequired.set(false);
  }
  async restore(): Promise<boolean> {
    if (this.session.user()) return true;
    if (!this.session.establishmentId()) {
      const def = this.session.defaultEstablishmentId();
      if (def) this.session.selectEstablishment(def);
    }
    try {
      this.acceptSession(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', { context: new HttpContext().set(QUIET_AUTH, true) }),
        ),
      );
      return true;
    } catch (error) {
      if (needsSelection(error)) {
        try {
          const items = (await this.establishments()).filter((item) => item.operational !== false);
          if (items.length > 0) {
            const defId = this.session.defaultEstablishmentId();
            const target = items.find((i) => i.id === defId) ?? items[0];
            await this.selectEstablishment(target.id);
            this.session.setDefaultEstablishment(target.id);
            return true;
          }
        } catch {
          /* ignore error */
        }
      }
      this.session.user.set(null);
      this.session.selectionRequired.set(needsSelection(error));
      return false;
    }
  }
  async login(username: string, password: string): Promise<void> {
    this.clearContext();
    await this.postLogin(username, password);
    const def = this.session.defaultEstablishmentId();
    if (def) {
      this.session.selectEstablishment(def);
    }
    try {
      this.acceptSession(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', {
            context: new HttpContext().set(QUIET_AUTH, true),
          }),
        ),
      );
    } catch (error) {
      if (!needsSelection(error)) throw error;
      try {
        const items = (await this.establishments()).filter((item) => item.operational !== false);
        if (items.length > 0) {
          const target = def && items.some((i) => i.id === def) ? def : items[0].id;
          await this.selectEstablishment(target);
          this.session.setDefaultEstablishment(target);
          return;
        }
      } catch {
        /* ignore error */
      }
      this.session.selectionRequired.set(true);
    }
  }
  async reauthenticate(password: string): Promise<void> {
    const previous = this.session.user();
    if (!previous || !this.session.reauthenticationRequired()) return;

    await this.postLogin(previous.name, password);
    let user: User;
    try {
      user = await firstValueFrom(
        this.http.get<User>('/api/auth/me', {
          context: new HttpContext().set(QUIET_AUTH, true),
        }),
      );
    } catch (error) {
      await this.endServerSession().catch(() => undefined);
      throw error;
    }
    if (
      this.session.user() !== previous ||
      user.id !== previous.id ||
      user.clinicId !== previous.clinicId ||
      user.organizationId !== previous.organizationId ||
      user.organizationRole !== previous.organizationRole ||
      user.practitionerId !== previous.practitionerId ||
      user.staffMemberId !== previous.staffMemberId ||
      user.mustChangePassword ||
      previous.roles.some((role) => !user.roles.includes(role)) ||
      previous.capabilities?.some((capability) => !user.capabilities?.includes(capability)) ||
      previous.activeModules?.some((module) => !user.activeModules?.includes(module))
    ) {
      await this.endServerSession().catch(() => undefined);
      throw new HttpErrorResponse({ status: 403, error: { code: 'WorkspaceAccessChanged' } });
    }
    this.acceptSession(user);
    this.session.reauthenticationRequired.set(false);
  }

  private postLogin(username: string, password: string): Promise<void> {
    return firstValueFrom(
      this.http.post<void>(
        '/api/auth/login',
        { username, password },
        { context: new HttpContext().set(QUIET_AUTH, true) },
      ),
    );
  }

  clearContext(): void {
    this.session.reauthenticationRequired.set(false);
    this.session.user.set(null);
    this.session.selectEstablishment(null);
    this.session.selectionRequired.set(false);
  }
  async establishments(): Promise<EstablishmentChoice[]> {
    return firstValueFrom(this.http.get<EstablishmentChoice[]>('/api/auth/establishments'));
  }
  async selectEstablishment(id: string): Promise<void> {
    const previousUser = this.session.user();
    const previousId = this.session.establishmentId();
    this.session.user.set(null);
    this.session.selectEstablishment(id);
    try {
      this.acceptSession(
        await firstValueFrom(
          this.http.get<User>('/api/auth/me', {
            context: new HttpContext().set(QUIET_AUTH, true),
          }),
        ),
      );
      this.session.selectionRequired.set(false);
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) this.clearContext();
      else {
        this.session.user.set(previousUser);
        this.session.selectEstablishment(previousUser ? previousId : null);
      }
      throw error;
    }
  }
  /** Replaces the user's own password; the server keeps this session and ends the others. */
  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    await firstValueFrom(
      this.http.post('/api/auth/change-password', { currentPassword, newPassword }),
    );
    // The restriction is lifted server-side; reload the session so guards and menus see it.
    this.session.user.set(null);
    await this.restore();
  }
  /** Ends the server session without touching the local context, so a lock can hide data first. */
  async endServerSession(): Promise<void> {
    await this.postLogout(true);
  }
  private postLogout(quiet: boolean): Promise<void> {
    return firstValueFrom(
      this.http.post<void>('/api/auth/logout', null, {
        context: quiet ? new HttpContext().set(QUIET_AUTH, true) : undefined,
      }),
    );
  }
  async logout(): Promise<void> {
    try {
      await this.postLogout(true);
    } catch (error) {
      if (!(error instanceof HttpErrorResponse && error.status === 401)) throw error;
    }
    this.clearContext();
  }
}
export const apiInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || request.context.get(PUBLIC_ANONYMOUS)) {
    return next(request);
  }
  const direct = new HttpClient(inject(HttpBackend));
  const session = inject(Session);
  const router = inject(Router);
  const quiet = request.context.get(QUIET_AUTH);
  if (session.reauthenticationRequired() && !quiet)
    return throwError(() => new HttpErrorResponse({ status: 401 }));
  const requestUser = session.user();
  const establishment = session.establishmentId() ?? requestUser?.clinicId ?? null;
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
      // A response from the previous establishment must not reset a newer session.
      const currentContext =
        requestUser === session.user() &&
        establishment === (session.establishmentId() ?? session.user()?.clinicId ?? null);
      if (error instanceof HttpErrorResponse && error.status === 401 && currentContext && !quiet) {
        if (requestUser) session.reauthenticationRequired.set(true);
        else {
          session.selectEstablishment(null);
          session.selectionRequired.set(false);
          void router.navigate(['/entrar'], { queryParams: { returnUrl: router.url } });
        }
      }
      if (
        error instanceof HttpErrorResponse &&
        error.error?.code === 'EstablishmentSelectionRequired' &&
        currentContext &&
        !session.user() &&
        !request.context.get(QUIET_AUTH)
      ) {
        session.user.set(null);
        session.selectionRequired.set(true);
        void router.navigate(['/estabelecimentos'], {
          queryParams: { returnUrl: router.url },
        });
      }
      return throwError(() => error);
    }),
  );
};
export const authenticated: CanActivateFn = async (_route, state) => {
  const auth = inject(Auth);
  const router = inject(Router);
  const session = inject(Session);
  if (session.reauthenticationRequired()) return false;
  if (!(await auth.restore()))
    return router.createUrlTree([session.selectionRequired() ? '/estabelecimentos' : '/entrar'], {
      queryParams: { returnUrl: state.url },
    });
  // A password set by someone else must be replaced before anything else is reachable.
  return session.user()?.mustChangePassword && !state.url.startsWith('/conta')
    ? router.createUrlTree(['/conta'], { queryParams: { returnUrl: state.url } })
    : true;
};

/**
 * Destinations survive redirects only when they stay inside the app: a single leading slash and no
 * protocol-relative or backslash trick. Anything else falls back to the given screen.
 */
export function internalReturn(url: string | null | undefined, fallback: string): string {
  return typeof url === 'string' &&
    url.startsWith('/') &&
    !url.startsWith('//') &&
    !url.startsWith('/\\')
    ? url
    : fallback;
}
export const administrator: CanActivateFn = () =>
  inject(Session).isAdmin() || inject(Router).createUrlTree(['/meu-gabinete']);
export const teamManager: CanActivateFn = () =>
  inject(Session).canManageTeam() || inject(Router).createUrlTree(['/meu-gabinete']);
export const permitted =
  (...capabilities: string[]): CanActivateFn =>
  () =>
    capabilities.some((capability) => inject(Session).can(capability)) ||
    inject(Router).createUrlTree(['/meu-gabinete']);
export const agendaReader: CanActivateFn = () =>
  inject(Session).canReadAgenda() || inject(Router).createUrlTree(['/meu-gabinete']);

export const licensed =
  (module: string): CanActivateFn =>
  () =>
    inject(Session).hasModule(module) ||
    inject(Router).createUrlTree(['/modulos'], { queryParams: { module } });
