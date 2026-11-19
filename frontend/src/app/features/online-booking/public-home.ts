import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Meta, Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { catchError, EMPTY, map, startWith, Subject, switchMap, takeUntil } from 'rxjs';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import { OnlineBookingApi, PublicHomePage, PublicHomeService } from './online-booking-api';

interface ServiceGroup {
  category: string | null;
  items: PublicHomeService[];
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

function visitorTimeZone(): string | null {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || null;
  } catch {
    return null;
  }
}

/** Public establishment homepage (/g/:slug): anonymous, token-based, renders only populated sections. */
@Component({
  selector: 'gf-public-home',
  imports: [RouterLink, Icon, BookingPrivacy, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  templateUrl: './public-home.html',
  styleUrl: './public-home.css',
})
export class PublicHome {
  readonly slug = input.required<string>();
  private readonly api = inject(OnlineBookingApi);
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);
  private readonly doc = inject(DOCUMENT);
  private readonly destroy = inject(DestroyRef);

  private readonly retry$ = new Subject<void>();
  private readonly slugChanged$ = new Subject<void>();
  private readonly privacyTrigger$ = new Subject<string>();
  private readonly previousDescription =
    this.meta.getTag('name="description"')?.getAttribute('content') ?? null;
  private readonly heroCta = viewChild<ElementRef<HTMLElement>>('heroCta');

  protected readonly loading = signal(true);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly home = signal<PublicHomePage | null>(null);
  protected readonly failedImages = signal<ReadonlySet<string>>(new Set());
  protected readonly privacyNotice = signal<string | null | undefined>(undefined);
  protected readonly privacyFailed = signal(false);
  protected readonly showStickyCta = signal(false);
  private privacyLoadedSlug: string | null = null;

  protected readonly hasAboutSection = computed(() => {
    const h = this.home();
    return !!h && (!!h.about?.trim() || h.highlights.length > 0);
  });

  protected readonly serviceGroups = computed<ServiceGroup[]>(() => {
    const services = this.home()?.services ?? [];
    if (!services.length) return [];
    const hasNamedCategory = services.some((s) => !!s.category?.trim());
    if (!hasNamedCategory) return [{ category: null, items: services }];
    const mapByCategory = new Map<string, PublicHomeService[]>();
    const uncategorized: PublicHomeService[] = [];
    for (const service of services) {
      const cat = service.category?.trim();
      if (cat) {
        const list = mapByCategory.get(cat) ?? [];
        list.push(service);
        mapByCategory.set(cat, list);
      } else {
        uncategorized.push(service);
      }
    }
    const groups: ServiceGroup[] = [...mapByCategory.entries()].map(([category, items]) => ({
      category,
      items,
    }));
    if (uncategorized.length) groups.push({ category: 'Outros serviços', items: uncategorized });
    return groups;
  });

  protected readonly formattedAddress = computed(() => {
    const c = this.home()?.contacts;
    if (!c) return '';
    return [c.addressLine?.trim(), [c.postalCode?.trim(), c.city?.trim()].filter(Boolean).join(' ')]
      .filter(Boolean)
      .join(', ');
  });

  protected readonly shortLocation = computed(() => {
    const c = this.home()?.contacts;
    if (!c) return '';
    return c.city?.trim() || this.formattedAddress();
  });

  protected readonly mapUrl = computed(() => {
    const address = this.formattedAddress();
    return address
      ? `https://www.openstreetmap.org/search?query=${encodeURIComponent(address)}`
      : null;
  });

  protected readonly hasContacts = computed(() => {
    const c = this.home()?.contacts;
    if (!c) return false;
    return !!(
      c.addressLine?.trim() ||
      c.postalCode?.trim() ||
      c.city?.trim() ||
      c.phone?.trim() ||
      c.email?.trim() ||
      c.openingHours?.trim()
    );
  });

  protected readonly hasHeroQuickInfo = computed(() => this.hasContacts());

  protected readonly isSparse = computed(() => {
    const h = this.home();
    if (!h) return false;
    return (
      !this.hasHeroQuickInfo() &&
      !this.hasAboutSection() &&
      h.services.length <= 2 &&
      h.equipment.length === 0
    );
  });

  protected readonly timeZoneNote = computed<string | null>(() => {
    const zone = this.home()?.timeZone?.trim();
    if (!zone) return null;
    const localZone = visitorTimeZone();
    if (localZone && localZone === zone) return null;
    return friendlyTimeZone(zone);
  });

  protected readonly teamCards = computed(() =>
    (this.home()?.team ?? []).map((person) => ({
      person,
      image: this.publicImage(person.imageUrl),
    })),
  );

  protected readonly teamGridClass = computed(() =>
    this.isSparse() ? 'grid-cols-1 sm:grid-cols-2' : 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3',
  );

  protected readonly equipmentGridClass = computed(() => {
    const count = this.home()?.equipment.length ?? 0;
    if (count <= 2 || count === 4) return 'grid-cols-1 md:grid-cols-2';
    return 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3';
  });

  protected highlightsGridClass(count: number): string {
    if (count <= 2 || count === 4) return 'grid-cols-1 sm:grid-cols-2';
    return 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3';
  }

  constructor() {
    effect((onCleanup) => {
      const target = this.heroCta()?.nativeElement;
      const available = this.home()?.bookingAvailable ?? false;
      this.showStickyCta.set(false);
      if (!target || !available || typeof IntersectionObserver === 'undefined') return;
      const observer = new IntersectionObserver(
        (entries) => {
          const entry = entries[entries.length - 1];
          if (!entry) return;
          this.showStickyCta.set(!entry.isIntersecting && entry.boundingClientRect.bottom <= 0);
        },
        { threshold: 0 },
      );
      observer.observe(target);
      onCleanup(() => observer.disconnect());
    });

    toObservable(this.slug)
      .pipe(
        switchMap((slug) =>
          this.retry$.pipe(
            startWith(undefined),
            switchMap(() => {
              this.slugChanged$.next();
              this.loading.set(true);
              this.notFound.set(false);
              this.error.set(null);
              this.home.set(null);
              this.failedImages.set(new Set());
              this.privacyNotice.set(undefined);
              this.privacyFailed.set(false);
              this.privacyLoadedSlug = null;
              return this.api.home(slug).pipe(
                catchError((err: unknown) => {
                  if (err instanceof HttpErrorResponse && err.status === 404) {
                    this.notFound.set(true);
                    this.title.setTitle('Página não encontrada');
                  } else {
                    this.error.set(errorMessage(err));
                  }
                  this.loading.set(false);
                  return EMPTY;
                }),
              );
            }),
          ),
        ),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe((data) => {
        this.home.set(data);
        this.loading.set(false);
        this.applySeo(data);
      });

    this.privacyTrigger$
      .pipe(
        switchMap((slug) =>
          this.api.privacy(slug).pipe(
            takeUntil(this.slugChanged$),
            map(({ privacyNotice }) => ({ slug, notice: privacyNotice ?? null })),
            catchError(() => {
              if (slug === this.slug()) {
                this.privacyLoadedSlug = null;
                this.privacyFailed.set(true);
                this.privacyNotice.set(null);
              }
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe(({ slug, notice }) => {
        if (slug !== this.slug()) return;
        this.privacyFailed.set(false);
        this.privacyNotice.set(notice);
      });

    this.destroy.onDestroy(() => {
      this.slugChanged$.next();
      if (this.previousDescription !== null) {
        this.meta.updateTag({ name: 'description', content: this.previousDescription });
      } else {
        this.meta.removeTag('name="description"');
      }
    });
  }

  protected retry(): void {
    this.retry$.next();
  }

  protected focusMain(event?: Event): void {
    event?.preventDefault();
    const main = this.doc.getElementById('main');
    if (!main) return;
    main.scrollIntoView?.({ block: 'start' });
    main.focus();
  }

  protected scrollToSection(id: string): void {
    this.doc.getElementById(id)?.scrollIntoView?.({ block: 'start' });
  }

  protected onPrivacyOpened(): void {
    const slug = this.slug();
    if (this.privacyLoadedSlug === slug) return;
    this.retryPrivacy();
  }

  protected retryPrivacy(): void {
    const slug = this.slug();
    this.privacyLoadedSlug = slug;
    this.privacyFailed.set(false);
    this.privacyNotice.set(undefined);
    this.privacyTrigger$.next(slug);
  }

  protected initials(name: string): string {
    return name
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((part) => Array.from(part)[0] ?? '')
      .join('')
      .toLocaleUpperCase('pt-PT');
  }

  protected sanitizeTel(phone: string | null | undefined): string | null {
    if (!phone) return null;
    const cleaned = phone.replace(/[^\d+]/g, '');
    return /\d/.test(cleaned) ? cleaned : null;
  }

  protected sanitizeMailto(email: string | null | undefined): string | null {
    const trimmed = email?.trim() ?? '';
    if (!trimmed || /[\s?&#]/.test(trimmed) || !trimmed.includes('@')) return null;
    return `mailto:${trimmed}`;
  }

  protected imageFailed(url: string): void {
    this.failedImages.update((failed) => new Set([...failed, url]));
  }

  private publicImage(value: string | null | undefined): string | null {
    if (!value) return null;
    try {
      const url = new URL(value, window.location.origin);
      if (
        url.origin !== window.location.origin ||
        !url.pathname.startsWith('/api/public/booking/') ||
        url.username ||
        url.password ||
        this.failedImages().has(url.href)
      ) {
        return null;
      }
      return url.href;
    } catch {
      return null;
    }
  }

  private applySeo(data: PublicHomePage): void {
    const tagline = data.tagline?.trim();
    this.title.setTitle(tagline ? `${data.clinicName} · ${tagline}` : data.clinicName);
    const description =
      tagline ||
      data.intro?.trim() ||
      data.about?.trim().replace(/\s+/g, ' ').slice(0, 160) ||
      `Consulte os serviços, a equipa e os contactos de ${data.clinicName}.`;
    this.meta.updateTag({ name: 'description', content: description });
  }
}
