import { DOCUMENT, Location, NgTemplateOutlet } from '@angular/common';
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
import {
  catchError,
  EMPTY,
  exhaustMap,
  filter,
  fromEvent,
  interval,
  map,
  merge,
  of,
  startWith,
  Subject,
  switchMap,
  takeUntil,
} from 'rxjs';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingPrivacy } from './booking-privacy';
import {
  OnlineBookingApi,
  PortalRequestItem,
  PortalRequests,
  PortalRequestStatus,
  PublicEquipmentAvailability,
  PublicHomePage,
  PublicHomeService,
} from './online-booking-api';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import { capitalizeLabel, PublicAvatar, PublicHeader, publicTimeZoneNote } from './public-chrome';
import { PublicState } from './public-state';

interface ServiceGroup {
  category: string | null;
  items: PublicHomeService[];
  startIndex: number;
}

const PORTAL_REQUEST_STATUSES: Readonly<
  Record<PortalRequestStatus, { label: string; tone: 'neutral' | 'success' | 'warning' | 'info' }>
> = {
  Pending: { label: 'Aguarda confirmação', tone: 'warning' },
  Proposed: { label: 'Novo horário proposto', tone: 'info' },
  Accepted: { label: 'Aceite', tone: 'success' },
  Cancelled: { label: 'Cancelado', tone: 'neutral' },
  Completed: { label: 'Concluído', tone: 'neutral' },
  NoShow: { label: 'Falta registada', tone: 'neutral' },
  Expired: { label: 'Expirado', tone: 'neutral' },
};

const PAST_REQUEST_STATUSES = new Set<PortalRequestStatus>([
  'Cancelled',
  'Completed',
  'NoShow',
  'Expired',
]);

