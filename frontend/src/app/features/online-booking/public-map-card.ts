import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { Icon } from '../../shared/icon';
import { UiButton } from '../../shared/ui/primitives';

/** Static schematic SVG map card for public pages: zero iframes, zero external requests, brand tokens only. */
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
      <svg
        viewBox="0 0 640 360"
        preserveAspectRatio="xMidYMid slice"
        class="block h-full w-full"
        role="img"
        [attr.aria-label]="'Mapa ilustrativo da localização de ' + clinicName()"
      >
        <rect width="640" height="360" fill="var(--color-subtle)" />

        <!-- Urban blocks -->
        <g fill="var(--color-surface)" stroke="var(--color-line)" stroke-width="1.5">
          <rect x="18" y="18" width="168" height="96" rx="10" />
          <rect x="210" y="18" width="196" height="96" rx="10" />
          <rect x="432" y="18" width="188" height="96" rx="10" />
          <rect x="18" y="138" width="168" height="104" rx="10" />
          <rect x="210" y="138" width="196" height="104" rx="10" />
          <rect x="18" y="266" width="168" height="76" rx="10" />
          <rect x="210" y="266" width="196" height="76" rx="10" />
        </g>

        <!-- Urban green area -->
        <rect
          x="432"
          y="138"
          width="188"
          height="204"
          rx="12"
          fill="var(--color-success-soft)"
          stroke="var(--color-brand-200)"
          stroke-width="1.5"
        />
        <path
          d="M448,298 Q516,246 604,264"
          fill="none"
          stroke="var(--color-surface)"
          stroke-width="5"
          stroke-linecap="round"
        />
        <circle cx="482" cy="186" r="14" fill="var(--color-brand-200)" opacity="0.7" />
        <circle cx="556" cy="212" r="18" fill="var(--color-brand-200)" opacity="0.55" />
        <circle cx="518" cy="304" r="12" fill="var(--color-brand-200)" opacity="0.7" />

        <!-- Subtle water accent -->
        <path d="M0,326 Q66,312 118,360 L0,360 Z" fill="var(--color-info-soft)" />

        <!-- Secondary roads -->
        <g stroke="var(--color-line)" stroke-width="18" stroke-linecap="square">
          <line x1="0" y1="126" x2="640" y2="126" />
          <line x1="0" y1="254" x2="432" y2="254" />
          <line x1="198" y1="0" x2="198" y2="360" />
        </g>
        <g stroke="var(--color-surface)" stroke-width="14" stroke-linecap="square">
          <line x1="0" y1="126" x2="640" y2="126" />
          <line x1="0" y1="254" x2="432" y2="254" />
          <line x1="198" y1="0" x2="198" y2="360" />
        </g>

        <!-- Main avenue -->
        <line
          x1="420"
          y1="0"
          x2="420"
          y2="360"
          stroke="var(--color-warning-soft)"
          stroke-width="22"
        />
        <line
          x1="420"
          y1="0"
          x2="420"
          y2="360"
          stroke="var(--color-surface)"
          stroke-width="12"
          opacity="0.65"
        />

        <!-- Suggested walking route -->
        <path
          d="M420,254 L306,254 L306,184"
          fill="none"
          stroke="var(--color-brand-700)"
          stroke-width="4"
          stroke-dasharray="6 6"
          stroke-linecap="round"
        />
        <circle cx="420" cy="254" r="5" fill="var(--color-brand-700)" />

        <!-- Highlighted building -->
        <rect
          x="268"
          y="148"
          width="76"
          height="56"
          rx="8"
          fill="var(--color-brand-100)"
          stroke="var(--color-brand-500)"
          stroke-width="2"
        />

        <!-- Brand location pin -->
        <ellipse cx="306" cy="186" rx="12" ry="5" fill="var(--color-ink)" opacity="0.18" />
        <path
          d="M306,134 C293,134 283,144 283,157 C283,173 306,186 306,186 C306,186 329,173 329,157 C329,144 319,134 306,134 Z"
          fill="var(--color-brand-700)"
          stroke="var(--color-surface)"
          stroke-width="2.5"
        />
        <circle cx="306" cy="156" r="6.5" fill="var(--color-surface)" />
      </svg>

      <div
        class="pointer-events-none absolute top-4 left-4 inline-flex max-w-xs items-center gap-2 rounded-full border border-line bg-surface/95 px-3.5 py-1.5 text-xs font-semibold text-ink shadow-card"
        aria-hidden="true"
      >
        <span class="size-2 shrink-0 rounded-full bg-brand-700"></span>
        <span class="truncate">{{ clinicName() }}</span>
      </div>
    </div>

    <div
      class="flex flex-wrap items-center justify-between gap-4 bg-surface px-5 py-4 sm:px-6 sm:py-5"
    >
      <div class="min-w-0 flex-1">
        <p class="m-0 text-base font-semibold wrap-anywhere text-ink">
          {{ locality() || clinicName() }}
        </p>
        <p class="m-0 mt-0.5 text-sm leading-relaxed wrap-anywhere text-muted">
          {{ address() }}
        </p>
      </div>
      <a
        gfButton
        variant="secondary"
        class="min-h-11 shrink-0 rounded-full! border-brand-200 bg-brand-50 px-5 text-brand-700 hover:bg-brand-100"
        [href]="mapUrl()"
        target="_blank"
        rel="noopener noreferrer"
      >
        <gf-icon name="mapPin" />
        <span>Abrir direções</span>
        <span class="sr-only"> (abre no Google Maps)</span>
        <gf-icon name="externalLink" />
      </a>
    </div>
  `,
})
export class PublicMapCard {
  readonly clinicName = input.required<string>();
  readonly address = input.required<string>();
  readonly mapUrl = input.required<string>();
  readonly locality = input<string | null>(null);
}
