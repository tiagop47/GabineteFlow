import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  OnChanges,
  OnInit,
  SimpleChanges,
  viewChild,
} from '@angular/core';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import type { CalendarAppointmentInput } from './calendar-export';
import { PortalContext } from './patient-portal-context';
import { PatientPortalEquipment, PortalEquipmentState } from './patient-portal-equipment';
import { PatientPortalHistory } from './patient-portal-history';
import { PatientPortalPacks, PortalPacksState } from './patient-portal-packs';
import { PortalPreIntakeState } from './patient-portal-pre-intake';
import { PatientPortalPreIntake } from './patient-portal-pre-intake-card';
import { PortalRequestsState } from './patient-portal-requests';
import { PatientPortalRequests } from './patient-portal-requests-card';
import { PatientPortalSignIn, PortalAccessState } from './patient-portal-sign-in';
import { clearAllBookingDrafts } from './public-booking-draft';
import { PublicHeader } from './public-chrome';
import { PublicState } from './public-state';

/**
 * Área de cliente container: owns the session lifecycle and wires the use-case states
 * (sign-in, requests, pre-intake, packs, equipment) to their cards.
 */
@Component({
  selector: 'gf-patient-portal',
  imports: [
    UnsavedLeaveDialog,
    NgTemplateOutlet,
    BookingPrivacy,
    PublicHeader,
    PublicState,
    Icon,
    PatientPortalSignIn,
    PatientPortalPacks,
    PatientPortalRequests,
    PatientPortalPreIntake,
    PatientPortalHistory,
    PatientPortalEquipment,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  template: `
    @if (crash.crashed()) {
      <gf-public-state
        kind="unexpected"
        [slug]="slug()"
        [clinicName]="ctx.clinicName()"
        (retry)="reloadPage()"
      />
    } @else {
      <gf-public-header
        [slug]="slug()"
        [clinicName]="ctx.clinicName()"
        [backToHome]="true"
        [compact]="true"
      >
        @if (session()) {
          <button
            gfButton
            variant="secondary"
            type="button"
            class="size-11 min-h-11 shrink-0 p-0!"
            aria-label="Terminar sessão"
            title="Terminar sessão"
            [disabled]="ctx.busy()"
            [attr.aria-busy]="ctx.busy() ? 'true' : null"
            (click)="logout()"
          >
            <gf-icon name="logout" />
          </button>
        }
      </gf-public-header>
      <main
        id="main"
        tabindex="-1"
        class="mx-auto flex flex-col gap-4 px-4 py-6 sm:px-6 md:py-8"
        [class.max-w-lg]="!session()"
        [class.max-w-3xl]="session()"
      >
        @if (session() && !ctx.checking()) {
          <header class="flex flex-col gap-1">
            <h1 class="m-0 text-2xl font-semibold tracking-tight sm:text-3xl">Área de cliente</h1>
            @if (ctx.sessionEmail(); as email) {
              <p class="m-0 text-sm wrap-anywhere text-muted">Sessão com {{ email }}</p>
            }
          </header>
          <ng-container [ngTemplateOutlet]="portalError" />
          @if (packs.packsLoading() || packs.packs().length > 0 || packs.packsError()) {
            <section
              gfCard
              gfPortalPacks
              class="flex flex-col gap-4 p-4"
              aria-labelledby="portal-packs-title"
              [ctx]="ctx"
              [packs]="packs"
            ></section>
          }
          <section
            gfCard
            gfPortalRequests
            class="flex flex-col gap-4 p-4 sm:p-6"
            aria-labelledby="portal-requests-title"
            [ctx]="ctx"
            [requests]="requests"
            [preIntake]="preIntake"
          ></section>
          <ng-container [ngTemplateOutlet]="preIntakeCard" />
          @if (requests.currentPageRequests(); as result) {
            @if (requests.groupedRequests().past.length) {
              <section
                gfCard
                gfPortalHistory
                class="flex flex-col gap-2 p-4 sm:p-6"
                aria-labelledby="portal-past-title"
                [attr.aria-busy]="requests.refreshingRequests() ? 'true' : null"
                [ctx]="ctx"
                [requests]="requests"
                [preIntake]="preIntake"
                [timeZone]="result.timeZone"
              ></section>
            }
          }
          @if (requests.showRequestsPagination()) {
            <nav class="flex flex-wrap items-center gap-2" aria-label="Páginas de pedidos">
              <button
                gfButton
                variant="secondary"
                [disabled]="requests.loadingRequests() || requests.requestedPage() === 1"
                (click)="requests.selectRequestsPage(requests.requestedPage() - 1)"
              >
                Anterior
              </button>
              <span class="text-sm">Página {{ requests.requestedPage() }}</span>
              <button
                gfButton
                variant="secondary"
                [disabled]="requests.loadingRequests() || !requests.currentPageRequests()?.hasMore"
                (click)="requests.selectRequestsPage(requests.requestedPage() + 1)"
              >
                Seguinte
              </button>
            </nav>
          }
          @if (
            equipment.equipmentLoading() ||
            equipment.equipmentError() ||
            equipment.equipment().length
          ) {
            <section
              gfCard
              gfPortalEquipment
              class="flex flex-col gap-4 p-4 sm:p-6"
              aria-labelledby="portal-equipment-title"
              [ctx]="ctx"
              [equipment]="equipment"
            ></section>
          }
          <gf-booking-privacy [notice]="ctx.privacyNotice()" />
        } @else {
          <section
            gfCard
            gfPortalSignIn
            class="flex flex-col gap-6 p-5 shadow-card sm:p-8"
            aria-labelledby="portal-title"
            [ctx]="ctx"
            [access]="access"
            [errorTemplate]="portalError"
          ></section>
          @if (preIntake.expiredDraft()) {
            <ng-container [ngTemplateOutlet]="preIntakeCard" />
          }
        }
      </main>
      <ng-template #preIntakeCard>
        @if (preIntake.preIntakeFor()) {
          <section
            gfCard
            gfPortalPreIntake
            class="flex flex-col gap-4 p-5"
            aria-labelledby="pre-intake-title"
            [preIntake]="preIntake"
            [requests]="requests"
          ></section>
        }
      </ng-template>
      <ng-template #portalError>
        @if (ctx.error(); as message) {
          <p
            id="portal-error"
            role="alert"
            class="m-0 rounded-md bg-danger-soft p-3 text-sm text-danger"
          >
            {{ message }}
          </p>
        }
      </ng-template>
    }
    <gf-unsaved-leave-dialog [departure]="departure" />
  `,
})
export class PatientPortal implements OnInit, OnChanges {
  readonly slug = input.required<string>();
  readonly retomar = input<string>();

  private readonly requestsCard = viewChild(PatientPortalRequests);
  private readonly preIntakeCard = viewChild(PatientPortalPreIntake);
  private readonly signInCard = viewChild(PatientPortalSignIn);

  protected readonly ctx = new PortalContext(this.slug);
  protected readonly requests: PortalRequestsState = new PortalRequestsState(this.ctx, {
    focusHeading: () => this.requestsCard()?.focusHeading(),
    closePreIntake: (afterClose) => this.preIntake.requestClose(afterClose),
  });
  protected readonly preIntake = new PortalPreIntakeState(this.ctx, this.requests, {
    heading: () => this.preIntakeCard()?.heading(),
    form: () => this.preIntakeCard()?.form(),
  });
  protected readonly packs = new PortalPacksState(this.ctx, this.requests);
  protected readonly equipment = new PortalEquipmentState(this.ctx);
  protected readonly access = new PortalAccessState(this.ctx, {
    restore: () => this.restore(),
    emailInput: () => this.signInCard()?.emailInput(),
  });
  // Same signal as the context; kept here for the header, layout and tests.
  protected readonly session = this.ctx.session;
  protected readonly departure = new DraftDeparture();

  hasUnsavedChanges(): boolean {
    return this.preIntake.hasUnsavedChanges();
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected readonly crash = inject(PublicCrashState);

  private readonly title = inject(Title);
  private readonly syncTitle = effect(() => {
    const clinicName = this.ctx.clinicName();
    if (clinicName) this.title.setTitle(`Área de cliente · ${clinicName}`);
  });

  ngOnInit(): void {
    this.crash.reset();
    const unsubscribePortalSync = this.ctx.portalSync.onEvent((event) => {
      this.ctx.clearSession();
      if (event.type === 'changed' && (!event.slug || event.slug === this.slug())) {
        void this.restore(false);
      }
    });
    this.ctx.destroy.onDestroy(() => unsubscribePortalSync());

    this.access.captureResume(this.retomar());
    this.access.readLinkFromUrl();
    if (this.access.linkToken) this.ctx.checking.set(false);
    else void this.restore();
  }

  ngOnChanges(changes: SimpleChanges<PatientPortal>): void {
    if (changes['retomar']) this.access.captureResume(this.retomar());
    if (!changes['slug'] || changes['slug'].firstChange) return;
    this.access.linkToken = null;
    this.access.pendingResume.set(null);
    this.access.captureResume(this.retomar());
    this.ctx.clearSession();
    void this.restore();
  }

  protected async logout(): Promise<void> {
    const ctx = this.ctx;
    const token = ctx.session();
    if (!token || ctx.busy()) return;
    ctx.busy.set(true);
    ctx.error.set('');
    try {
      await firstValueFrom(
        ctx.http.post<void>('/api/patient-portal/session/logout', null, {
          headers: { 'X-CSRF-TOKEN': token },
          context: ctx.anonymousContext(),
        }),
      );
      this.endSessionEverywhere();
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) this.endSessionEverywhere();
      else ctx.error.set('Não foi possível terminar a sessão. Tente novamente.');
    } finally {
      ctx.busy.set(false);
    }
  }

  protected downloadCalendarEvent(event: CalendarAppointmentInput): void {
    this.requests.downloadCalendarEvent(event);
  }

  protected reloadPage(): void {
    this.crash.reset();
    this.ctx.window?.location.reload();
  }

  private endSessionEverywhere(): void {
    this.ctx.clearSession();
    clearAllBookingDrafts();
    this.ctx.portalSync.broadcastLogout();
  }

  private async restore(showError = true): Promise<void> {
    const ctx = this.ctx;
    const slug = ctx.slug();
    const generation = ctx.generation;
    ctx.checking.set(true);
    ctx.sessionCheckFailed.set(false);
    try {
      const response = await firstValueFrom(
        ctx.http
          .get<{ token: string; contact?: { email?: string | null } | null }>(ctx.endpoint(), {
            context: ctx.anonymousContext(),
          })
          .pipe(takeUntilDestroyed(ctx.destroy)),
      );
      if (!ctx.isCurrentSession(generation, slug)) return;
      ctx.session.set(response.token);
      ctx.sessionEmail.set(response.contact?.email ?? null);
      if (await this.access.returnToBookingIfResuming(generation, slug)) return;
      void this.requests.loadRequests(1);
      void this.packs.loadPacks();
      void this.equipment.loadEquipment();
    } catch (error) {
      if (!ctx.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        ctx.clearSession();
      } else {
        ctx.sessionCheckFailed.set(true);
        if (showError) ctx.error.set('Não foi possível verificar a sessão. Tente novamente.');
      }
    } finally {
      if (ctx.isCurrentSession(generation, slug)) ctx.checking.set(false);
    }
  }
}
