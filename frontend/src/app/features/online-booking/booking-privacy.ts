import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { UiButton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-booking-privacy',
  imports: [UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <details
      class="group rounded-xl border border-line bg-surface open:shadow-card"
      (toggle)="onToggle($any($event.target).open)"
    >
      <summary
        class="flex min-h-11 cursor-pointer list-none items-center justify-between gap-3 rounded-xl px-4 py-2 text-sm font-semibold text-brand-700 hover:bg-subtle focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700 [&::-webkit-details-marker]:hidden"
      >
        Privacidade e cookies
        <span class="text-lg leading-none group-open:rotate-45" aria-hidden="true">+</span>
      </summary>
      <div class="flex flex-col gap-4 border-t border-line px-4 py-4 text-sm leading-relaxed">
        @if (notice(); as text) {
          <p class="m-0 wrap-anywhere whitespace-pre-wrap">{{ text }}</p>
        } @else if (notice() === undefined) {
          <p class="m-0" role="status">A carregar o aviso de privacidade…</p>
        } @else {
          <div class="flex flex-col items-start gap-2">
            <p class="m-0 text-muted">
              O aviso de privacidade está indisponível. Peça uma cópia através dos contactos da
              página inicial antes de partilhar os seus dados.
            </p>
            @if (failed()) {
              <button gfButton variant="secondary" type="button" (click)="retry.emit()">
                Tentar novamente
              </button>
            }
          </div>
        }
        <div class="rounded-md bg-subtle p-3">
          <p class="m-0 font-semibold">Cookies e armazenamento no navegador</p>
          <dl class="m-0 mt-3 space-y-3">
            <div>
              <dt class="font-medium">Segurança dos formulários</dt>
              <dd class="m-0 text-muted">
                <code class="wrap-anywhere">__Host-GabineteFlow-CSRF</code> protege o envio durante
                a sessão do navegador.
              </dd>
            </div>
            <div>
              <dt class="font-medium">Sessão da área de cliente</dt>
              <dd class="m-0 text-muted">
                <code class="wrap-anywhere">__Host-GabineteFlow-Patient</code> mantém a sessão, que
                dura até oito horas.
              </dd>
            </div>
            <div>
              <dt class="font-medium">Ficheiros da aplicação</dt>
              <dd class="m-0 text-muted">
                O navegador pode guardar ficheiros estáticos e mostrar a página de indisponibilidade
                quando não há ligação.
              </dd>
            </div>
          </dl>
        </div>
      </div>
    </details>
  `,
})
export class BookingPrivacy {
  readonly notice = input<string | null>();
  readonly failed = input(false);
  readonly opened = output<void>();
  readonly retry = output<void>();

  protected onToggle(open: boolean): void {
    if (open) this.opened.emit();
  }
}
