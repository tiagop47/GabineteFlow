import { DestroyRef, InjectionToken, computed, inject, Injectable, signal } from '@angular/core';
import {
  HttpBackend,
  HttpClient,
  HttpContext,
  HttpContextToken,
  HttpErrorResponse,
  HttpInterceptorFn,
} from '@angular/common/http';
import { CanActivateFn, Router, UrlTree } from '@angular/router';
import {
  Observable,
  catchError,
  finalize,
  firstValueFrom,
  shareReplay,
  switchMap,
  throwError,
} from 'rxjs';
import { User } from './models';
import { isPublicPageRoute } from './public-route';
import {
  clearScreenLockReturn,
  readScreenLockReturn,
  saveScreenLockReturn,
} from './screen-lock-storage';
import { SessionSync, SessionSyncEvent } from './session-sync';

export interface AccessDeniedNotice {
  message: string;
  actionLabel: string;
  action: () => void;
}

export const ACCESS_DENIED_NOTIFIER = new InjectionToken<(notice: AccessDeniedNotice) => void>(
  'ACCESS_DENIED_NOTIFIER',
);

const LOGOUT_FAILED_NOTICE =
  'Não foi possível terminar a sessão no servidor. Os dados foram ocultados, mas a sessão pode continuar aberta: desbloqueie e volte a sair quando houver ligação.';

const QUIET_AUTH = new HttpContextToken(() => false);
const CANDIDATE_ESTABLISHMENT = new HttpContextToken<string | null>(() => null);
const AUTH_REQUEST_CURRENT = new HttpContextToken<() => boolean>(() => () => true);
export const PUBLIC_ANONYMOUS = new HttpContextToken(() => false);
const selectionStorageKey = 'gabineteflow.establishment';
const defaultStorageKey = 'gabineteflow.default_establishment';

export interface CsrfTokenResponse {
  token: string;
  userId?: string | null;
}

/**
 * Coalesces concurrent CSRF token requests for the same identity so parallel writes do not race
 * and overwrite the antiforgery cookie before the first write leaves the browser.
 */
@Injectable({ providedIn: 'root' })
export class CsrfTokenLoader {
  private inflight: { identityKey: string; request: Observable<CsrfTokenResponse> } | null = null;

