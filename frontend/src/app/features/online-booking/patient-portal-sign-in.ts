import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  signal,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom, map, Subscription, takeWhile, timer } from 'rxjs';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import { decodeBookingResume, encodeBookingResume } from './booking-resume';
import type { PortalContext } from './patient-portal-context';
import { capitalizeLabel } from './public-chrome';

export interface PortalAccessHooks {
  restore(): Promise<void>;
  emailInput(): HTMLInputElement | undefined;
}

/** Email link sign-in, link redemption and the return to an interrupted booking. */
export class PortalAccessState {
  readonly email = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.email, Validators.maxLength(254)],
  });
  readonly requestedEmail = signal<string | null>(null);
  readonly requested = computed(() => this.requestedEmail() !== null);
  readonly resendSeconds = signal(0);
  linkToken: string | null = null;
  readonly pendingResume = signal<string | null>(null);
  private resendTimer: Subscription | null = null;
  readonly resumingBooking = computed(() => decodeBookingResume(this.pendingResume()));
  readonly resumingSummary = computed(() => {
    const resume = this.resumingBooking();
    if (!resume) return null;
    const ctx = this.ctx.publicContext();
    const sameSlug = !!ctx && ctx.slug === this.ctx.slug();
    const serviceName = sameSlug
      ? (ctx.services.find((service) => service.id === resume.serviceId)?.name ?? null)
      : null;
    const practitionerName =
      sameSlug && resume.practitionerId
        ? (ctx.practitioners.find((person) => person.id === resume.practitionerId)?.name ?? null)
        : null;
    const timeZone = sameSlug ? ctx.timeZone : null;
    let formattedDateAndTime: string | null = null;
    if (timeZone) {
      try {
        formattedDateAndTime = `${capitalizeLabel(dateLabel(localDate(resume.selectedStartInstant, timeZone)))} às ${timeLabel(resume.selectedStartInstant, timeZone)}`;
      } catch {
        // A malformed instant must never crash the page; fall back to visitDate.
        formattedDateAndTime = null;
      }
    }
    return { serviceName, practitionerName, formattedDateAndTime, visitDate: resume.visitDate };
  });

  private readonly router = inject(Router);

  constructor(
    private readonly ctx: PortalContext,
    private readonly hooks: PortalAccessHooks,
  ) {
    ctx.onClear(() => this.resetAccess());
  }

  private resetAccess(): void {
    this.requestedEmail.set(null);
    this.resendSeconds.set(0);
    this.resendTimer?.unsubscribe();
    this.resendTimer = null;
    this.email.reset('');
  }

  /** Reads the one-time link and booking resume from the URL fragment, then removes them. */
  readLinkFromUrl(): void {
    const location = this.ctx.window?.location;
    const hash = location?.hash ?? '';
    if (hash.startsWith('#link=')) {
      const fragment = hash.slice('#link='.length);
      const resumeIndex = fragment.indexOf('&resume=');
      if (resumeIndex >= 0) {
        this.linkToken = fragment.slice(0, resumeIndex) || null;
        this.captureResume(fragment.slice(resumeIndex + '&resume='.length));
      } else {
        this.linkToken = fragment || null;
      }
      this.scrubSecretFromUrl();
    } else if (hash.startsWith('#resume=')) {
      this.captureResume(hash.slice('#resume='.length));
      this.scrubSecretFromUrl();
    }
  }

  captureResume(value: string | null | undefined): void {
    const decoded = decodeBookingResume(value);
    if (!decoded) return;
    const encoded = encodeBookingResume(decoded);
    if (encoded) this.pendingResume.set(encoded);
  }

  async requestLink(): Promise<void> {
    const ctx = this.ctx;
    if (ctx.busy() || this.resendSeconds() > 0) return;
    ctx.error.set('');
    if (this.email.invalid) {
      this.email.markAsTouched();
      // The inline error next to the field carries the message; focus moves there.
      setTimeout(() => this.hooks.emailInput()?.focus());
      return;
    }
    ctx.busy.set(true);
    this.requestedEmail.set(null);
    const email = this.email.value;
    const generation = ctx.generation;
    const slug = ctx.slug();
    const endpoint = ctx.endpoint();
    try {
      const headers = await this.anonymousHeaders();
      if (!ctx.isCurrentSession(generation, slug)) return;
      const bookingResume = this.pendingResume();
      await firstValueFrom(
        ctx.http.post<void>(
          endpoint + '/link',
          bookingResume ? { email, bookingResume } : { email },
          { headers, context: ctx.anonymousContext() },
        ),
      );
      if (!ctx.isCurrentSession(generation, slug)) return;
      this.requestedEmail.set(email);
      this.resendSeconds.set(60);
      const resendAt = Date.now() + 60_000;
      this.resendTimer?.unsubscribe();
      this.resendTimer = timer(1000, 1000)
        .pipe(
          map(() => Math.max(0, Math.ceil((resendAt - Date.now()) / 1000))),
          takeWhile((seconds) => seconds > 0, true),
          takeUntilDestroyed(ctx.destroy),
        )
        .subscribe((seconds) => this.resendSeconds.set(seconds));
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      ctx.error.set(
        error instanceof HttpErrorResponse && error.status === 429
          ? 'Fez vários pedidos. Aguarde um minuto e volte a tentar.'
          : 'Não foi possível pedir o link agora. Tente novamente dentro de um minuto.',
      );
    } finally {
      ctx.busy.set(false);
    }
  }

  async redeem(): Promise<void> {
    const ctx = this.ctx;
    const token = this.linkToken;
    if (ctx.busy() || !token) return;
    const slug = ctx.slug();
    const generation = ctx.generation;
    ctx.busy.set(true);
    ctx.error.set('');
    try {
      const headers = await this.anonymousHeaders();
      if (!ctx.isCurrentSession(generation, slug)) return;
      await firstValueFrom(
        ctx.http.post<void>(
          ctx.endpoint() + '/redeem',
          { token },
          { headers, context: ctx.anonymousContext() },
        ),
      );
      ctx.portalSync.broadcastSessionChanged(slug);
      if (ctx.destroy.destroyed) return;
      this.linkToken = null;
      if (await this.returnToBookingIfResuming(generation, slug)) return;
      ctx.clearSession();
      if (ctx.slug() === slug) {
        await this.hooks.restore();
      }
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.linkToken = null;
        ctx.error.set('Este link expirou ou já foi usado. Peça um novo link de acesso.');
      } else {
        ctx.error.set('Não foi possível entrar. Tente novamente.');
      }
    } finally {
      ctx.busy.set(false);
    }
  }

  retrySession(): void {
    if (this.ctx.checking()) return;
    this.ctx.error.set('');
    void this.hooks.restore();
  }

  async returnToBookingIfResuming(generation: number, slug: string): Promise<boolean> {
    const resume = this.pendingResume();
    if (!resume || !this.ctx.isCurrentSession(generation, slug)) return false;
    this.pendingResume.set(null);
    this.clearResumeFromUrl();
    await this.router.navigate(['/marcar', slug], {
      queryParams: { retomar: resume },
      replaceUrl: true,
    });
    return true;
  }

  private async anonymousHeaders(): Promise<Record<string, string>> {
    const { token } = await firstValueFrom(
      this.ctx.http.get<{ token: string }>('/api/auth/csrf', {
        context: this.ctx.anonymousContext(),
      }),
    );
    return { 'X-CSRF-TOKEN': token };
  }

  private scrubSecretFromUrl(): void {
    const win = this.ctx.window;
    const location = win?.location;
    if (!location) return;
    const url = new URL(location.href);
    url.hash = '';
    win?.history.replaceState(win.history.state, '', url.pathname + url.search);
  }

  private clearResumeFromUrl(): void {
    const win = this.ctx.window;
    const location = win?.location;
    if (!location) return;
    const url = new URL(location.href);
    if (!url.searchParams.has('retomar')) return;
    url.searchParams.delete('retomar');
    win?.history.replaceState(win.history.state, '', url.pathname + url.search + url.hash);
  }
}

