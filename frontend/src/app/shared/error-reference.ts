import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  linkedSignal,
} from '@angular/core';
import { UiButton } from './ui/primitives';

type CopyState = 'idle' | 'copied' | 'failed';

/**
 * Optional "Copiar referência" action for HTTP error support references, keeping alert text short.
 *
 *   <gf-alert tone="danger">
 *     {{ error() }}
 *     <gf-error-reference [reference]="errorRef()" />
 *   </gf-alert>
 */
@Component({
  selector: 'gf-error-reference',
  imports: [UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (normalizedReference(); as ref) {
      <div class="mt-2 flex flex-wrap items-center gap-2">
        <button gfButton variant="secondary" type="button" (click)="copy(ref)">
          {{ copyState() === 'copied' ? 'Referência copiada' : 'Copiar referência' }}
        </button>
        <span
          role="status"
          class="text-xs"
          [class.font-medium]="copyState() === 'copied'"
          [class.sr-only]="copyState() === 'idle'"
        >
          @if (copyState() === 'copied') {
            Referência copiada.
          } @else if (copyState() === 'failed') {
            Não foi possível copiar. Referência: <code class="wrap-anywhere">{{ ref }}</code>
          }
        </span>
      </div>
    }
  `,
})
export class ErrorReference {
  private readonly destroy = inject(DestroyRef);
  private copyRevision = 0;

  readonly reference = input<string | null | undefined>(null);
  protected readonly normalizedReference = computed(() => {
    const value = this.reference()?.trim();
    return value ? value : null;
  });
  protected readonly copyState = linkedSignal<string | null, CopyState>({
    source: this.normalizedReference,
    computation: () => 'idle',
  });

  protected async copy(reference: string): Promise<void> {
    const revision = ++this.copyRevision;
    const clipboard = typeof navigator !== 'undefined' ? navigator.clipboard : undefined;
    if (typeof clipboard?.writeText !== 'function') {
      this.copyState.set('failed');
      return;
    }
    try {
      await clipboard.writeText(reference);
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.copyState.set('copied');
    } catch {
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.copyState.set('failed');
    }
  }
}