/** Public establishment homepage (/g/:slug): anonymous, token-based, renders only populated sections. */
@Component({
  selector: 'gf-public-home',
  imports: [
    RouterLink,
    NgTemplateOutlet,
    Icon,
    BookingPrivacy,
    PublicAvatar,
    PublicHeader,
    PublicState,
    ...UI_PRIMITIVES,
  ],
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
  private readonly location = inject(Location);
  private readonly destroy = inject(DestroyRef);
  private readonly portalSync = inject(PatientPortalSessionSync);
  protected readonly crash = inject(PublicCrashState);

  private readonly retry$ = new Subject<void>();
  private readonly slugChanged$ = new Subject<void>();
  private readonly privacyTrigger$ = new Subject<string>();
  private readonly portalTrigger$ = new Subject<string>();
  private readonly portalInvalidated$ = new Subject<void>();
  private portalGeneration = 0;
  private readonly previousDescription =
    this.meta.getTag('name="description"')?.getAttribute('content') ?? null;
  private readonly heroCta = viewChild<ElementRef<HTMLElement>>('heroCta');

  protected readonly loading = signal(true);
  protected readonly notFound = signal(false);
  protected readonly serverError = signal(false);
  protected readonly home = signal<PublicHomePage | null>(null);
  protected readonly coverFailed = signal(false);
  protected readonly failedEquipmentImages = signal<ReadonlySet<string>>(new Set());
  /** Last successful estimate per machine; a failed refresh keeps it. */
  protected readonly equipmentAvailability = signal<
    ReadonlyMap<string, PublicEquipmentAvailability>
  >(new Map());
  protected readonly portalRequests = signal<PortalRequests | null>(null);
  protected readonly privacyNotice = signal<string | null | undefined>(undefined);
  protected readonly privacyFailed = signal(false);
  protected readonly showStickyCta = signal(false);
  protected readonly showAllMobileServices = signal(false);
  protected readonly requestStatuses = PORTAL_REQUEST_STATUSES;
  private privacyLoadedSlug: string | null = null;

  protected readonly newsItems = computed(() => this.home()?.news ?? []);

  /** Equipment leads above services when published alongside a small service list (≤ 2). */
  protected readonly equipmentBeforeServices = computed(() => {
    const h = this.home();
    return !!h && h.equipment.length > 0 && h.services.length <= 2;
  });

  protected readonly nextAvailableSlot = computed<string | null>(() => {
    const h = this.home();
    if (!h?.bookingAvailable) return null;
    let earliestMs = Number.POSITIVE_INFINITY;
    let earliestUtc: string | null = null;
    for (const item of this.equipmentAvailability().values()) {
      if (item.inMaintenance || !item.nextFreeStartsAtUtc) continue;
      const ms = Date.parse(item.nextFreeStartsAtUtc);
      if (Number.isFinite(ms) && ms < earliestMs) {
        earliestMs = ms;
        earliestUtc = item.nextFreeStartsAtUtc;
      }
    }
    return earliestUtc ? timeLabel(earliestUtc, h.timeZone) : null;
  });

  protected readonly hasProposedRequest = computed(() =>
    this.summaryRequests().some((r) => this.isProposalActive(r)),
  );

  protected readonly hasActivePortalSummary = computed(() => this.summaryRequests().length > 0);

  protected effectiveRequestStartsAt(item: PortalRequestItem): string {
    return item.status === 'Proposed' && item.proposedStartsAt
      ? item.proposedStartsAt
      : item.startsAt;
  }

  protected isProposalActive(item: PortalRequestItem, now = Date.now()): boolean {
    return (
      item.status === 'Proposed' &&
      Boolean(item.proposedStartsAt) &&
      Date.parse(item.proposedStartsAt!) >= now &&
      (!item.proposalExpiresAt || Date.parse(item.proposalExpiresAt) > now)
    );
  }

  protected statusBadge(item: PortalRequestItem) {
    if (item.status === 'Proposed' && !this.isProposalActive(item)) {
      return PORTAL_REQUEST_STATUSES.Expired;
    }
    return PORTAL_REQUEST_STATUSES[item.status];
  }

  protected readonly summaryRequests = computed<PortalRequestItem[]>(() => {
    const result = this.portalRequests();
    if (!result?.items.length) return [];
    const now = Date.now();
    const upcoming: PortalRequestItem[] = [];
    const past: PortalRequestItem[] = [];
    for (const item of result.items) {
      const effective = this.effectiveRequestStartsAt(item);
      const isProposed = item.status === 'Proposed';
      const activeProposal = isProposed && this.isProposalActive(item, now);
      if (
        PAST_REQUEST_STATUSES.has(item.status) ||
        Date.parse(effective) < now ||
        (isProposed && !activeProposal)
      ) {
        past.push(item);
      } else {
        upcoming.push(item);
      }
    }
    upcoming.sort(
      (a, b) =>
        Date.parse(this.effectiveRequestStartsAt(a)) - Date.parse(this.effectiveRequestStartsAt(b)),
    );
    past.sort(
      (a, b) =>
        Date.parse(this.effectiveRequestStartsAt(b)) - Date.parse(this.effectiveRequestStartsAt(a)),
    );
    return [...upcoming, ...past].slice(0, 3);
  });

  protected readonly hasMoreSummaryRequests = computed(() => {
    const result = this.portalRequests();
    if (!result) return false;
    return result.hasMore || result.items.length > 3;
  });

  protected readonly hasAboutSection = computed(() => {
    const h = this.home();
    return !!h && (!!h.about?.trim() || h.highlights.length > 0);
  });

  protected readonly serviceGroups = computed<ServiceGroup[]>(() => {
    const services = this.home()?.services ?? [];
    if (!services.length) return [];
    const hasNamedCategory = services.some((s) => !!s.category?.trim());
    if (!hasNamedCategory) return [{ category: null, items: services, startIndex: 0 }];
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
    const groups: ServiceGroup[] = [];
    let offset = 0;
    for (const [category, items] of mapByCategory.entries()) {
      groups.push({ category, items, startIndex: offset });
      offset += items.length;
    }
    if (uncategorized.length) {
      groups.push({ category: 'Outros serviços', items: uncategorized, startIndex: offset });
    }
    return groups;
  });

  protected readonly formattedAddress = computed(() => {
    const c = this.home()?.contacts;
    if (!c) return '';
    return [c.addressLine?.trim(), [c.postalCode?.trim(), c.city?.trim()].filter(Boolean).join(' ')]
      .filter(Boolean)
      .join(', ');
  });

  protected readonly mapUrl = computed(() => {
    const address = this.formattedAddress();
    return address
      ? `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(address)}`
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

  protected readonly heroOpeningHours = computed(() => {
    const raw = this.home()?.contacts?.openingHours?.trim();
    if (!raw) return null;
    return raw
      .split(/\r?\n+/)
      .map((l) => l.trim())
      .filter(Boolean)
      .join(' · ');
  });

  /** Hero aside only shows phone, address and opening hours — not email alone. */
  protected readonly hasHeroQuickInfo = computed(() => {
    const c = this.home()?.contacts;
    if (!c) return false;
    return !!(c.phone?.trim() || this.formattedAddress() || c.openingHours?.trim());
  });

  /** Address / phone / email for the contacts `<dl>` column (hours are separate). */
  protected readonly hasContactDetails = computed(() => {
    const c = this.home()?.contacts;
    return !!(this.formattedAddress() || c?.phone?.trim() || c?.email?.trim());
  });

  protected readonly heroLocality = computed(() => this.home()?.contacts?.city?.trim() || null);

  protected readonly heroBadge = computed(() => {
    const h = this.home();
    if (!h?.bookingAvailable) return null;
    const city = this.heroLocality();
    return city ? `Marcação online disponível · ${city}` : 'Marcação online disponível';
  });

  protected readonly isSparse = computed(() => {
    const h = this.home();
    if (!h) return false;
    return (
      !(h.coverImageUrl && !this.coverFailed()) &&
      !this.hasHeroQuickInfo() &&
      !this.hasAboutSection() &&
      !this.newsItems().length &&
      h.services.length <= 2 &&
      h.equipment.length === 0
    );
  });

  protected readonly timeZoneNote = computed(() => publicTimeZoneNote(this.home()?.timeZone));

  protected readonly teamGridClass = computed(() => {
    const count = this.home()?.team.length ?? 0;
    if (this.isSparse() && count > 1) return 'grid-cols-1 sm:grid-cols-2';
    return this.compactGridClass(count);
  });

  protected readonly equipmentCards = computed(() => {
    const h = this.home();
    return (
      h?.equipment.map((item) => ({
        item,
        services: h.services.filter((service) => service.equipmentId === item.id),
      })) ?? []
    );
  });

  protected readonly equipmentGridClass = computed(() => {
    const count = this.home()?.equipment.length ?? 0;
    if (count <= 1) return 'max-w-xl grid-cols-1';
    if (count === 2) return 'grid-cols-1 sm:grid-cols-2';
    return 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3';
  });

  protected equipmentEstimate(id: string): { label: string; serviceId: string | null } | null {
    const item = this.equipmentAvailability().get(id);
    const home = this.home();
    if (!item || !home) return null;
    if (item.inMaintenance)
      // The card already shows the maintenance badge from the homepage reading.
      return home.equipment.some((machine) => machine.id === id && machine.inMaintenance)
        ? null
        : { label: 'Em manutenção', serviceId: null };
    if (!item.nextFreeStartsAtUtc) return { label: 'Sem vagas hoje', serviceId: null };
    return {
      label: `Próxima vaga estimada: ${timeLabel(item.nextFreeStartsAtUtc, home.timeZone)}`,
      serviceId: item.serviceId,
    };
  }

  protected markEquipmentImageFailed(id: string): void {
    this.failedEquipmentImages.update((failed) => new Set([...failed, id]));
  }

  /** 1 stays full-width; 2/4 use two columns; 3+ use three on desktop to limit orphans. */
  protected serviceGridClass(count: number): string {
    return this.compactGridClass(count);
  }

  protected compactGridClass(count: number): string {
    if (count <= 1) return 'grid-cols-1';
    if (count === 2 || count === 4) return 'grid-cols-1 sm:grid-cols-2';
    return 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3';
  }

  /** Visible CTA uses the given name; PT-PT titles (Dr.ª, Enf., …) are skipped. */
  protected publicFirstName(fullName: string): string {
    const titles = new Set([
      'dr',
      'dra',
      'doutor',
      'doutora',
      'prof',
      'profa',
      'eng',
      'enga',
      'enf',
      'enfa',
      'sr',
      'sra',
    ]);
    const parts = fullName.trim().split(/\s+/).filter(Boolean);
    for (const part of parts) {
      const normalized = part.replace(/[.\u00aa\u00ba]+$/g, '').toLocaleLowerCase('pt-PT');
      if (!titles.has(normalized)) return part;
    }
    return parts[0] ?? fullName;
  }

  constructor() {
    this.crash.reset();

    // Estimated next free start per machine: on load, every 60 s while visible and when the tab regains focus.
    toObservable(this.home)
      .pipe(
        switchMap((home) => {
          this.equipmentAvailability.set(new Map());
          const view = this.doc.defaultView;
          if (!home || !home.bookingAvailable || !home.equipment.length || !view) return EMPTY;
          return merge(of(0), interval(60_000), fromEvent(view, 'focus')).pipe(
            filter(() => this.doc.visibilityState !== 'hidden'),
            exhaustMap(() =>
              this.api.equipmentAvailability(home.slug).pipe(catchError(() => EMPTY)),
            ),
            map((items) => ({ slug: home.slug, items })),
          );
        }),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe(({ slug, items }) => {
        if (slug !== this.home()?.slug) return;
        this.equipmentAvailability.set(new Map(items.map((item) => [item.equipmentId, item])));
      });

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
              this.crash.reset();
              this.loading.set(true);
              this.notFound.set(false);
              this.serverError.set(false);
              this.home.set(null);
              this.coverFailed.set(false);
              this.failedEquipmentImages.set(new Set());
              this.showAllMobileServices.set(false);
              this.portalRequests.set(null);
              this.privacyNotice.set(undefined);
              this.privacyFailed.set(false);
              this.privacyLoadedSlug = null;
              return this.api.home(slug).pipe(
                map((data) => ({ slug, data })),
                catchError((err: unknown) => {
                  if (err instanceof HttpErrorResponse && err.status === 404) {
                    this.notFound.set(true);
                    this.title.setTitle('Página não encontrada');
                  } else {
                    this.serverError.set(true);
                    this.title.setTitle('Não foi possível carregar a página');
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
      .subscribe(({ slug, data }) => {
        if (slug !== this.slug()) return;
        this.coverFailed.set(false);
        this.failedEquipmentImages.set(new Set());
        this.home.set(data);
        this.loading.set(false);
        this.applySeo(data);
        this.portalTrigger$.next(slug);
      });

    this.portalTrigger$
      .pipe(
        switchMap((slug) => {
          const generation = ++this.portalGeneration;
          return this.api.portalRequests(slug, 1).pipe(
            takeUntil(merge(this.slugChanged$, this.portalInvalidated$)),
            map((requests) => ({ slug, generation, requests })),
            catchError(() => {
              if (slug === this.slug() && generation === this.portalGeneration) {
                this.portalRequests.set(null);
              }
              return EMPTY;
            }),
          );
        }),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe(({ slug, generation, requests }) => {
        if (slug !== this.slug() || generation !== this.portalGeneration) return;
        this.portalRequests.set(requests);
      });

    const unsubscribePortalSync = this.portalSync.onEvent((event) => {
      this.portalGeneration++;
      this.portalInvalidated$.next();
      this.portalRequests.set(null);
      if (event.type === 'changed' && this.home() && (!event.slug || event.slug === this.slug())) {
        this.portalTrigger$.next(this.slug());
      }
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
      unsubscribePortalSync();
      this.portalGeneration++;
      this.portalInvalidated$.next();
      this.slugChanged$.next();
      this.portalRequests.set(null);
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

  protected reloadPage(): void {
    this.crash.reset();
    this.doc.defaultView?.location.reload();
  }

  protected focusMain(event?: Event): void {
    event?.preventDefault();
    const main = this.doc.getElementById('main');
    if (!main) return;
    main.scrollIntoView?.({ block: 'start' });
    main.focus();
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

  protected formatNewsDate(instant: string, zone: string): string {
    try {
      return new Intl.DateTimeFormat('pt-PT', {
        day: 'numeric',
        month: 'long',
        year: 'numeric',
        timeZone: zone,
      }).format(new Date(instant));
    } catch {
      return instant;
    }
  }

  protected formatRequestDate(instant: string, zone: string): string {
    try {
      return `${capitalizeLabel(dateLabel(localDate(instant, zone)))} às ${timeLabel(instant, zone)}`;
    } catch {
      return instant;
    }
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
