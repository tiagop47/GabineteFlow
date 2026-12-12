import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { DraftDeparture } from '../core/pos-draft.guard';
import { Dialog } from './dialog';
import { UiButton } from './ui/primitives';

/** Same leave prompt as marcação online: stay editing or discard and leave the route. */
@Component({
  selector: 'gf-unsaved-leave-dialog',
  imports: [Dialog, UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (departure().pending()) {
      <gf-dialog title="Alterações por guardar" (closed)="departure().answer(false)">
        <p class="m-0 text-sm text-ink">
          Esta página tem alterações por guardar. Se sair agora, essas alterações perdem-se.
        </p>
        <div class="mt-4 flex flex-wrap justify-end gap-2">
          <button gfButton variant="secondary" type="button" (click)="departure().answer(false)">
            Continuar a editar
          </button>
          <button gfButton variant="danger" type="button" (click)="departure().answer(true)">
            Sair sem guardar
          </button>
        </div>
      </gf-dialog>
    }
  `,
})
export class UnsavedLeaveDialog {
  readonly departure = input.required<DraftDeparture>();
}
