import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient } from '@angular/common/http';
import { Subscription } from 'rxjs';
import { Session } from '../../core/auth';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

interface Module {
  code: string;
  name: string;
  dependencies: string[];
  licensed: boolean;
}

const MODULE_DESCRIPTIONS: Record<string, string> = {
  Core: 'Consultas, pacientes, ficha clínica, agenda diária e catálogo de serviços. Incluído na subscrição base.',
  Communications:
    'Modelos de mensagem, confirmações e lembretes de consulta por SMS e email. Os envios por SMS dependem de saldo disponível.',
  OnlineBooking:
    'Página pública de agendamento e área de cliente para pedidos e consulta de marcações.',
  SmartScheduling: 'Lista de espera e sugestões para preencher vagas de consultas canceladas.',
  Reports:
    'Fecho de caixa cego com dupla conferência, conferência de fecho e produtividade por profissional.',
  XdSync: 'Sincronização de clientes com faturação no software XD e conferência de fecho.',
};

const DEPENDENCY_NAMES: Record<string, string> = {
  Core: 'Base',
  Communications: 'Comunicações',
  Reports: 'Relatórios',
  XdSync: 'Integração XD',
  OnlineBooking: 'Marcação online',
  SmartScheduling: 'Agenda inteligente',
};

@Component({
  selector: 'gf-modules',
  imports: [PageHeader, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="mx-auto max-w-4xl space-y-6">
      <gf-page-header
        title="Módulos da organização"
        description="As licenças aplicam-se a todos os gabinetes da empresa. Para ativar um módulo, contacte a administração da plataforma."
      />
      @if (failed()) {
        <gf-alert tone="danger">
          Não foi possível verificar as licenças.
          <button
            gfButton
            variant="secondary"
            class="mt-2 block"
            [disabled]="loading()"
            (click)="load()"
          >
            {{ loading() ? 'A verificar…' : 'Tentar novamente' }}
          </button>
        </gf-alert>
      }
      @if (loading() && !failed()) {
        <p class="sr-only" role="status">A verificar licenças…</p>
        <div class="space-y-3" aria-hidden="true">
          @for (row of [1, 2, 3, 4, 5, 6]; track row) {
            <section gfCard class="p-4">
              <gf-skeleton width="half" />
              <gf-skeleton class="mt-2" width="three-quarters" />
            </section>
          }
        </div>
      } @else if (!failed() && modules().length === 0) {
        <gf-empty-state
          title="Sem módulos registados"
          description="Não existem módulos configurados para a organização."
        />
      }
      <h2 #modulesResults tabindex="-1" class="sr-only">Licenças da organização</h2>
      @for (module of modules(); track module.code) {
        <section gfCard class="flex flex-wrap items-center justify-between gap-3 p-4">
          <div class="max-w-2xl min-w-0">
            <h2 class="m-0 text-base font-semibold">{{ module.name }}</h2>
            @if (description(module.code)) {
              <p class="mt-1 mb-0 text-sm text-muted">
                {{ description(module.code) }}
              </p>
            }
            @if (module.dependencies.length) {
              <p class="mt-1 mb-0 text-xs text-muted">
                {{ dependenciesText(module.dependencies) }}
              </p>
            }
          </div>
          <gf-badge [tone]="module.licensed ? 'success' : 'neutral'">{{
            module.licensed ? 'Ativo' : 'Não subscrito'
          }}</gf-badge>
        </section>
      }
    </div>
  `,
})
export class Modules {
  protected readonly modules = signal<Module[]>([]);
  protected readonly failed = signal(false);
  protected readonly loading = signal(true);
  private readonly session = inject(Session);
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly modulesResults = viewChild<ElementRef<HTMLElement>>('modulesResults');
  private requestId = 0;
  private loadSubscription: Subscription | null = null;

  constructor() {
    this.load();
  }

  protected description(code: string): string {
    return MODULE_DESCRIPTIONS[code] ?? '';
  }

  protected dependenciesText(dependencies: string[]): string {
    if (!dependencies.length) return '';
    const translated = dependencies.map((dep) => DEPENDENCY_NAMES[dep] ?? dep).join(', ');
    return dependencies.length === 1 ? `Requer: ${translated}` : `Requisitos: ${translated}`;
  }

  /** Read-only retry: licenses are never changed from this screen. */
  protected load(): void {
    const request = ++this.requestId;
    this.loading.set(true);
    // The alert stays mounted during the retry so the focused action keeps its place;
    // failed() only clears when a read succeeds.
    const requestUser = this.session.user();
    // Only the latest read may answer: an older subscription is cancelled outright.
    this.loadSubscription?.unsubscribe();
    this.loadSubscription = this.http
      .get<Module[]>('/api/modules')
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (modules) => {
          if (request !== this.requestId) return;
          // The session object is the context: a renewed login for the same user id
          // still replaces it, so a late answer must not touch screen or menu.
          if (this.session.user() !== requestUser) return;
          this.loading.set(false);
          const recovered = this.failed();
          this.modules.set(modules);
          this.failed.set(false);
          if (recovered) {
            // The alert unmounts on success: move focus to a stable result target.
            setTimeout(() => this.modulesResults()?.nativeElement.focus());
          }
          if (requestUser) {
            this.session.user.update(
              (user) =>
                user && {
                  ...user,
                  activeModules: modules.filter((m) => m.licensed).map((m) => m.code),
                },
            );
          }
        },
        error: () => {
          if (request !== this.requestId) return;
          if (this.session.user() !== requestUser) return;
          this.loading.set(false);
          // Drop the stale list so outdated «Ativo» badges never sit next to the error.
          this.modules.set([]);
          this.failed.set(true);
        },
      });
  }
}
