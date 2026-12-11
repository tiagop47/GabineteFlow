import { ChangeDetectionStrategy, Component, ElementRef, input, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingContactLine } from './booking-contact-line';
import { BookingProposal } from './booking-proposal';
import type { PortalContext } from './patient-portal-context';
import { appointmentRange, displayStartsAt } from './patient-portal-helpers';
import type { PortalPreIntakeState } from './patient-portal-pre-intake';
import type { PortalRequestsState } from './patient-portal-requests';

/** «Os meus pedidos»: upcoming requests, proposals to answer and calendar export. */
@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalRequests]',
  imports: [RouterLink, BookingContactLine, BookingProposal, Icon, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let state = requests();
    <div class="flex flex-wrap items-center justify-between gap-3 border-b border-line pb-4">
      <h2
        #requestsHeading
        id="portal-requests-title"
        tabindex="-1"
        class="m-0 text-xl font-semibold tracking-tight focus-visible:outline-brand-700"
      >
        Os meus pedidos
      </h2>
      <div class="flex flex-wrap items-center gap-2">
        <button
          gfButton
          variant="secondary"
          [disabled]="state.loadingRequests() || ctx().busy()"
          [attr.aria-busy]="state.loadingRequests() ? 'true' : null"
          (click)="state.refreshRequests()"
        >
          {{ state.refreshingRequests() ? 'A atualizar…' : 'Atualizar pedidos' }}
        </button>
        @if (ctx().bookingAvailable()) {
          <a
            gfButton
            [variant]="
              state.hasActionableProposal() || preIntake().preIntakeFormVisible()
                ? 'secondary'
                : 'primary'
            "
            [routerLink]="['/marcar', ctx().slug()]"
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
      [class]="state.requestsStatus() ? 'm-0 text-sm text-muted' : 'sr-only'"
    >
      {{ state.requestsStatus() }}
    </p>
    @if (state.proposalFeedback(); as feedback) {
      <gf-alert [tone]="feedback.tone">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <p class="m-0">{{ feedback.message }}</p>
          @if (feedback.rebookParams && ctx().bookingAvailable()) {
            <a
              gfButton
              variant="secondary"
              [routerLink]="['/marcar', ctx().slug()]"
              [queryParams]="feedback.rebookParams"
            >
              Procurar outro horário
            </a>
          }
        </div>
      </gf-alert>
    }
    @if (state.currentPageRequests(); as result) {
      @if (state.requestsError()) {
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
            [disabled]="state.loadingRequests() || ctx().busy()"
            (click)="state.refreshRequests()"
          >
            Tentar novamente
          </button>
        </div>
      }
      <div
        class="flex flex-col gap-6"
        [attr.aria-busy]="state.refreshingRequests() ? 'true' : null"
      >
        @if (result.items.length) {
          @if (state.groupedRequests().upcoming.length) {
            <section class="flex flex-col gap-2" aria-labelledby="portal-upcoming-title">
              <h3 id="portal-upcoming-title" class="m-0 text-sm font-semibold text-muted">
                Próximas
              </h3>
              <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
                @for (item of state.groupedRequests().upcoming; track item.id) {
                  @let view = state.requestViews().get(item.id);
                  @if (view?.actionable && item.proposedStartsAt) {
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
                        [busyAction]="state.proposalBusyAction(item.id)"
                        [disabled]="ctx().busy() || state.loadingRequests()"
                        (accepted)="state.respondToProposal(item, 'accept')"
                        (declined)="state.respondToProposal(item, 'decline')"
                      />
                    </li>
                  } @else {
                    <li class="min-w-0 py-4">
                      <div class="w-full min-w-0">
                        <div data-request-heading class="flex items-start justify-between gap-3">
                          <p class="m-0 min-w-0 font-semibold wrap-anywhere">
                            {{ item.serviceName }}
                          </p>
                          <gf-badge class="shrink-0" [tone]="view?.badge?.tone ?? 'neutral'">
                            {{ view?.badge?.label }}
                          </gf-badge>
                        </div>
                        <time
                          class="mt-1 block text-sm tabular-nums"
                          [attr.datetime]="displayStartsAt(item)"
                        >
                          {{ appointmentRange(item, result.timeZone) }}
                        </time>
                        <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
                          {{ item.practitionerName }}
                        </p>
                        @if (state.calendarActionsById().get(item.id); as meta) {
                          <div class="mt-3 flex flex-col gap-2 sm:flex-row">
                            <button
                              gfButton
                              variant="secondary"
                              type="button"
                              (click)="state.downloadCalendarEvent(meta.event)"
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
                                variant="secondary"
                                [href]="googleUrl"
                                target="_blank"
                                rel="noopener noreferrer"
                              >
                                <gf-icon name="externalLink" />Google Calendar<span class="sr-only">
                                  — {{ meta.accessibleWhen }} (abre numa nova janela)</span
                                >
                              </a>
                            }
                          </div>
                        }
                        @if (
                          state.requests()?.preIntakeEnabled &&
                          item.status === 'Accepted' &&
                          item.preIntakeStatus !== 'Submitted'
                        ) {
                          <div class="mt-2">
                            <button
                              gfButton
                              variant="secondary"
                              type="button"
                              (click)="preIntake().openPreIntake(item)"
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
                              (click)="preIntake().openPreIntake(item)"
                            >
                              Ver ou editar pré-ficha<span class="sr-only">
                                — {{ appointmentRange(item, result.timeZone) }}</span
                              >
                            </button>
                          </div>
                        }
                      </div>
                    </li>
                  }
                }
              </ul>
              <gf-booking-contact-line [slug]="ctx().slug()" [clinicName]="ctx().clinicName()" />
            </section>
          } @else {
            <gf-empty-state title="Sem pedidos próximos" />
          }
        } @else if (state.requestedPage() === 1) {
          <gf-empty-state
            title="Ainda não tem pedidos"
            description="Os pedidos de marcação que fizer nesta Área de cliente aparecem aqui."
          />
        } @else {
          <gf-empty-state title="Não há mais pedidos nesta página" />
        }
      </div>
    } @else if (state.loadingRequests()) {
      <div class="flex flex-col gap-4">
        <gf-skeleton width="quarter" />
        <gf-skeleton shape="block" />
        <gf-skeleton shape="block" />
      </div>
    } @else if (state.requestsError()) {
      <p role="alert" class="m-0 text-danger">Não foi possível carregar os pedidos.</p>
      <button
        gfButton
        variant="secondary"
        class="self-start"
        [disabled]="state.loadingRequests() || ctx().busy()"
        (click)="state.selectRequestsPage(state.requestedPage())"
      >
        Tentar novamente
      </button>
    }
  `,
})
export class PatientPortalRequests {
  readonly ctx = input.required<PortalContext>();
  readonly requests = input.required<PortalRequestsState>();
  readonly preIntake = input.required<PortalPreIntakeState>();
  protected readonly displayStartsAt = displayStartsAt;
  protected readonly appointmentRange = appointmentRange;
  private readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('requestsHeading');

  focusHeading(): void {
    this.heading()?.nativeElement.focus();
  }
}
