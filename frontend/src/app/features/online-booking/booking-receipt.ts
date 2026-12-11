import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { instantDateLabel, timeLabel } from '../../core/clinic-time';
import { UiBadge, UiButton, UiCard } from '../../shared/ui/primitives';
import { BookingContactLine } from './booking-contact-line';
import type { OnlineBookingReceipt } from './online-booking-api';
import { downloadBookingReceiptFile, formatTimeZoneLabel } from './public-booking-contact';
import { capitalizeLabel } from './public-chrome';

@Component({
  selector: 'gf-booking-receipt',
  imports: [RouterLink, UiBadge, UiButton, UiCard, BookingContactLine],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      gfCard
      class="mx-auto flex w-full max-w-2xl flex-col gap-5 rounded-2xl! p-5 shadow-card sm:p-8"
      aria-labelledby="receipt-title"
    >
      <header class="flex flex-col items-start gap-2">
        <gf-badge tone="warning">Aguarda confirmação</gf-badge>
        <h2 #heading id="receipt-title" tabindex="-1" class="m-0 text-2xl font-semibold">
          O seu pedido foi recebido
        </h2>
        <p class="m-0">{{ clinicName() }} vai contactar por telefone para confirmar o pedido.</p>
      </header>
      <dl class="m-0 grid gap-3 rounded-xl bg-subtle p-4 sm:grid-cols-2 sm:p-5">
        <div class="sm:col-span-2">
          <dt class="text-sm text-muted">Referência do pedido</dt>
          <dd class="m-0 text-lg font-semibold wrap-anywhere tabular-nums">
            {{ receipt().reference }}
          </dd>
        </div>
        <div>
          <dt class="text-sm text-muted">Dia e hora</dt>
          <dd class="m-0 font-medium">{{ day() }}</dd>
          <dd class="m-0 tabular-nums">{{ hours() }} · {{ zoneLabel() }}</dd>
        </div>
        <div>
          <dt class="text-sm text-muted">Serviço e profissional</dt>
          <dd class="m-0 font-medium wrap-anywhere">{{ receipt().serviceName }}</dd>
          <dd class="m-0 wrap-anywhere">{{ receipt().practitionerName }}</dd>
        </div>
      </dl>
      <p class="m-0 text-sm text-muted">
        O horário fica reservado após aprovação. O pedido expira ao fim de 24 horas ou à hora
        escolhida, se esta chegar primeiro.
      </p>
      <gf-booking-contact-line [slug]="slug()" [clinicName]="clinicName()" />
      <div class="flex flex-col gap-3 sm:flex-row sm:flex-wrap">
        <a gfButton variant="primary" [routerLink]="['/marcar', slug(), 'conta']">
          Ver os meus pedidos
        </a>
        <button gfButton variant="secondary" (click)="copyReference()">Copiar referência</button>
      </div>
      <div role="status" aria-atomic="true" [class.sr-only]="copyState() === 'idle'">
        @if (copyState() === 'copied') {
          <p class="m-0 text-sm font-medium text-success">
            Referência {{ receipt().reference }} copiada.
          </p>
        } @else if (copyState() === 'failed') {
          <p class="m-0 text-sm font-medium text-danger">
            Não foi possível copiar a referência automaticamente. Copie
            <strong>{{ receipt().reference }}</strong> manualmente.
          </p>
        }
      </div>
      <div class="flex flex-wrap gap-x-4 gap-y-1 border-t border-line pt-2">
        <button gfButton variant="quiet" (click)="downloadReceipt()">
          Guardar comprovativo do pedido
        </button>
        <button gfButton variant="quiet" (click)="startOver.emit()">Fazer outra marcação</button>
      </div>
      <p class="m-0 text-sm text-muted">Não foi enviado qualquer email ou SMS.</p>
    </section>
  `,
})
export class BookingReceipt {
  readonly slug = input.required<string>();
  readonly clinicName = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly receipt = input.required<OnlineBookingReceipt>();
  readonly startOver = output<void>();

  private readonly destroy = inject(DestroyRef);
  private readonly heading = viewChild.required<ElementRef<HTMLHeadingElement>>('heading');
  private copyRevision = 0;
  protected readonly copyState = signal<'idle' | 'copied' | 'failed'>('idle');
  protected readonly day = computed(() =>
    capitalizeLabel(instantDateLabel(this.receipt().startsAt, this.timeZone())),
  );
  protected readonly hours = computed(() => {
    const { startsAt, endsAt } = this.receipt();
    return `${timeLabel(startsAt, this.timeZone())}–${timeLabel(endsAt, this.timeZone())}`;
  });
  protected readonly zoneLabel = computed(() => formatTimeZoneLabel(this.timeZone()));

  constructor() {
    afterNextRender(() => this.heading().nativeElement.focus());
  }

  protected async copyReference(): Promise<void> {
    const revision = ++this.copyRevision;
    const reference = this.receipt().reference.trim();
    if (!reference) return;
    let result: 'copied' | 'failed' = 'failed';
    try {
      if (navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(reference);
        result = 'copied';
      }
    } catch {
      result = 'failed';
    }
    if (revision === this.copyRevision && !this.destroy.destroyed) this.copyState.set(result);
  }

  protected downloadReceipt(): void {
    downloadBookingReceiptFile(
      this.clinicName(),
      this.receipt(),
      `${this.day()}, ${this.hours()}`,
      this.zoneLabel(),
    );
  }
}