  load(direct: HttpClient, identityKey: string): Observable<CsrfTokenResponse> {
    if (this.inflight && this.inflight.identityKey === identityKey) {
      return this.inflight.request;
    }
    const request = direct.get<CsrfTokenResponse>('/api/auth/csrf', { withCredentials: true }).pipe(
      finalize(() => {
        if (this.inflight?.request === request) this.inflight = null;
      }),
      shareReplay({ bufferSize: 1, refCount: false }),
    );
    this.inflight = { identityKey, request };
    return request;
  }
}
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
function isSigningModeLocked(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status === 423 &&
    error.error?.code === 'SigningModeActive'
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
  readonly signingModeActive = signal(false);
  /** Monotonic epoch incremented whenever the active user or establishment context changes. */
  readonly contextEpoch = signal(0);
  private readonly sessionSync = inject(SessionSync);
  private readonly contextClearedListeners = new Set<() => void>();

  onContextCleared(listener: () => void): () => void {
    this.contextClearedListeners.add(listener);
    return () => this.contextClearedListeners.delete(listener);
  }

  notifyContextCleared(): void {
    for (const listener of this.contextClearedListeners) {
      listener();
    }
  }

  bumpContextEpoch(): void {
    this.contextEpoch.update((v) => v + 1);
  }
  setSigningMode(active: boolean): void {
    if (active) {
      this.user.set(null);
      this.reauthenticationRequired.set(false);
      this.selectionRequired.set(false);
      // The interceptor, the tablet and a sibling tab can all observe the same lock.
      if (this.signingModeActive()) return;
    }
    this.signingModeActive.set(active);
    this.sessionSync.broadcastSigningMode(active);
  }
  operatorName(actorId: string): string {
    const user = this.user();
    if (user?.id === actorId) return user.name || 'Operador';
    return /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(actorId)
      ? 'Operador não identificado'
      : actorId || 'Operador';
  }
  setDefaultEstablishment(id: string, broadcast = true): void {
    this.defaultEstablishmentId.set(id);
    try {
      localStorage.setItem(defaultStorageKey, id);
    } catch {
      /* Selection works when browser storage is unavailable. */
    }
    if (broadcast) this.sessionSync.broadcastDefaultEstablishment(id);
  }
  selectEstablishment(id: string | null): void {
    const changed = this.establishmentId() !== id;
    this.establishmentId.set(id);
    if (changed) this.bumpContextEpoch();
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
  private readonly router = inject(Router);
  private readonly sessionSync = inject(SessionSync);
  private readonly destroyRef = inject(DestroyRef);
  private authGeneration = 0;
  private selectionRevision = 0;
  private restoreInFlight: { generation: number; promise: Promise<boolean> } | null = null;

  constructor() {
    const unsubscribe = this.sessionSync.onEvent((event) => this.handleSyncEvent(event));
    this.destroyRef.onDestroy(unsubscribe);
  }

  private handleSyncEvent(event: SessionSyncEvent): void {
    const url = this.router.url ?? '';
    if (event.type === 'lock') this.applyLockSync(url);
    else if (event.type === 'logout') this.applyLogoutSync(url);
    else if (event.type === 'login') this.applyLoginSync(event.userId, url);
    else if (event.type === 'reauthenticated') void this.applyReauthenticatedSync(event.userId);
    else if (event.type === 'signing-mode') this.applySigningModeSync(event.active, url);
    else if (event.type === 'default-establishment') {
      this.session.defaultEstablishmentId.set(event.establishmentId);
    }
  }

  private async applyReauthenticatedSync(userId: string): Promise<void> {
    const current = this.session.user();
    if (!current || current.id !== userId || !this.session.reauthenticationRequired()) return;

    // The other tab confirmed the identity, but may be working in a different clinic.
    const gen = this.authGeneration;
    const id = this.session.establishmentId() ?? current.clinicId;
    try {
      const fresh = await this.fetchUser(id);
      if (
        gen !== this.authGeneration ||
        this.session.user() !== current ||
        !this.session.reauthenticationRequired() ||
        (this.session.establishmentId() ?? current.clinicId) !== id ||
        fresh.clinicId !== id ||
        !workspaceAccessUnchanged(current, fresh)
      ) {
        return;
      }
      this.acceptSession(fresh);
      this.session.reauthenticationRequired.set(false);
    } catch {
      // Keep the draft obscured until this workspace can be verified.
    }
  }

  private applySigningModeSync(active: boolean, url: string): void {
    if (active) this.clearContext();
    this.session.signingModeActive.set(active);
    if (active && !url.startsWith('/assinar') && !isPublicPageRoute(url)) {
      void this.router.navigate(['/assinar'], { replaceUrl: true });
    } else if (!active && url.startsWith('/assinar')) {
      void this.router.navigate(['/hoje'], { replaceUrl: true });
    }
  }

  private applyLockSync(url: string): void {
    const user = this.session.user();
    const establishment = this.session.establishmentId();
    if (user) {
      saveScreenLockReturn(user.name, url, establishment ?? user.clinicId);
    }
    this.clearContext();
    if (!user && (!establishment || url.startsWith('/entrar'))) return;
    if (!url.startsWith('/bloqueado') && !isPublicPageRoute(url)) {
      void this.router.navigate(['/bloqueado'], { replaceUrl: true });
    }
  }

  private applyLogoutSync(url: string): void {
    const hadSession = !!this.session.user() || !!this.session.establishmentId();
    const hadLock = !!readScreenLockReturn();
    const hadSigning = this.session.signingModeActive();
    clearScreenLockReturn();
    this.clearContext();
    this.session.signingModeActive.set(false);
    const needsLogin =
      hadSession ||
      hadLock ||
      hadSigning ||
      url.startsWith('/estabelecimentos') ||
      url.startsWith('/bloqueado');
    // The tablet is classified as public for staff guards, but must exit on logout.
    if (
      url.startsWith('/assinar') ||
      (needsLogin && !url.startsWith('/entrar') && !isPublicPageRoute(url))
    ) {
      void this.router.navigate(['/entrar'], { replaceUrl: true });
    }
  }

  private applyLoginSync(userId: string, url: string): void {
    const current = this.session.user();
    if (!current || current.id === userId) {
      this.invalidateAuthRequests();
      return;
    }
    clearScreenLockReturn();
    this.clearContext();
    if (!url.startsWith('/entrar') && !isPublicPageRoute(url)) {
      void this.router.navigate(['/entrar'], { replaceUrl: true });
    }
  }

  private authContext(): HttpContext {
    const gen = this.authGeneration;
    // The interceptor sees failures before the awaiting caller can discard a stale response.
    return new HttpContext().set(AUTH_REQUEST_CURRENT, () => gen === this.authGeneration);
  }

  private fetchUser(establishmentId: string | null = null): Promise<User> {
    const context = this.authContext()
      .set(QUIET_AUTH, true)
      .set(CANDIDATE_ESTABLISHMENT, establishmentId);
    return firstValueFrom(this.http.get<User>('/api/auth/me', { context }));
  }

  private acceptSession(user: User): void {
    this.session.selectEstablishment(user.clinicId);
    if (!this.session.defaultEstablishmentId()) {
      this.session.setDefaultEstablishment(user.clinicId);
    }
    this.session.user.set(user);
    this.session.selectionRequired.set(false);
    this.session.signingModeActive.set(false);
  }
  async restore(): Promise<boolean> {
    if (readScreenLockReturn() || this.session.signingModeActive()) return false;
    if (this.session.user()) return true;
    const generation = this.authGeneration;
    if (this.restoreInFlight?.generation === generation) {
      return this.restoreInFlight.promise;
    }
    const promise = this.performRestore().finally(() => {
      if (this.restoreInFlight?.promise === promise) this.restoreInFlight = null;
    });
    this.restoreInFlight = { generation, promise };
    return promise;
  }

  private async performRestore(): Promise<boolean> {
    const gen = this.authGeneration;
    if (!this.session.establishmentId()) {
      const def = this.session.defaultEstablishmentId();
      if (def) this.session.selectEstablishment(def);
    }
    try {
      const user = await this.fetchUser();
      if (gen !== this.authGeneration) return false;
      this.acceptSession(user);
      return true;
    } catch (error) {
      if (gen !== this.authGeneration) return false;
      if (isSigningModeLocked(error)) {
        this.session.setSigningMode(true);
        return false;
      }
      const selectionRequired = needsSelection(error);
      if (selectionRequired) {
        const selected = await this.tryDefaultEstablishment(gen);
        if (gen !== this.authGeneration) return false;
        if (selected) return true;
      }
      this.session.user.set(null);
      this.session.selectionRequired.set(selectionRequired);
      this.session.signingModeActive.set(false);
      return false;
    }
  }

  private async tryDefaultEstablishment(gen: number): Promise<boolean> {
    try {
      const choices = await this.establishments();
      if (gen !== this.authGeneration) return false;
      const items = choices.filter((item) => item.operational !== false);
      const preferred = this.session.defaultEstablishmentId();
      const target = items.find((item) => item.id === preferred) ?? items[0];
      if (!target) return false;
      await this.selectEstablishment(target.id);
      if (gen !== this.authGeneration) return false;
      this.session.setDefaultEstablishment(target.id);
      return true;
    } catch {
      // The caller can offer manual selection if the same authentication is still current.
      return false;
    }
  }

  private ensureCurrentLogin(gen: number): void {
    // Both login and unlock navigate on resolution, so a superseded login must reject.
    if (gen !== this.authGeneration) {
      throw new HttpErrorResponse({ status: 401, error: { code: 'SessionIdentityChanged' } });
    }
  }

  async login(username: string, password: string): Promise<void> {
    this.clearContext();
    const gen = this.authGeneration;
    await this.postLogin(username, password);
    this.ensureCurrentLogin(gen);
    const def = this.session.defaultEstablishmentId();
    if (def) this.session.selectEstablishment(def);
    try {
      const user = await this.fetchUser();
      this.ensureCurrentLogin(gen);
      this.acceptSession(user);
    } catch (error) {
      this.ensureCurrentLogin(gen);
      if (!needsSelection(error)) throw error;
      const selected = await this.tryDefaultEstablishment(gen);
      this.ensureCurrentLogin(gen);
      if (!selected) this.session.selectionRequired.set(true);
    }
    clearScreenLockReturn();
    const user = this.session.user();
    if (user) this.sessionSync.broadcastLogin(user.id);
  }

  async reauthenticate(password: string): Promise<void> {
    const previous = this.session.user();
    if (!previous || !this.session.reauthenticationRequired()) return;

    const gen = this.authGeneration;
    await this.postLogin(previous.name, password);
    this.ensureCurrentLogin(gen);
    let user: User;
    try {
      user = await this.fetchUser();
    } catch (error) {
      this.ensureCurrentLogin(gen);
      await this.endServerSession().catch(() => undefined);
      throw error;
    }
    this.ensureCurrentLogin(gen);
    if (this.session.user() !== previous || !workspaceAccessUnchanged(previous, user)) {
      await this.endServerSession().catch(() => undefined);
      throw new HttpErrorResponse({ status: 403, error: { code: 'WorkspaceAccessChanged' } });
    }
    this.acceptSession(user);
    this.session.reauthenticationRequired.set(false);
    this.sessionSync.broadcastReauthenticated(user.id);
  }

  private postLogin(username: string, password: string): Promise<void> {
    return firstValueFrom(
      this.http.post<void>(
        '/api/auth/login',
        { username, password },
        { context: this.authContext().set(QUIET_AUTH, true) },
      ),
    );
  }

  private invalidateAuthRequests(): void {
    this.authGeneration++;
    this.selectionRevision++;
    this.restoreInFlight = null;
  }

  clearContext(): void {
    this.invalidateAuthRequests();
    this.session.notifyContextCleared();
    this.session.reauthenticationRequired.set(false);
    this.session.user.set(null);
    this.session.selectEstablishment(null);
    this.session.selectionRequired.set(false);
    this.session.bumpContextEpoch();
  }
  async establishments(): Promise<EstablishmentChoice[]> {
    return firstValueFrom(
      this.http.get<EstablishmentChoice[]>('/api/auth/establishments', {
        context: this.authContext(),
      }),
    );
  }
  async selectEstablishment(id: string): Promise<void> {
    const revision = ++this.selectionRevision;
    const previousUser = this.session.user();
    const previousId = this.session.establishmentId();
    const sameContext = () =>
      this.selectionRevision === revision &&
      this.session.user() === previousUser &&
      this.session.establishmentId() === previousId;
    let user: User;
    try {
      user = await this.fetchUser(id);
    } catch (error) {
      if (sameContext()) {
        if (error instanceof HttpErrorResponse && error.status === 401) {
          if (previousUser) this.session.reauthenticationRequired.set(true);
          else this.clearContext();
        } else if (!previousUser) {
          this.session.selectEstablishment(null);
        }
      }
      throw error;
    }
    const identityChanged = previousUser && user.id !== previousUser.id;
    if (sameContext() && identityChanged) this.session.reauthenticationRequired.set(true);
    if (!sameContext() || this.session.reauthenticationRequired() || user.clinicId !== id) {
      throw new HttpErrorResponse({ status: 403, error: { code: 'WorkspaceAccessChanged' } });
    }
    if (previousId && previousId !== id) {
      this.session.notifyContextCleared();
    }
    this.acceptSession(user);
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
        context: this.authContext().set(QUIET_AUTH, quiet),
      }),
    );
  }
  async logout(): Promise<void> {
    this.invalidateAuthRequests();
    const gen = this.authGeneration;
    const epoch = this.session.contextEpoch();
    try {
      await this.postLogout(true);
    } catch (error) {
      if (isSigningModeLocked(error)) {
        if (gen === this.authGeneration && epoch === this.session.contextEpoch()) {
          this.session.setSigningMode(true);
          await this.router.navigate(['/assinar'], { replaceUrl: true });
        }
        // Callers navigate to /entrar only after a completed logout.
        throw error;
      }
      if (!(error instanceof HttpErrorResponse && error.status === 401)) {
        await this.lockAfterFailedLogout();
        throw error;
      }
    }
    Auth.terminateLocalSession(this, this.sessionSync);
  }

  static terminateLocalSession(auth: Auth, sync: SessionSync): void {
    clearScreenLockReturn();
    auth.clearContext();
    sync.broadcastLogout();
  }
  /**
   * Offline, 5xx or timeout: the server session may still be open, so never leave patient data on a
   * shared reception screen.
   */
  private async lockAfterFailedLogout(): Promise<void> {
    const user = this.session.user();
    if (user) {
      saveScreenLockReturn(
        user.name,
        this.router.url,
        this.session.establishmentId() ?? user.clinicId,
        LOGOUT_FAILED_NOTICE,
      );
      this.clearContext();
      this.sessionSync.broadcastLock();
      void this.endServerSession().catch(() => undefined);
      await this.router.navigateByUrl('/bloqueado', { replaceUrl: true });
      return;
    }
    // Without a user there is nothing to lock, but the context must still go.
    this.clearContext();
  }
}
export const apiInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || request.context.get(PUBLIC_ANONYMOUS)) {
    return next(request);
  }
  const direct = new HttpClient(inject(HttpBackend));
  const csrfLoader = inject(CsrfTokenLoader);
  const session = inject(Session);
  const router = inject(Router);
  const quiet = request.context.get(QUIET_AUTH);
  if (session.reauthenticationRequired() && !quiet)
    return throwError(() => new HttpErrorResponse({ status: 401 }));
  const requestUser = session.user();
  const requestEpoch = session.contextEpoch();
  const establishment = session.establishmentId() ?? requestUser?.clinicId ?? null;
  const requestEstablishment = request.context.get(CANDIDATE_ESTABLISHMENT) ?? establishment;
  const discoveryRoute = [
    '/api/auth/login',
    '/api/auth/logout',
    '/api/auth/csrf',
    '/api/auth/establishments',
  ].includes(request.url);
  const secured = request.clone({
    withCredentials: true,
    ...(requestEstablishment && !discoveryRoute
      ? { setHeaders: { 'X-Establishment-Id': requestEstablishment } }
      : {}),
  });
  // Get a fresh identity-bound token for every mutation (coalescing parallel writes). Never blindly retry a write.
  const response = ['GET', 'HEAD', 'OPTIONS'].includes(request.method)
    ? next(secured)
    : csrfLoader.load(direct, requestUser?.id ?? '').pipe(
        switchMap((csrf) => {
          if (
            requestUser &&
            !discoveryRoute &&
            csrf.userId !== undefined &&
            csrf.userId !== requestUser.id
          ) {
            if (requestUser === session.user()) {
              session.user.set(null);
              session.selectEstablishment(null);
              session.selectionRequired.set(false);
              if (!request.context.get(QUIET_AUTH)) {
                void router.navigate(['/entrar'], { queryParams: { returnUrl: router.url } });
              }
            }
            return throwError(
              () =>
                new HttpErrorResponse({
                  status: 401,
                  statusText: 'Unauthorized',
                  url: request.url,
                  error: {
                    code: 'SessionIdentityChanged',
                    title:
                      'A sessão foi alterada noutro separador. Inicie sessão novamente antes de continuar.',
                  },
                }),
            );
          }
          return next(secured.clone({ setHeaders: { 'X-CSRF-TOKEN': csrf.token } }));
        }),
      );
  return response.pipe(
    catchError((error: unknown) => {
      if (
        error instanceof HttpErrorResponse &&
        request.context.get(AUTH_REQUEST_CURRENT)() &&
        requestEpoch === session.contextEpoch()
      ) {
        reactToSessionHttpError(error, {
          requestUser,
          establishment,
          quiet,
          quietAuth: request.context.get(QUIET_AUTH),
          session,
          router,
        });
      }
      return throwError(() => error);
    }),
  );
};

