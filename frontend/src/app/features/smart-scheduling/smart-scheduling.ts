import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  DOCUMENT,
  effect,
  ElementRef,
  inject,
  Injector,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  Subject,
  catchError,
  combineLatest,
  distinctUntilChanged,
  firstValueFrom,
  map,
  of,
  switchMap,
  takeUntil,
  timer,
} from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, Practitioner, Service } from '../../core/models';
import { errorDetails } from '../../core/errors';
import { dateTimeLabel, localDate, toInstant } from '../../core/clinic-time';
import { ListPages, paged } from '../../shared/paged';
import { LoadError } from '../../shared/load-error';
import { Dialog } from '../../shared/dialog';
import { ErrorReference } from '../../shared/error-reference';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PageHeader } from '../../shared/ui/page-header';
import { WhatsappContact } from '../../shared/whatsapp-contact';
import {
  SmartSchedulingApi,
  Suggestion,
  Vacancy,
  WaitlistEntry,
  WaitlistOfferSummary,
} from './smart-scheduling-api';
import { emailBadges, offerBadges, offerWhatsAppUrl, withOffers } from './smart-scheduling-offers';

interface WaitlistFormErrors {
  patientId?: string;
  serviceId?: string;
  earliest?: string;
  latest?: string;
}

@Component({
  selector: 'gf-smart-scheduling',
  imports: [
    UnsavedLeaveDialog,
    Dialog,
    ErrorReference,
    FormsModule,
    RouterLink,
    WhatsappContact,
    ListPages,
    LoadError,
    PageHeader,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './smart-scheduling.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SmartScheduling implements OnInit {
  protected readonly departure = new DraftDeparture();

  hasUnsavedChanges(): boolean {
    // Closing the form only hides it; the values come back on reopen, so they are still a draft.
    return Boolean(
      this.patientId || this.serviceId || this.practitionerId || this.earliest || this.latest,
    );
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected readonly session = inject(Session);
  private readonly document = inject(DOCUMENT);
  private selectionEpoch = this.session.contextEpoch();
  private readonly api = inject(SmartSchedulingApi);
  private readonly clinic = inject(ClinicApi);
  private readonly destroy = inject(DestroyRef);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);
  private readonly injector = inject(Injector);
  private readonly patientSearch = viewChild<ElementRef<HTMLInputElement>>('patientSearch');
  private readonly vacancyHeading = viewChild<ElementRef<HTMLElement>>('vacancyHeading');
  private readonly confirmation = viewChild<ElementRef<HTMLElement>>('confirmation');
  private readonly approveButton = viewChild<ElementRef<HTMLButtonElement>>('approveButton');
  private readonly keepCancelBtn = viewChild<ElementRef<HTMLButtonElement>>('keepCancelBtn');
  private readonly intervalFormat = computed(() => {
    const options: Intl.DateTimeFormatOptions = {
      timeZone: this.session.timeZone(),
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
    };
    return {
      local: new Intl.DateTimeFormat('pt-PT', options),
      withOffset: new Intl.DateTimeFormat('pt-PT', { ...options, timeZoneName: 'shortOffset' }),
    };
  });
  protected readonly entries = signal<WaitlistEntry[]>([]);
  // Bumped when a waitlist or offer deadline passes, even if the page is idle.
  private readonly clock = signal(0);
  // Created in the injection context, so the timer dies with the component.
  private readonly expiryTimer = effect((onCleanup) => {
    this.clock();
    const now = Date.now();
    let next = Infinity;
    for (const entry of this.entries()) {
      if (entry.status !== 'Waiting') continue;
      const end = Date.parse(entry.latestEnd);
      if (end >= now) next = Math.min(next, end);
    }
    for (const { activeOffer } of this.suggestions()) {
      if (activeOffer?.status !== 'Pending') continue;
      const end = Date.parse(activeOffer.expiresAtUtc);
      if (end > now) next = Math.min(next, end);
    }
    if (!Number.isFinite(next)) return;
    const handle = setTimeout(
      () => this.clock.update((tick) => tick + 1),
      Math.min(Math.max(0, next - now + 1), 2_147_483_647),
    );
    onCleanup(() => clearTimeout(handle));
  });
  protected readonly vacancies = signal<Vacancy[]>([]);
  protected readonly suggestions = signal<Suggestion[]>([]);
  protected readonly offerBadges = offerBadges;
  protected readonly emailBadges = emailBadges;
  protected readonly offerWhatsAppUrl = offerWhatsAppUrl;
  protected readonly dateTimeLabel = dateTimeLabel;
  protected readonly canCopy = typeof navigator.clipboard?.writeText === 'function';
  protected readonly offersUnavailable = signal(false);
  protected readonly offerNotice = signal('');
  protected readonly offerError = signal('');
  protected readonly offerErrorRef = signal<string | null>(null);
  protected readonly savingOffer = signal<string | null>(null);
  protected readonly vacancyPages = paged(() => this.vacancies());
  protected readonly suggestionPages = paged(() => this.suggestions(), {
    resetWhen: () => this.selectedVacancy()?.id,
  });
  protected readonly selectedVacancy = signal<Vacancy | null>(null);
  protected readonly selectedSuggestion = signal<Suggestion | null>(null);
  protected readonly patients = signal<Patient[]>([]);
  protected readonly services = signal<Service[]>([]);
  protected readonly servicesStatus = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly servicesError = signal('');
  protected readonly servicesErrorRef = signal<string | null>(null);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly error = signal('');
  protected readonly errorRef = signal<string | null>(null);
  protected readonly formError = signal('');
  protected readonly formErrorRef = signal<string | null>(null);
  protected readonly formErrors = signal<WaitlistFormErrors>({});
  protected readonly patientSearchError = signal('');
  protected readonly patientSearchErrorRef = signal<string | null>(null);
  protected readonly vacanciesError = signal('');
  protected readonly vacanciesErrorRef = signal<string | null>(null);
  protected readonly waitlistError = signal('');
  protected readonly waitlistErrorRef = signal<string | null>(null);
  protected readonly suggestionError = signal('');
  protected readonly suggestionErrorRef = signal<string | null>(null);
  protected readonly approvalError = signal('');
  protected readonly approvalErrorRef = signal<string | null>(null);
  protected readonly cancelError = signal('');
  protected readonly cancelErrorRef = signal<string | null>(null);
  protected readonly cancelStale = signal(false);
  protected readonly cancelNotice = signal('');
  protected readonly pendingCancel = signal<WaitlistEntry | null>(null);
  protected readonly success = signal('');
  protected readonly busy = signal(false);
  protected readonly loadingVacancies = signal(true);
  protected readonly loadingWaitlist = signal(true);
  protected readonly loading = computed(() => this.loadingVacancies() || this.loadingWaitlist());
  protected readonly loadingSuggestions = signal(false);
  protected readonly showForm = signal(false);
  protected readonly searching = signal(false);
  protected readonly searched = signal(false);
  protected readonly patientQuery = signal('');
  protected readonly page = signal(1);
  protected readonly requestedPage = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly bookedDate = signal<string | null>(null);
  private readonly query = new Subject<string>();
  private readonly selectionChanged = new Subject<void>();
  protected patientId = '';
  protected serviceId = '';
  protected practitionerId = '';
  protected earliest = '';
  protected latest = '';
  private generation = 0;
  private vacanciesGeneration = 0;
  private waitlistGeneration = 0;
  private servicesGeneration = 0;
  private setErrorState(
    messageSignal: ReturnType<typeof signal<string>>,
    refSignal: ReturnType<typeof signal<string | null>>,
    error: unknown,
  ): void {
    const details = errorDetails(error);
    messageSignal.set(details.message);
    refSignal.set(details.reference);
  }
  protected intervalLabel(start: string, end: string): string {
    const from = new Date(start);
    const to = new Date(end);
    const { local, withOffset } = this.intervalFormat();
    const offset = (instant: Date) =>
      withOffset.formatToParts(instant).find((part) => part.type === 'timeZoneName')?.value;
    // An interval crossing a clock change needs both offsets to show which times were approved.
    return offset(from) === offset(to)
      ? local.formatRange(from, to)
      : `${withOffset.format(from)} – ${withOffset.format(to)}`;
  }
  protected state(entry: WaitlistEntry): string {
    this.clock();
    return entry.status === 'Booked'
      ? 'Marcada'
      : entry.status === 'Cancelled'
        ? 'Retirada'
        : new Date(entry.latestEnd).getTime() < Date.now()
          ? 'Prazo terminado'
          : 'Em espera';
  }
  constructor() {
    effect(() => {
      const epoch = this.session.contextEpoch();
      if (this.selectionEpoch === epoch) return;
      this.selectionEpoch = epoch;
      this.clearSelection();
      if (this.savingOffer()) {
        this.savingOffer.set(null);
        this.busy.set(false);
      }
    });
    this.query
      .pipe(
        distinctUntilChanged(),
        switchMap((query) => {
          this.patientSearchError.set('');
          this.patientSearchErrorRef.set(null);
          this.patientId = '';
          this.patients.set([]);
          this.searched.set(false);
          this.searching.set(query.length >= 2);
          if (query.length < 2) return of(null);
          return timer(250).pipe(
            // Cancel the previous request as soon as the search text changes.
            switchMap(() => this.clinic.bookingPatients(query)),
            catchError((e) => {
              this.setErrorState(this.patientSearchError, this.patientSearchErrorRef, e);
              return of(null);
            }),
          );
        }),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe({
        next: (patients) => {
          this.searching.set(false);
          this.searched.set(patients !== null);
          this.patients.set(patients ?? []);
          if (patients?.length === 1) {
            this.patientId = patients[0].id;
            this.clearFormFieldError('patientId');
          }
        },
      });
    this.loadServices();
    this.clinic
      .practitioners()
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (rows) => this.practitioners.set(rows.filter((p) => p.active)),
        error: (e) => this.setErrorState(this.error, this.errorRef, e),
      });
  }

  ngOnInit(): void {
    void this.reload();
  }

  protected loadServices(): void {
    const generation = ++this.servicesGeneration;
    this.servicesStatus.set('loading');
    this.servicesError.set('');
    this.servicesErrorRef.set(null);
    this.clinic
      .services()
      .pipe(takeUntilDestroyed(this.destroy))
      .subscribe({
        next: (rows) => {
          if (generation !== this.servicesGeneration) return;
          this.services.set(rows.filter((s) => s.active));
          this.servicesStatus.set('loaded');
        },
        error: (e) => {
          if (generation !== this.servicesGeneration) return;
          this.servicesStatus.set('error');
          this.setErrorState(this.servicesError, this.servicesErrorRef, e);
        },
      });
  }
  protected search(value: string): void {
    this.formError.set('');
    this.patientQuery.set(value);
    this.query.next(value.trim());
  }
  protected clearFormFieldError(field: keyof WaitlistFormErrors): void {
    const current = this.formErrors();
    if (!current[field] && !(field === 'earliest' && current.latest)) return;
    const next: WaitlistFormErrors = { ...current };
    delete next[field];
    if (field === 'earliest' && this.earliest && this.latest && this.latest > this.earliest) {
      delete next.latest;
    }
    this.formErrors.set(next);
    if (!Object.keys(next).length) this.formError.set('');
  }
  protected toggleForm(trigger: HTMLElement): void {
    this.showForm.update((open) => !open);
    this.formError.set('');
    this.formErrors.set({});
    if (this.showForm()) {
      afterNextRender(() => this.patientSearch()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } else {
      trigger.focus();
    }
  }
  protected async refreshVacancies(heading: HTMLElement): Promise<void> {
    if (this.busy() || this.loadingVacancies()) return;
    this.approvalError.set('');
    this.clearSelection();
    heading.focus();
    await this.loadVacancies();
  }
  protected async retryWaitlist(heading: HTMLElement): Promise<void> {
    if (this.busy() || this.loadingWaitlist()) return;
    heading.focus();
    await this.loadWaitlist(this.requestedPage());
  }
  protected async loadVacancies(): Promise<boolean> {
    const generation = ++this.vacanciesGeneration;
    this.loadingVacancies.set(true);
    this.vacanciesError.set('');
    this.vacanciesErrorRef.set(null);
    try {
      const vacancies = await firstValueFrom(this.api.vacancies());
      if (generation !== this.vacanciesGeneration) return false;
      this.vacancies.set(vacancies);
      return true;
    } catch (e) {
      if (generation === this.vacanciesGeneration)
        this.setErrorState(this.vacanciesError, this.vacanciesErrorRef, e);
      return false;
    } finally {
      if (generation === this.vacanciesGeneration) this.loadingVacancies.set(false);
    }
  }
  protected async loadWaitlist(page = this.requestedPage()): Promise<boolean> {
    const generation = ++this.waitlistGeneration;
    this.requestedPage.set(page);
    this.loadingWaitlist.set(true);
    this.waitlistError.set('');
    this.waitlistErrorRef.set(null);
    try {
      const entries = await firstValueFrom(this.api.list(page));
      if (generation !== this.waitlistGeneration) return false;
      this.entries.set(entries.items);
      this.page.set(entries.page);
      this.totalPages.set(entries.totalPages);
      return true;
    } catch (e) {
      if (generation === this.waitlistGeneration)
        this.setErrorState(this.waitlistError, this.waitlistErrorRef, e);
      return false;
    } finally {
      if (generation === this.waitlistGeneration) this.loadingWaitlist.set(false);
    }
  }
  protected async reload(page = this.page()): Promise<boolean> {
    const [waitlistOk, vacanciesOk] = await Promise.all([
      this.loadWaitlist(page),
      this.loadVacancies(),
    ]);
    return waitlistOk && vacanciesOk;
  }
  protected changePage(target: number, heading: HTMLElement): void {
    if (this.busy() || this.loadingWaitlist() || target < 1 || target > this.totalPages()) return;
    heading.focus();
    void this.loadWaitlist(target);
  }
  protected async add(): Promise<void> {
    if (this.busy()) return;
    this.formError.set('');
    this.success.set('');
    const { errors, firstInvalidId } = this.validateWaitlistForm();
    this.formErrors.set(errors);
    if (firstInvalidId) {
      this.formError.set('Complete os dados da lista de espera.');
      afterNextRender(
        () => this.host.nativeElement.querySelector<HTMLElement>(`#${firstInvalidId}`)?.focus(),
        { injector: this.injector },
      );
      return;
    }
    this.busy.set(true);
    try {
      await firstValueFrom(
        this.api.add({
          patientId: this.patientId,
          serviceId: this.serviceId,
          preferredPractitionerId: this.practitionerId || null,
          earliestStart: toInstant(this.earliest, this.session.timeZone()),
          latestEnd: toInstant(this.latest, this.session.timeZone()),
        }),
      );
      this.resetWaitlistForm();
      await this.reloadSelection(1);
    } catch (e) {
      this.setErrorState(this.formError, this.formErrorRef, e);
    } finally {
      this.busy.set(false);
    }
  }

  private validateWaitlistForm(): { errors: WaitlistFormErrors; firstInvalidId: string | null } {
    const errors: WaitlistFormErrors = {};
    let firstInvalidId: string | null = null;
    if (!this.patientId) {
      errors.patientId = 'Selecione um cliente.';
      firstInvalidId ??= 'waitlist-patient';
    }
    if (!this.serviceId) {
      errors.serviceId = this.missingServiceMessage();
      firstInvalidId ??= 'waitlist-service';
    }
    if (!this.earliest) {
      errors.earliest = 'Indique a data e hora iniciais.';
      firstInvalidId ??= 'waitlist-earliest';
    }
    if (!this.latest) {
      errors.latest = 'Indique a data e hora finais.';
      firstInvalidId ??= 'waitlist-latest';
    } else if (this.earliest && this.latest <= this.earliest) {
      errors.latest = 'A data final deve ser posterior à inicial.';
      firstInvalidId ??= 'waitlist-latest';
    }
    return { errors, firstInvalidId };
  }

  private missingServiceMessage(): string {
    if (this.servicesStatus() === 'loading') return 'Aguarde o carregamento dos serviços.';
    if (this.servicesStatus() === 'error') {
      return 'Não foi possível carregar os serviços. Tente novamente antes de guardar.';
    }
    return this.services().length
      ? 'Selecione um serviço.'
      : 'Não existem serviços ativos configurados neste gabinete.';
  }

  private resetWaitlistForm(): void {
    this.success.set('Cliente adicionado à lista de espera.');
    this.search('');
    this.serviceId = '';
    this.practitionerId = '';
    this.earliest = '';
    this.latest = '';
    this.formErrors.set({});
    this.formError.set('');
    this.showForm.set(false);
  }
  protected async chooseVacancy(vacancy: Vacancy, heading?: HTMLElement): Promise<void> {
    const generation = ++this.generation;
    this.selectionChanged.next();
    this.clearOfferFeedback();
    this.offersUnavailable.set(false);
    this.selectedVacancy.set(vacancy);
    this.selectedSuggestion.set(null);
    this.suggestions.set([]);
    this.loadingSuggestions.set(true);
    this.suggestionError.set('');
    this.suggestionErrorRef.set(null);
    heading?.focus();
    try {
      const { rows, offers } = await firstValueFrom(
        combineLatest({
          rows: this.api.suggestions(vacancy.id),
          offers: this.api.listOffers(vacancy.id).pipe(catchError(() => of(null))),
        }).pipe(takeUntil(this.selectionChanged), takeUntilDestroyed(this.destroy)),
      );
      if (!this.currentSelection(generation)) return;
      this.offersUnavailable.set(offers === null);
      this.suggestions.set(withOffers(rows, offers ?? [], vacancy.id));
    } catch (e) {
      if (this.currentSelection(generation))
        this.setErrorState(this.suggestionError, this.suggestionErrorRef, e);
    } finally {
      if (this.currentSelection(generation)) this.loadingSuggestions.set(false);
    }
  }
  private currentSelection(generation: number): boolean {
    return (
      !this.destroy.destroyed &&
      this.selectionEpoch === this.session.contextEpoch() &&
      generation === this.generation
    );
  }
  private clearOfferFeedback(): void {
    this.offerNotice.set('');
    this.offerError.set('');
    this.offerErrorRef.set(null);
  }
  protected offerStatus(
    offer?: WaitlistOfferSummary | null,
  ): WaitlistOfferSummary['status'] | undefined {
    this.clock();
    if (offer?.status === 'Pending' && Date.parse(offer.expiresAtUtc) <= Date.now()) {
      return 'Expired';
    }
    return offer?.status;
  }
  protected offerLink(offer: WaitlistOfferSummary): string | null {
    const token = offer.publicToken;
    if (!token || token === '.' || token === '..' || this.offerStatus(offer) !== 'Pending')
      return null;
    return `${this.document.location.origin}/vaga/${encodeURIComponent(token)}`;
  }
  protected async copyOffer(offer: WaitlistOfferSummary): Promise<void> {
    const generation = this.generation;
    const link = this.offerLink(offer);
    if (!link || this.busy() || !this.currentSelection(generation)) return;
    if (!this.suggestions().some((row) => row.activeOffer === offer)) return;
    this.clearOfferFeedback();
    try {
      await navigator.clipboard.writeText(link);
      if (this.currentSelection(generation)) this.offerNotice.set('Ligação copiada.');
    } catch {
      if (this.currentSelection(generation))
        this.offerError.set('Não foi possível copiar a ligação.');
    }
  }
  protected async changeOffer(
    suggestion: Suggestion,
    action: 'send' | 'cancel',
    heading: HTMLElement,
  ): Promise<void> {
    const generation = this.generation;
    const epoch = this.session.contextEpoch();
    const vacancy = this.selectedVacancy();
    if (!vacancy || this.busy() || !this.currentSelection(generation)) return;
    if (!this.suggestions().includes(suggestion)) return;
    const request = this.offerRequest(suggestion, vacancy.id, action);
    if (!request) return;
    this.clearOfferFeedback();
    this.approvalError.set('');
    this.busy.set(true);
    this.savingOffer.set(suggestion.entryId);
    try {
      const updated = await firstValueFrom(
        request.pipe(takeUntil(this.selectionChanged), takeUntilDestroyed(this.destroy)),
      );
      if (!this.currentSelection(generation)) return;
      if (updated.vacancyId !== vacancy.id || updated.waitlistEntryId !== suggestion.entryId) {
        this.offerError.set(
          'Não foi possível verificar a oferta. Atualize as vagas antes de continuar.',
        );
        return;
      }
      this.suggestions.update((rows) =>
        rows.map((row) => (row === suggestion ? { ...row, activeOffer: updated } : row)),
      );
      this.offerNotice.set(action === 'cancel' ? 'Oferta cancelada.' : 'Oferta criada.');
      heading.focus();
    } catch (e) {
      if (!this.currentSelection(generation)) return;
      await this.handleOfferError(e, vacancy);
    } finally {
      if (!this.destroy.destroyed && epoch === this.session.contextEpoch()) {
        this.savingOffer.set(null);
        this.busy.set(false);
      }
    }
  }
  private offerRequest(suggestion: Suggestion, vacancyId: string, action: 'send' | 'cancel') {
    const offer = suggestion.activeOffer;
    const status = this.offerStatus(offer);
    if (action === 'cancel') {
      if (!offer || status !== 'Pending') return null;
      return this.api
        .cancelOffer(offer.id)
        .pipe(
          map(
            (result): WaitlistOfferSummary =>
              result ?? { ...offer, status: 'Cancelled', publicToken: null },
          ),
        );
    }
    if (this.offersUnavailable() || status === 'Pending' || status === 'Claimed') return null;
    return this.api.sendOffer(suggestion, vacancyId, {
      sendEmail: !!suggestion.patientEmail?.trim(),
    });
  }
  private async handleOfferError(error: unknown, vacancy: Vacancy): Promise<void> {
    if (error instanceof HttpErrorResponse && [409, 412].includes(error.status)) {
      this.approvalErrorRef.set(null);
      this.approvalError.set(
        'A vaga ou a oferta mudou. Reveja as sugestões atualizadas antes de continuar.',
      );
      this.vacancyHeading()?.nativeElement.focus();
      await this.reloadSelection(this.page(), vacancy);
    } else {
      this.setErrorState(this.offerError, this.offerErrorRef, error);
    }
  }
  protected openVacancy(vacancy: Vacancy, heading: HTMLElement): void {
    this.approvalError.set('');
    void this.chooseVacancy(vacancy, heading);
  }
  protected selectSuggestion(suggestion: Suggestion): void {
    this.approvalError.set('');
    this.selectedSuggestion.set(suggestion);
    afterNextRender(() => this.confirmation()?.nativeElement.focus(), { injector: this.injector });
  }
  protected deselectSuggestion(heading: HTMLElement): void {
    this.selectedSuggestion.set(null);
    heading.focus();
  }
  private clearSelection(): void {
    this.generation++;
    this.selectionChanged.next();
    this.clearOfferFeedback();
    this.offersUnavailable.set(false);
    this.selectedVacancy.set(null);
    this.selectedSuggestion.set(null);
    this.suggestions.set([]);
    this.loadingSuggestions.set(false);
    this.suggestionError.set('');
  }
  private async reloadSelection(
    page = this.page(),
    vacancy = this.selectedVacancy(),
  ): Promise<void> {
    this.clearSelection();
    const generation = this.generation;
    const [, vacanciesOk] = await Promise.all([this.loadWaitlist(page), this.loadVacancies()]);
    if (vacanciesOk && this.currentSelection(generation)) {
      const current = this.vacancies().find((row) => row.id === vacancy?.id);
      if (current) await this.chooseVacancy(current);
    }
  }
  protected async approve(heading?: HTMLElement): Promise<void> {
    const suggestion = this.selectedSuggestion(),
      vacancy = this.selectedVacancy();
    if (this.busy() || !suggestion || !vacancy) return;
    this.busy.set(true);
    this.approvalError.set('');
    this.success.set('');
    this.bookedDate.set(null);
    try {
      const appointment = await firstValueFrom(this.api.approve(suggestion, vacancy.id));
      this.bookedDate.set(localDate(appointment.startsAt, this.session.timeZone()));
      this.success.set('Marcação criada. A vaga foi ocupada e a entrada ficou tratada.');
      this.clearSelection();
      heading?.focus();
      await this.reload();
    } catch (e) {
      if (e instanceof HttpErrorResponse && [409, 412].includes(e.status)) {
        this.approvalError.set(
          'A vaga ou a sugestão mudou. Reveja as sugestões atualizadas antes de confirmar novamente.',
        );
        heading?.focus();
        await this.reloadSelection(this.page(), vacancy);
      } else {
        this.setErrorState(this.approvalError, this.approvalErrorRef, e);
        afterNextRender(() => this.approveButton()?.nativeElement.focus(), {
          injector: this.injector,
        });
      }
    } finally {
      this.busy.set(false);
    }
  }
  protected requestCancel(entry: WaitlistEntry): void {
    if (this.busy()) return;
    this.cancelError.set('');
    this.cancelStale.set(false);
    this.cancelNotice.set('');
    this.pendingCancel.set(entry);
    afterNextRender(() => this.keepCancelBtn()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }
  protected closeCancelDialog(): void {
    if (this.busy()) return;
    this.pendingCancel.set(null);
    this.cancelStale.set(false);
    this.cancelError.set('');
  }
  protected async confirmCancel(heading: HTMLElement): Promise<void> {
    const entry = this.pendingCancel();
    if (this.busy() || !entry || this.cancelStale()) return;
    this.busy.set(true);
    this.cancelError.set('');
    this.cancelNotice.set('');
    try {
      await firstValueFrom(this.api.cancel(entry));
      this.pendingCancel.set(null);
      this.cancelStale.set(false);
      this.cancelNotice.set(`Pedido de ${entry.patientName} retirado da lista de espera.`);
      afterNextRender(() => heading.focus(), { injector: this.injector });
      await this.reloadSelection();
    } catch (e) {
      if (e instanceof HttpErrorResponse && [409, 412].includes(e.status)) {
        this.cancelStale.set(true);
        this.cancelError.set(
          'Este pedido foi alterado ou já foi tratado por outra pessoa. Atualize a lista antes de continuar.',
        );
      } else {
        this.setErrorState(this.cancelError, this.cancelErrorRef, e);
      }
    } finally {
      this.busy.set(false);
    }
  }
  protected async refreshAfterCancelConflict(heading: HTMLElement): Promise<void> {
    const entry = this.pendingCancel();
    if (this.busy() || !entry) return;
    this.busy.set(true);
    this.cancelError.set('');
    try {
      const [waitlistOk] = await Promise.all([
        this.loadWaitlist(this.page()),
        this.loadVacancies(),
      ]);
      if (!waitlistOk) {
        this.cancelError.set(this.waitlistError() || 'Não foi possível atualizar a lista.');
        return;
      }
      const refreshed = this.entries().find((row) => row.id === entry.id);
      if (refreshed && refreshed.status === 'Waiting') {
        this.pendingCancel.set(refreshed);
        this.cancelStale.set(false);
        afterNextRender(() => this.keepCancelBtn()?.nativeElement.focus(), {
          injector: this.injector,
        });
      } else {
        this.pendingCancel.set(null);
        this.cancelStale.set(false);
        this.cancelNotice.set(
          refreshed
            ? `Lista atualizada. O pedido de ${entry.patientName} já não está em espera.`
            : `Lista atualizada. O pedido de ${entry.patientName} não aparece na página atual; verifique a lista antes de tentar novamente.`,
        );
        afterNextRender(() => heading.focus(), { injector: this.injector });
      }
    } finally {
      this.busy.set(false);
    }
  }
}
