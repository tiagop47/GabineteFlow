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
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { catchError, firstValueFrom, map, of, switchMap } from 'rxjs';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import { PublicBookingPage } from './online-booking-api';
import { PublicHeader } from './public-chrome';

const requestStatuses = {
  Pending: { label: 'Aguarda confirmação', tone: 'warning' },
  Accepted: { label: 'Aceite', tone: 'success' },
  Cancelled: { label: 'Cancelado', tone: 'neutral' },
  Completed: { label: 'Concluído', tone: 'neutral' },
  NoShow: { label: 'Falta registada', tone: 'neutral' },
} as const;

interface PortalRequests {
  timeZone: string;
  items: {
    id: string;
    startsAt: string;
    serviceName: string;
    practitionerName: string;
    status: keyof typeof requestStatuses;
  }[];
  hasMore: boolean;
}

@Component({
  selector: 'gf-patient-portal',
  imports: [ReactiveFormsModule, RouterLink, BookingPrivacy, PublicHeader, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  template: `
    <gf-public-header [slug]="slug()" [clinicName]="clinicName()" [backToHome]="true" />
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
          <a gfButton variant="quiet" [routerLink]="['/marcar', slug()]">Marcação online</a>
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
        } @else if (session()) {
          <div class="flex flex-wrap items-center justify-between gap-3 border-b border-line pb-4">
            <h2
              #requestsHeading
              tabindex="-1"
              class="m-0 text-xl font-semibold tracking-tight focus-visible:outline-brand-700"
            >
              Os meus pedidos
            </h2>
            <a
              gfButton
              variant="primary"
              [routerLink]="['/marcar', slug()]"
              [queryParams]="{ conta: '1' }"
              >Fazer um pedido</a
            >
          </div>
          @if (loadingRequests()) {
            <p role="status" class="m-0">A carregar os pedidos…</p>
          } @else if (requestsError()) {
            <p role="alert" class="m-0 text-danger">Não foi possível carregar os pedidos.</p>
            <button
              gfButton
              variant="secondary"
              class="self-start"
              (click)="selectRequestsPage(requestedPage())"
            >
              Tentar novamente
            </button>
          } @else if (requests(); as result) {
            @if (result.items.length) {
              <div class="flex flex-col gap-6">
                @if (groupedRequests().upcoming.length) {
                  <section class="flex flex-col gap-2" aria-labelledby="portal-upcoming-title">
                    <h3 id="portal-upcoming-title" class="m-0 text-sm font-semibold text-muted">
                      Próximas
                    </h3>
                    <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
                      @for (item of groupedRequests().upcoming; track item.id) {
                        <li
                          class="flex min-w-0 flex-col items-start gap-2 py-4 sm:flex-row sm:justify-between"
                        >
                          <div class="min-w-0">
                            <p class="m-0 font-semibold wrap-anywhere">{{ item.serviceName }}</p>
                            <time class="mt-1 block text-sm" [attr.datetime]="item.startsAt">
                              {{ appointmentDate(item.startsAt, result.timeZone) }}
                            </time>
                            <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                              {{ item.practitionerName }}
                            </p>
                          </div>
                          <gf-badge class="shrink-0" [tone]="requestStatuses[item.status].tone">
                            {{ requestStatuses[item.status].label }}
                          </gf-badge>
                        </li>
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
                            <time class="mt-1 block text-sm" [attr.datetime]="item.startsAt">
                              {{ appointmentDate(item.startsAt, result.timeZone) }}
                            </time>
                            <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                              {{ item.practitionerName }}
                            </p>
                          </div>
                          <gf-badge class="shrink-0" [tone]="requestStatuses[item.status].tone">
                            {{ requestStatuses[item.status].label }}
                          </gf-badge>
                        </li>
                      }
                    </ul>
                  </section>
                }
              </div>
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
                  [disabled]="requestedPage() === 1"
                  (click)="selectRequestsPage(requestedPage() - 1)"
                >
                  Anterior
                </button>
                <span aria-live="polite" class="text-sm">Página {{ requestedPage() }}</span>
                <button
                  gfButton
                  variant="secondary"
                  [disabled]="!result.hasMore"
                  (click)="selectRequestsPage(requestedPage() + 1)"
                >
                  Seguinte
                </button>
              </nav>
            }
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
          <p class="m-0 text-muted">Confirme para aceder aos seus pedidos neste estabelecimento.</p>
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
  `,
})
export class PatientPortal implements OnInit {
  private static readonly pastStatuses = new Set<keyof typeof requestStatuses>([
    'Cancelled',
    'Completed',
    'NoShow',
  ]);
  readonly slug = input.required<string>();
  protected readonly email = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.email, Validators.maxLength(254)],
  });
  protected readonly checking = signal(true);
  protected readonly busy = signal(false);
  protected readonly requested = signal(false);
  protected readonly error = signal('');
  protected readonly session = signal<string | null>(null);
  protected readonly requests = signal<PortalRequests | null>(null);
  protected readonly groupedRequests = computed(() => {
    const result = this.requests();
    if (!result) return { upcoming: [], past: [] };
    const now = Date.now();
    const upcoming: PortalRequests['items'] = [];
    const past: PortalRequests['items'] = [];
    for (const item of result.items) {
      if (PatientPortal.pastStatuses.has(item.status) || Date.parse(item.startsAt) < now) {
        past.push(item);
      } else {
        upcoming.push(item);
      }
    }
    upcoming.sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt));
    past.sort((a, b) => Date.parse(b.startsAt) - Date.parse(a.startsAt));
    return { upcoming, past };
  });
  protected readonly loadingRequests = signal(false);
  protected readonly requestsError = signal(false);
  protected readonly requestedPage = signal(1);
  protected readonly privacyNotice = signal<string | null | undefined>(undefined);
  protected readonly requestStatuses = requestStatuses;
  private readonly requestsHeading = viewChild<ElementRef<HTMLHeadingElement>>('requestsHeading');
  protected linkToken: string | null = null;
  private readonly destroy = inject(DestroyRef);
  private readonly window = inject(DOCUMENT).defaultView;
  // The portal has its own cookie and antiforgery identity.
  private readonly http = new HttpClient(inject(HttpBackend));
  private readonly clinicIdentity = toSignal(
    toObservable(this.slug).pipe(
      switchMap((slug) =>
        this.http
          .get<Pick<PublicBookingPage, 'clinicName'>>(
            `/api/public/booking/${encodeURIComponent(slug)}`,
          )
          .pipe(
            map(({ clinicName }) => ({ slug, clinicName })),
            catchError(() => of(null)),
          ),
      ),
    ),
  );
  protected readonly clinicName = computed(() => {
    const identity = this.clinicIdentity();
    return identity && identity.slug === this.slug() ? identity.clinicName : null;
  });
  private readonly endpoint = computed(
    () => `/api/patient-portal/session/${encodeURIComponent(this.slug())}`,
  );

  async ngOnInit(): Promise<void> {
    void this.loadPrivacyNotice();
    const location = this.window?.location;
    if (location?.hash.startsWith('#link=')) {
      this.linkToken = location.hash.slice(6);
      this.window?.history.replaceState(this.window.history.state, '', location.pathname);
    }
    try {
      if (!this.linkToken) await this.restore();
    } catch (error) {
      if (!(error instanceof HttpErrorResponse && error.status === 401)) {
        this.error.set('Não foi possível verificar a sessão. Tente novamente.');
      }
    } finally {
      this.checking.set(false);
    }
  }

  private async loadPrivacyNotice(): Promise<void> {
    const slug = this.slug();
    try {
      const { privacyNotice } = await firstValueFrom(
        this.http
          .get<{ privacyNotice: string | null }>(
            `/api/public/booking/${encodeURIComponent(slug)}/privacy`,
          )
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (slug === this.slug()) this.privacyNotice.set(privacyNotice ?? null);
    } catch {
      if (!this.destroy.destroyed && slug === this.slug()) this.privacyNotice.set(null);
    }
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
    if (this.busy() || !this.linkToken) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const headers = await this.anonymousHeaders();
      await firstValueFrom(
        this.http.post<void>(this.endpoint() + '/redeem', { token: this.linkToken }, { headers }),
      );
      this.linkToken = null;
      await this.restore();
    } catch (error) {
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
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) this.clearSession();
      else this.error.set('Não foi possível terminar a sessão. Tente novamente.');
    } finally {
      this.busy.set(false);
    }
  }

  private async restore(): Promise<void> {
    const response = await firstValueFrom(this.http.get<{ token: string }>(this.endpoint()));
    this.session.set(response.token);
    void this.loadRequests(1);
  }

  protected selectRequestsPage(page: number): void {
    this.requestsHeading()?.nativeElement.focus();
    void this.loadRequests(page);
  }

  private async loadRequests(page: number): Promise<void> {
    const token = this.session();
    if (!token || this.loadingRequests()) return;
    this.requestedPage.set(page);
    this.loadingRequests.set(true);
    this.requestsError.set(false);
    try {
      const result = await firstValueFrom(
        this.http
          .get<PortalRequests>(this.endpoint() + '/requests', { params: { page } })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.session() === token) this.requests.set(result);
    } catch (error) {
      if (this.destroy.destroyed || this.session() !== token) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
      } else {
        this.requestsError.set(true);
      }
    } finally {
      this.loadingRequests.set(false);
    }
  }

  protected appointmentDate(instant: string, zone: string): string {
    const date = dateLabel(localDate(instant, zone));
    return `${date.charAt(0).toLocaleUpperCase('pt-PT')}${date.slice(1)} às ${timeLabel(instant, zone)}`;
  }

  private clearSession(): void {
    this.session.set(null);
    this.requests.set(null);
  }

  private async anonymousHeaders(): Promise<Record<string, string>> {
    const { token } = await firstValueFrom(this.http.get<{ token: string }>('/api/auth/csrf'));
    return { 'X-CSRF-TOKEN': token };
  }
}
