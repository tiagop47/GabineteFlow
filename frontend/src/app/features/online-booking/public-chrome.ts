import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

function initials(name: string): string {
  return name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => Array.from(part)[0] ?? '')
    .join('')
    .toLocaleUpperCase('pt-PT');
}

const FRIENDLY_ZONES: Readonly<Record<string, string>> = {
  'Europe/Lisbon': 'Horas de Lisboa',
  'Atlantic/Madeira': 'Horas da Madeira',
  'Atlantic/Azores': 'Horas dos Açores',
  UTC: 'Horas UTC',
};

function friendlyTimeZone(zone: string): string {
  const known = FRIENDLY_ZONES[zone];
  if (known) return known;
  const city = zone.split('/').pop()?.replace(/_/g, ' ').trim();
  return city ? `Horas de ${city}` : 'Hora local do estabelecimento';
}

export function capitalizeLabel(value: string): string {
  return value ? `${value.charAt(0).toLocaleUpperCase('pt-PT')}${value.slice(1)}` : value;
}

export function publicTimeZoneNote(zone: string | null | undefined): string | null {
  const targetZone = zone?.trim();
  if (!targetZone) return null;
  try {
    if (Intl.DateTimeFormat().resolvedOptions().timeZone === targetZone) return null;
  } catch {
    // Fall back to showing the clinic time zone if the browser cannot resolve its own.
  }
  return friendlyTimeZone(targetZone);
}

@Component({
  selector: 'gf-public-header',
  imports: [RouterLink, ...UI_PRIMITIVES],
  host: { class: 'sticky top-0 z-20 block border-b border-line/60 bg-canvas/85 backdrop-blur-md' },
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header
      class="mx-auto flex min-h-14 items-center justify-between gap-2 px-4 py-2 sm:gap-4 sm:px-6"
      [class.max-w-3xl]="compact()"
      [class.max-w-5xl]="!compact()"
    >
      @if (clinicName(); as name) {
        @if (backToHome()) {
          <div class="flex min-h-10 min-w-0 items-center gap-2 text-ink sm:gap-3">
            <span
              class="grid size-7 shrink-0 place-items-center rounded-md bg-brand-700 text-xs font-semibold text-surface"
              aria-hidden="true"
            >
              {{ monogram() }}
            </span>
            <span class="truncate text-sm font-semibold tracking-tight text-ink sm:text-base">
              {{ name }}
            </span>
          </div>
        } @else {
          <a
            [routerLink]="['/g', slug()]"
            class="flex min-h-10 min-w-0 items-center gap-2 text-ink no-underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700 sm:gap-3"
            [class.min-h-11]="bookingLayout()"
          >
            <span
              class="grid size-7 shrink-0 place-items-center rounded-md bg-brand-700 text-xs font-semibold text-surface"
              aria-hidden="true"
            >
              {{ monogram() }}
            </span>
            <span class="truncate text-sm font-semibold tracking-tight text-ink sm:text-base">
              {{ name }}
            </span>
          </a>
        }
      }
      <ng-content />
      @if (backToHome()) {
        <a
          gfButton
          variant="quiet"
          class="ml-auto shrink-0 whitespace-nowrap"
          [class]="bookingLayout() ? 'min-h-11 rounded-full!' : ''"
          [routerLink]="['/g', slug()]"
        >
          <span aria-hidden="true">←</span> Página inicial
        </a>
      }
    </header>
  `,
})
export class PublicHeader {
  readonly slug = input.required<string>();
  readonly clinicName = input<string | null>(null);
  readonly backToHome = input(false);
  readonly compact = input(false);
  readonly bookingLayout = input(false);
  protected readonly monogram = computed(() => initials(this.clinicName() ?? ''));
}

@Component({
  selector: 'gf-public-avatar',
  host: { class: 'block shrink-0', 'aria-hidden': 'true' },
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (image(); as url) {
      <img
        [src]="url"
        alt=""
        [attr.width]="size() === 'cover' ? null : size() === 'sm' ? 40 : 64"
        [attr.height]="size() === 'cover' ? null : size() === 'sm' ? 40 : 64"
        loading="lazy"
        decoding="async"
        referrerpolicy="no-referrer"
        class="object-cover"
        [class.rounded-full]="size() !== 'cover'"
        [class.border]="size() !== 'cover'"
        [class.border-line]="size() !== 'cover'"
        [class.size-10]="size() === 'sm'"
        [class.size-16]="size() === 'md'"
        [class.absolute]="size() === 'cover'"
        [class.inset-0]="size() === 'cover'"
        [class.size-full]="size() === 'cover'"
        (error)="failedImage.set(url)"
      />
    } @else if (size() === 'cover') {
      <div class="absolute inset-0 grid place-items-center overflow-hidden">
        <div
          class="relative grid h-28 w-36 max-w-full place-items-center rounded-t-full rounded-b-public-card bg-surface/60"
        >
          <span class="size-12 rounded-full border-4 border-surface/90 bg-surface/50"></span>
          <span class="absolute -bottom-2 h-5 w-28 rounded-full bg-surface/90 shadow-card"></span>
        </div>
      </div>
    } @else {
      <span
        class="grid place-items-center rounded-full bg-brand-100 font-semibold text-brand-800"
        [class.size-10]="size() === 'sm'"
        [class.text-sm]="size() === 'sm'"
        [class.size-16]="size() !== 'sm'"
        [class.text-lg]="size() !== 'sm'"
      >
        {{ monogram() }}
      </span>
    }
  `,
})
export class PublicAvatar {
  readonly name = input.required<string>();
  readonly imageUrl = input<string | null>();
  readonly size = input<'md' | 'sm' | 'cover'>('md');
  protected readonly failedImage = signal<string | null>(null);
  protected readonly monogram = computed(() => initials(this.name()));
  protected readonly image = computed(() => {
    const value = this.imageUrl();
    if (!value) return null;
    try {
      const url = new URL(value, window.location.origin);
      return url.origin === window.location.origin &&
        url.pathname.startsWith('/api/public/booking/') &&
        !url.username &&
        !url.password &&
        this.failedImage() !== url.href
        ? url.href
        : null;
    } catch {
      return null;
    }
  });
}