function workspaceAccessUnchanged(previous: User, current: User): boolean {
  const identityMatches =
    current.id === previous.id &&
    current.clinicId === previous.clinicId &&
    current.organizationId === previous.organizationId &&
    current.organizationRole === previous.organizationRole &&
    current.practitionerId === previous.practitionerId &&
    current.staffMemberId === previous.staffMemberId &&
    !current.mustChangePassword;
  if (!identityMatches) return false;
  return (
    previous.roles.every((role) => current.roles.includes(role)) &&
    (previous.capabilities?.every((capability) => current.capabilities?.includes(capability)) ??
      true) &&
    (previous.activeModules?.every((module) => current.activeModules?.includes(module)) ?? true)
  );
}

function reactToSessionHttpError(
  error: HttpErrorResponse,
  ctx: {
    requestUser: User | null;
    establishment: string | null;
    quiet: boolean;
    quietAuth: boolean;
    session: Session;
    router: Router;
  },
): void {
  // A response from the previous establishment must not reset a newer session.
  const currentEstablishment =
    ctx.session.establishmentId() ?? ctx.session.user()?.clinicId ?? null;
  const currentContext =
    ctx.requestUser === ctx.session.user() && ctx.establishment === currentEstablishment;
  if (!currentContext) return;
  const errorCode = error.error?.code;
  if (error.status === 401 && !ctx.quiet) {
    reactToUnauthorized(ctx.requestUser, ctx.session, ctx.router);
  }
  if (isSigningModeLocked(error)) {
    reactToSigningModeLocked(ctx.quiet, ctx.session, ctx.router);
  }
  if (!ctx.quietAuth && !ctx.session.user() && errorCode === 'EstablishmentSelectionRequired') {
    reactToEstablishmentSelectionRequired(ctx.session, ctx.router);
  }
}

