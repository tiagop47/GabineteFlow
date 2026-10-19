import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { whatsappContactUrl } from '../core/contact-links';
import { UiButton } from './ui/primitives';

/** Opens a manual conversation only; never sends a message automatically. */
@Component({
  selector: 'gf-whatsapp-contact',
  imports: [UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (url(); as contactUrl) {
      <a
        gfButton
        [href]="contactUrl"
        target="_blank"
        rel="noopener noreferrer"
        aria-label="Abrir conversa com o paciente no WhatsApp"
        >Abrir WhatsApp</a
      >
    } @else {
      <button gfButton disabled>Abrir WhatsApp</button>
      <p class="mt-1 text-sm text-muted">
        Adicione à ficha um telemóvel com indicativo internacional para abrir o WhatsApp.
      </p>
    }
  `,
})
export class WhatsappContact {
  readonly phone = input<string | null | undefined>();
  protected readonly url = computed(() => whatsappContactUrl(this.phone()));
}
