import { DOCUMENT } from '@angular/common';
import { HttpBackend, HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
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
import {
  AbstractControl,
  FormControl,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { catchError, firstValueFrom, map, of, switchMap } from 'rxjs';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import {
  buildAppointmentIcs,
  buildGoogleCalendarUrl,
  calendarEventFilename,
  downloadIcsFile,
  type CalendarAppointmentInput,
} from './calendar-export';
import { BookingProposal } from './booking-proposal';
import { decodeBookingResume, encodeBookingResume } from './booking-resume';
import {
  OnlineBookingApi,
  PortalPreIntakeView,
  PortalSessionPack,
  PortalRequestItem,
  PortalRequests,
  PortalRequestStatus,
  SavePortalPreIntakeRequest,
} from './online-booking-api';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import { clearAllBookingDrafts } from './public-booking';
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

interface CalendarActionMeta {
  event: CalendarAppointmentInput;
  googleUrl: string | null;
  accessibleWhen: string;
}

const nonBlankText = (control: AbstractControl): ValidationErrors | null =>
  (control.value ?? '').trim().length === 0 ? { blank: true } : null;

@Component({
  selector: 'gf-patient-portal',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    BookingPrivacy,
    BookingProposal,
    PublicHeader,
    PublicState,
    Icon,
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
              <a
                gfButton
                variant="quiet"
                [routerLink]="['/marcar', slug()]"
                [queryParams]="pendingResume() ? { retomar: pendingResume() } : {}"
                >Marcação online</a
              >
            }
          </header>
          @if (resumingBooking() && !session()) {
            @if (resumingSummary(); as summary) {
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
            @if (packs().length > 0 || packsError()) {
              <section gfCard class="flex flex-col gap-4 p-4" aria-labelledby="portal-packs-title">
                <h2 id="portal-packs-title" class="m-0 text-lg font-semibold">
                  Os meus packs de sessões
                </h2>
                @if (packsError()) {
                  <gf-alert tone="warning">
                    <div class="flex flex-wrap items-center justify-between gap-3">
                      <p class="m-0">
                        Não foi possível carregar os seus packs de sessões. Os pedidos e a pré-ficha
                        continuam disponíveis.
                      </p>
                      <button
                        gfButton
                        variant="secondary"
                        type="button"
                        [disabled]="packsLoading()"
                        (click)="retryPacks()"
                      >
                        Tentar novamente
                      </button>
                    </div>
                  </gf-alert>
                }
                @if (packs().length) {
                  <ul class="m-0 flex list-none flex-col gap-4 p-0">
                    @for (pack of packs(); track pack.id) {
                      <li
                        class="flex flex-col gap-3 border-t border-line pt-4 first:border-t-0 first:pt-0 sm:flex-row sm:items-center sm:justify-between"
                      >
                        <div class="min-w-0">
                          <div class="flex flex-wrap items-center gap-2">
                            <p class="m-0 font-semibold wrap-anywhere">{{ pack.packName }}</p>
                            @if (pack.expiringSoon) {
                              <gf-badge tone="warning">Expira em breve</gf-badge>
                            }
                          </div>
                          @if (pack.serviceName; as serviceName) {
                            <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                              {{ serviceName }}
                            </p>
                          }
                          <p class="m-0 mt-1 text-sm tabular-nums">
                            @if (pack.remainingSessions === 1) {
                              1 sessão disponível
                            } @else {
                              {{ pack.remainingSessions }} de {{ pack.totalSessions }} sessões
                              disponíveis
                            }
                          </p>
                          @if (packExpiryLabel(pack); as expiry) {
                            <p class="m-0 mt-1 text-sm text-muted">{{ expiry }}</p>
                          }
                        </div>
                        <a
                          gfButton
                          variant="secondary"
                          class="shrink-0 self-start"
                          [routerLink]="['/marcar', slug()]"
                          [queryParams]="pack.serviceId ? { servico: pack.serviceId } : {}"
                          >Marcar próxima sessão</a
                        >
                      </li>
                    }
                  </ul>
                }
              </section>
            }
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
                                @if (calendarActionsById().get(item.id); as meta) {
                                  <div class="mt-2 flex flex-wrap items-center gap-2">
                                    <button
                                      gfButton
                                      variant="quiet"
                                      type="button"
                                      (click)="downloadCalendarEvent(meta.event)"
                                    >
                                      <gf-icon name="calendar" />Adicionar ao calendário (.ics)<span
                                        class="sr-only"
                                      >
                                        — {{ meta.accessibleWhen }}</span
                                      >
                                    </button>
                                    @if (meta.googleUrl; as googleUrl) {
                                      <a
                                        gfButton
                                        variant="quiet"
                                        [href]="googleUrl"
                                        target="_blank"
                                        rel="noopener noreferrer"
                                      >
                                        <gf-icon name="externalLink" />Google Calendar<span
                                          class="sr-only"
                                        >
                                          — {{ meta.accessibleWhen }} (abre numa nova janela)</span
                                        >
                                      </a>
                                    }
                                  </div>
                                }
                                @if (
                                  requests()?.preIntakeEnabled &&
                                  item.status === 'Accepted' &&
                                  item.preIntakeStatus !== 'Submitted'
                                ) {
                                  <div class="mt-2">
                                    <button
                                      gfButton
                                      variant="secondary"
                                      type="button"
                                      (click)="openPreIntake(item)"
                                    >
                                      Preencher pré-ficha<span class="sr-only">
                                        — {{ appointmentRange(item, result.timeZone) }}</span
                                      >
                                    </button>
                                  </div>
                                }
                                @if (item.preIntakeStatus === 'Submitted') {
                                  <div class="mt-2 flex flex-wrap items-center gap-2">
                                    <gf-badge tone="info">Pré-ficha preenchida</gf-badge>
                                    <button
                                      gfButton
                                      variant="quiet"
                                      type="button"
                                      (click)="openPreIntake(item)"
                                    >
                                      Ver ou editar pré-ficha<span class="sr-only">
                                        — {{ appointmentRange(item, result.timeZone) }}</span
                                      >
                                    </button>
                                  </div>
                                }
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
                              @if (item.preIntakeStatus === 'Submitted') {
                                <div class="mt-2 flex flex-wrap items-center gap-2">
                                  <gf-badge tone="info">Pré-ficha preenchida</gf-badge>
                                  <button
                                    gfButton
                                    variant="quiet"
                                    type="button"
                                    (click)="openPreIntake(item)"
                                  >
                                    Ver pré-ficha<span class="sr-only">
                                      — {{ appointmentRange(item, result.timeZone) }}</span
                                    >
                                  </button>
                                </div>
                              }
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
              </div>
            } @else if (loadingRequests()) {
              <div class="flex flex-col gap-4">
                <gf-skeleton width="quarter" />
                <gf-skeleton shape="block" />
                <gf-skeleton shape="block" />
              </div>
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
            @if (showRequestsPagination()) {
              <nav class="flex flex-wrap items-center gap-2" aria-label="Páginas de pedidos">
                <button
                  gfButton
                  variant="secondary"
                  [disabled]="loadingRequests() || requestedPage() === 1"
                  (click)="selectRequestsPage(requestedPage() - 1)"
                >
                  Anterior
                </button>
                <span class="text-sm">Página {{ requestedPage() }}</span>
                <button
                  gfButton
                  variant="secondary"
                  [disabled]="loadingRequests() || !currentPageRequests()?.hasMore"
                  (click)="selectRequestsPage(requestedPage() + 1)"
                >
                  Seguinte
                </button>
              </nav>
            }
            @if (preIntakeFor()) {
              <section gfCard class="flex flex-col gap-4 p-5" aria-labelledby="pre-intake-title">
                <div class="flex flex-col gap-1">
                  <h2
                    #preIntakeHeading
                    id="pre-intake-title"
                    tabindex="-1"
                    class="m-0 text-lg font-semibold focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
                  >
                    Pré-ficha antes da consulta
                  </h2>
                  @if (preIntakeTargetLabel(); as target) {
                    <p class="m-0 text-sm text-muted">{{ target }}</p>
                  }
                </div>
                <p class="m-0 text-sm text-muted">
                  Opcional — ajuda o profissional a preparar a sua consulta.
                </p>
                @if (preIntakeNotice(); as notice) {
                  <gf-alert tone="success">{{ notice }}</gf-alert>
                }
                @if (preIntakeLoading()) {
                  <p role="status" class="m-0">A carregar a pré-ficha…</p>
                } @else {
                  @if (preIntakeError()) {
                    <gf-alert tone="danger">{{ preIntakeError() }}</gf-alert>
                    @if (preIntakeLoadFailed()) {
                      <div class="flex flex-wrap items-center gap-2">
                        <button
                          gfButton
                          variant="secondary"
                          type="button"
                          (click)="reloadPreIntake()"
                        >
                          Tentar novamente
                        </button>
                        <button gfButton variant="quiet" type="button" (click)="closePreIntake()">
                          Fechar
                        </button>
                      </div>
                    }
                  }
                  @if (preIntakeStale()) {
                    <button gfButton variant="secondary" type="button" (click)="reloadPreIntake()">
                      Recarregar
                    </button>
                  }
                  @if (preIntakeFormVisible()) {
                    <form
                      class="flex flex-col gap-4"
                      (submit)="$event.preventDefault(); savePreIntake()"
                    >
                      <label class="flex flex-col gap-1 text-sm font-medium">
                        Motivo principal da consulta
                        <textarea
                          gfField
                          rows="3"
                          maxlength="1000"
                          required
                          [formControl]="preIntakeMainReason"
                          [attr.aria-invalid]="
                            preIntakeMainReason.touched && preIntakeMainReason.invalid
                              ? 'true'
                              : null
                          "
                          [attr.aria-describedby]="
                            preIntakeMainReason.touched && preIntakeMainReason.invalid
                              ? 'pre-intake-main-reason-help pre-intake-main-reason-error'
                              : 'pre-intake-main-reason-help'
                          "
                        ></textarea>
                        <span
                          id="pre-intake-main-reason-help"
                          class="text-xs font-normal text-muted"
                          >Campo obrigatório.</span
                        >
                        @if (preIntakeMainReason.touched && preIntakeMainReason.invalid) {
                          <span
                            id="pre-intake-main-reason-error"
                            class="text-xs font-normal text-danger"
                            >Indique o motivo principal da consulta.</span
                          >
                        }
                      </label>
                      <label class="flex flex-col gap-1 text-sm font-medium">
                        Alergias ou contraindicações relevantes
                        <textarea
                          gfField
                          rows="3"
                          maxlength="1000"
                          [formControl]="preIntakeAllergies"
                          [attr.aria-invalid]="
                            preIntakeAllergies.touched && preIntakeAllergies.invalid ? 'true' : null
                          "
                        ></textarea>
                      </label>
                      <label class="flex flex-col gap-1 text-sm font-medium">
                        Medicação atual ou condições relevantes
                        <textarea
                          gfField
                          rows="3"
                          maxlength="1000"
                          [formControl]="preIntakeMedication"
                          [attr.aria-invalid]="
                            preIntakeMedication.touched && preIntakeMedication.invalid
                              ? 'true'
                              : null
                          "
                        ></textarea>
                      </label>
                      <label class="flex flex-col gap-1 text-sm font-medium">
                        Observações para o profissional
                        <textarea
                          gfField
                          rows="4"
                          maxlength="1500"
                          [formControl]="preIntakeNotes"
                          [attr.aria-invalid]="
                            preIntakeNotes.touched && preIntakeNotes.invalid ? 'true' : null
                          "
                        ></textarea>
                      </label>
                      <label class="flex min-h-10 cursor-pointer items-start gap-2 text-sm">
                        <input
                          type="checkbox"
                          [formControl]="preIntakeConsent"
                          class="mt-1 size-4 accent-brand-700 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
                        />
                        <span
                          >Confirmo que sou o titular ou representante legal autorizado e consinto
                          expressamente o tratamento destes dados de saúde para preparação da minha
                          consulta. Posso retirar este consentimento e limpar a pré-ficha a qualquer
                          momento antes da incorporação clínica.</span
                        >
                      </label>
                      <div class="flex flex-wrap items-center gap-2">
                        <button
                          gfButton
                          variant="primary"
                          type="submit"
                          [disabled]="preIntakeBusy()"
                        >
                          {{
                            preIntake()?.status === 'Submitted'
                              ? 'Atualizar pré-ficha'
                              : 'Guardar pré-ficha'
                          }}
                        </button>
                        @if (preIntake()?.canRevoke) {
                          @if (preIntakeConfirmRevoke()) {
                            <div
                              class="flex w-full flex-col gap-2 rounded-md border border-danger bg-danger-soft p-3"
                              role="group"
                              aria-label="Confirmar retirada do consentimento"
                            >
                              <p class="m-0 text-sm">
                                Ao retirar o consentimento, a pré-ficha é limpa de forma permanente
                                e os dados enviados não podem ser recuperados.
                              </p>
                              <div class="flex flex-wrap items-center gap-2">
                                <button
                                  gfButton
                                  variant="danger"
                                  type="button"
                                  [disabled]="preIntakeBusy()"
                                  (click)="confirmRevokePreIntake()"
                                >
                                  Confirmar limpeza
                                </button>
                                <button
                                  gfButton
                                  variant="quiet"
                                  type="button"
                                  [disabled]="preIntakeBusy()"
                                  (click)="cancelRevokePreIntake()"
                                >
                                  Cancelar
                                </button>
                              </div>
                            </div>
                          } @else {
                            <button
                              gfButton
                              variant="danger"
                              type="button"
                              [disabled]="preIntakeBusy()"
                              (click)="preIntakeConfirmRevoke.set(true)"
                            >
                              Retirar consentimento e limpar pré-ficha
                            </button>
                          }
                        }
                        <button gfButton variant="quiet" type="button" (click)="closePreIntake()">
                          Fechar
                        </button>
                      </div>
                    </form>
                  } @else if (preIntakeReadOnly(); as view) {
                    <dl class="m-0 flex flex-col gap-3 text-sm">
                      <div>
                        <dt class="font-medium text-ink">Motivo principal da consulta</dt>
                        <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
                          {{ view.mainReason }}
                        </dd>
                      </div>
                      @if (view.allergiesOrContraindications; as allergies) {
                        <div>
                          <dt class="font-medium text-ink">
                            Alergias ou contraindicações relevantes
                          </dt>
                          <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
                            {{ allergies }}
                          </dd>
                        </div>
                      }
                      @if (view.currentMedicationOrConditions; as medication) {
                        <div>
                          <dt class="font-medium text-ink">
                            Medicação atual ou condições relevantes
                          </dt>
                          <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">
                            {{ medication }}
                          </dd>
                        </div>
                      }
                      @if (view.additionalNotes; as notes) {
                        <div>
                          <dt class="font-medium text-ink">Observações para o profissional</dt>
                          <dd class="m-0 mt-1 wrap-anywhere whitespace-pre-line">{{ notes }}</dd>
                        </div>
                      }
                    </dl>
                    <div class="flex flex-wrap items-center gap-2">
                      @if (view.canRevoke) {
                        @if (preIntakeConfirmRevoke()) {
                          <div
                            class="flex w-full flex-col gap-2 rounded-md border border-danger bg-danger-soft p-3"
                            role="group"
                            aria-label="Confirmar retirada do consentimento"
                          >
                            <p class="m-0 text-sm">
                              Ao retirar o consentimento, a pré-ficha é limpa de forma permanente e
                              os dados enviados não podem ser recuperados.
                            </p>
                            <div class="flex flex-wrap items-center gap-2">
                              <button
                                gfButton
                                variant="danger"
                                type="button"
                                [disabled]="preIntakeBusy()"
                                (click)="confirmRevokePreIntake()"
                              >
                                Confirmar limpeza
                              </button>
                              <button
                                gfButton
                                variant="quiet"
                                type="button"
                                [disabled]="preIntakeBusy()"
                                (click)="cancelRevokePreIntake()"
                              >
                                Cancelar
                              </button>
                            </div>
                          </div>
                        } @else {
                          <button
                            gfButton
                            variant="danger"
                            type="button"
                            [disabled]="preIntakeBusy()"
                            (click)="preIntakeConfirmRevoke.set(true)"
                          >
                            Retirar consentimento e limpar pré-ficha
                          </button>
                        }
                      }
                      <button gfButton variant="quiet" type="button" (click)="closePreIntake()">
                        Fechar
                      </button>
                    </div>
                  } @else if (preIntake(); as view) {
                    @if (!preIntakeNotice()) {
                      <p class="m-0 text-sm text-muted">
                        @if (view.status === 'Revoked') {
                          Consentimento retirado e pré-ficha limpa.
                        } @else {
                          A pré-ficha já não está disponível para consulta.
                        }
                      </p>
                    }
                    <div class="flex flex-wrap items-center gap-2">
                      <button gfButton variant="quiet" type="button" (click)="closePreIntake()">
                        Fechar
                      </button>
                    </div>
                  }
                }
              </section>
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
            <p class="m-0 text-sm text-muted">
              O link é válido durante 15 minutos e só pode ser usado uma vez.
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
                <p class="m-0 mt-1 text-muted">
                  O link é válido durante 15 minutos e só pode ser usado uma vez.
                </p>
              </div>
            } @else {
              <p id="portal-access-help" class="m-0 text-muted">
                @if (resumingBooking()) {
                  Indique o seu email para entrar ou criar a sua Área de Cliente e concluir a
                  marcação.
                } @else {
                  Indique o seu email para receber um link de acesso aos seus pedidos.
                }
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
  readonly retomar = input<string>();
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
  protected readonly packs = signal<PortalSessionPack[]>([]);
  protected readonly packsError = signal(false);
  protected readonly packsLoading = signal(false);
  protected readonly loadedPage = signal<number | null>(null);
  protected readonly loadingRequests = signal(false);
  protected readonly requestsError = signal(false);
  protected readonly requestsStatus = signal('');
  protected readonly requestedPage = signal(1);
  protected readonly showRequestsPagination = signal(false);
  protected readonly proposalActions = signal<Readonly<Record<string, 'accept' | 'decline'>>>({});
  protected readonly proposalFeedback = signal<ProposalFeedback | null>(null);
  protected readonly preIntakeFor = signal<string | null>(null);
  protected readonly preIntakeLoading = signal(false);
  protected readonly preIntake = signal<PortalPreIntakeView | null>(null);
  protected readonly preIntakeError = signal('');
  protected readonly preIntakeBusy = signal(false);
  protected readonly preIntakeStale = signal(false);
  protected readonly preIntakeLoadFailed = signal(false);
  protected readonly preIntakeNotice = signal('');
  protected readonly preIntakeConfirmRevoke = signal(false);
  protected readonly preIntakeMainReason = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, nonBlankText, Validators.maxLength(1000)],
  });
  protected readonly preIntakeAllergies = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1000)],
  });
  protected readonly preIntakeMedication = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1000)],
  });
  protected readonly preIntakeNotes = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(1500)],
  });
  protected readonly preIntakeConsent = new FormControl(false, {
    nonNullable: true,
    validators: [Validators.requiredTrue],
  });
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
  protected readonly preIntakeFormVisible = computed(() => {
    if (this.preIntakeLoadFailed()) return false;
    const view = this.preIntake();
    return !view || (view.canEdit && view.status === 'Submitted');
  });
  protected readonly preIntakeReadOnly = computed(() => {
    const view = this.preIntake();
    return view && !view.canEdit && view.status === 'Submitted' ? view : null;
  });
  protected readonly preIntakeTargetLabel = computed(() => {
    const id = this.preIntakeFor();
    const result = this.currentPageRequests();
    const item = id && result ? result.items.find((entry) => entry.id === id) : undefined;
    return item && result
      ? `${item.serviceName} · ${this.appointmentRange(item, result.timeZone)}`
      : '';
  });
  protected readonly calendarActionsById = computed<ReadonlyMap<string, CalendarActionMeta>>(() => {
    const result = this.currentPageRequests();
    if (!result) return new Map();
    const now = Date.now();
    const origin = this.window?.location?.origin ?? '';
    const portalUrl = /^https?:\/\//.test(origin)
      ? `${origin}/marcar/${encodeURIComponent(this.slug())}/conta`
      : null;
    const clinicName = this.clinicName();
    const map = new Map<string, CalendarActionMeta>();
    for (const item of this.groupedRequests().upcoming) {
      if (item.status !== 'Accepted') continue;
      const startMs = Date.parse(item.startsAt);
      if (Number.isNaN(startMs) || startMs < now) continue;
      const event: CalendarAppointmentInput = {
        id: item.id,
        clinicName,
        practitionerName: item.practitionerName,
        startsAt: item.startsAt,
        endsAt: item.endsAt ?? null,
        timeZone: result.timeZone ?? null,
        portalUrl,
      };
      map.set(item.id, {
        event,
        googleUrl: buildGoogleCalendarUrl(event),
        accessibleWhen: this.appointmentRange(item, result.timeZone),
      });
    }
    return map;
  });
  protected readonly requestStatuses = requestStatuses;
  private readonly requestsHeading = viewChild<ElementRef<HTMLHeadingElement>>('requestsHeading');
  private readonly preIntakeHeading = viewChild<ElementRef<HTMLHeadingElement>>('preIntakeHeading');
  protected linkToken: string | null = null;
  protected readonly pendingResume = signal<string | null>(null);
  protected readonly resumingBooking = computed(() => decodeBookingResume(this.pendingResume()));
  protected readonly resumingSummary = computed(() => {
    const resume = this.resumingBooking();
    if (!resume) return null;
    const ctx = this.publicContext();
    const sameSlug = !!ctx && ctx.slug === this.slug();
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
  private readonly destroy = inject(DestroyRef);
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly portalSync = inject(PatientPortalSessionSync);
  private readonly api = inject(OnlineBookingApi);
  private readonly router = inject(Router);
  private sessionGeneration = 0;
  private requestsGeneration = 0;
  // The portal has its own cookie and antiforgery identity.
  private readonly http = new HttpClient(inject(HttpBackend));
  protected readonly crash = inject(PublicCrashState);
  private readonly publicContext = toSignal(
    toObservable(this.slug).pipe(
      switchMap((slug) =>
        this.api.page(slug).pipe(
          map(({ clinicName, privacyNotice, services, practitioners, timeZone }) => ({
            slug,
            clinicName,
            privacyNotice: privacyNotice ?? null,
            bookingAvailable: true,
            services: services ?? [],
            practitioners: practitioners ?? [],
            timeZone: timeZone ?? null,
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
                  timeZone: null as string | null,
                })),
                catchError(() =>
                  of({
                    slug,
                    clinicName: null,
                    privacyNotice: null,
                    bookingAvailable: false,
                    services: [] as { id: string; name: string }[],
                    practitioners: [] as { id: string; name: string }[],
                    timeZone: null as string | null,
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
              timeZone: null as string | null,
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
  private readonly title = inject(Title);
  private readonly syncTitle = effect(() => {
    const clinicName = this.clinicName();
    if (clinicName) this.title.setTitle(`Área de cliente · ${clinicName}`);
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
    this.captureResume(this.retomar());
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
    if (this.linkToken) this.checking.set(false);
    else void this.restore();
  }

  ngOnChanges(changes: SimpleChanges<PatientPortal>): void {
    if (changes['retomar']) this.captureResume(this.retomar());
    if (!changes['slug'] || changes['slug'].firstChange) return;
    this.linkToken = null;
    this.pendingResume.set(null);
    this.captureResume(this.retomar());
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
      const bookingResume = this.pendingResume();
      await firstValueFrom(
        this.http.post<void>(
          this.endpoint() + '/link',
          bookingResume ? { email: this.email.value, bookingResume } : { email: this.email.value },
          { headers },
        ),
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
      this.linkToken = null;
      if (await this.returnToBookingIfResuming(generation, slug)) return;
      this.clearSession();
      if (this.slug() === slug) {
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
      clearAllBookingDrafts();
      this.portalSync.broadcastLogout();
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        clearAllBookingDrafts();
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

  protected downloadCalendarEvent(event: CalendarAppointmentInput): void {
    const ics = buildAppointmentIcs(event);
    if (!ics) {
      this.error.set('Não foi possível gerar o ficheiro de calendário. Tente novamente.');
      return;
    }
    this.error.set('');
    try {
      downloadIcsFile(calendarEventFilename(event.id), ics);
    } catch {
      this.error.set('Não foi possível descarregar o ficheiro de calendário. Tente novamente.');
    }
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

  protected async openPreIntake(item: PortalRequestItem): Promise<void> {
    if (this.busy() || this.preIntakeBusy()) return;
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.preIntakeFor.set(item.id);
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeNotice.set('');
    this.preIntakeConfirmRevoke.set(false);
    this.preIntakeLoading.set(true);
    this.resetPreIntakeForm();
    try {
      const view = await firstValueFrom(
        this.api.portalPreIntake(slug, item.id).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || this.preIntakeFor() !== item.id) return;
      this.preIntake.set(view);
      if (view && view.status === 'Submitted') {
        this.preIntakeMainReason.setValue(view.mainReason ?? '');
        this.preIntakeAllergies.setValue(view.allergiesOrContraindications ?? '');
        this.preIntakeMedication.setValue(view.currentMedicationOrConditions ?? '');
        this.preIntakeNotes.setValue(view.additionalNotes ?? '');
        this.preIntakeConsent.setValue(true);
      }
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
        this.closePreIntake();
      } else {
        this.preIntakeError.set('Não foi possível carregar a pré-ficha. Tente novamente.');
        this.preIntakeLoadFailed.set(true);
      }
    } finally {
      if (this.isCurrentSession(generation, slug) && this.preIntakeFor() === item.id) {
        this.preIntakeLoading.set(false);
        this.focusPreIntakeHeading();
      }
    }
  }

  protected closePreIntake(): void {
    this.preIntakeFor.set(null);
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoading.set(false);
    this.preIntakeBusy.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeNotice.set('');
    this.preIntakeConfirmRevoke.set(false);
    this.resetPreIntakeForm();
  }

  private focusPreIntakeHeading(): void {
    setTimeout(() => {
      const heading = this.preIntakeHeading()?.nativeElement;
      if (!heading) return;
      heading.focus({ preventScroll: true });
      heading.scrollIntoView?.({ block: 'start' });
    });
  }

  private resetPreIntakeForm(): void {
    this.preIntakeMainReason.setValue('');
    this.preIntakeAllergies.setValue('');
    this.preIntakeMedication.setValue('');
    this.preIntakeNotes.setValue('');
    this.preIntakeConsent.setValue(false);
    this.preIntakeMainReason.markAsPristine();
    this.preIntakeAllergies.markAsPristine();
    this.preIntakeMedication.markAsPristine();
    this.preIntakeNotes.markAsPristine();
    this.preIntakeConsent.markAsPristine();
  }

  protected async savePreIntake(): Promise<void> {
    const token = this.session();
    const appointmentId = this.preIntakeFor();
    if (!token || !appointmentId || this.preIntakeBusy()) return;
    this.preIntakeMainReason.markAsTouched();
    this.preIntakeConsent.markAsTouched();
    if (this.preIntakeMainReason.invalid || this.preIntakeConsent.invalid) {
      this.preIntakeError.set('Preencha o motivo principal e confirme o consentimento.');
      return;
    }
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.preIntakeBusy.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeNotice.set('');
    const version = this.preIntake()?.version ?? 0;
    const body: SavePortalPreIntakeRequest = {
      mainReason: this.preIntakeMainReason.value.trim(),
      allergiesOrContraindications: this.preIntakeAllergies.value.trim() || null,
      currentMedicationOrConditions: this.preIntakeMedication.value.trim() || null,
      additionalNotes: this.preIntakeNotes.value.trim() || null,
      consentAccepted: true,
      version,
    };
    try {
      const view = await firstValueFrom(
        this.api
          .savePortalPreIntake(slug, appointmentId, body, token)
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      this.preIntakeNotice.set('Pré-ficha guardada.');
      this.updatePreIntakeStatus(appointmentId, 'Submitted');
      this.preIntakeConsent.setValue(true);
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse) {
        if (error.status === 401) {
          this.clearSession();
          this.portalSync.broadcastLogout();
          this.error.set('A sessão terminou. Peça um novo link de acesso.');
          this.closePreIntake();
        } else if (error.status === 409) {
          this.preIntakeError.set(
            'Não foi possível guardar: a pré-ficha já não pode ser alterada ou a consulta não está disponível.',
          );
        } else if (error.status === 412) {
          this.preIntakeError.set(
            'A pré-ficha foi alterada noutro local. Recarregue para continuar.',
          );
          this.preIntakeStale.set(true);
        } else if (error.status === 429) {
          this.preIntakeError.set('Fez vários pedidos. Aguarde um minuto e volte a tentar.');
        } else {
          this.preIntakeError.set('Não foi possível guardar a pré-ficha. Tente novamente.');
        }
      } else {
        this.preIntakeError.set('Não foi possível guardar a pré-ficha. Tente novamente.');
      }
    } finally {
      if (this.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeBusy.set(false);
      }
    }
  }

  protected confirmRevokePreIntake(): void {
    this.preIntakeConfirmRevoke.set(false);
    void this.revokePreIntake();
  }

  protected cancelRevokePreIntake(): void {
    this.preIntakeConfirmRevoke.set(false);
  }

  protected async revokePreIntake(): Promise<void> {
    const token = this.session();
    const appointmentId = this.preIntakeFor();
    if (!token || !appointmentId || this.preIntakeBusy()) return;
    const slug = this.slug();
    const generation = this.sessionGeneration;
    const version = this.preIntake()?.version ?? 0;
    this.preIntakeBusy.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeNotice.set('');
    try {
      const view = await firstValueFrom(
        this.api
          .revokePortalPreIntake(slug, appointmentId, version, token)
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      this.preIntakeNotice.set('Consentimento retirado e pré-ficha limpa.');
      this.updatePreIntakeStatus(appointmentId, 'Revoked');
      this.resetPreIntakeForm();
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse) {
        if (error.status === 401) {
          this.clearSession();
          this.portalSync.broadcastLogout();
          this.error.set('A sessão terminou. Peça um novo link de acesso.');
          this.closePreIntake();
        } else if (error.status === 409) {
          this.preIntakeError.set(
            'Não foi possível retirar o consentimento: a pré-ficha já não está disponível. Atualize os pedidos.',
          );
        } else if (error.status === 412) {
          this.preIntakeError.set(
            'A pré-ficha foi alterada noutro local. Recarregue para continuar.',
          );
          this.preIntakeStale.set(true);
        } else if (error.status === 429) {
          this.preIntakeError.set('Fez vários pedidos. Aguarde um minuto e volte a tentar.');
        } else {
          this.preIntakeError.set('Não foi possível retirar o consentimento. Tente novamente.');
        }
      } else {
        this.preIntakeError.set('Não foi possível retirar o consentimento. Tente novamente.');
      }
    } finally {
      if (this.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeBusy.set(false);
      }
    }
  }

  protected async reloadPreIntake(): Promise<void> {
    const slug = this.slug();
    const appointmentId = this.preIntakeFor();
    if (!appointmentId) return;
    const generation = this.sessionGeneration;
    this.preIntakeLoading.set(true);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoadFailed.set(false);
    try {
      const view = await firstValueFrom(
        this.api.portalPreIntake(slug, appointmentId).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || this.preIntakeFor() !== appointmentId) return;
      this.preIntake.set(view);
      if (view && view.status === 'Submitted') {
        this.preIntakeMainReason.setValue(view.mainReason ?? '');
        this.preIntakeAllergies.setValue(view.allergiesOrContraindications ?? '');
        this.preIntakeMedication.setValue(view.currentMedicationOrConditions ?? '');
        this.preIntakeNotes.setValue(view.additionalNotes ?? '');
        this.preIntakeConsent.setValue(true);
      } else {
        this.resetPreIntakeForm();
      }
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
        this.closePreIntake();
      } else {
        this.preIntakeError.set('Não foi possível carregar a pré-ficha. Tente novamente.');
        this.preIntakeLoadFailed.set(true);
      }
    } finally {
      if (this.isCurrentSession(generation, slug) && this.preIntakeFor() === appointmentId) {
        this.preIntakeLoading.set(false);
      }
    }
  }

  private updatePreIntakeStatus(
    appointmentId: string,
    status: 'None' | 'Submitted' | 'Revoked',
  ): void {
    this.requests.update((r) => {
      if (!r) return r;
      return {
        ...r,
        items: r.items.map((i) => (i.id === appointmentId ? { ...i, preIntakeStatus: status } : i)),
      };
    });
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
      if (await this.returnToBookingIfResuming(generation, slug)) return;
      void this.loadRequests(1);
      void this.loadPacks();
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
    this.closePreIntake();
    void this.loadRequests(page);
  }

  protected refreshRequests(): void {
    if (!this.session() || this.loadingRequests() || this.busy()) return;
    this.requestsHeading()?.nativeElement.focus();
    void this.loadRequests(this.requestedPage(), true);
  }

  protected retryPacks(): void {
    if (!this.session() || this.packsLoading()) return;
    void this.loadPacks();
  }

  private async loadPacks(): Promise<void> {
    if (!this.session()) return;
    const slug = this.slug();
    const generation = this.sessionGeneration;
    this.packsLoading.set(true);
    this.packsError.set(false);
    try {
      const result = await firstValueFrom(
        this.api.portalPacks(slug).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug)) return;
      this.packs.set(result);
    } catch (error) {
      if (!this.isCurrentSession(generation, slug)) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearSession();
        this.portalSync.broadcastLogout();
        this.error.set('A sessão terminou. Peça um novo link de acesso.');
      } else {
        this.packs.set([]);
        this.packsError.set(true);
      }
    } finally {
      if (this.isCurrentSession(generation, slug)) this.packsLoading.set(false);
    }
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
    this.requestsStatus.set(
      keepingCurrentPage
        ? 'A atualizar os pedidos…'
        : this.showRequestsPagination()
          ? `A carregar página ${page}…`
          : 'A carregar os pedidos…',
    );
    try {
      const result = await firstValueFrom(
        this.http
          .get<PortalRequests>(this.endpoint() + '/requests', { params: { page } })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (!this.isCurrentSession(generation, slug) || reqGen !== this.requestsGeneration) return;
      this.requests.set(result);
      this.loadedPage.set(page);
      this.showRequestsPagination.set(page > 1 || result.hasMore);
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

  protected packExpiryLabel(pack: PortalSessionPack): string | null {
    if (!pack.expiresAt) return null;
    const zone = this.portalTimeZone();
    if (!zone) return null;
    try {
      return `Válido até ${capitalizeLabel(dateLabel(localDate(pack.expiresAt, zone)))}`;
    } catch {
      return null;
    }
  }

  private portalTimeZone(): string | null {
    const result = this.currentPageRequests();
    if (result?.timeZone) return result.timeZone;
    const ctx = this.publicContext();
    return ctx && ctx.slug === this.slug() && ctx.timeZone ? ctx.timeZone : null;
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
    this.packs.set([]);
    this.packsError.set(false);
    this.packsLoading.set(false);
    this.loadedPage.set(null);
    this.checking.set(false);
    this.sessionCheckFailed.set(false);
    this.loadingRequests.set(false);
    this.requestsError.set(false);
    this.requestsStatus.set('');
    this.requestedPage.set(1);
    this.showRequestsPagination.set(false);
    this.proposalActions.set({});
    this.proposalFeedback.set(null);
    this.error.set('');
    this.preIntakeFor.set(null);
    this.preIntake.set(null);
    this.preIntakeError.set('');
    this.preIntakeStale.set(false);
    this.preIntakeLoading.set(false);
    this.preIntakeBusy.set(false);
    this.preIntakeLoadFailed.set(false);
    this.preIntakeNotice.set('');
    this.preIntakeConfirmRevoke.set(false);
    this.resetPreIntakeForm();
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

  private captureResume(value: string | null | undefined): void {
    const decoded = decodeBookingResume(value);
    if (!decoded) return;
    const encoded = encodeBookingResume(decoded);
    if (encoded) this.pendingResume.set(encoded);
  }

  private scrubSecretFromUrl(): void {
    const location = this.window?.location;
    if (!location) return;
    const url = new URL(location.href);
    url.hash = '';
    this.window?.history.replaceState(this.window.history.state, '', url.pathname + url.search);
  }

  private clearResumeFromUrl(): void {
    const location = this.window?.location;
    if (!location) return;
    const url = new URL(location.href);
    if (!url.searchParams.has('retomar')) return;
    url.searchParams.delete('retomar');
    this.window?.history.replaceState(
      this.window.history.state,
      '',
      url.pathname + url.search + url.hash,
    );
  }

  private async returnToBookingIfResuming(generation: number, slug: string): Promise<boolean> {
    const resume = this.pendingResume();
    if (!resume || !this.isCurrentSession(generation, slug)) return false;
    this.pendingResume.set(null);
    this.clearResumeFromUrl();
    await this.router.navigate(['/marcar', slug], {
      queryParams: { retomar: resume },
      replaceUrl: true,
    });
    return true;
  }
}
