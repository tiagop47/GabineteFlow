import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import type { PortalContext } from './patient-portal-context';
import { appointmentRange, displayStartsAt, statusBadge } from './patient-portal-helpers';
import type { PortalPreIntakeState } from './patient-portal-pre-intake';
import type { PortalRequestsState } from './patient-portal-requests';

/** «Anteriores»: past requests with rebooking and read access to the pre-intake. */
@Component({
  // Attribute selector: the card's own <section> is the host, so it stays a direct child of <main>.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'section[gfPortalHistory]',
  imports: [RouterLink, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let state = requests();
    <h2 id="portal-past-title" class="m-0 text-lg font-semibold">Anteriores</h2>
    <ul class="m-0 flex list-none flex-col divide-y divide-line p-0">
      @for (item of state.groupedRequests().past; track item.id) {
        <li class="min-w-0 py-4">
          <div class="w-full min-w-0">
            <div data-request-heading class="flex items-start justify-between gap-3">
              <p class="m-0 min-w-0 font-semibold wrap-anywhere">
                {{ item.serviceName }}
              </p>
              <gf-badge class="shrink-0" [tone]="statusBadge(item).tone">
                {{ statusBadge(item).label }}
              </gf-badge>
            </div>
            <time class="mt-1 block text-sm tabular-nums" [attr.datetime]="displayStartsAt(item)">
              {{ appointmentRange(item, timeZone()) }}
            </time>
            <p class="m-0 mt-1 text-sm wrap-anywhere text-muted">
              {{ item.practitionerName }}
            </p>
            @if (state.historyRebookQueryParams(item); as rebookParams) {
              <a
                gfButton
                variant="quiet"
                class="mt-2 px-0!"
                [routerLink]="['/marcar', ctx().slug()]"
                [queryParams]="rebookParams"
                >Voltar a marcar</a
              >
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
                  Ver pré-ficha<span class="sr-only">
                    — {{ appointmentRange(item, timeZone()) }}</span
                  >
                </button>
              </div>
            }
          </div>
        </li>
      }
    </ul>
  `,
})
export class PatientPortalHistory {
  readonly ctx = input.required<PortalContext>();
  readonly requests = input.required<PortalRequestsState>();
  readonly preIntake = input.required<PortalPreIntakeState>();
  readonly timeZone = input.required<string>();
  protected readonly statusBadge = statusBadge;
  protected readonly displayStartsAt = displayStartsAt;
  protected readonly appointmentRange = appointmentRange;
}
