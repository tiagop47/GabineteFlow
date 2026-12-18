import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ErrorReference } from './error-reference';
import { UiAlert, UiButton } from './ui/primitives';

/**
 * A read that failed and can be tried again: the message, the support reference when there is
 * one, and «Tentar novamente». Every screen shows load failures the same way.
 *
 *   <gf-load-error [reference]="errorRef()" [busy]="loading()" (retry)="load()">
 *     {{ error() }}
 *   </gf-load-error>
 */
@Component({
  selector: 'gf-load-error',
  imports: [ErrorReference, UiAlert, UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    <gf-alert tone="danger">
      <ng-content />
      <gf-error-reference [reference]="reference()" />
      <button
        gfButton
        type="button"
        class="mt-2 block"
        [disabled]="busy()"
        [attr.aria-busy]="busy() || null"
        (click)="retry.emit()"
      >
        {{ busy() ? busyLabel() : 'Tentar novamente' }}
      </button>
    </gf-alert>
  `,
})
export class LoadError {
  readonly reference = input<string | null | undefined>(null);
  /** True while the retry runs, so a second tap cannot start a parallel request. */
  readonly busy = input(false);
  readonly busyLabel = input('A tentar…');
  readonly retry = output<void>();
}
