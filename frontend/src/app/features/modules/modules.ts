import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Session } from '../../core/auth';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

interface Module {
  code: string;
  name: string;
  dependencies: string[];
  licensed: boolean;
}
@Component({
  selector: 'gf-modules',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div class="space-y-4">
    <h1 class="text-2xl font-semibold">Módulos da organização</h1>
    <p>
      As licenças aplicam-se a todos os gabinetes da empresa. Para ativar um módulo, contacte a
      administração da plataforma.
    </p>
    @if (failed()) {
      <gf-alert tone="danger"
        >Não foi possível verificar as licenças.
        <button gfButton variant="secondary" class="mt-2" (click)="load()">Tentar novamente</button>
      </gf-alert>
    }
    @if (loading()) {
      <p class="text-sm text-muted" role="status">A verificar licenças…</p>
    }
    @for (module of modules(); track module.code) {
      <section gfCard class="flex flex-wrap items-center justify-between gap-3 p-4">
        <div>
          <h2 class="font-semibold">{{ module.name }}</h2>
          @if (module.code === 'Communications') {
            <p class="text-sm text-muted">
              Inclui SMS e email. Os envios dependem da configuração de cada canal e, no caso de
              SMS, de saldo disponível.
            </p>
          }
          @if (module.dependencies.length) {
            <p class="text-sm text-muted">Requer: {{ module.dependencies.join(', ') }}</p>
          }
        </div>
        <gf-badge [tone]="module.licensed ? 'success' : 'neutral'">{{
          module.licensed ? 'Ativo' : 'Não subscrito'
        }}</gf-badge>
      </section>
    }
  </div>`,
})
export class Modules {
  protected readonly modules = signal<Module[]>([]);
  protected readonly failed = signal(false);
  protected readonly loading = signal(true);
  private readonly session = inject(Session);
  private readonly http = inject(HttpClient);

  constructor() {
    this.load();
  }

  /** Read-only retry: licenses are never changed from this screen. */
  protected load(): void {
    this.loading.set(true);
    this.failed.set(false);
    this.http.get<Module[]>('/api/modules').subscribe({
      next: (modules) => {
        this.modules.set(modules.filter((module) => module.code !== 'SmartScheduling'));
        this.session.user.update(
          (user) =>
            user && {
              ...user,
              activeModules: modules.filter((m) => m.licensed).map((m) => m.code),
            },
        );
        this.loading.set(false);
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }
}
