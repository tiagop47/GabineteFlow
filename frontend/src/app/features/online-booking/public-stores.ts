import { DOCUMENT, Location } from '@angular/common';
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
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, startWith, Subject, switchMap } from 'rxjs';
import { euros } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingApi, PublicHomePage } from './online-booking-api';
import {
  formatPublicAddress,
  safePublicBookingImageUrl,
  sanitizeMailto,
  sanitizeTelHref,
} from './public-presentation';
import { PublicAvatar } from './public-chrome';
import { PublicEquipmentCard } from './public-equipment-card';
import { PublicState } from './public-state';

/** Public establishment chooser (/lojas): anonymous, lists only the published pages of the installation. */
@Component({
  selector: 'gf-public-stores',
  imports: [RouterLink, Icon, PublicAvatar, PublicEquipmentCard, PublicState, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-h-dvh flex-col bg-canvas text-ink' },
  templateUrl: './public-stores.html',
})
export class PublicStores {
  private readonly api = inject(OnlineBookingApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);
  private readonly destroy = inject(DestroyRef);
  private readonly doc = inject(DOCUMENT);
  private readonly location = inject(Location);
  protected readonly crash = inject(PublicCrashState);

  private readonly retry$ = new Subject<void>();
  private readonly failedCovers = signal<ReadonlySet<string>>(new Set());

  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly companyName = signal('');
  protected readonly zones = signal<PublicHomePage[]>([]);
  private readonly requestedZone = signal<string | null>(null);
  protected readonly selectedZone = computed(() =>
    this.zones().some((zone) => zone.slug === this.requestedZone()) ? this.requestedZone() : null,
  );
  protected readonly selectedZonePage = computed(() =>
    this.selectedZone()
      ? (this.zones().find((zone) => zone.slug === this.selectedZone()) ?? null)
      : null,
  );
  protected readonly activeZones = computed(() =>
    this.zones().filter((zone) => !this.selectedZone() || zone.slug === this.selectedZone()),
  );
  protected readonly directBookingSlug = computed(() =>
    this.selectedZonePage()?.bookingAvailable ? this.selectedZonePage()!.slug : null,
  );
  protected readonly heroSubtitle = computed(
    () =>
      this.selectedZonePage()?.tagline ||
      this.selectedZonePage()?.intro ||
      'Conheça os nossos espaços, serviços e equipa. Filtre por zona e marque online em segundos.',
  );
  protected readonly heroCover = computed(() => {
    const origin = this.doc.defaultView?.location.origin ?? '';
    const candidates = this.selectedZonePage() ? [this.selectedZonePage()!] : this.activeZones();
    for (const z of candidates) {
      if (this.failedCovers().has(z.slug)) continue;
      const url = safePublicBookingImageUrl(z.coverImageUrl, origin);
      if (url) return { slug: z.slug, url };
    }
    return null;
  });
  protected readonly services = computed(() =>
    this.activeZones().flatMap((zone) => zone.services.map((item) => ({ zone, item }))),
  );
  protected readonly equipment = computed(() =>
    this.activeZones().flatMap((zone) => zone.equipment.map((item) => ({ zone, item }))),
  );
  protected readonly team = computed(() =>
    this.activeZones().flatMap((zone) => zone.team.map((item) => ({ zone, item }))),
  );
  protected readonly news = computed(() =>
    this.activeZones()
      .flatMap((zone) => (zone.news ?? []).map((item) => ({ zone, item })))
      .sort((a, b) => Date.parse(b.item.publishedAt) - Date.parse(a.item.publishedAt)),
  );
  protected readonly sections = computed(() => [
    ...(this.services().length ? [{ id: 'servicos', label: 'Serviços' }] : []),
    ...(this.equipment().length ? [{ id: 'equipamentos', label: 'Equipamentos' }] : []),
    ...(this.team().length ? [{ id: 'equipa', label: 'Equipa' }] : []),
    ...(this.news().length ? [{ id: 'novidades', label: 'Novidades' }] : []),
    { id: 'contactos', label: 'Contactos' },
  ]);
  protected readonly canBook = computed(() =>
    this.activeZones().some((zone) => zone.bookingAvailable),
  );

  constructor() {
    this.crash.reset();
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroy)).subscribe((params) => {
      this.requestedZone.set(params.get('zona'));
    });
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
          return this.api.companyHome().pipe(
            catchError(() => {
              this.failed.set(true);
              this.loading.set(false);
              return EMPTY;
            }),
          );
        }),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe((home) => {
        const stores = home.zones;
        this.zones.set(stores);
        this.companyName.set(home.companyName);
        this.title.setTitle(`${home.companyName || 'Estabelecimentos'} · GabineteFlow`);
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

  protected selectZone(slug: string | null): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { zona: slug },
      queryParamsHandling: 'merge',
      preserveFragment: true,
      scroll: 'manual',
    });
  }

  protected scrollToSection(event: MouseEvent, id: string): void {
    if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
      return;
    const section = this.doc.getElementById(id);
    if (!section) return;
    event.preventDefault();
    const path = this.location.path();
    if (this.location.path(true) !== `${path}#${id}`) this.location.go(`${path}#${id}`);
    section.focus({ preventScroll: true });
    section.scrollIntoView?.({ block: 'start' });
  }

  protected formatNewsDate(instant: string, zone: string): string {
    try {
      return new Intl.DateTimeFormat('pt-PT', {
        day: '2-digit',
        month: '2-digit',
        year: 'numeric',
        timeZone: zone,
      }).format(new Date(instant));
    } catch {
      return instant;
    }
  }

  protected equipmentServices(zone: PublicHomePage, id: string) {
    return zone.services.filter((service) => service.equipmentId === id);
  }

  protected readonly addressOf = formatPublicAddress;
  protected readonly telHref = sanitizeTelHref;
  protected readonly mailtoHref = sanitizeMailto;
  protected readonly formatPrice = euros;

  protected markCoverFailed(slug: string): void {
    this.failedCovers.update((failed) => new Set([...failed, slug]));
  }

  protected focusMain(event: MouseEvent, main: HTMLElement): void {
    event.preventDefault();
    main.scrollIntoView?.({ block: 'start' });
    main.focus();
  }
}
