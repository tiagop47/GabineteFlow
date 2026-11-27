import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { Session } from './core/auth';
import { AppUpdate } from './core/app-update';
import { InternalCrashState } from './core/public-error-handler';
import { Reauthentication } from './layout/reauthentication';
import { Dialog } from './shared/dialog';
import { UiButton } from './shared/ui/primitives';

@Component({
  selector: 'gf-root',
  imports: [RouterOutlet, Reauthentication, Dialog, UiButton],
  template: `
    @if (appUpdate.available()) {
      <div
        role="status"
        class="sticky top-0 z-60 flex flex-wrap items-center justify-center gap-3 border-b border-line bg-info-soft p-3 text-sm text-ink"
      >
        <span>Nova versão disponível —</span>
        <button gfButton variant="secondary" (click)="appUpdate.update()">Atualizar</button>
        @if (appUpdate.saveFirst()) {
          <span
            >Guarde ou descarte as alterações e aguarde a conclusão da operação pendente antes de
            atualizar.</span
          >
        }
      </div>
    }
    <div [attr.inert]="internalCrash.crashed() ? '' : null"><router-outlet /></div>
    @if (internalCrash.crashed()) {
      <gf-dialog title="Ocorreu um erro inesperado neste ecrã." [dismissible]="false">
        <p>Recarregar a página ou voltar ao início pode fazer perder alterações por guardar.</p>
        @if (internalCrash.reference(); as reference) {
          <p class="mt-2 text-xs">Referência {{ reference }}.</p>
        }
        <div class="mt-4 flex flex-wrap gap-2">
          <button gfButton variant="primary" (click)="reloadPage()">Recarregar página</button>
          <a gfButton variant="secondary" href="/hoje">Voltar ao início</a>
        </div>
      </gf-dialog>
    } @else if (session.reauthenticationRequired()) {
      <gf-reauthentication />
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  protected readonly appUpdate = inject(AppUpdate);
  protected readonly session = inject(Session);
  protected readonly internalCrash = inject(InternalCrashState);

  protected reloadPage(): void {
    window.location.reload();
  }
}
