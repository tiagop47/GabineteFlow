import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

interface SetupState {
  service: boolean;
  practitioner: boolean;
}

/**
 * What a new clinic still needs before its first appointment. Only for who can set it up, and never from a
 * failed read: an unknown state shows nothing instead of reporting something as missing.
 */
@Component({
  selector: 'gf-first-steps',
  imports: [RouterLink, Icon, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (pending(); as steps) {
      <section gfCard class="mb-6 p-4 md:p-6" aria-labelledby="first-steps-title">
        <h2 id="first-steps-title" class="m-0 text-lg font-semibold">Primeiros passos</h2>
        <p class="mt-1 mb-4 text-sm text-muted">
          Falta pouco para fazer a primeira marcação. {{ done() }} de {{ steps.length }} concluídos.
        </p>
        <ol class="m-0 flex list-none flex-col divide-y divide-line p-0">
          @for (step of steps; track step.title) {
            <li class="flex flex-wrap items-center gap-3 py-3">
              <span
                class="grid size-8 shrink-0 place-items-center rounded-full text-sm font-semibold"
                [class]="step.done ? 'bg-success-soft text-success' : 'bg-brand-100 text-brand-800'"
                aria-hidden="true"
              >
                @if (step.done) {
                  <gf-icon name="check" />
                } @else {
                  {{ $index + 1 }}
                }
              </span>
              <div class="min-w-0 flex-1">
                <p class="m-0 font-medium">
                  {{ step.title }}
                  @if (step.done) {
                    <span class="sr-only">(concluído)</span>
                  }
                </p>
                <p class="m-0 text-sm text-muted">{{ step.detail }}</p>
              </div>
              @if (!step.done) {
                <a
                  gfButton
                  class="max-sm:w-full"
                  [routerLink]="step.route"
                  [queryParams]="step.query"
                  >{{ step.action }}</a
                >
              }
            </li>
          }
        </ol>
        <p class="mt-3 mb-0 text-sm text-muted">
          Os horários são opcionais para as marcações feitas pela equipa. São necessários para as
          sugestões e para a marcação online.
        </p>
      </section>
    }
  `,
})
export class FirstSteps {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly state = signal<SetupState | null>(null);

  protected readonly pending = computed(() => {
    const state = this.state();
    if (!state || (state.service && state.practitioner)) return null;
    return [
      {
        title: 'Crie um serviço',
        detail: 'Nome, duração e preço.',
        action: 'Criar serviço',
        route: '/configuracao',
        query: { tab: 'servicos' },
        done: state.service,
      },
      {
        title: 'Adicione quem atende os clientes',
        detail: 'Crie a conta da pessoa e o seu perfil de agenda.',
        action: 'Adicionar pessoa',
        route: '/funcionarios',
        query: {},
        done: state.practitioner,
      },
    ];
  });
  protected readonly done = computed(() => this.pending()?.filter((step) => step.done).length ?? 0);

  constructor() {
    effect((onCleanup) => {
      // Read again for another user or clinic; a late answer of the previous one is dropped.
      this.session.user();
      this.session.establishmentId();
      this.state.set(null);
      if (!this.session.isAdmin() || !this.session.canManageTeam()) return;
      const request = forkJoin({
        services: this.api.services(),
        practitioners: this.api.practitioners(),
      }).subscribe({
        next: ({ services, practitioners }) =>
          this.state.set({
            service: services.some((service) => service.active),
            practitioner: practitioners.some((practitioner) => practitioner.active),
          }),
        error: () => this.state.set(null),
      });
      onCleanup(() => request.unsubscribe());
    });
  }
}
