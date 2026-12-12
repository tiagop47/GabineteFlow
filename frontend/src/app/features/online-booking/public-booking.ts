import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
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
import { DraftDeparture } from '../../core/pos-draft.guard';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { addDays, dateLabel, instantDateLabel, timeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { PublicCrashState } from '../../core/public-error-handler';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { capitalizeLabel, PublicAvatar, PublicHeader, publicTimeZoneNote } from './public-chrome';
import { PublicState } from './public-state';
import { BookingPrivacy } from './booking-privacy';
import { BookingReceipt } from './booking-receipt';
import {
  BookingSubmissionRecovery,
  type BookingSubmissionRecoveryState,
} from './booking-submission-recovery';
import { COUNTRY_DIAL_CODES, formatInternationalPhone } from '../../core/phone';
import { decodeBookingResume, encodeBookingResume, type BookingResume } from './booking-resume';
import { PatientPortalSessionSync } from './patient-portal-session-sync';
import {
  OnlineBookingApi,
  OnlineBookingReceipt,
  PublicBookingPage,
  PublicSlot,
} from './online-booking-api';
import {
  buildBookingRequestBody,
  createBookingContactForm,
  formatTimeZoneLabel,
  isBookingContactComplete,
  normalizeBookingContactForm,
  prefillBookingContactForm,
} from './public-booking-contact';
import {
  BookingDraft,
  clearAllBookingDrafts,
  clearBookingDraft,
  hasUnresolvedBookingSubmission,
  readBookingDraft,
  setUnresolvedBookingSubmission,
  validateDraftAgainstPage,
  writeBookingDraft,
} from './public-booking-draft';
import {
  BookingSessionTransientError,
  BookingSubmissionUnknownError,
  PublicBookingSession,
} from './public-booking-session';
import {
  computeDayWindow,
  computeLastWindowStart,
  computePagedWindow,
  earliestSlot,
  findExactSlot,
  formatChipDay,
  groupSlotsByPeriod,
  PublicBookingSlots,
} from './public-booking-slots';

type BookingPageState = 'loading' | 'ready' | 'not-found' | 'server-error' | 'booking-unavailable';

@Component({
  selector: 'gf-public-booking',
  imports: [
    UnsavedLeaveDialog,
    ReactiveFormsModule,
    NgTemplateOutlet,
    RouterLink,
    PublicAvatar,
    PublicHeader,
    PublicState,
    BookingPrivacy,
    BookingReceipt,
    BookingSubmissionRecovery,
    Icon,
    ...UI_PRIMITIVES,
  ],
  providers: [PublicBookingSession, PublicBookingSlots],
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
  private readonly portalSync = inject(PatientPortalSessionSync);
  private readonly portalSession = inject(PublicBookingSession);
  private readonly slotSearch = inject(PublicBookingSlots);
  private readonly destroy = inject(DestroyRef);
  protected readonly crash = inject(PublicCrashState);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly title = inject(Title);

  private pageRevision = 0;
  private pendingResume: BookingResume | null = null;
  private resumeConsumed = false;

  protected readonly sessionToken = this.portalSession.token;
  protected readonly sessionContact = this.portalSession.contact;
  protected readonly sessionState = this.portalSession.state;
  protected readonly loggingOut = this.portalSession.loggingOut;
  protected readonly authGateError = this.portalSession.authGateError;
  protected readonly usingSavedContact = signal(false);

  protected readonly date = this.slotSearch.date;
  protected readonly windowStart = this.slotSearch.windowStart;
  protected readonly showOtherDate = this.slotSearch.showOtherDate;
  protected readonly slots = this.slotSearch.slots;
  protected readonly loadingSlots = this.slotSearch.loading;
  protected readonly loadingResultsHeight = this.slotSearch.loadingResultsHeight;
  protected readonly slotsReadAt = this.slotSearch.readAt;
  protected readonly chosen = this.slotSearch.chosen;
  protected readonly slotError = this.slotSearch.error;
  protected readonly searchNotice = this.slotSearch.searchNotice;
  protected readonly searchProgress = this.slotSearch.searchProgress;
  protected readonly slotSelectionCleared = signal(false);

  protected readonly heading = viewChild<ElementRef<HTMLElement>>('stepHeading');
  private readonly submissionAlert = viewChild('submissionAlert', {
    read: ElementRef<HTMLElement>,
  });
  private readonly slotResults = viewChild<ElementRef<HTMLElement>>('slotResults');
  protected readonly continueButton = viewChild<ElementRef<HTMLButtonElement>>('continueButton');
  private readonly contactForm = viewChild<ElementRef<HTMLFormElement>>('contactForm');

  protected readonly labels = ['Serviço', 'Horário', 'Os seus dados', 'Rever pedido'];
  protected readonly step = signal(0);
  protected readonly departure = new DraftDeparture();

  hasUnsavedChanges(): boolean {
    return !this.receipt() && this.form.dirty;
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = createBookingContactForm(inject(FormBuilder));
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
  protected readonly selectedEquipment = computed(() => {
    const id = this.service()?.equipmentId;
    return (this.page()?.equipment ?? []).find((item) => item.id === id) ?? null;
  });
  protected readonly sending = signal(false);
  protected readonly submissionRecovery = signal<BookingSubmissionRecoveryState | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly receipt = signal<OnlineBookingReceipt | null>(null);
  protected readonly portalBooking = computed(() => this.conta() === '1');

  private readonly syncDayWindow = effect(() => {
    const day = this.date();
    const start = this.windowStart();
    if (!day) return;
    if (!start || day < start || day > addDays(start, 6)) this.windowStart.set(day);
  });
  private readonly syncTitle = effect(() => this.applyTitle());

  protected readonly firstDay = computed(() => (this.page() ? today(this.page()!.timeZone) : ''));
  protected readonly lastDay = computed(() =>
    this.page() ? addDays(this.firstDay(), this.page()!.maxDaysAhead) : '',
  );
  protected readonly days = computed(() =>
    computeDayWindow(this.windowStart(), this.firstDay(), this.lastDay()),
  );
  protected readonly lastWindowStart = computed(() =>
    computeLastWindowStart(this.firstDay(), this.lastDay()),
  );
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
    const zone = this.page()?.timeZone;
    return zone ? groupSlotsByPeriod(this.slots(), zone) : [];
  });
  protected readonly nextSlot = computed(() =>
    this.loadingSlots() || this.slotError() ? null : earliestSlot(this.slots()),
  );
  protected readonly selectedSlot = computed(() => {
    const chosen = this.chosen();
    return chosen && !this.loadingSlots() && !this.slotError()
      ? findExactSlot(this.slots(), chosen)
      : null;
  });

  async ngOnInit(): Promise<void> {
    this.crash.reset();
    const unsubscribePortalSync = this.portalSync.onEvent((event) => {
      if (event.type === 'logout') {
        this.applyPortalSessionChange('anonymous');
        clearAllBookingDrafts();
        return;
      }
      if (event.type === 'changed') {
        // The portal cookie is shared by every public booking route.
        this.applyPortalSessionChange('unknown');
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
    clearBookingDraft(String(slug.previousValue));
    clearBookingDraft(String(slug.currentValue));
    this.resetBookingState();
    this.captureResume(this.retomar());
    void this.loadPage();
  }

  private applyTitle(): void {
    const clinicName = this.page()?.clinicName;
    if (clinicName) this.title.setTitle(`Marcar · ${clinicName}`);
  }

  /** The router reuses this component across clinics: drop every trace of the previous one. */
  private resetBookingState(): void {
    this.pageRevision++;
    this.slotSearch.reset();
    this.pendingResume = null;
    this.resumeConsumed = false;
    this.pageState.set('loading');
    this.page.set(null);
    this.showAllServices.set(false);
    this.serviceId.set(null);
    this.practitionerId.set(null);
    this.sending.set(false);
    this.submissionRecovery.set(null);
    this.error.set(null);
    this.receipt.set(null);
    this.step.set(0);
    this.clearIdentification('unknown');
  }

  private clearIdentification(state: 'anonymous' | 'unknown'): void {
    this.portalSession.clear(state);
    this.usingSavedContact.set(false);
    this.sending.set(false);
    this.receipt.set(null);
    this.form.reset();
    if (this.step() === 3) this.move(2);
  }

  private applyPortalSessionChange(state: 'anonymous' | 'unknown'): void {
    const needsRecovery = this.sending() || this.submissionRecovery() || this.receipt();
    this.clearIdentification(state);
    if (needsRecovery) {
      this.submissionRecovery.set('interrupted');
    } else if (state === 'unknown' && this.step() === 2) {
      void this.enterIdentificationStep(true);
    }
  }

  protected async loadPage(): Promise<void> {
    const revision = this.beginPageLoad();
    if (hasUnresolvedBookingSubmission(this.slug())) {
      this.submissionRecovery.set('restored');
      return;
    }
    try {
      const page = await firstValueFrom(
        this.api.page(this.slug()).pipe(takeUntilDestroyed(this.destroy)),
      );
      if (this.isStalePage(revision)) return;
      await this.applyLoadedPage(page, revision);
    } catch (err) {
      if (this.isStalePage(revision)) return;
      this.pageState.set(
        err instanceof HttpErrorResponse && err.status === 404 ? 'not-found' : 'server-error',
      );
    }
  }

  private beginPageLoad(): number {
    this.crash.reset();
    const revision = ++this.pageRevision;
    this.pageState.set('loading');
    this.page.set(null);
    this.serviceId.set(null);
    this.practitionerId.set(null);
    this.chosen.set(null);
    this.slotSelectionCleared.set(false);
    this.receipt.set(null);
    this.step.set(0);
    return revision;
  }

  private isStalePage(revision: number): boolean {
    return this.destroy.destroyed || revision !== this.pageRevision;
  }

  private async applyLoadedPage(page: PublicBookingPage, revision: number): Promise<void> {
    this.page.set(page);
    this.date.set(this.firstDay());
    this.windowStart.set(this.firstDay());
    this.applyPreselectedPractitioner(page);
    if (!page.practitioners.length) {
      this.clearResumeUrl();
      this.pageState.set('booking-unavailable');
      return;
    }
    this.pageState.set('ready');
    if (await this.tryApplyResume()) return;
    if (this.isStalePage(revision)) return;
    if (!this.pendingResume) {
      const draft = readBookingDraft(this.slug());
      if (draft && (await this.restoreDraft(draft))) return;
    }
    if (this.isStalePage(revision)) return;
    this.applyPreselectedService(page);
  }

  private applyPreselectedPractitioner(page: PublicBookingPage): void {
    const preselected = this.profissional()?.trim();
    if (preselected && page.practitioners.some((p) => p.id === preselected)) {
      this.practitionerId.set(preselected);
    }
  }

  private applyPreselectedService(page: PublicBookingPage): void {
    const preselected = this.servico()?.trim();
    if (preselected && page.services.some((s) => s.id === preselected)) {
      this.chooseService(preselected);
    }
  }

  protected reloadPage(): void {
    void this.loadPage();
  }

  protected refreshSession(force = false): Promise<'authenticated' | 'anonymous' | 'transient'> {
    return this.portalSession.refresh(this.slug(), force);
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

  private validateResumeNotice(resume: BookingResume, page: PublicBookingPage): string | null {
    if (!page.services.some((s) => s.id === resume.serviceId)) {
      return 'O pedido anterior já não está disponível. Escolha novamente o horário.';
    }
    if (resume.practitionerId && !page.practitioners.some((p) => p.id === resume.practitionerId)) {
      return 'O profissional do pedido anterior já não está disponível. Escolha novamente.';
    }
    if (resume.visitDate < this.firstDay() || resume.visitDate > this.lastDay()) {
      return 'O horário anterior já não está disponível. Escolha novamente.';
    }
    return null;
  }

  private async tryApplyResume(): Promise<boolean> {
    const resume = this.pendingResume;
    const page = this.page();
    if (!resume || !page) return false;
    const notice = this.validateResumeNotice(resume, page);
    if (notice) {
      this.clearResumeUrl();
      this.searchNotice.set(notice);
      return false;
    }
    this.serviceId.set(resume.serviceId);
    this.practitionerId.set(resume.practitionerId);
    this.date.set(resume.visitDate);
    this.move(1);
    const loading = this.loadSlots(false, true);
    const revision = this.slotSearch.currentRevision();
    await Promise.all([loading, this.refreshSession(true)]);
    if (
      this.destroy.destroyed ||
      this.pendingResume !== resume ||
      this.slotSearch.currentRevision() !== revision ||
      this.step() !== 1
    ) {
      return true;
    }
    // A transient slots failure keeps the resume so the user can retry on Step 1.
    if (this.slotError()) return true;
    await this.finishResumeSelection(resume);
    return true;
  }

  private async finishResumeSelection(resume: BookingResume): Promise<void> {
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
      return;
    }
    this.chosen.set(exact);
    this.clearResumeUrl();
    this.move(2);
    if (this.sessionState() === 'unknown') await this.enterIdentificationStep();
    else this.applyIdentificationSession();
  }

  private persistDraft(): void {
    if (!this.page() || this.receipt() || this.destroy.destroyed) return;
    writeBookingDraft(this.slug(), {
      step: this.step(),
      serviceId: this.serviceId(),
      practitionerId: this.practitionerId(),
      date: this.date(),
      chosen: this.chosen(),
    });
  }

  /**
   * Rebuilds an in-progress booking after a refresh. Mirrors tryApplyResume: validates
   * the draft against the freshly loaded page, reloads slots and re-checks the session.
   */
  private async restoreDraft(draft: BookingDraft): Promise<boolean> {
    const page = this.page();
    if (!page) return false;
    const validated = validateDraftAgainstPage(draft, page, this.firstDay(), this.lastDay());
    if (validated.kind === 'step0') {
      if (validated.practitionerId) this.practitionerId.set(validated.practitionerId);
      this.persistDraft();
      return false;
    }
    if (validated.kind === 'invalid') {
      clearBookingDraft(this.slug());
      return false;
    }
    this.serviceId.set(validated.serviceId);
    this.practitionerId.set(validated.practitionerId);
    this.date.set(validated.date);
    // Keep the saved slot so a transient slots failure does not drop the selection.
    this.chosen.set(validated.chosen);
    this.move(1);
    const loading = this.loadSlots(false, true);
    const revision = this.slotSearch.currentRevision();
    await loading;
    if (this.destroy.destroyed || this.slotSearch.currentRevision() !== revision) return true;
    // A transient slots failure keeps the draft so the user can retry on Step 1.
    if (this.slotError()) return true;
    await this.finishDraftRestoration(validated.chosen, validated.step);
    return true;
  }

  private async finishDraftRestoration(
    savedSlot: PublicSlot | null,
    savedStep: number,
  ): Promise<void> {
    const chosen = savedSlot ? findExactSlot(this.slots(), savedSlot) : null;
    if (savedSlot && !chosen) {
      this.searchNotice.set(
        'O horário que tinha escolhido já não está disponível. Escolha outro horário.',
      );
    }
    this.chosen.set(chosen);
    this.persistDraft();
    if (chosen && savedStep >= 2) {
      this.move(2);
      // The session is only checked now, as if the user had just picked the slot.
      await this.enterIdentificationStep();
    }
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
      prefillBookingContactForm(this.form, this.sessionContact());
      if (!!this.chosen() && isBookingContactComplete(this.form)) {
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
    if (this.sending() || this.loggingOut() || this.submissionRecovery() || step > this.step())
      return;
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
    if (!this.sessionToken() || this.loggingOut() || this.sending()) return;
    this.error.set(null);
    const result = await this.portalSession.logout();
    if (result === 'failed') {
      this.showSubmissionError('Não foi possível terminar a sessão. Tente novamente.');
      return;
    }
    if (result === 'logged-out') {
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
    this.slotSelectionCleared.set(false);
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
    if (this.chosen()) this.slotSelectionCleared.set(true);
    this.practitionerId.set(id || null);
    this.persistDraft();
    void this.loadSlots();
  }

  protected chooseDate(value: string): void {
    if (!value || value === this.date() || value < this.firstDay() || value > this.lastDay())
      return;
    if (this.chosen()) this.slotSelectionCleared.set(true);
    this.date.set(value);
    this.showOtherDate.set(false);
    void this.loadSlots();
  }

  protected pageDays(direction: -1 | 1): void {
    const paged = computePagedWindow(
      this.windowStart(),
      this.date(),
      this.firstDay(),
      this.lastWindowStart(),
      direction,
    );
    if (!paged) return;
    this.windowStart.set(paged.windowStart);
    if (paged.date !== this.date()) {
      if (this.chosen()) this.slotSelectionCleared.set(true);
      this.date.set(paged.date);
      void this.loadSlots();
    }
  }

  protected chipDay(day: string): string {
    return formatChipDay(day);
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
    this.slotSelectionCleared.set(false);
    this.chosen.set(slot);
    this.error.set(null);
    this.persistDraft();
  }

  protected continueWithSlot(): void {
    if (!this.selectedSlot() || this.step() !== 1) return;
    this.move(2);
    void this.enterIdentificationStep();
  }

  protected review(): void {
    if (this.sessionState() !== 'authenticated' || this.loggingOut()) return;
    normalizeBookingContactForm(this.form);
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
    const loading = this.loadSlots(false, true);
    const revision = this.slotSearch.currentRevision();
    await loading;
    if (
      this.destroy.destroyed ||
      this.slotSearch.currentRevision() !== revision ||
      this.step() !== 1
    )
      return;
    if (this.slotError() || !pending) return;
    const match = findExactSlot(this.slots(), pending);
    this.chosen.set(match);
    this.persistDraft();
    if (!match) {
      this.searchNotice.set(
        'O horário que tinha escolhido já não está disponível. Escolha outro horário.',
      );
    }
  }

  private loadSlots(findNext = false, resuming = false): Promise<void> {
    const serviceId = this.serviceId();
    if (!serviceId || !this.date()) return Promise.resolve();
    if (!resuming && this.pendingResume) this.clearResumeUrl();
    return this.slotSearch.load({
      slug: this.slug(),
      serviceId,
      practitionerId: this.practitionerId(),
      lastDay: this.lastDay(),
      findNext,
      resuming,
      resultsHeight: this.slotResults()?.nativeElement.getBoundingClientRect().height ?? null,
      onSettled: () => this.persistDraft(),
    });
  }

  protected async submit(): Promise<void> {
    const slot = this.chosen();
    if (!slot || !this.canSubmitBooking()) return;
    const body = buildBookingRequestBody(this.form, this.serviceId()!, slot);
    const requestKey = this.portalSession.prepareRequestKey(body);
    const verifiedEmail = this.sessionContact()?.email ?? null;
    this.sending.set(true);
    this.error.set(null);
    this.authGateError.set(null);
    try {
      const receipt = await this.portalSession.submitRequest(
        this.slug(),
        body,
        requestKey,
        verifiedEmail,
      );
      if (this.destroy.destroyed || !this.portalSession.isCurrentRequest(requestKey)) return;
      this.applySubmissionSuccess(receipt);
    } catch (error) {
      if (this.destroy.destroyed || !this.portalSession.isCurrentRequest(requestKey)) return;
      await this.handleSubmissionError(error);
    } finally {
      if (!this.destroy.destroyed && this.portalSession.isCurrentRequest(requestKey)) {
        this.sending.set(false);
      }
    }
  }

  private canSubmitBooking(): boolean {
    return (
      !this.form.invalid &&
      !this.sending() &&
      !this.loggingOut() &&
      this.step() === 3 &&
      (!this.submissionRecovery() || this.submissionRecovery() === 'retry') &&
      !this.receipt()
    );
  }

  private applySubmissionSuccess(receipt: OnlineBookingReceipt): void {
    setUnresolvedBookingSubmission(this.slug(), false);
    this.submissionRecovery.set(null);
    this.receipt.set(receipt);
    this.form.markAsPristine();
    clearBookingDraft(this.slug());
  }

  private async handleSubmissionError(error: unknown): Promise<void> {
    if (this.submissionRecovery() === 'retry') {
      this.handleVerificationError(error);
      return;
    }
    if (error instanceof BookingSubmissionUnknownError) {
      this.submissionRecovery.set('retry');
      return;
    }
    setUnresolvedBookingSubmission(this.slug(), false);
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
  }

  private handleVerificationError(error: unknown): void {
    if (error instanceof HttpErrorResponse) {
      switch (error.status) {
        case 401:
          this.applyPortalSessionChange('anonymous');
          return;
        case 409:
          this.error.set(errorMessage(error));
          this.submissionRecovery.set('conflict');
          return;
        case 429:
          this.error.set('Aguarde antes de tentar novamente ou consulte os seus pedidos.');
          return;
      }
    }
    this.error.set('Ainda não foi possível verificar o pedido.');
  }

  protected async startAnotherRequest(): Promise<void> {
    const recovery = this.submissionRecovery();
    if (!recovery || recovery === 'retry' || this.sending()) return;
    setUnresolvedBookingSubmission(this.slug(), false);
    this.submissionRecovery.set(null);
    this.error.set(null);
    if (recovery === 'conflict') {
      this.form.controls.consent.reset(false);
      this.move(1);
      await this.loadSlots();
      return;
    }
    if (this.pendingResume) this.clearResumeUrl();
    if (!this.page()) {
      clearBookingDraft(this.slug());
      const loading = this.loadPage();
      const revision = this.pageRevision;
      await loading;
      if (this.isStalePage(revision) || this.pageState() !== 'ready') return;
    }
    this.startOver();
  }

  private showSubmissionError(message: string): void {
    this.error.set(message);
    afterNextRender(() => this.submissionAlert()?.nativeElement.focus(), {
      injector: this.injector,
    });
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
}
