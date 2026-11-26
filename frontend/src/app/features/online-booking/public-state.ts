import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PublicHeader } from './public-chrome';

export type PublicStateKind = 'not-found' | 'booking-unavailable' | 'server-error' | 'unexpected';

interface StateCopy {
  title: string;
  description: string;
  action: 'home' | 'clinic' | 'retry';
  actionLabel: string;
}

const COPY: Record<PublicStateKind, StateCopy> = {
  'not-found': {
    title: 'Página não encontrada',
    description: 'O endereço que indicou não existe ou já não está disponível.',
    action: 'home',
    actionLabel: 'Voltar ao início',
  },
  'booking-unavailable': {
    title: 'Marcação online indisponível',
    description: 'Consulte os contactos na página inicial.',
    action: 'clinic',
    actionLabel: 'Ver página inicial',
  },
  'server-error': {
    title: 'Não foi possível carregar a página',
    description: 'Não foi possível concluir o pedido neste momento. Tente novamente.',
    action: 'retry',
    actionLabel: 'Tentar novamente',
  },
  unexpected: {
    title: 'Ocorreu um erro inesperado',
    description: 'Não foi possível mostrar esta página. Tente novamente.',
    action: 'retry',
    actionLabel: 'Tentar novamente',
  },
};

@Component({
  selector: 'gf-public-state',
  imports: [RouterLink, PublicHeader, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  template: `
    @if (slug(); as clinicSlug) {
      <gf-public-header
        [slug]="clinicSlug"
        [clinicName]="clinicName() ?? null"
        [backToHome]="backToHome()"
        [compact]="true"
        [bookingLayout]="bookingLayout()"
      />
    }
    <main
      id="main"
      tabindex="-1"
      class="mx-auto flex max-w-3xl flex-col px-4 py-8 sm:px-6 md:py-12"
    >
      <section
        gfCard
        class="mx-auto flex w-full max-w-xl flex-col items-center gap-4 p-6 text-center shadow-card sm:p-8"
        [class.rounded-public-panel]="bookingLayout()"
        aria-labelledby="public-state-title"
      >
        <span
          class="grid size-20 place-items-center rounded-full bg-brand-100 text-brand-700"
          aria-hidden="true"
        >
          @switch (kind()) {
            @case ('not-found') {
              <svg
                class="size-10"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                stroke-width="1.7"
                stroke-linecap="round"
                stroke-linejoin="round"
              >
                <circle cx="11" cy="11" r="7" />
                <path d="m20 20-3.5-3.5" />
                <path d="M8.5 8.5 13.5 13.5M13.5 8.5 8.5 13.5" />
              </svg>
            }
            @case ('booking-unavailable') {
              <svg
                class="size-10"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                stroke-width="1.7"
                stroke-linecap="round"
                stroke-linejoin="round"
              >
                <path
                  d="M8 2v4m8-4v4M3 10h18M5 4h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2"
                />
                <path d="m9 14 6 6m0-6-6 6" />
              </svg>
            }
            @case ('server-error') {
              <svg
                class="size-10"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                stroke-width="1.7"
                stroke-linecap="round"
                stroke-linejoin="round"
              >
                <path d="M12 3 2.5 19a1 1 0 0 0 .87 1.5h17.26a1 1 0 0 0 .87-1.5L12 3Z" />
                <path d="M12 9v4" />
                <circle cx="12" cy="16.5" r="0.8" fill="currentColor" stroke="none" />
              </svg>
            }
            @case ('unexpected') {
              <svg
                class="size-10"
                viewBox="0 0 24 24"
                fill="none"
                stroke="currentColor"
                stroke-width="1.7"
                stroke-linecap="round"
                stroke-linejoin="round"
              >
                <circle cx="12" cy="12" r="9" />
                <path d="M12 8v4" />
                <circle cx="12" cy="16" r="0.8" fill="currentColor" stroke="none" />
              </svg>
            }
          }
        </span>
        <h1
          id="public-state-title"
          class="m-0 text-2xl font-semibold tracking-tight text-ink sm:text-3xl"
        >
          {{ copy().title }}
        </h1>
        <p class="m-0 max-w-md text-sm leading-relaxed text-muted sm:text-base">
          {{ copy().description }}
        </p>
        <div class="mt-2 flex w-full flex-col items-stretch gap-2 sm:w-auto sm:flex-row">
          @switch (copy().action) {
            @case ('home') {
              <a
                gfButton
                variant="primary"
                class="min-h-11 justify-center"
                [class]="bookingLayout() ? 'rounded-full!' : ''"
                routerLink="/"
              >
                {{ copy().actionLabel }}
              </a>
            }
            @case ('clinic') {
              @if (slug(); as clinicSlug) {
                <a
                  gfButton
                  variant="primary"
                  class="min-h-11 justify-center"
                  [class]="bookingLayout() ? 'rounded-full!' : ''"
                  [routerLink]="['/g', clinicSlug]"
                >
                  {{ copy().actionLabel }}
                </a>
              }
            }
            @case ('retry') {
              <button
                gfButton
                variant="primary"
                type="button"
                class="min-h-11 justify-center"
                [class]="bookingLayout() ? 'rounded-full!' : ''"
                (click)="retry.emit()"
              >
                {{ copy().actionLabel }}
              </button>
            }
          }
          @if (secondaryHome() && copy().action !== 'home') {
            <a gfButton variant="secondary" class="min-h-11 justify-center" routerLink="/">
              Voltar ao início
            </a>
          }
        </div>
      </section>
    </main>
  `,
})
export class PublicState {
  readonly kind = input.required<PublicStateKind>();
  readonly slug = input<string | null>(null);
  readonly clinicName = input<string | null>(null);
  readonly backToHome = input(false);
  readonly secondaryHome = input(false);
  readonly bookingLayout = input(false);
  readonly retry = output<void>();

  protected readonly copy = computed(() => COPY[this.kind()]);
}
