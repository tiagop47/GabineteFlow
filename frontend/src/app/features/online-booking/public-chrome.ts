import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { OnlineBookingApi, PublicStoreItem } from './online-booking-api';
import { RouterLink } from '@angular/router';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { safePublicBookingImageUrl } from './public-presentation';

// Titles such as "Dra." must not become the monogram's first letter.
const HONORIFICS = /^(?:dr|dra|enf|prof|ft)\.?$/i;

export function initials(name: string): string {
  const parts = name.trim().split(/\s+/);
  const meaningful = parts.filter((part) => !HONORIFICS.test(part));
  return (meaningful.length ? meaningful : parts)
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
  imports: [RouterLink, Icon, ...UI_PRIMITIVES],
  host: {
    class: 'sticky top-0 z-20 block border-b border-line/80 bg-canvas/90 backdrop-blur-md',
    '(document:click)': 'onOutsideClick($event)',
    '(document:keydown.escape)': 'onEscape($event)',
  },
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header
      class="mx-auto flex min-h-16 items-center justify-between gap-2 px-4 py-2 sm:gap-4 sm:px-6"
      [class.max-w-3xl]="compact()"
      [class.max-w-5xl]="!compact()"
    >
      @if (clinicName(); as name) {
        @if (canSwitchStores()) {
          <div #storePicker class="relative min-w-0">
            <button
              #storeTrigger
              type="button"
              class="flex min-h-11 max-w-full min-w-0 items-center gap-2 rounded-lg px-2 text-left text-sm font-semibold text-ink focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700 sm:text-base"
              [attr.aria-expanded]="storesOpen()"
              aria-controls="public-store-picker"
              (click)="toggleStores()"
            >
              <span class="truncate">{{ name }}</span>
              <gf-icon name="chevronDown" class="text-muted" />
            </button>
            @if (storesOpen()) {
              <nav
                id="public-store-picker"
                aria-label="Escolher outra loja"
                class="fixed inset-x-4 top-20 max-h-96 overflow-y-auto rounded-xl border border-line bg-surface p-2 shadow-card sm:absolute sm:inset-x-auto sm:top-full sm:left-0 sm:mt-2 sm:w-80"
              >
                @if (storesLoading()) {
                  <p role="status" class="px-3 py-3 text-sm text-muted">A carregar lojas…</p>
                } @else if (storesError()) {
                  <p role="alert" class="px-3 py-2 text-sm text-muted">
                    Não foi possível carregar as lojas.
                  </p>
                  <button gfButton variant="quiet" (click)="loadStores()">Tentar novamente</button>
                } @else {
                  <ul class="m-0 list-none p-0">
                    @for (store of otherStores(); track store.slug) {
                      <li>
                        <a
                          [routerLink]="[backToHome() ? '/marcar' : '/g', store.slug]"
                          class="flex min-h-11 flex-col justify-center rounded-lg px-3 py-2 text-ink no-underline hover:bg-subtle focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
                          (click)="closeStores()"
                        >
                          <span class="text-sm font-semibold wrap-anywhere">{{ store.name }}</span>
                          @if (store.city) {
                            <span class="text-sm text-muted">{{ store.city }}</span>
                          }
                        </a>
                      </li>
                    } @empty {
                      <li class="px-3 py-3 text-sm text-muted">Não há outras lojas publicadas.</li>
                    }
                  </ul>
                }
              </nav>
            }
          </div>
        } @else if (backToHome()) {
          <div
            #storeFallback
            tabindex="-1"
            class="flex min-h-11 min-w-0 items-center gap-2.5 text-ink sm:gap-3"
          >
            <span
              class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-700 text-xs font-bold tracking-wide text-surface shadow-card sm:size-10 sm:text-sm"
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
            #storeFallback
            [routerLink]="['/g', slug()]"
            class="flex min-h-11 min-w-0 items-center gap-2.5 rounded-lg pr-2 text-ink no-underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700 sm:gap-3"
          >
            <span
              class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-700 text-xs font-bold tracking-wide text-surface shadow-card sm:size-10 sm:text-sm"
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
      <div class="ml-auto flex min-w-0 shrink-0 items-center gap-2">
        <ng-content />
        @if (backToHome()) {
          <a
            gfButton
            variant="quiet"
            class="min-h-11 shrink-0 rounded-full! whitespace-nowrap"
            [routerLink]="['/g', slug()]"
            aria-label="Página inicial"
          >
            <gf-icon name="arrow" /><span class="max-sm:sr-only">Página inicial</span>
          </a>
        }
      </div>
    </header>
  `,
})
export class PublicHeader {
  readonly slug = input.required<string>();
  readonly clinicName = input<string | null>(null);
  readonly backToHome = input(false);
  readonly compact = input(false);
  protected readonly monogram = computed(() => initials(this.clinicName() ?? ''));
  readonly allowStoreSwitch = input(false);
  readonly hasOtherStores = input<boolean | undefined>(undefined);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly storeFallback = viewChild<ElementRef<HTMLElement>>('storeFallback');
  private readonly storePicker = viewChild<ElementRef<HTMLElement>>('storePicker');
  private readonly storeTrigger = viewChild<ElementRef<HTMLButtonElement>>('storeTrigger');
  protected readonly storesOpen = signal(false);
  protected readonly storesLoading = signal(false);
  protected readonly storesError = signal(false);
  private readonly stores = signal<PublicStoreItem[] | null>(null);
  protected readonly otherStores = computed(() =>
    (this.stores() ?? []).filter((store) => store.slug !== this.slug()),
  );
  protected readonly canSwitchStores = computed(
    () =>
      this.allowStoreSwitch() &&
      (this.storesOpen() ||
        (this.stores() !== null ? this.otherStores().length > 0 : this.hasOtherStores() !== false)),
  );

  protected toggleStores(): void {
    if (this.storesOpen()) {
      this.closeStores();
      return;
    }
    this.storesOpen.set(true);
    if (this.stores() === null && !this.storesLoading()) this.loadStores();
  }

  protected loadStores(): void {
    this.storesLoading.set(true);
    this.storesError.set(false);
    this.injector
      .get(OnlineBookingApi)
      .stores()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ stores }) => {
          this.stores.set(stores);
          this.storesLoading.set(false);
        },
        error: () => {
          this.storesError.set(true);
          this.storesLoading.set(false);
        },
      });
  }

  protected closeStores(): void {
    this.storeTrigger()?.nativeElement.focus();
    this.storesOpen.set(false);
    if (!this.canSwitchStores()) {
      afterNextRender(() => this.storeFallback()?.nativeElement.focus(), {
        injector: this.injector,
      });
    }
  }

  protected onOutsideClick(event: MouseEvent): void {
    if (this.storesOpen() && !this.storePicker()?.nativeElement.contains(event.target as Node)) {
      this.closeStores();
    }
  }

  protected onEscape(event: Event): void {
    if (!this.storesOpen()) return;
    event.preventDefault();
    this.closeStores();
  }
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
        [attr.width]="size() === 'sm' ? 40 : 64"
        [attr.height]="size() === 'sm' ? 40 : 64"
        loading="lazy"
        decoding="async"
        referrerpolicy="no-referrer"
        class="rounded-full border border-line object-cover"
        [class.size-10]="size() === 'sm'"
        [class.size-16]="size() === 'md'"
        (error)="failedImage.set(url)"
      />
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
  readonly size = input<'md' | 'sm'>('md');
  protected readonly failedImage = signal<string | null>(null);
  protected readonly monogram = computed(() => initials(this.name()));
  protected readonly image = computed(() => {
    const url = safePublicBookingImageUrl(this.imageUrl(), window.location.origin);
    return url === this.failedImage() ? null : url;
  });
}
