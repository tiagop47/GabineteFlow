import { DOCUMENT } from '@angular/common';
import { HttpBackend, HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  input,
  OnChanges,
  OnInit,
  signal,
  SimpleChanges,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { catchError, firstValueFrom, map, of, switchMap } from 'rxjs';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import { BookingProposal } from './booking-proposal';
import {
  OnlineBookingApi,
  PortalRequestItem,
  PortalRequests,
  PortalRequestStatus,
} from './online-booking-api';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import { capitalizeLabel, PublicHeader } from './public-chrome';
import { PublicState } from './public-state';

const requestStatuses = {
  Pending: { label: 'Aguarda confirmação', tone: 'warning' },
  Proposed: { label: 'Novo horário proposto', tone: 'info' },
  Accepted: { label: 'Aceite', tone: 'success' },
  Cancelled: { label: 'Cancelado', tone: 'neutral' },
  Completed: { label: 'Concluído', tone: 'neutral' },
  NoShow: { label: 'Falta registada', tone: 'neutral' },
  Expired: { label: 'Expirado', tone: 'neutral' },
} as const satisfies Record<
  PortalRequestStatus,
  { label: string; tone: 'neutral' | 'success' | 'warning' | 'danger' | 'info' }
>;

interface ProposalFeedback {
  tone: 'info' | 'success' | 'warning' | 'danger';
  message: string;
  rebookParams?: Record<string, string> | null;
}

@Component({
  selector: 'gf-patient-portal',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    BookingPrivacy,
    BookingProposal,
    PublicHeader,
    PublicState,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  template: `
    @if (crash.crashed()) {
      <gf-public-state
        kind="unexpected"
        [slug]="slug()"
        [clinicName]="clinicName()"
        (retry)="reloadPage()"
      />
    } @else {
      <gf-public-header
        [slug]="slug()"
        [clinicName]="clinicName()"
        [backToHome]="true"
        [compact]="true"
      />
      <main
        id="main"
        tabindex="-1"
        class="mx-auto flex flex-col gap-4 px-4 py-6 sm:px-6 md:py-8"
        [class.max-w-lg]="!session()"
        [class.max-w-3xl]="session()"
      >
        <section
          gfCard
          class="flex flex-col gap-6 p-5 shadow-card sm:p-8"
          aria-labelledby="portal-title"
        >
          <header class="flex flex-wrap items-center justify-between gap-3">
            <h1 id="portal-title" class="m-0 text-2xl font-semibold tracking-tight sm:text-3xl">
              Área de cliente
            </h1>
            @if (!session() && bookingAvailable()) {
              <a gfButton variant="quiet" [routerLink]="['/marcar', slug()]">Marcação online</a>
            }
          </header>
          @if (error(); as message) {
            <p
              id="portal-error"
              role="alert"
              class="m-0 rounded-md bg-danger-soft p-3 text-sm text-danger"
            >
              {{ message }}
            </p>
          }
          @if (checking()) {
            <p role="status" class="m-0">A verificar o acesso…</p>
          } @else if (sessionCheckFailed()) {
            <button gfButton variant="primary" type="button" (click)="retrySession()">
              Voltar a verificar sessão
            </button>
          } @else if (session()) {
            <div
              class="flex flex-wrap items-center justify-between gap-3 border-b border-line pb-4"
            >
              <h2
                #requestsHeading
                tabindex="-1"
                class="m-0 text-xl font-semibold tracking-tight focus-visible:outline-brand-700"
              >
                Os meus pedidos
              </h2>
              <div class="flex flex-wrap items-center gap-2">
                <button
                  gfButton
                  variant="secondary"
                  [disabled]="loadingRequests() || busy()"
                  [attr.aria-busy]="loadingRequests() ? 'true' : null"
                  (click)="refreshRequests()"
                >
                  {{ refreshingRequests() ? 'A atualizar…' : 'Atualizar pedidos' }}
                </button>
                @if (bookingAvailable()) {
                  <a
                    gfButton
                    [variant]="hasActionableProposal() ? 'secondary' : 'primary'"
                    [routerLink]="['/marcar', slug()]"
                    [queryParams]="{ conta: '1' }"
                    >Fazer um pedido</a
                  >
                }
              </div>
            </div>
            <p
              role="status"
              aria-live="polite"
              aria-atomic="true"
              [class]="requestsStatus() ? 'm-0 text-sm text-muted' : 'sr-only'"
            >
              {{ requestsStatus() }}
            </p>
            @if (proposalFeedback(); as feedback) {
              <gf-alert [tone]="feedback.tone">
                <div class="flex flex-wrap items-center justify-between gap-3">
                  <p class="m-0">{{ feedback.message }}</p>
                  @if (feedback.rebookParams && bookingAvailable()) {
                    <a
                      gfButton
                      variant="secondary"
                      [routerLink]="['/marcar', slug()]"
                      [queryParams]="feedback.rebookParams"
                    >
                      Procurar outro horário
                    </a>
                  }
                </div>
              </gf-alert>
            }
            @if (currentPageRequests(); as result) {
              @if (requestsError()) {
                <div
                  role="alert"
                  class="flex flex-wrap items-center justify-between gap-3 rounded-md border border-warning bg-warning-soft p-3 text-sm text-warning"
                >
                  <p class="m-0">
                    Não foi possível atualizar os pedidos. A mostrar a última leitura desta página.
                  </p>
                  <button
                    gfButton
                    variant="secondary"
                    [disabled]="loadingRequests() || busy()"
                    (click)="refreshRequests()"
                  >
                    Tentar novamente
                  </button>
                </div>
              }
              <div
                class="flex flex-col gap-6"
                [attr.aria-busy]="refreshingRequests() ? 'true' : null"
              >
                @if (result.items.length) {
                  @if (groupedRequests().upcoming.length) {
                    <section class="flex flex-col gap-2" aria-labelledby="portal-upcoming-title">
                      <h3 id="portal-upcoming-title" class="m-0 text-sm font-semibold text-muted">
                        Próximas
                      </h3>
                      <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
                        @for (item of groupedRequests().upcoming; track item.id) {
                          @if (isActionableProposal(item) && item.proposedStartsAt) {
                            <li class="py-3">
                              <gf-booking-proposal
                                mode="portal"
                                [serviceName]="item.serviceName"
                                [practitionerName]="item.practitionerName"
                                [originalStartsAt]="item.startsAt"
                                [originalEndsAt]="item.endsAt ?? null"
                                [proposedStartsAt]="item.proposedStartsAt"
                                [proposedEndsAt]="item.proposedEndsAt ?? null"
                                [expiresAt]="item.proposalExpiresAt ?? null"
                                [timeZone]="result.timeZone"
                                [busyAction]="proposalBusyAction(item.id)"
                                [disabled]="busy() || loadingRequests()"
                                (accepted)="respondToProposal(item, 'accept')"
                                (declined)="respondToProposal(item, 'decline')"
                              />
                            </li>
                          } @else {
                            <li
                              class="flex min-w-0 flex-col items-start gap-2 py-4 sm:flex-row sm:justify-between"
                            >
                              <div class="min-w-0">
                                <p class="m-0 font-semibold wrap-anywhere">
                                  {{ item.serviceName }}
                                </p>
                                <time
                                  class="mt-1 block text-sm tabular-nums"
                                  [attr.datetime]="displayStartsAt(item)"
                                >
                                  {{ appointmentRange(item, result.timeZone) }}
                                </time>
                                <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                                  {{ item.practitionerName }}
                                </p>
                              </div>
                              <gf-badge class="shrink-0" [tone]="statusBadge(item).tone">
                                {{ statusBadge(item).label }}
                              </gf-badge>
                            </li>
                          }
                        }
                      </ul>
                    </section>
                  }
                  @if (groupedRequests().past.length) {
                    <section class="flex flex-col gap-2" aria-labelledby="portal-past-title">
                      <h3 id="portal-past-title" class="m-0 text-sm font-semibold text-muted">
                        Anteriores
                      </h3>
                      <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
                        @for (item of groupedRequests().past; track item.id) {
                          <li
                            class="flex min-w-0 flex-col items-start gap-2 py-4 sm:flex-row sm:justify-between"
                          >
                            <div class="min-w-0">
                              <p class="m-0 font-semibold wrap-anywhere">{{ item.serviceName }}</p>
                              <time
                                class="mt-1 block text-sm tabular-nums"
                                [attr.datetime]="displayStartsAt(item)"
                              >
                                {{ appointmentRange(item, result.timeZone) }}
                              </time>
                              <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                                {{ item.practitionerName }}
                              </p>
                            </div>
                            <gf-badge class="shrink-0" [tone]="statusBadge(item).tone">
                              {{ statusBadge(item).label }}
                            </gf-badge>
                          </li>
                        }
                      </ul>
                    </section>
                  }
                } @else if (requestedPage() === 1) {
                  <gf-empty-state
                    title="Ainda não tem pedidos"
                    description="Os pedidos de marcação que fizer nesta área de cliente aparecem aqui."
                  />
                } @else {
                  <gf-empty-state title="Não há mais pedidos nesta página" />
                }
                @if (requestedPage() > 1 || result.hasMore) {
                  <nav class="flex flex-wrap items-center gap-2" aria-label="Páginas de pedidos">
                    <button
                      gfButton
                      variant="secondary"
                      [disabled]="loadingRequests() || requestedPage() === 1"
                      (click)="selectRequestsPage(requestedPage() - 1)"
                    >
                      Anterior
                    </button>
                    <span aria-live="polite" class="text-sm">Página {{ requestedPage() }}</span>
                    <button
                      gfButton
                      variant="secondary"
                      [disabled]="loadingRequests() || !result.hasMore"
                      (click)="selectRequestsPage(requestedPage() + 1)"
                    >
                      Seguinte
                    </button>
                  </nav>
                }
              </div>
            } @else if (loadingRequests()) {
              <p role="status" class="m-0">A carregar os pedidos…</p>
            } @else if (requestsError()) {
              <p role="alert" class="m-0 text-danger">Não foi possível carregar os pedidos.</p>
              <button
                gfButton
                variant="secondary"
                class="self-start"
                [disabled]="loadingRequests() || busy()"
                (click)="selectRequestsPage(requestedPage())"
              >
                Tentar novamente
              </button>
            }
            <button
              gfButton
              variant="quiet"
              class="self-start"
              [disabled]="busy()"
              (click)="logout()"
            >
              Terminar sessão
            </button>
            <gf-booking-privacy [notice]="privacyNotice()" />
          } @else if (linkToken) {
            <p class="m-0 text-muted">
              Confirme para aceder aos seus pedidos neste estabelecimento.
            </p>
            <gf-booking-privacy [notice]="privacyNotice()" />
            <button gfButton variant="primary" [disabled]="busy()" (click)="redeem()">
              {{ busy() ? 'A entrar…' : 'Entrar' }}
            </button>
          } @else {
            @if (requested()) {
              <div role="status" class="rounded-md bg-brand-50 p-4 text-sm">
                <p class="m-0 font-semibold">Consulte o seu email</p>
                <p class="m-0 mt-1 text-muted">
                  Abra o link de acesso. Se não chegar, verifique o spam ou peça outro link após um
                  minuto.
                </p>
              </div>
            } @else {
              <p id="portal-access-help" class="m-0 text-muted">
                Indique o seu email para receber um link de acesso aos seus pedidos.
              </p>
            }
            <gf-booking-privacy [notice]="privacyNotice()" />
            <form class="flex flex-col gap-3" (submit)="$event.preventDefault(); requestLink()">
              <label for="portal-email" class="text-sm font-medium">Email</label>
              <input
                gfField
                class="min-h-12"
                id="portal-email"
                type="email"
                autocomplete="email"
                maxlength="254"
                required
                [attr.aria-describedby]="
                  error() ? 'portal-error' : requested() ? null : 'portal-access-help'
                "
                [attr.aria-invalid]="email.touched && email.invalid ? 'true' : null"
                [formControl]="email"
              />
              <button gfButton variant="primary" type="submit" class="min-h-12" [disabled]="busy()">
                {{
                  busy() ? 'A enviar…' : requested() ? 'Pedir outro link' : 'Enviar link de acesso'
                }}
              </button>
            </form>
          }
        </section>
      </main>
    }
  `,
})
export class PatientPortal implements OnInit, OnChanges {
  private static readonly pastStatuses = new Set<PortalRequestStatus>([
    'Cancelled',
    'Completed',
    'NoShow',
    'Expired',
  ]);
  readonly slug = input.required<string>();
  protected readonly email = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.email, Validators.maxLength(254)],
  });
  protected readonly checking = signal(true);
  protected readonly sessionCheckFailed = signal(false);
  protected readonly busy = signal(false);
  protected readonly requested = signal(false);
  protected readonly error = signal('');
  protected readonly session = signal<string | null>(null);
  protected readonly requests = signal<PortalRequests | null>(null);
  protected readonly loadedPage = signal<number | null>(null);
  protected readonly loadingRequests = signal(false);
  protected readonly requestsError = signal(false);
  protected readonly requestsStatus = signal('');
  protected readonly requestedPage = signal(1);
  protected readonly proposalActions = signal<Readonly<Record<string, 'accept' | 'decline'>>>({});
  protected readonly proposalFeedback = signal<ProposalFeedback | null>(null);
  protected readonly currentPageRequests = computed(() =>
    this.loadedPage() === this.requestedPage() ? this.requests() : null,
  );
  protected readonly refreshingRequests = computed(
    () => this.loadingRequests() && this.currentPageRequests() !== null,
  );
  protected readonly groupedRequests = computed(() => {
    const result = this.currentPageRequests();
    if (!result) return { upcoming: [], past: [] };
    const now = Date.now();
    const upcoming: PortalRequestItem[] = [];
    const past: PortalRequestItem[] = [];
    for (const item of result.items) {
      if (item.status === 'Proposed') {
        if (this.isProposalActiveAt(item, now)) upcoming.push(item);
        else past.push(item);
      } else if (PatientPortal.pastStatuses.has(item.status) || Date.parse(item.startsAt) < now) {
        past.push(item);
      } else {
        upcoming.push(item);
      }
    }
    upcoming.sort((a, b) => {
      const aProposed = a.status === 'Proposed' ? 0 : 1;
      const bProposed = b.status === 'Proposed' ? 0 : 1;
      if (aProposed !== bProposed) return aProposed - bProposed;
      return Date.parse(this.displayStartsAt(a)) - Date.parse(this.displayStartsAt(b));
    });
    past.sort((a, b) => Date.parse(this.displayStartsAt(b)) - Date.parse(this.displayStartsAt(a)));
    return { upcoming, past };
  });
  protected readonly hasActionableProposal = computed(() =>
    this.groupedRequests().upcoming.some((item) => this.isActionableProposal(item)),
  );
  protected readonly requestStatuses = requestStatuses;
  private readonly requestsHeading = viewChild<ElementRef<HTMLHeadingElement>>('requestsHeading');
  protected linkToken: string | null = null;
  private readonly destroy = inject(DestroyRef);
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly portalSync = inject(PatientPortalSessionSync);
  private readonly api = inject(OnlineBookingApi);
  private sessionGeneration = 0;
  private requestsGeneration = 0;
  // The portal has its own cookie and antiforgery identity.
  private readonly http = new HttpClient(inject(HttpBackend));
  protected readonly crash = inject(PublicCrashState);
  private readonly publicContext = toSignal(
    toObservable(this.slug).pipe(
      switchMap((slug) =>
        this.api.page(slug).pipe(
          map(({ clinicName, privacyNotice, services, practitioners }) => ({
            slug,
            clinicName,
            privacyNotice: privacyNotice ?? null,
            bookingAvailable: true,
            services: services ?? [],
            practitioners: practitioners ?? [],
          })),
          catchError((error: unknown) => {
            if (error instanceof HttpErrorResponse && error.status === 404) {
              return this.api.privacy(slug).pipe(
                map(({ privacyNotice }) => ({
                  slug,
                  clinicName: null,
                  privacyNotice: privacyNotice ?? null,
                  bookingAvailable: false,
                  services: [] as { id: string; name: string }[],
                  practitioners: [] as { id: string; name: string }[],
                })),
                catchError(() =>
                  of({
                    slug,
                    clinicName: null,
                    privacyNotice: null,
                    bookingAvailable: false,
                    services: [] as { id: string; name: string }[],
                    practitioners: [] as { id: string; name: string }[],
                  }),
                ),
              );
            }
            return of({
              slug,
              clinicName: null,
              privacyNotice: null,
              bookingAvailable: false,
              services: [] as { id: string; name: string }[],
              practitioners: [] as { id: string; name: string }[],
            });
          }),
        ),
      ),
    ),
  );
  protected readonly clinicName = computed(() => {
    const ctx = this.publicContext();
    return ctx && ctx.slug === this.slug() ? ctx.clinicName : null;
  });
  protected readonly privacyNotice = computed<string | null | undefined>(() => {
    const ctx = this.publicContext();
    return ctx && ctx.slug === this.slug() ? ctx.privacyNotice : undefined;
  });
  protected readonly bookingAvailable = computed(() => {
    const ctx = this.publicContext();
    return !!ctx && ctx.slug === this.slug() && ctx.bookingAvailable;
  });
  private readonly endpoint = computed(
    () => `/api/patient-portal/session/${encodeURIComponent(this.slug())}`,
  );

  ngOnInit(): void {
    this.crash.reset();
    const unsubscribePortalSync = this.portalSync.onEvent((event) => {
      this.clearSession();
      if (event.type === 'changed' && (!event.slug || event.slug === this.slug())) {
        void this.restore(false);
      }
    });
    this.destroy.onDestroy(() => unsubscribePortalSync());

    const location = this.window?.location;
    if (location?.hash.startsWith('#link=')) {
      this.linkToken = location.hash.slice(6);
      this.window?.history.replaceState(this.window.history.state, '', location.pathname);
    }
    if (this.linkToken) this.checking.set(false);
    else void this.restore();
  }

  ngOnChanges(changes: SimpleChanges<PatientPortal>): void {
    if (!changes.slug || changes.slug.firstChange) return;
    this.linkToken = null;
    this.clearSession();
    void this.restore();
  }

  protected async requestLink(): Promise<void> {
    if (this.busy()) return;
    this.error.set('');
    if (this.email.invalid) {
      this.email.markAsTouched();
      this.error.set('Introduza um endereço de email válido.');
      return;
    }
    this.busy.set(true);
    this.requested.set(false);
    try {
      const headers = await this.anonymousHeaders();
      await firstValueFrom(
        this.http.post<void>(this.endpoint() + '/link', { email: this.email.value }, { headers }),
      );
      this.requested.set(true);
    } catch (error) {
      this.error.set(
        error instanceof HttpErrorResponse && error.status === 429
          ? 'Fez vários pedidos. Aguarde um minuto e volte a tentar.'
          : 'Não foi possível pedir o link agora. Tente novamente dentro de um minuto.',
      );
    } finally {
      this.busy.set(false);
    }
  }

  protected async redeem(): Promise<void> {
    const token = this.linkToken;
    if (this.busy() || !token) return;
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.busy.set(true);
    this.error.set('');
    try {
      const headers = await this.anonymousHeaders();
      if (!this.isCurrentSession(generation, slug)) return;
      await firstValueFrom(
        this.http.post<void>(this.endpoint() + '/redeem', { token }, { headers }),
      );
      this.portalSync.broadcastSessionChanged(slug);
      if (this.destroy.destroyed) return;
      this.clearSession();
      if (this.slug() === slug) {
        this.linkToken = null;
        await this.restore();
      }
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.linkToken = null;
        this.error.set('Este link expirou ou já foi usado. Peça um novo link de acesso.');
      } else {
        this.error.set('Não foi possível entrar. Tente novamente.');
      }
    } finally {
      this.busy.set(false);
    }
  }

  protected async logout(): Promise<void> {
    const token = this.session();
    if (!token || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post<void>('/api/patient-portal/session/logout', null, {
          headers: { 'X-CSRF-TOKEN': token },
        }),
      );
      this.clearSession();
      this.portalSync.broadcastLogout();
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
      } else this.error.set('Não foi possível terminar a sessão. Tente novamente.');
    } finally {
      this.busy.set(false);
    }
  }

  protected proposalBusyAction(id: string): 'accept' | 'decline' | null {
    return this.proposalActions()[id] ?? null;
  }

  protected isActionableProposal(item: PortalRequestItem): boolean {
    return (
      item.status === 'Proposed' &&
      Boolean(item.proposedStartsAt) &&
      item.proposalVersion != null &&
      this.isProposalActiveAt(item, Date.now())
    );
  }

  protected statusBadge(item: PortalRequestItem) {
    if (item.status === 'Proposed' && !this.isProposalActiveAt(item, Date.now())) {
      return requestStatuses.Expired;
    }
    return requestStatuses[item.status];
  }

  protected displayStartsAt(item: PortalRequestItem): string {
    return item.status === 'Proposed' && item.proposedStartsAt
      ? item.proposedStartsAt
      : item.startsAt;
  }

  protected appointmentRange(item: PortalRequestItem, zone: string): string {
    const start = this.displayStartsAt(item);
    const end = item.status === 'Proposed' ? item.proposedEndsAt : item.endsAt;
    const base = this.appointmentDate(start, zone);
    return end ? `${base} – ${timeLabel(end, zone)}` : base;
  }

  protected async respondToProposal(
    item: PortalRequestItem,
    action: 'accept' | 'decline',
  ): Promise<void> {
    const token = this.session();
    if (
      !token ||
      this.busy() ||
      this.loadingRequests() ||
      this.proposalActions()[item.id] ||
      item.proposalVersion == null
    ) {
      return;
    }
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.requestsHeading()?.nativeElement.focus();
    this.setProposalAction(item.id, action);
    this.proposalFeedback.set(null);
    this.error.set('');
    try {
      const updated = await firstValueFrom(
        this.http
          .post<PortalRequestItem | null>(
            `${this.endpoint()}/requests/${encodeURIComponent(item.id)}/proposal/${action}`,
            { proposalVersion: item.proposalVersion },
            { headers: { 'X-CSRF-TOKEN': token } },
          )
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug)) return;
      this.setProposalAction(item.id, null);
      await this.loadRequests(this.requestedPage(), false, true);
      if (!this.isCurrentSession(generation, slug)) return;
      this.requestsHeading()?.nativeElement.focus();
      const refreshed = this.requestsError()
        ? null
        : (this.currentPageRequests()?.items.find((entry) => entry.id === item.id) ?? null);
      const returnedStatus = updated?.status ?? null;
      const refreshedStatus = refreshed?.status ?? null;
      const effectiveStatus = refreshedStatus ?? returnedStatus;
      if (action === 'accept') {
        if (returnedStatus === 'Accepted' && refreshedStatus === 'Accepted') {
          this.proposalFeedback.set({
            tone: 'success',
            message: 'Horário aceite. A sua marcação ficou confirmada.',
          });
          this.requestsStatus.set('Horário aceite.');
        } else if (effectiveStatus === 'Cancelled') {
          this.proposalFeedback.set({
            tone: 'info',
            message: 'O pedido foi cancelado. Atualizámos o estado do pedido.',
            rebookParams: this.buildRebookQueryParams(item),
          });
          this.requestsStatus.set('Pedido cancelado.');
        } else if (effectiveStatus === 'Expired') {
          this.proposalFeedback.set({
            tone: 'warning',
            message: 'Esta proposta expirou. Atualizámos o estado do pedido.',
            rebookParams: this.buildRebookQueryParams(item),
          });
          this.requestsStatus.set('Proposta expirada.');
        } else {
          this.proposalFeedback.set({
            tone: 'info',
            message: 'Resposta registada. Consulte o estado atual do pedido na lista.',
          });
          this.requestsStatus.set('Estado do pedido atualizado.');
        }
      } else if (effectiveStatus === 'Cancelled' || effectiveStatus === 'Expired') {
        this.proposalFeedback.set({
          tone: 'info',
          message: 'Proposta recusada.',
          rebookParams: this.buildRebookQueryParams(item),
        });
        this.requestsStatus.set('Proposta recusada.');
      } else if (effectiveStatus === 'Accepted') {
        this.proposalFeedback.set({
          tone: 'info',
          message: 'O pedido já se encontra aceite. Atualizámos o estado do pedido.',
        });
        this.requestsStatus.set('Estado do pedido atualizado.');
      } else {
        this.proposalFeedback.set({
          tone: 'info',
          message: 'Resposta registada. Consulte o estado atual do pedido na lista.',
        });
        this.requestsStatus.set('Estado do pedido atualizado.');
      }
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      this.setProposalAction(item.id, null);
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
      } else if (error instanceof HttpErrorResponse && error.status === 409) {
        const rebookParams = this.buildRebookQueryParams(item);
        await this.loadRequests(this.requestedPage(), false, true);
        if (!this.isCurrentSession(generation, slug)) return;
        this.requestsHeading()?.nativeElement.focus();
        this.proposalFeedback.set({
          tone: 'warning',
          message:
            'Esta proposta já não está disponível ou o horário foi ocupado. Atualizámos o estado do pedido.',
          rebookParams,
        });
      } else if (error instanceof HttpErrorResponse && error.status === 429) {
        this.proposalFeedback.set({
          tone: 'danger',
          message: 'Fez vários pedidos. Aguarde um minuto e volte a tentar.',
        });
      } else {
        this.proposalFeedback.set({
          tone: 'danger',
          message: 'Não foi possível concluir a ação. Tente novamente.',
        });
      }
    }
  }

  private async restore(showError = true): Promise<void> {
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.checking.set(true);
    this.sessionCheckFailed.set(false);
    try {
      const response = await firstValueFrom(
        this.http.get<{ token: string }>(this.endpoint()).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug)) return;
      this.session.set(response.token);
      void this.loadRequests(1);
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (!(error instanceof HttpErrorResponse && error.status === 401)) {
        this.sessionCheckFailed.set(true);
        if (showError) this.error.set('Não foi possível verificar a sessão. Tente novamente.');
      }
    } finally {
      if (this.isCurrentSession(generation, slug)) this.checking.set(false);
    }
  }

  protected retrySession(): void {
    if (this.checking()) return;
    this.error.set('');
    void this.restore();
  }

  protected selectRequestsPage(page: number): void {
    if (this.loadingRequests()) return;
    this.requestsHeading()?.nativeElement.focus();
    void this.loadRequests(page);
  }

  protected refreshRequests(): void {
    if (!this.session() || this.loadingRequests() || this.busy()) return;
    this.requestsHeading()?.nativeElement.focus();
    void this.loadRequests(this.requestedPage(), true);
  }

  private async loadRequests(page: number, announce = false, force = false): Promise<void> {
    if (!this.session() || (!force && this.loadingRequests())) return;
    const slug = this.slug();
    const generation = this.sessionGeneration;
    const reqGen = ++this.requestsGeneration;
    const keepingCurrentPage = this.loadedPage() === page && this.requests() !== null;
    if (!keepingCurrentPage) {
      this.requests.set(null);
      this.loadedPage.set(null);
    }
    this.requestedPage.set(page);
    this.loadingRequests.set(true);
    this.requestsError.set(false);
    this.requestsStatus.set(keepingCurrentPage ? 'A atualizar os pedidos…' : '');
    try {
      const result = await firstValueFrom(
        this.http
          .get<PortalRequests>(this.endpoint() + '/requests', { params: { page } })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || reqGen !== this.requestsGeneration) return;
      this.requests.set(result);
      this.loadedPage.set(page);
      this.requestsStatus.set(announce ? 'Pedidos atualizados.' : '');
    } catch (error) {
      if (!this.isCurrentSession(generation, slug) || reqGen !== this.requestsGeneration) return;
      this.requestsStatus.set('');
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
      } else {
        this.requestsError.set(true);
      }
    } finally {
      if (this.isCurrentSession(generation, slug) && reqGen === this.requestsGeneration) {
        this.loadingRequests.set(false);
      }
    }
  }

  protected appointmentDate(instant: string, zone: string): string {
    return `${capitalizeLabel(dateLabel(localDate(instant, zone)))} às ${timeLabel(instant, zone)}`;
  }

  private isProposalActiveAt(item: PortalRequestItem, now: number): boolean {
    if (!item.proposedStartsAt) return false;
    if (item.proposalExpiresAt && Date.parse(item.proposalExpiresAt) <= now) return false;
    return Date.parse(item.proposedStartsAt) >= now;
  }

  private buildRebookQueryParams(item: PortalRequestItem): Record<string, string> {
    const params: Record<string, string> = { conta: '1' };
    const ctx = this.publicContext();
    const serviceId =
      item.serviceId?.trim() ||
      this.uniqueIdByName(ctx?.slug === this.slug() ? ctx.services : [], item.serviceName);
    const practitionerId =
      item.practitionerId?.trim() ||
      this.uniqueIdByName(
        ctx?.slug === this.slug() ? ctx.practitioners : [],
        item.practitionerName,
      );
    if (serviceId) params['servico'] = serviceId;
    if (practitionerId) params['profissional'] = practitionerId;
    return params;
  }

  private uniqueIdByName(
    items: readonly { id: string; name: string }[],
    name: string,
  ): string | null {
    const matches = items.filter((entry) => entry.name === name);
    return matches.length === 1 ? matches[0].id : null;
  }

  private setProposalAction(id: string, action: 'accept' | 'decline' | null): void {
    this.proposalActions.update((current) => {
      const next = { ...current };
      if (action) next[id] = action;
      else delete next[id];
      return next;
    });
  }

  private clearSession(): void {
    this.sessionGeneration++;
    this.requestsGeneration++;
    this.session.set(null);
    this.requests.set(null);
    this.loadedPage.set(null);
    this.checking.set(false);
    this.sessionCheckFailed.set(false);
    this.loadingRequests.set(false);
    this.requestsError.set(false);
    this.requestsStatus.set('');
    this.requestedPage.set(1);
    this.proposalActions.set({});
    this.proposalFeedback.set(null);
    this.error.set('');
  }

  private isCurrentSession(generation: number, slug: string): boolean {
    return !this.destroy.destroyed && generation === this.sessionGeneration && slug === this.slug();
  }

  protected reloadPage(): void {
    this.crash.reset();
    this.window?.location.reload();
  }

  private async anonymousHeaders(): Promise<Record<string, string>> {
    const { token } = await firstValueFrom(this.http.get<{ token: string }>('/api/auth/csrf'));
    return { 'X-CSRF-TOKEN': token };
  }
}
