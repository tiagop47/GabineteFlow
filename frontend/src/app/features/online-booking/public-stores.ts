import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Meta, Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, map, startWith, Subject, switchMap } from 'rxjs';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingApi, PublicStoreItem } from './online-booking-api';
import { PublicState } from './public-state';

const TONE_COUNT = 5;

/** Public establishment chooser (/lojas): anonymous, lists only the published pages of the installation. */
@Component({
  selector: 'gf-public-stores',
  imports: [RouterLink, Icon, PublicState, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-h-dvh flex-col bg-canvas text-ink' },
  templateUrl: './public-stores.html',
  styleUrl: './tokens-public.css',
})
export class PublicStores {
  private readonly api = inject(OnlineBookingApi);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);
  private readonly destroy = inject(DestroyRef);
  private readonly doc = inject(DOCUMENT);
  protected readonly crash = inject(PublicCrashState);

  private readonly retry$ = new Subject<void>();
  private readonly failedCovers = signal<ReadonlySet<string>>(new Set());

  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly stores = signal<PublicStoreItem[]>([]);

  protected readonly storesGridClass = computed(() =>
    this.stores().length === 2
      ? 'grid-cols-1 sm:grid-cols-2'
      : 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3',
  );

  constructor() {
    this.crash.reset();
    this.title.setTitle('Estabelecimentos · GabineteFlow');
    this.meta.updateTag({
      name: 'description',
      content: 'Escolha o estabelecimento e faça a sua marcação online.',
    });

    this.retry$
      .pipe(
        startWith(undefined),
        switchMap(() => {
          this.loading.set(true);
          this.failed.set(false);
          this.failedCovers.set(new Set());
          return this.api.stores().pipe(
            map((list) => list.stores),
            catchError(() => {
              this.failed.set(true);
              this.loading.set(false);
              return EMPTY;
            }),
          );
        }),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe((stores) => {
        this.stores.set(stores);
        if (stores.length === 1) {
          // Keep the skeleton while the single establishment's page takes over; a rejected or
          // cancelled navigation must not leave the page stuck loading.
          void this.router
            .navigate(['/g', stores[0].slug], { replaceUrl: true })
            .then((navigated) => {
              if (!navigated) {
                this.failed.set(true);
                this.loading.set(false);
              }
            })
            .catch(() => {
              this.failed.set(true);
              this.loading.set(false);
            });
          return;
        }
        this.loading.set(false);
      });
  }

  protected retry(): void {
    this.retry$.next();
  }

  protected reloadPage(): void {
    this.crash.reset();
    this.doc.defaultView?.location.reload();
  }

  protected markCoverFailed(slug: string): void {
    this.failedCovers.update((failed) => new Set([...failed, slug]));
  }

  protected toneClass(index: number): string {
    return `public-tone-${Math.abs(index) % TONE_COUNT}`;
  }

  protected coverFor(store: PublicStoreItem): string | null {
    const url = store.coverImageUrl;
    if (!url || this.failedCovers().has(store.slug)) return null;
    try {
      const parsed = new URL(url, window.location.origin);
      return parsed.origin === window.location.origin &&
        parsed.pathname.startsWith('/api/public/booking/')
        ? parsed.href
        : null;
    } catch {
      return null;
    }
  }

  protected addressOf(store: PublicStoreItem): string {
    return [
      store.addressLine?.trim(),
      [store.postalCode?.trim(), store.city?.trim()].filter(Boolean).join(' '),
    ]
      .filter(Boolean)
      .join(', ');
  }

  protected telHref(phone: string | null): string | null {
    if (!phone) return null;
    const cleaned = phone.replace(/[^\d+]/g, '');
    return /\d/.test(cleaned) ? `tel:${cleaned}` : null;
  }
}
