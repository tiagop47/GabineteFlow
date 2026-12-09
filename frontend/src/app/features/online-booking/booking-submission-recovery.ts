import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  input,
  output,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { UiAlert, UiButton, UiCard } from '../../shared/ui/primitives';

export type BookingSubmissionRecoveryState = 'retry' | 'interrupted' | 'restored' | 'conflict';

@Component({
  selector: 'gf-booking-submission-recovery',
  imports: [RouterLink, UiAlert, UiButton, UiCard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      gfCard
      class="mx-auto flex w-full max-w-2xl flex-col gap-4 rounded-2xl! p-5 shadow-card sm:p-8"
      aria-labelledby="booking-recovery-title"
    >
      <h2 #heading id="booking-recovery-title" tabindex="-1" class="m-0 text-2xl font-semibold">
        {{ state() === 'interrupted' ? 'A sessão mudou' : 'Falta verificar o pedido' }}
      </h2>
      @switch (state()) {
        @case ('interrupted') {
          <p class="m-0">
            Entre na conta usada para fazer a marcação e consulte os seus pedidos antes de enviar
            outro.
          </p>
        }
        @case ('retry') {
          <p class="m-0">
            O gabinete pode ter recebido o pedido. Pode tentar novamente sem criar um segundo
            pedido.
          </p>
        }
        @case ('restored') {
          <p class="m-0">
            O envio anterior pode ter chegado ao gabinete. Consulte os seus pedidos antes de iniciar
            um pedido novo.
          </p>
        }
        @case ('conflict') {
          <p class="m-0">
            Consulte os seus pedidos para verificar o envio anterior antes de escolher outro
            horário.
          </p>
        }
      }
      @if (error() && (state() === 'retry' || state() === 'conflict')) {
        <gf-alert #notice tabindex="-1" tone="warning">{{ error() }}</gf-alert>
      }
      <div class="flex flex-col gap-3 sm:flex-row">
        @if (state() === 'retry') {
          <button gfButton variant="primary" [disabled]="sending()" (click)="retry.emit()">
            {{ sending() ? 'A verificar pedido…' : 'Tentar o mesmo pedido' }}
          </button>
        }
        <a
          gfButton
          [variant]="state() === 'retry' ? 'secondary' : 'primary'"
          [routerLink]="['/marcar', slug(), 'conta']"
        >
          Ver os meus pedidos
        </a>
        @if (state() !== 'retry') {
          <button gfButton variant="secondary" [disabled]="sending()" (click)="startAnother.emit()">
            {{ state() === 'conflict' ? 'Escolher outro horário' : 'Iniciar um pedido novo' }}
          </button>
        }
      </div>
    </section>
  `,
})
export class BookingSubmissionRecovery {
  readonly slug = input.required<string>();
  readonly state = input.required<BookingSubmissionRecoveryState>();
  readonly sending = input.required<boolean>();
  readonly error = input<string | null>(null);
  readonly retry = output<void>();
  readonly startAnother = output<void>();
  private readonly heading = viewChild.required<ElementRef<HTMLHeadingElement>>('heading');
  private readonly notice = viewChild('notice', { read: ElementRef<HTMLElement> });

  constructor() {
    afterRenderEffect(() => {
      if (this.state() === 'interrupted' || !this.sending()) {
        (this.notice()?.nativeElement ?? this.heading().nativeElement).focus();
      }
    });
  }
}