@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalSignIn]',
  imports: [ReactiveFormsModule, NgTemplateOutlet, RouterLink, BookingPrivacy, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="flex flex-wrap items-center justify-between gap-3">
      <h1 id="portal-title" class="m-0 text-2xl font-semibold tracking-tight sm:text-3xl">
        Área de cliente
      </h1>
      @if (ctx().bookingAvailable()) {
        <a
          gfButton
          variant="quiet"
          [routerLink]="['/marcar', ctx().slug()]"
          [queryParams]="access().pendingResume() ? { retomar: access().pendingResume() } : {}"
          >Marcação online</a
        >
      }
    </header>
    @if (access().resumingBooking()) {
      @if (access().resumingSummary(); as summary) {
        <div class="rounded-md border border-brand-100 bg-brand-50 p-4 text-sm">
          <p class="m-0 font-semibold text-ink">A concluir o seu pedido de marcação</p>
          <p class="m-0 mt-1 text-ink">
            @if (summary.serviceName) {
              {{ summary.serviceName }}
              @if (summary.practitionerName) {
                · {{ summary.practitionerName }}
              }
              @if (summary.formattedDateAndTime) {
                · {{ summary.formattedDateAndTime }}
              }
            } @else {
              {{ summary.formattedDateAndTime || summary.visitDate }}
            }
          </p>
          <p class="m-0 mt-1 text-muted">
            O horário escolhido está guardado. Assim que confirmar o seu email, regressa
            automaticamente à revisão do pedido.
          </p>
        </div>
      }
    }
    <ng-container [ngTemplateOutlet]="errorTemplate()" />
    @if (ctx().checking()) {
      <p class="sr-only" role="status">A verificar o acesso…</p>
      <div class="flex flex-col gap-3" aria-hidden="true">
        <gf-skeleton width="half" />
        <gf-skeleton shape="block" />
      </div>
    } @else if (ctx().sessionCheckFailed()) {
      <button gfButton variant="primary" type="button" (click)="access().retrySession()">
        Voltar a verificar sessão
      </button>
    } @else if (access().linkToken) {
      <p class="m-0 text-muted">Confirme para aceder aos seus pedidos neste estabelecimento.</p>
      <p class="m-0 text-sm text-muted">
        O link é válido durante 15 minutos e só pode ser usado uma vez.
      </p>
      <gf-booking-privacy [notice]="ctx().privacyNotice()" />
      <button gfButton variant="primary" [disabled]="ctx().busy()" (click)="access().redeem()">
        {{ ctx().busy() ? 'A entrar…' : 'Entrar' }}
      </button>
    } @else {
      @if (access().requested()) {
        <div role="status" class="rounded-md bg-brand-50 p-4 text-sm">
          <p class="m-0 font-semibold wrap-anywhere">
            Consulte o email {{ access().requestedEmail() }}
          </p>
          <p class="m-0 mt-1 text-muted">
            Se o endereço estiver errado, corrija-o no campo abaixo e peça outro link.
          </p>
          <p class="m-0 mt-1 text-muted">
            Abra o link de acesso. Se não chegar, verifique o spam ou peça outro link após um
            minuto.
          </p>
          <p class="m-0 mt-1 text-muted">
            O link é válido durante 15 minutos e só pode ser usado uma vez.
          </p>
        </div>
      } @else {
        <p id="portal-access-help" class="m-0 text-muted">
          @if (access().resumingBooking()) {
            Indique o seu email para entrar ou criar a sua Área de cliente e concluir a marcação.
          } @else {
            Indique o seu email para receber um link de acesso aos seus pedidos.
          }
        </p>
      }
      <gf-booking-privacy [notice]="ctx().privacyNotice()" />
      <form class="flex flex-col gap-3" (submit)="$event.preventDefault(); access().requestLink()">
        <label for="portal-email" class="text-sm font-medium">Email</label>
        <input
          #portalEmailInput
          gfField
          class="min-h-12"
          id="portal-email"
          type="email"
          autocomplete="email"
          maxlength="254"
          required
          [attr.aria-describedby]="emailDescribedBy()"
          [attr.aria-invalid]="access().email.touched && access().email.invalid ? 'true' : null"
          [formControl]="access().email"
        />
        @if (access().email.touched && access().email.invalid) {
          <p id="portal-email-error" class="m-0 text-sm text-danger" role="alert">
            Indique um endereço de email válido.
          </p>
        }
        <button
          gfButton
          variant="primary"
          type="submit"
          class="min-h-12"
          [disabled]="ctx().busy() || access().resendSeconds() > 0"
        >
          @if (ctx().busy()) {
            A enviar…
          } @else if (access().resendSeconds()) {
            Pedir outro link ({{ access().resendSeconds() }}s)
          } @else {
            {{ access().requested() ? 'Pedir outro link' : 'Enviar link de acesso' }}
          }
        </button>
      </form>
    }
  `,
})
export class PatientPortalSignIn {
  readonly ctx = input.required<PortalContext>();
  readonly access = input.required<PortalAccessState>();
  readonly errorTemplate = input.required<TemplateRef<unknown>>();
  private readonly emailInputRef = viewChild<ElementRef<HTMLInputElement>>('portalEmailInput');

  emailInput(): HTMLInputElement | undefined {
    return this.emailInputRef()?.nativeElement;
  }

  // Plain method: FormControl touched/invalid are not signals, so a computed would go stale.
  protected emailDescribedBy(): string | null {
    const access = this.access();
    const ids: string[] = [];
    if (this.ctx().error()) ids.push('portal-error');
    else if (!access.requested()) ids.push('portal-access-help');
    if (access.email.touched && access.email.invalid) ids.push('portal-email-error');
    return ids.length ? ids.join(' ') : null;
  }
}
