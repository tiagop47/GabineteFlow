import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { capitalizeLabel } from './public-chrome';

/**
 * Purely presentational counter-proposal summary shared by the patient portal and reception queue.
 * Authorization, session generation, reads, mutations and CSRF stay with the parent component.
 */
@Component({
  selector: 'gf-booking-proposal',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @if (mode() === 'portal') {
      <article class="flex flex-col gap-3 rounded-md border border-brand-200 bg-brand-50 p-4">
        <div class="flex flex-wrap items-start justify-between gap-2">
          <div class="min-w-0">
            @if (serviceName(); as service) {
              <p class="m-0 font-semibold wrap-anywhere text-ink">{{ service }}</p>
            }
            @if (practitionerName(); as practitioner) {
              <p class="m-0 mt-0.5 text-sm wrap-anywhere text-muted">{{ practitioner }}</p>
            }
          </div>
          <gf-badge class="shrink-0" tone="info">Novo horário proposto</gf-badge>
        </div>

        <div class="grid gap-2 sm:grid-cols-2">
          <div class="rounded-sm border border-line bg-surface p-3">
            <p class="m-0 text-xs font-medium text-muted">Novo horário</p>
            <time
              class="mt-1 block text-sm font-semibold text-ink tabular-nums"
              [attr.datetime]="proposedStartsAt()"
            >
              {{ proposedRange() }}
            </time>
          </div>
          <div class="rounded-sm border border-line bg-subtle p-3">
            <p class="m-0 text-xs font-medium text-muted">Pedido original</p>
            <time
              class="mt-1 block text-sm text-muted tabular-nums"
              [attr.datetime]="originalStartsAt()"
            >
              {{ originalRange() }}
            </time>
          </div>
        </div>

        @if (expiresAt(); as expires) {
          <p class="m-0 text-xs text-muted">
            Responder até
            <time class="font-medium text-ink tabular-nums" [attr.datetime]="expires">
              {{ expiresLabel() }} </time
            >.
          </p>
        }

        <div class="flex flex-wrap gap-2">
          <button
            gfButton
            variant="primary"
            class="flex-1 sm:flex-none"
            [disabled]="disabled() || busyAction() !== null"
            [attr.aria-busy]="busyAction() === 'accept' ? 'true' : null"
            (click)="accepted.emit()"
          >
            {{ busyAction() === 'accept' ? 'A aceitar…' : 'Aceitar horário' }}
          </button>
          <button
            gfButton
            variant="secondary"
            class="flex-1 sm:flex-none"
            [disabled]="disabled() || busyAction() !== null"
            [attr.aria-busy]="busyAction() === 'decline' ? 'true' : null"
            (click)="declined.emit()"
          >
            {{ busyAction() === 'decline' ? 'A recusar…' : 'Recusar' }}
          </button>
        </div>
      </article>
    } @else {
      <div
        class="mt-2 flex flex-col gap-1.5 rounded-sm border border-info bg-info-soft p-3 text-sm"
      >
        <div class="flex flex-wrap items-center gap-2">
          <gf-badge tone="info">Proposta enviada</gf-badge>
          <time class="font-semibold text-ink tabular-nums" [attr.datetime]="proposedStartsAt()">
            {{ proposedRange() }}
          </time>
        </div>
        <p class="m-0 text-xs text-ink">
          @if (expiresAt(); as expires) {
            Válida até
            <time class="font-medium tabular-nums" [attr.datetime]="expires">
              {{ expiresLabel() }}
            </time>
            ·
          }
          A vaga só fica reservada quando o cliente aceitar.
        </p>
      </div>
    }
  `,
})
export class BookingProposal {
  readonly mode = input<'portal' | 'reception'>('portal');
  readonly serviceName = input<string | null>(null);
  readonly practitionerName = input<string | null>(null);
  readonly originalStartsAt = input.required<string>();
  readonly originalEndsAt = input<string | null>(null);
  readonly proposedStartsAt = input.required<string>();
  readonly proposedEndsAt = input<string | null>(null);
  readonly expiresAt = input<string | null>(null);
  readonly timeZone = input.required<string>();
  readonly busyAction = input<'accept' | 'decline' | null>(null);
  readonly disabled = input(false);

  readonly accepted = output<void>();
  readonly declined = output<void>();

  protected readonly proposedRange = computed(() =>
    this.formatRange(this.proposedStartsAt(), this.proposedEndsAt(), this.timeZone()),
  );
  protected readonly originalRange = computed(() =>
    this.formatRange(this.originalStartsAt(), this.originalEndsAt(), this.timeZone()),
  );
  protected readonly expiresLabel = computed(() => {
    const expires = this.expiresAt();
    return expires ? this.formatInstant(expires, this.timeZone()) : '';
  });

  private formatRange(startsAt: string, endsAt: string | null, zone: string): string {
    const day = capitalizeLabel(dateLabel(localDate(startsAt, zone), true));
    const start = timeLabel(startsAt, zone);
    return endsAt ? `${day} · ${start} – ${timeLabel(endsAt, zone)}` : `${day} às ${start}`;
  }

  private formatInstant(instant: string, zone: string): string {
    const day = capitalizeLabel(dateLabel(localDate(instant, zone), true));
    return `${day} às ${timeLabel(instant, zone)}`;
  }
}