function reactToEstablishmentSelectionRequired(session: Session, router: Router): void {
  session.user.set(null);
  session.selectionRequired.set(true);
  void router.navigate(['/estabelecimentos'], {
    queryParams: { returnUrl: router.url },
  });
}

function reactToSigningModeLocked(quiet: boolean, session: Session, router: Router): void {
  session.setSigningMode(true);
  if (!quiet && !isPublicPageRoute(router.url ?? '')) {
    void router.navigate(['/assinar'], { replaceUrl: true });
  }
}

function reactToUnauthorized(requestUser: User | null, session: Session, router: Router): void {
  if (requestUser) {
    session.reauthenticationRequired.set(true);
    return;
  }
  session.selectEstablishment(null);
  session.selectionRequired.set(false);
  void router.navigate(['/entrar'], { queryParams: { returnUrl: router.url } });
}
/** Staff entry gate shared by the root landing and `authenticated`: resolves the session once
 * and picks the destination (signing tablet, establishment choice, login or through). Kept as a
 * plain function so guards that already awaited can reuse it without an injection context. */
export async function staffSessionGate(
  auth: Auth,
  router: Router,
  session: Session,
  state: { url: string },
): Promise<boolean | UrlTree> {
  if (readScreenLockReturn()) return router.createUrlTree(['/bloqueado']);
  if (session.reauthenticationRequired()) return false;
  const restored = await auth.restore();
  if (readScreenLockReturn()) return router.createUrlTree(['/bloqueado']);
  if (!restored) {
    if (session.signingModeActive()) return router.createUrlTree(['/assinar']);
    return router.createUrlTree([session.selectionRequired() ? '/estabelecimentos' : '/entrar'], {
      queryParams: { returnUrl: state.url },
    });
  }
  // A password set by someone else must be replaced before anything else is reachable.
  return session.user()?.mustChangePassword && !state.url.startsWith('/conta')
    ? router.createUrlTree(['/conta'], { queryParams: { returnUrl: state.url } })
    : true;
}
export const authenticated: CanActivateFn = (_route, state) =>
  staffSessionGate(inject(Auth), inject(Router), inject(Session), state);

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
function capabilityRedirect(requiredAccess: string): UrlTree {
  const router = inject(Router);
  const agendaAllowed = inject(Session).canReadAgenda();
  const notify = inject(ACCESS_DENIED_NOTIFIER, { optional: true });
  notify?.({
    message: requiredAccess + ' Contacte o responsável do gabinete se precisar de acesso.',
    actionLabel: agendaAllowed ? 'Abrir Hoje' : 'Abrir conta',
    action: () => void router.navigate([agendaAllowed ? '/hoje' : '/conta']),
  });
  return router.createUrlTree(['/meu-gabinete']);
}
export const administrator: CanActivateFn = () =>
  inject(Session).isAdmin() || capabilityRedirect('Esta página exige acesso de administrador.');
export const teamManager: CanActivateFn = () =>
  inject(Session).canManageTeam() ||
  capabilityRedirect('Esta página exige acesso à gestão da equipa.');
export const permitted =
  (...capabilities: string[]): CanActivateFn =>
  () =>
    capabilities.some((capability) => inject(Session).can(capability)) ||
    capabilityRedirect('A sua conta não tem acesso a esta página.');
export const agendaReader: CanActivateFn = () =>
  inject(Session).canReadAgenda() || capabilityRedirect('A sua conta não tem acesso à agenda.');

export const licensed =
  (module: string): CanActivateFn =>
  () =>
    inject(Session).hasModule(module) ||
    inject(Router).createUrlTree(['/modulos'], { queryParams: { module } });
