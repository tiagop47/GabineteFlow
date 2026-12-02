import { NgTemplateOutlet } from '@angular/common';
import { HttpBackend, HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  OnChanges,
  OnInit,
  signal,
  SimpleChanges,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import { addDays, dateLabel, instantDateLabel, timeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { capitalizeLabel, PublicAvatar, PublicHeader, publicTimeZoneNote } from './public-chrome';
import { PublicState } from './public-state';
import { BookingPrivacy } from './booking-privacy';
import {
  COUNTRY_DIAL_CODES,
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
} from '../../core/phone';
import { decodeBookingResume, encodeBookingResume, type BookingResume } from './booking-resume';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import {
  OnlineBookingApi,
  OnlineBookingReceipt,
  PublicBookingPage,
  PublicSlot,
} from './online-booking-api';

type BookingPageState = 'loading' | 'ready' | 'not-found' | 'server-error' | 'booking-unavailable';
type ReferenceCopyState = 'idle' | 'copied' | 'failed';
type LabeledSlot = { slot: PublicSlot; timeRange: string };

const TIME_ZONE_LABELS = new Map([
  ['Europe/Lisbon', 'Hora de Lisboa'],
  ['Atlantic/Azores', 'Hora dos Açores'],
  ['Atlantic/Madeira', 'Hora da Madeira'],
]);

function formatTimeZoneLabel(zone: string): string {
  return TIME_ZONE_LABELS.get(zone) ?? zone;
}

// Only the booking selection is persisted: contact data must never survive in storage.
interface BookingDraft {
  step: number;
  serviceId: string | null;
  practitionerId: string | null;
  date: string;
  chosen: PublicSlot | null;
}

const BOOKING_DRAFT_PREFIX = 'gabineteflow.booking-draft.';

function bookingDraftKey(slug: string): string {
  return `${BOOKING_DRAFT_PREFIX}${slug}`;
}

/** Drops every clinic's draft; the portal logout broadcast carries no slug. */
export function clearAllBookingDrafts(): void {
  try {
    const keys: string[] = [];
    for (let index = 0; index < sessionStorage.length; index++) {
      const key = sessionStorage.key(index);
      if (key?.startsWith(BOOKING_DRAFT_PREFIX)) keys.push(key);
    }
    for (const key of keys) sessionStorage.removeItem(key);
  } catch {
    /* Storage may be unavailable in restricted contexts. */
  }
}

function isCalendarDate(value: string): boolean {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return false;
  const year = Number(match[1]);
  const month = Number(match[2]);
  const day = Number(match[3]);
  const date = new Date(Date.UTC(year, month - 1, day));
  return (
    date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day
  );
}

function isDraftSlot(value: unknown): value is PublicSlot {
  if (typeof value !== 'object' || value === null) return false;
  const slot = value as Record<string, unknown>;
  return (
    typeof slot['practitionerId'] === 'string' &&
    typeof slot['practitionerName'] === 'string' &&
    typeof slot['startsAt'] === 'string' &&
    typeof slot['endsAt'] === 'string'
  );
}

class BookingSessionTransientError extends Error {
  constructor() {
    super('Transient portal session failure');
  }
}

/**
 * National numbers are validated against the selected dial code (9 digits for +351,
 * 6–14 for the others); a pasted "+…" international number is checked on its own.
 */
function phoneNumber(control: AbstractControl<string>): ValidationErrors | null {
  const value = (control.value ?? '').replace(/[\s().-]/g, '');
  if (!value) return null;
  if (value.startsWith('+')) {
    return /^\+\d{9,15}$/.test(value) ? null : { phone: true };
  }
  if (value.startsWith('00')) {
    return /^\+\d{9,15}$/.test(`+${value.slice(2)}`) ? null : { phone: true };
  }
  const code = control.parent?.get('countryCode')?.value;
  return isValidNationalPhone(typeof code === 'string' ? code : DEFAULT_COUNTRY_CODE, value)
    ? null
    : { phone: true };
}

@Component({
  selector: 'gf-public-booking',
  imports: [
    ReactiveFormsModule,
    NgTemplateOutlet,
    RouterLink,
    PublicAvatar,
    PublicHeader,
    PublicState,
    BookingPrivacy,
    Icon,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-h-dvh bg-canvas text-ink' },
  templateUrl: './public-booking.html',
  styleUrl: './public-booking.css',
})
export class PublicBooking implements OnInit, OnChanges {
  readonly slug = input.required<string>();
  readonly conta = input<string>();
  readonly servico = input<string>();
  readonly profissional = input<string>();
  readonly retomar = input<string>();
  private readonly api = inject(OnlineBookingApi);
  private readonly portalHttp = new HttpClient(inject(HttpBackend));
  private readonly portalSync = inject(PatientPortalSessionSync);
  private readonly destroy = inject(DestroyRef);
  protected readonly crash = inject(PublicCrashState);
  private readonly router = inject(Router);
  private readonly cancelSlots = new Subject<void>();
  private revision = 0;
  private pageRevision = 0;
  private sessionRevision = 0;
  private copyRevision = 0;
  private requestKey = crypto.randomUUID();
  private requestBody = '';
  private pendingResume: BookingResume | null = null;
  private resumeConsumed = false;
  protected readonly sessionToken = signal<string | null>(null);
  protected readonly sessionContact = signal<{
    name: string | null;
    phone: string | null;
    email: string | null;
  } | null>(null);
  protected readonly sessionState = signal<
    'unknown' | 'checking' | 'authenticated' | 'anonymous' | 'transient'
  >('unknown');
  protected readonly usingSavedContact = signal(false);
  protected readonly loggingOut = signal(false);
  protected readonly authGateError = signal<string | null>(null);
  protected readonly heading = viewChild<ElementRef<HTMLElement>>('stepHeading');
  private readonly submissionAlert = viewChild('submissionAlert', {
    read: ElementRef<HTMLElement>,
  });
  private readonly slotResults = viewChild<ElementRef<HTMLElement>>('slotResults');
  private readonly contactForm = viewChild<ElementRef<HTMLFormElement>>('contactForm');
  private readonly receiptHeading = viewChild<ElementRef<HTMLHeadingElement>>('receiptHeading');
  private readonly injector = inject(Injector);
  private readonly title = inject(Title);
  protected readonly labels = ['Serviço', 'Horário', 'Os seus dados', 'Rever pedido'];
  protected readonly step = signal(0);
  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(100)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    // Checked as the client types it ("912 789 456"): the same normalization review() applies before sending.
    phone: ['', [Validators.required, phoneNumber]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    consent: [false, Validators.requiredTrue],
  });
  private readonly countryCode = toSignal(this.form.controls.countryCode.valueChanges, {
    initialValue: this.form.controls.countryCode.value,
  });
  private readonly phone = toSignal(this.form.controls.phone.valueChanges, {
    initialValue: this.form.controls.phone.value,
  });
  protected readonly selectedPhonePlaceholder = computed(() => {
    const code = this.countryCode();
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || '912 345 678';
  });
  protected readonly formattedPhone = computed(() => {
    const raw = this.phone();
    const code = this.countryCode();
    return formatInternationalPhone(code, raw) || raw;
  });
  protected readonly pageState = signal<BookingPageState>('loading');
  protected readonly page = signal<PublicBookingPage | null>(null);
  protected readonly serviceId = signal<string | null>(null);
  protected readonly service = computed(() =>
    this.page()?.services.find((s) => s.id === this.serviceId()),
  );
  protected readonly timeZoneNote = computed(() => publicTimeZoneNote(this.page()?.timeZone));
  protected readonly timeZoneLabel = computed(() => {
    const zone = this.page()?.timeZone;
    return zone ? formatTimeZoneLabel(zone) : '';
  });
  protected readonly serviceSearch = signal('');
  protected readonly showAllServices = signal(false);
  protected readonly services = computed(() => {
    const normalize = (text: string) =>
      text
        .normalize('NFD')
        .replace(/[\u0300-\u036f]/g, '')
        .toLowerCase();
    const term = normalize(this.serviceSearch().trim());
    return this.page()?.services.filter((s) => normalize(s.name).includes(term)) ?? [];
  });
  protected readonly practitionerId = signal<string | null>(null);
  protected readonly selectedPractitioner = computed(
    () => this.page()?.practitioners.find((p) => p.id === this.practitionerId()) ?? null,
  );
  protected readonly date = signal('');
  // The 7-day strip only moves when the selected day leaves the current window,
  // so clicking a visible day does not reshuffle the other buttons.
  protected readonly windowStart = signal('');
  protected readonly showOtherDate = signal(false);
  protected readonly slots = signal<PublicSlot[]>([]);
  protected readonly loadingSlots = signal(false);
  protected readonly loadingResultsHeight = signal<number | null>(null);
  protected readonly slotsReadAt = signal<string | null>(null);
  protected readonly chosen = signal<PublicSlot | null>(null);
  protected readonly selectedEquipment = computed(() => {
    const id = this.service()?.equipmentId;
    return (this.page()?.equipment ?? []).find((item) => item.id === id) ?? null;
  });
  protected readonly sending = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly slotError = signal<string | null>(null);
  protected readonly searchNotice = signal<string | null>(null);
  protected readonly searchProgress = signal<string | null>(null);
  protected readonly receipt = signal<OnlineBookingReceipt | null>(null);
  protected readonly referenceCopyState = signal<ReferenceCopyState>('idle');
  protected readonly portalBooking = computed(() => this.conta() === '1');
  private readonly syncDayWindow = effect(() => {
    const day = this.date();
    const start = this.windowStart();
    if (!day) return;
    if (!start || day < start || day > addDays(start, 6)) this.windowStart.set(day);
  });
  private readonly syncTitle = effect(() => this.applyTitle());

  private applyTitle(): void {
    const clinicName = this.page()?.clinicName;
    if (clinicName) this.title.setTitle(`Marcar · ${clinicName}`);
  }
  protected readonly firstDay = computed(() => (this.page() ? today(this.page()!.timeZone) : ''));
  protected readonly lastDay = computed(() =>
    this.page() ? addDays(this.firstDay(), this.page()!.maxDaysAhead) : '',
  );
  protected readonly days = computed(() => {
    const start = this.windowStart();
    return start
      ? Array.from({ length: 7 }, (_, i) => addDays(start, i)).filter(
          (d) => d >= this.firstDay() && d <= this.lastDay(),
        )
      : [];
  });
  // Latest windowStart that still ends on or before lastDay, so the strip keeps seven chips.
  protected readonly lastWindowStart = computed(() => {
    const first = this.firstDay();
    const last = this.lastDay();
    if (!first || !last) return '';
    const tail = addDays(last, -6);
    return tail > first ? tail : first;
  });
  protected readonly canPageDaysBack = computed(() => {
    const start = this.windowStart();
    const first = this.firstDay();
    return !!start && !!first && start > first;
  });
  protected readonly canPageDaysForward = computed(() => {
    const start = this.windowStart();
    const lastStart = this.lastWindowStart();
    return !!start && !!lastStart && start < lastStart;
  });
  protected readonly periods = computed(() => {
    const periods = ['Madrugada', 'Manhã', 'Tarde', 'Noite'].map((name) => ({
      name,
      slots: [] as LabeledSlot[],
    }));
    for (const slot of this.slots()) {
      const start = this.time(slot.startsAt);
      const hour = Number(start.split(':')[0]);
      periods[Math.floor(hour / 6)]?.slots.push({
        slot,
        timeRange: `${start}–${this.time(slot.endsAt)}`,
      });
    }
    return periods.filter((period) => period.slots.length);
  });
  protected readonly nextSlot = computed(() => {
    if (this.loadingSlots() || this.slotError()) return null;
    let next: PublicSlot | null = null;
    for (const slot of this.slots()) {
      if (!next || Date.parse(slot.startsAt) < Date.parse(next.startsAt)) next = slot;
    }
    return next;
  });

  async ngOnInit(): Promise<void> {
    this.crash.reset();
    const unsubscribePortalSync = this.portalSync.onEvent((event) => {
      if (event.type === 'logout') {
        this.clearIdentification('anonymous');
        clearAllBookingDrafts();
        return;
      }
      if (event.type === 'changed') {
        // The portal cookie is shared by every public booking route.
        this.clearIdentification('unknown');
        if (this.step() === 2) void this.enterIdentificationStep(true);
      }
    });
    this.destroy.onDestroy(() => unsubscribePortalSync());
    this.form.valueChanges
      .pipe(takeUntilDestroyed(this.destroy))
      .subscribe(() => this.persistDraft());
    this.captureResume(this.retomar());
    await this.loadPage();
  }

  ngOnChanges(changes: SimpleChanges<PublicBooking>): void {
    const slug = changes['slug'];
    if (!slug || slug.firstChange) return;
    // Drafts are keyed per clinic; never leak one clinic's draft into another.
    try {
      sessionStorage.removeItem(bookingDraftKey(String(slug.previousValue)));
      sessionStorage.removeItem(bookingDraftKey(String(slug.currentValue)));
    } catch {
      /* Storage may be unavailable in restricted contexts. */
    }
    this.resetBookingState();
    this.captureResume(this.retomar());
    void this.loadPage();
  }

  /** The router reuses this component across clinics: drop every trace of the previous one. */
  private resetBookingState(): void {
    this.revision++;
    this.pageRevision++;
    this.copyRevision++;
    this.cancelSlots.next();
    this.pendingResume = null;
    this.resumeConsumed = false;
    this.pageState.set('loading');
    this.page.set(null);
    this.showAllServices.set(false);
    this.serviceId.set(null);
    this.practitionerId.set(null);
    this.date.set('');
    this.windowStart.set('');
    this.slots.set([]);
    this.loadingSlots.set(false);
    this.loadingResultsHeight.set(null);
    this.slotsReadAt.set(null);
    this.chosen.set(null);
    this.sending.set(false);
    this.error.set(null);
    this.slotError.set(null);
    this.searchNotice.set(null);
    this.searchProgress.set(null);
    this.receipt.set(null);
    this.referenceCopyState.set('idle');
    this.step.set(0);
    this.clearIdentification('unknown');
  }

  private clearIdentification(state: 'anonymous' | 'unknown'): void {
    this.sessionRevision++;
    this.requestKey = crypto.randomUUID();
    this.requestBody = '';
    this.sessionToken.set(null);
    this.sessionContact.set(null);
    this.sessionState.set(state);
    this.usingSavedContact.set(false);
    this.sending.set(false);
    this.authGateError.set(null);
    this.receipt.set(null);
    this.form.reset();
    if (this.step() === 3) this.move(2);
  }

  protected async loadPage(): Promise<void> {
    this.crash.reset();
    const revision = ++this.pageRevision;
    this.pageState.set('loading');
    this.page.set(null);
    this.serviceId.set(null);
    this.practitionerId.set(null);
    this.chosen.set(null);
    this.receipt.set(null);
    this.copyRevision++;
    this.referenceCopyState.set('idle');
    this.step.set(0);
    try {
      const page = await firstValueFrom(
        this.api.page(this.slug()).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.destroy.destroyed || revision !== this.pageRevision) return;
      this.page.set(page);
      this.date.set(this.firstDay());
      this.windowStart.set(this.firstDay());
      const preselectedPractitioner = this.profissional()?.trim();
      if (
        preselectedPractitioner &&
        page.practitioners.some((p) => p.id === preselectedPractitioner)
      ) {
        this.practitionerId.set(preselectedPractitioner);
      }
      if (!page.practitioners.length) {
        this.clearResumeUrl();
        this.pageState.set('booking-unavailable');
        return;
      }
      this.pageState.set('ready');
      if (await this.tryApplyResume()) return;
      if (this.destroy.destroyed || revision !== this.pageRevision) return;
      if (!this.pendingResume) {
        const draft = this.readDraft();
        if (draft && (await this.restoreDraft(draft))) return;
      }
      if (this.destroy.destroyed || revision !== this.pageRevision) return;
      const preselectedService = this.servico()?.trim();
      if (preselectedService && page.services.some((s) => s.id === preselectedService)) {
        this.chooseService(preselectedService);
      }
    } catch (err) {
      if (this.destroy.destroyed || revision !== this.pageRevision) return;
      if (err instanceof HttpErrorResponse && err.status === 404) {
        this.pageState.set('not-found');
      } else {
        this.pageState.set('server-error');
      }
    }
  }

  protected reloadPage(): void {
    void this.loadPage();
  }

  private sessionEndpoint(): string {
    return `/api/patient-portal/session/${encodeURIComponent(this.slug())}`;
  }

  protected async refreshSession(
    force = false,
  ): Promise<'authenticated' | 'anonymous' | 'transient'> {
    if (!force && this.sessionState() === 'authenticated' && this.sessionToken()) {
      return 'authenticated';
    }
    if (!force && this.sessionState() === 'anonymous') return 'anonymous';
    const revision = ++this.sessionRevision;
    this.sessionState.set('checking');
    this.authGateError.set(null);
    try {
      const response = await firstValueFrom(
        this.portalHttp
          .get<{
            token: string;
            contact?: { name: string | null; phone: string | null; email: string | null } | null;
          }>(this.sessionEndpoint())
          .pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.destroy.destroyed || revision !== this.sessionRevision) return 'transient';
      this.sessionToken.set(response?.token ?? null);
      this.sessionContact.set(response?.contact ?? null);
      this.sessionState.set(response?.token ? 'authenticated' : 'anonymous');
      return this.sessionState() === 'authenticated' ? 'authenticated' : 'anonymous';
    } catch (error) {
      if (this.destroy.destroyed || revision !== this.sessionRevision) return 'transient';
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.sessionToken.set(null);
        this.sessionContact.set(null);
        this.sessionState.set('anonymous');
        return 'anonymous';
      }
      this.sessionState.set('transient');
      return 'transient';
    }
  }

  private captureResume(value: string | null | undefined): void {
    if (this.resumeConsumed) return;
    const decoded = decodeBookingResume(value);
    if (decoded) this.pendingResume = decoded;
  }

  private clearResumeUrl(): void {
    if (this.resumeConsumed) return;
    this.resumeConsumed = true;
    this.pendingResume = null;
    void this.router
      .navigate([], {
        queryParams: { retomar: null },
        queryParamsHandling: 'merge',
        replaceUrl: true,
      })
      .then(() => {
        // Router navigation restores the static title; re-apply the clinic title.
        if (!this.destroy.destroyed) this.applyTitle();
      })
      .catch(() => {
        /* A cancelled navigation keeps the current title. */
      });
  }

  private async tryApplyResume(): Promise<boolean> {
    const resume = this.pendingResume;
    if (!resume) return false;
    const page = this.page();
    if (!page) return false;
    const service = page.services.find((s) => s.id === resume.serviceId);
    if (!service) {
      this.clearResumeUrl();
      this.searchNotice.set(
        'O pedido anterior já não está disponível. Escolha novamente o horário.',
      );
      return false;
    }
    if (resume.practitionerId && !page.practitioners.some((p) => p.id === resume.practitionerId)) {
      this.clearResumeUrl();
      this.searchNotice.set(
        'O profissional do pedido anterior já não está disponível. Escolha novamente.',
      );
      return false;
    }
    const day = resume.visitDate;
    if (day < this.firstDay() || day > this.lastDay()) {
      this.clearResumeUrl();
      this.searchNotice.set('O horário anterior já não está disponível. Escolha novamente.');
      return false;
    }

    this.serviceId.set(resume.serviceId);
    this.practitionerId.set(resume.practitionerId);
    this.date.set(day);
    this.move(1);
    const loading = this.loadSlots(false, true);
    const revision = this.revision;
    await Promise.all([loading, this.refreshSession(true)]);
    if (
      this.destroy.destroyed ||
      this.pendingResume !== resume ||
      this.revision !== revision ||
      this.step() !== 1
    ) {
      return true;
    }
    // A transient slots failure keeps the resume so the user can retry on Step 1.
    if (this.slotError()) return true;

    const exact = this.slots().find(
      (slot) =>
        (slot.startsAt === resume.selectedStartInstant ||
          Date.parse(slot.startsAt) === Date.parse(resume.selectedStartInstant)) &&
        (!resume.practitionerId || slot.practitionerId === resume.practitionerId),
    );
    if (!exact) {
      this.clearResumeUrl();
      this.searchNotice.set(
        'O horário que tinha escolhido já não está disponível. Escolha outro horário.',
      );
      return true;
    }

    this.chosen.set(exact);
    this.clearResumeUrl();
    this.move(2);
    if (this.sessionState() === 'unknown') await this.enterIdentificationStep();
    else this.applyIdentificationSession();
    return true;
  }

  private readDraft(): BookingDraft | null {
    try {
      const raw = sessionStorage.getItem(bookingDraftKey(this.slug()));
      if (!raw) return null;
      const parsed = JSON.parse(raw) as Partial<BookingDraft> | null;
      if (!parsed || typeof parsed !== 'object') return null;
      return {
        step:
          typeof parsed.step === 'number' && Number.isFinite(parsed.step)
            ? Math.min(Math.max(Math.trunc(parsed.step), 0), 3)
            : 0,
        serviceId: typeof parsed.serviceId === 'string' ? parsed.serviceId : null,
        practitionerId: typeof parsed.practitionerId === 'string' ? parsed.practitionerId : null,
        date: typeof parsed.date === 'string' ? parsed.date : '',
        chosen: isDraftSlot(parsed.chosen) ? parsed.chosen : null,
      };
    } catch {
      return null;
    }
  }

  private persistDraft(): void {
    if (!this.page() || this.receipt() || this.destroy.destroyed) return;
    const draft: BookingDraft = {
      step: this.step(),
      serviceId: this.serviceId(),
      practitionerId: this.practitionerId(),
      date: this.date(),
      chosen: this.chosen(),
    };
    try {
      sessionStorage.setItem(bookingDraftKey(this.slug()), JSON.stringify(draft));
    } catch {
      /* Storage may be unavailable in restricted contexts. */
    }
  }

  private clearDraft(): void {
    try {
      sessionStorage.removeItem(bookingDraftKey(this.slug()));
    } catch {
      /* Storage may be unavailable in restricted contexts. */
    }
  }

  /**
   * Rebuilds an in-progress booking after a refresh. Mirrors tryApplyResume: validates
   * the draft against the freshly loaded page, reloads slots and re-checks the session.
   */
  private async restoreDraft(draft: BookingDraft): Promise<boolean> {
    const page = this.page();
    if (!page) return false;
    const practitionerId =
      draft.practitionerId && page.practitioners.some((p) => p.id === draft.practitionerId)
        ? draft.practitionerId
        : null;
    if (!draft.serviceId) {
      // Step 0 draft: only the practitioner preference survives.
      if (practitionerId) this.practitionerId.set(practitionerId);
      this.persistDraft();
      return false;
    }
    const service = page.services.find((s) => s.id === draft.serviceId);
    if (
      !service ||
      !isCalendarDate(draft.date) ||
      draft.date < this.firstDay() ||
      draft.date > this.lastDay()
    ) {
      this.clearDraft();
      return false;
    }
    this.serviceId.set(service.id);
    this.practitionerId.set(practitionerId);
    this.date.set(draft.date);
    // Keep the saved slot so a transient slots failure does not drop the selection.
    this.chosen.set(draft.chosen);
    this.move(1);
    const loading = this.loadSlots(false, true);
    const revision = this.revision;
    await loading;
    if (this.destroy.destroyed || this.revision !== revision) return true;
    // A transient slots failure keeps the draft so the user can retry on Step 1.
    if (this.slotError()) return true;
    const chosen = draft.chosen
      ? (this.slots().find(
          (slot) =>
            slot.startsAt === draft.chosen!.startsAt &&
            slot.practitionerId === draft.chosen!.practitionerId,
        ) ?? null)
      : null;
    if (draft.chosen && !chosen) {
      this.searchNotice.set(
        'O horário que tinha escolhido já não está disponível. Escolha outro horário.',
      );
    }
    this.chosen.set(chosen);
    this.persistDraft();
    if (chosen && draft.step >= 2) {
      this.move(2);
      // The session is only checked now, as if the user had just picked the slot.
      await this.enterIdentificationStep();
    }
    return true;
  }

  protected async enterIdentificationStep(force = false): Promise<void> {
    await this.refreshSession(force);
    this.applyIdentificationSession();
  }

  private applyIdentificationSession(): void {
    if (this.destroy.destroyed || this.step() !== 2) return;
    const status = this.sessionState();
    this.authGateError.set(null);
    if (status === 'authenticated') {
      this.prefillFromContact();
      if (this.canAutoAdvanceToReview()) {
        if (!this.form.dirty && this.sessionContact()?.name?.trim()) {
          this.usingSavedContact.set(true);
        }
        this.move(3);
      }
      return;
    }
    if (status === 'transient') {
      this.authGateError.set(
        'Não foi possível confirmar a sua sessão. Tente novamente dentro de momentos.',
      );
    }
  }

  private prefillFromContact(): void {
    const contact = this.sessionContact();
    if (!contact) return;
    const name = this.form.controls.name;
    if (!name.value.trim() && contact.name?.trim()) name.setValue(contact.name.trim());
    const email = this.form.controls.email;
    if (!email.value.trim() && contact.email?.trim()) email.setValue(contact.email.trim());
    const phone = this.form.controls.phone;
    if (!phone.value.trim() && contact.phone?.trim()) {
      const { code, number } = splitPhone(contact.phone.trim());
      this.form.controls.countryCode.setValue(code);
      phone.setValue(number);
    }
  }

  private canAutoAdvanceToReview(): boolean {
    const name = this.form.controls.name;
    const phone = this.form.controls.phone;
    const email = this.form.controls.email;
    return (
      !!this.chosen() &&
      name.valid &&
      !!name.value.trim() &&
      phone.valid &&
      !!phone.value.replace(/[\s().-]/g, '') &&
      email.valid
    );
  }

  protected bookingResumeValue(): string | null {
    const slot = this.chosen();
    const serviceId = this.serviceId();
    if (!slot || !serviceId || !this.date()) return null;
    return encodeBookingResume({
      serviceId,
      practitionerId: slot.practitionerId,
      visitDate: this.date(),
      selectedStartInstant: slot.startsAt,
    });
  }

  protected portalQueryParams(): Record<string, string> {
    const resume = this.bookingResumeValue();
    return resume ? { retomar: resume } : {};
  }
  protected go(step: number): void {
    if (this.sending() || this.loggingOut() || step > this.step()) return;
    this.move(step);
  }

  protected editContact(): void {
    this.usingSavedContact.set(false);
    this.go(2);
  }

  protected continueWithSavedContact(): void {
    if (this.usingSavedContact() && this.sessionState() === 'authenticated' && !this.loggingOut()) {
      this.move(3);
    }
  }

  protected async logout(): Promise<void> {
    const token = this.sessionToken();
    if (!token || this.loggingOut() || this.sending()) return;
    const revision = this.sessionRevision;
    this.loggingOut.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(
        this.portalHttp
          .post<void>('/api/patient-portal/session/logout', null, {
            headers: { 'X-CSRF-TOKEN': token },
          })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
    } catch (error) {
      if (!(error instanceof HttpErrorResponse && error.status === 401)) {
        if (!this.destroy.destroyed && revision === this.sessionRevision) {
          this.showSubmissionError('Não foi possível terminar a sessão. Tente novamente.');
        }
        return;
      }
    } finally {
      this.loggingOut.set(false);
    }
    clearAllBookingDrafts();
    this.portalSync.broadcastLogout();
    if (!this.destroy.destroyed && revision === this.sessionRevision) {
      this.clearIdentification('anonymous');
      this.persistDraft();
    }
  }
  private move(step: number): void {
    this.step.set(step);
    this.persistDraft();
    afterNextRender(
      () => {
        if (this.step() === step) this.heading()?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }
  protected chooseService(id: string): void {
    if (this.sending()) return;
    this.serviceId.set(id);
    this.error.set(null);
    this.move(1);
    void this.loadSlots();
  }
  protected clearPractitioner(): void {
    this.choosePractitioner('');
    this.heading()?.nativeElement.focus();
  }
  protected choosePractitioner(id: string): void {
    this.practitionerId.set(id || null);
    this.persistDraft();
    void this.loadSlots();
  }
  protected chooseDate(value: string): void {
    if (!value || value === this.date() || value < this.firstDay() || value > this.lastDay())
      return;
    this.date.set(value);
    this.showOtherDate.set(false);
    void this.loadSlots();
  }
  /**
   * Pages the strip by its window (windowStart ± 7), never by the selected day:
   * shifting from a mid-window day used to skip days and disable «seguinte» early.
   */
  protected pageDays(direction: -1 | 1): void {
    const start = this.windowStart();
    const first = this.firstDay();
    const lastStart = this.lastWindowStart();
    if (!start || !first || !lastStart) return;
    const next = addDays(start, direction * 7);
    const clamped = next < first ? first : next > lastStart ? lastStart : next;
    if (clamped === start) return;
    this.windowStart.set(clamped);
    const end = addDays(clamped, 6);
    const day = this.date();
    const target = !day || day < clamped ? clamped : day > end ? end : day;
    if (target !== day) {
      this.date.set(target);
      void this.loadSlots();
    }
  }
  private static readonly CHIP_WEEKDAYS = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb'];
  /** Compact «qui 15» chip label; the calendar date is read at UTC noon. */
  protected chipDay(day: string): string {
    const weekday = PublicBooking.CHIP_WEEKDAYS[new Date(`${day}T12:00:00Z`).getUTCDay()];
    return `${weekday} ${Number(day.slice(8))}`;
  }
  protected time(instant: string): string {
    return timeLabel(instant, this.page()!.timeZone);
  }
  protected longDate(instant: string): string {
    return capitalizeLabel(instantDateLabel(instant, this.page()!.timeZone));
  }
  protected longDay(day: string): string {
    return dateLabel(day);
  }
  protected longDayHeading(day: string): string {
    return capitalizeLabel(dateLabel(day));
  }
  protected shortDay(day: string): string {
    return dateLabel(day, true);
  }
  protected selectSlot(slot: PublicSlot): void {
    if (this.pendingResume) this.clearResumeUrl();
    this.chosen.set(slot);
    this.error.set(null);
    this.move(2);
    void this.enterIdentificationStep();
  }
  protected review(): void {
    if (this.sessionState() !== 'authenticated' || this.loggingOut()) return;
    const raw = this.form.controls.phone.value.replace(/[\s().-]/g, '');
    if (raw.startsWith('+') || raw.startsWith('00')) {
      const { code, number } = splitPhone(raw);
      this.form.controls.countryCode.setValue(code);
      this.form.controls.phone.setValue(number);
    } else {
      this.form.controls.phone.setValue(raw);
    }
    this.form.controls.name.setValue(this.form.controls.name.value.trim());
    this.form.controls.email.setValue(this.form.controls.email.value.trim());
    this.form.markAllAsTouched();
    // The GDPR consent checkbox lives only on the review step, so it is not required here.
    const contactValid =
      this.form.controls.name.valid &&
      this.form.controls.phone.valid &&
      this.form.controls.email.valid;
    if (contactValid && this.chosen()) {
      this.move(3);
      return;
    }
    afterNextRender(
      () => {
        this.contactForm()
          ?.nativeElement.querySelector<HTMLElement>('[aria-invalid="true"]')
          ?.focus();
      },
      { injector: this.injector },
    );
  }
  /** One explicit search checks at most seven days sequentially, stopping on errors/rate limits. */
  protected async findNext(): Promise<void> {
    if (!this.loadingSlots()) await this.loadSlots(true);
  }
  protected async retrySlots(): Promise<void> {
    if (this.loadingSlots()) return;
    if (this.pendingResume) {
      void this.tryApplyResume();
      return;
    }
    const pending = this.chosen();
    await this.loadSlots();
    if (this.destroy.destroyed || this.slotError() || !pending) return;
    const match = this.slots().find(
      (slot) =>
        slot.startsAt === pending.startsAt && slot.practitionerId === pending.practitionerId,
    );
    if (!match) {
      this.searchNotice.set(
        'O horário que tinha escolhido já não está disponível. Escolha outro horário.',
      );
      return;
    }
    this.chosen.set(match);
    this.persistDraft();
  }
  private async loadSlots(findNext = false, resuming = false): Promise<void> {
    const service = this.serviceId();
    if (!service || !this.date()) return;
    if (!resuming && this.pendingResume) this.clearResumeUrl();
    this.loadingResultsHeight.set(
      this.slotResults()?.nativeElement.getBoundingClientRect().height ?? null,
    );
    const revision = ++this.revision;
    this.cancelSlots.next();
    if (!resuming) this.chosen.set(null);
    this.slots.set([]);
    this.slotsReadAt.set(null);
    this.slotError.set(null);
    this.searchNotice.set(null);
    this.searchProgress.set(null);
    this.loadingSlots.set(true);
    const start = findNext ? addDays(this.date(), 1) : this.date();
    const days = Array.from({ length: findNext ? 7 : 1 }, (_, i) => addDays(start, i)).filter(
      (day) => day <= this.lastDay(),
    );
    let lastChecked = '';
    try {
      for (const [index, day] of days.entries()) {
        if (findNext) {
          this.searchProgress.set(
            `A procurar horários livres… Dia ${index + 1} de ${days.length}.`,
          );
        }
        const found = await firstValueFrom(
          this.api
            .slots(this.slug(), service, day, this.practitionerId())
            .pipe(takeUntil(this.cancelSlots), takeUntilDestroyed(this.destroy)),
        );
        if (revision !== this.revision || this.destroy.destroyed) return;
        lastChecked = day;
        if (found.length || !findNext) {
          this.date.set(day);
          this.slots.set(found);
          this.slotsReadAt.set(new Date().toISOString());
          if (findNext) this.searchNotice.set(`Encontrámos horários em ${this.longDay(day)}.`);
          return;
        }
      }
      if (lastChecked) {
        this.date.set(lastChecked);
        this.slotsReadAt.set(new Date().toISOString());
        this.searchNotice.set(
          `Sem vagas nos dias pesquisados, até ${this.longDay(lastChecked)}. Pode continuar a procurar.`,
        );
      }
    } catch (error) {
      if (revision === this.revision && !this.destroy.destroyed)
        this.slotError.set(errorMessage(error));
    } finally {
      if (revision === this.revision && !this.destroy.destroyed) {
        this.searchProgress.set(null);
        this.loadingSlots.set(false);
        this.persistDraft();
      }
    }
  }
  protected async submit(): Promise<void> {
    const slot = this.chosen();
    if (
      this.form.invalid ||
      this.sending() ||
      this.loggingOut() ||
      !slot ||
      this.step() !== 3 ||
      this.receipt()
    )
      return;
    const value = this.form.getRawValue();
    const rawNumber = value.phone.replace(/[\s().-]/g, '');
    const normalizedPhone = formatInternationalPhone(value.countryCode, rawNumber) || rawNumber;
    const body = {
      serviceId: this.serviceId()!,
      practitionerId: slot.practitionerId,
      startsAt: slot.startsAt,
      name: value.name.trim(),
      phone: normalizedPhone,
      email: value.email.trim() || null,
      consent: value.consent,
      website: '',
    };
    // Preserve the key after an uncertain network response. Only a changed payload starts another attempt.
    const signature = JSON.stringify(body);
    if (this.requestBody && signature !== this.requestBody) this.requestKey = crypto.randomUUID();
    this.requestBody = signature;
    const requestKey = this.requestKey;
    const verifiedEmail = this.sessionContact()?.email ?? null;
    this.sending.set(true);
    this.error.set(null);
    this.authGateError.set(null);
    try {
      const receipt = await this.submitThroughPortal(body, requestKey, verifiedEmail);
      if (this.destroy.destroyed || this.requestKey !== requestKey) return;
      this.copyRevision++;
      this.referenceCopyState.set('idle');
      this.receipt.set(receipt);
      this.clearDraft();
      afterNextRender(() => this.receiptHeading()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } catch (error) {
      if (this.destroy.destroyed || this.requestKey !== requestKey) return;
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.clearIdentification('anonymous');
        this.showSubmissionError(
          'A sessão terminou. Entre novamente para concluir o pedido sem perder o horário escolhido.',
        );
        return;
      }
      if (error instanceof HttpErrorResponse && error.status === 409) {
        this.move(1);
        this.showSubmissionError(errorMessage(error));
        await this.loadSlots();
        return;
      }
      if (error instanceof BookingSessionTransientError) {
        this.showSubmissionError(
          'Não foi possível confirmar a sua sessão neste momento. O pedido não foi enviado; tente novamente.',
        );
        return;
      }
      this.showSubmissionError(errorMessage(error));
    } finally {
      if (!this.destroy.destroyed && this.requestKey === requestKey) this.sending.set(false);
    }
  }

  private showSubmissionError(message: string): void {
    this.error.set(message);
    afterNextRender(() => this.submissionAlert()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }

  private async submitThroughPortal(
    body: Parameters<OnlineBookingApi['request']>[1],
    requestKey: string,
    verifiedEmail: string | null,
  ): Promise<OnlineBookingReceipt> {
    const endpoint = this.sessionEndpoint() + '/requests';
    const confirmSession = async () => {
      const status = await this.refreshSession(true);
      if (status === 'transient' || requestKey !== this.requestKey) {
        throw new BookingSessionTransientError();
      }
      const token = this.sessionToken();
      if (
        status !== 'authenticated' ||
        !token ||
        (this.sessionContact()?.email ?? null) !== verifiedEmail
      ) {
        throw new HttpErrorResponse({ status: 401, statusText: 'Unauthorized' });
      }
      return token;
    };
    const send = (token: string) =>
      firstValueFrom(
        this.portalHttp
          .post<OnlineBookingReceipt>(endpoint, body, {
            headers: { 'X-CSRF-TOKEN': token, 'Idempotency-Key': requestKey },
          })
          .pipe(takeUntilDestroyed(this.destroy)),
      );
    const token = await confirmSession();
    try {
      return await send(token);
    } catch (error) {
      if (
        this.sessionState() === 'authenticated' &&
        this.requestKey === requestKey &&
        error instanceof HttpErrorResponse &&
        (error.status === 401 || (error.status === 400 && error.error?.code === 'CsrfInvalid'))
      ) {
        // Both responses reject the request before processing it.
        return send(await confirmSession());
      }
      throw error;
    }
  }

  /** Returns to step 0 after a confirmed request so the patient can book again. */
  protected startOver(): void {
    if (this.sending() || this.loggingOut()) return;
    this.receipt.set(null);
    this.chosen.set(null);
    // A second booking must ask for consent again.
    this.form.controls.consent.reset(false);
    this.slots.set([]);
    this.step.set(0);
    this.persistDraft();
    afterNextRender(() => this.heading()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }

  protected async copyReference(): Promise<void> {
    const reference = this.receipt()?.reference.trim();
    if (!reference) return;
    const revision = ++this.copyRevision;
    const clipboard = typeof navigator !== 'undefined' ? navigator.clipboard : undefined;
    if (typeof clipboard?.writeText !== 'function') {
      this.referenceCopyState.set('failed');
      return;
    }
    try {
      await clipboard.writeText(reference);
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.referenceCopyState.set('copied');
    } catch {
      if (revision !== this.copyRevision || this.destroy.destroyed) return;
      this.referenceCopyState.set('failed');
    }
  }

  protected downloadReceipt(): void {
    const r = this.receipt();
    if (!r) return;
    const text = [
      this.page()!.clinicName,
      'Pedido de marcação — aguarda confirmação',
      `Referência: ${r.reference}`,
      r.serviceName,
      `Profissional: ${r.practitionerName}`,
      `${this.longDate(r.startsAt)}, ${this.time(r.startsAt)}–${this.time(r.endsAt)}`,
      this.timeZoneLabel(),
      'Receberá um contacto por telefone para confirmar o pedido.',
      'Este comprovativo regista o pedido e não serve como recibo de pagamento.',
    ].join('\n');
    const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `pedido-${r.reference}.txt`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
