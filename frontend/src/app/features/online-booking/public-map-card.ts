import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterRenderEffect,
  computed,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { Icon } from '../../shared/icon';
import { UiButton } from '../../shared/ui/primitives';

const GOOGLE_MAPS_ORIGIN = 'https://www.google.com';

function googleMapsEmbedUrl(address: string): string | null {
  try {
    const url = new URL(`${GOOGLE_MAPS_ORIGIN}/maps?q=${encodeURIComponent(address)}&output=embed`);
    return url.origin === GOOGLE_MAPS_ORIGIN && url.protocol === 'https:' ? url.href : null;
  } catch {
    return null;
  }
}

function safeHttpUrl(raw: string): string | null {
  try {
    const url = new URL(raw);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.href : null;
  } catch {
    return null;
  }
}

/** Privacy-first map card for public pages: neutral static preview until click, then Google Maps embed. */
@Component({
  selector: 'gf-public-map-card',
  imports: [Icon, UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class:
      'flex h-full min-w-0 flex-col overflow-hidden rounded-2xl border border-line bg-surface shadow-card',
  },
  template: `
    <div class="relative min-h-64 flex-1 overflow-hidden border-b border-line bg-subtle">
      @if (embedUrl()) {
        <iframe
          #mapFrame
          class="block h-full min-h-64 w-full border-0"
          [title]="'Mapa de localização de ' + clinicName()"
          loading="lazy"
          referrerpolicy="no-referrer-when-downgrade"
          allowfullscreen
        ></iframe>
      } @else {
        <div
          class="flex h-full min-h-64 flex-col items-center justify-center gap-4 px-6 py-8 text-center"
        >
          <span
            class="grid size-12 place-items-center rounded-full border border-line bg-surface text-brand-700 shadow-card"
            aria-hidden="true"
          >
            <gf-icon name="mapPin" />
          </span>
          <div class="flex max-w-sm flex-col gap-1.5">
            <p class="m-0 text-xs leading-relaxed text-muted">
              O mapa é fornecido pelo Google; ao abrir, aplicam-se as regras de privacidade do
              Google.
            </p>
          </div>
          <button
            type="button"
            gfButton
            variant="secondary"
            class="min-h-11 rounded-full! bg-surface px-5"
            (click)="openMap()"
          >
            <gf-icon name="mapPin" />
            <span>Ver mapa</span>
          </button>
        </div>
      }
    </div>

    <div
      class="flex flex-col gap-3 bg-surface px-5 py-4 sm:flex-row sm:flex-wrap sm:items-center sm:justify-between sm:gap-4 sm:px-6 sm:py-5"
    >
      <div class="min-w-0 flex-1">
        <p class="m-0 text-base font-semibold wrap-anywhere text-ink">
          {{ locality() || clinicName() }}
        </p>
        <p class="m-0 mt-0.5 text-sm leading-relaxed wrap-anywhere text-muted">
          {{ address() }}
        </p>
      </div>
      @if (directionsUrl(); as href) {
        <a
          gfButton
          variant="secondary"
          class="min-h-11 shrink-0 rounded-full! border-brand-200 bg-brand-50 px-5 text-brand-700 hover:bg-brand-100"
          [href]="href"
          target="_blank"
          rel="noopener noreferrer"
        >
          <gf-icon name="mapPin" />
          <span>Abrir direções</span>
          <span class="sr-only"> (abre no Google Maps)</span>
          <gf-icon name="externalLink" />
        </a>
      }
    </div>
  `,
})
export class PublicMapCard {
  private readonly mapFrame = viewChild<ElementRef<HTMLIFrameElement>>('mapFrame');

  readonly clinicName = input.required<string>();
  readonly address = input.required<string>();
  readonly mapUrl = input.required<string>();
  readonly locality = input<string | null>(null);

  /** Tracks which address was explicitly opened so changing clinic/address resets the embed. */
  private readonly loadedAddress = signal<string | null>(null);

  protected readonly directionsUrl = computed(() => safeHttpUrl(this.mapUrl()));

  protected readonly embedUrl = computed(() => {
    const addr = this.address().trim();
    if (!addr || this.loadedAddress() !== addr) return null;
    return googleMapsEmbedUrl(addr);
  });

  constructor() {
    afterRenderEffect(() => {
      const frame = this.mapFrame()?.nativeElement;
      const url = this.embedUrl();
      if (!frame || !url || frame.getAttribute('src') === url) return;
      frame.src = url;
    });
  }

  protected openMap(): void {
    const addr = this.address().trim();
    if (addr) {
      this.loadedAddress.set(addr);
    }
  }
}
