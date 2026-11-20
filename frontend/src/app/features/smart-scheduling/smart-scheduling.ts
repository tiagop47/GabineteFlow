import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  Subject,
  catchError,
  distinctUntilChanged,
  firstValueFrom,
  of,
  switchMap,
  timer,
} from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, Practitioner, Service } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { toInstant } from '../../core/clinic-time';
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PageHeader } from '../../shared/ui/page-header';
import { WhatsappContact } from '../../shared/whatsapp-contact';
import { SmartSchedulingApi, Suggestion, Vacancy, WaitlistEntry } from './smart-scheduling-api';

@Component({
  selector: 'gf-smart-scheduling',
  imports: [FormsModule, RouterLink, WhatsappContact, ListPages, PageHeader, ...UI_PRIMITIVES],
  templateUrl: './smart-scheduling.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SmartScheduling {
  protected readonly session = inject(Session);
  private readonly api = inject(SmartSchedulingApi);
  private readonly clinic = inject(ClinicApi);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly patientSearch = viewChild<ElementRef<HTMLInputElement>>('patientSearch');
  private readonly confirmation = viewChild<ElementRef<HTMLElement>>('confirmation');
  private readonly approveButton = viewChild<ElementRef<HTMLButtonElement>>('approveButton');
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
  protected readonly vacancies = signal<Vacancy[]>([]);
  protected readonly suggestions = signal<Suggestion[]>([]);
  protected readonly vacancyPages = paged(() => this.vacancies());
  protected readonly suggestionPages = paged(() => this.suggestions(), {
    resetWhen: () => this.selectedVacancy()?.id,
  });
  protected readonly selectedVacancy = signal<Vacancy | null>(null);
  protected readonly selectedSuggestion = signal<Suggestion | null>(null);
  protected readonly patients = signal<Patient[]>([]);
  protected readonly services = signal<Service[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly error = signal('');
  protected readonly loadError = signal('');
  protected readonly suggestionError = signal('');
  protected readonly approvalError = signal('');
  protected readonly cancelError = signal('');
  protected readonly success = signal('');
  protected readonly busy = signal(false);
  protected readonly loading = signal(true);
  protected readonly loadingSuggestions = signal(false);
  protected readonly showForm = signal(false);
  protected readonly searching = signal(false);
  protected readonly searched = signal(false);
  protected readonly patientQuery = signal('');
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly bookedId = signal<string | null>(null);
  private readonly query = new Subject<string>();
  protected patientId = '';
  protected serviceId = '';
  protected practitionerId = '';
  protected earliest = '';
  protected latest = '';
  private generation = 0;
  private reloadGeneration = 0;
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
    return entry.status === 'Booked'
      ? 'Marcada'
      : entry.status === 'Cancelled'
        ? 'Retirada'
        : new Date(entry.latestEnd).getTime() < Date.now()
          ? 'Prazo terminado'
          : 'Em espera';
  }
  constructor() {
    this.query
      .pipe(
        distinctUntilChanged(),
        switchMap((query) => {
          this.patientId = '';
          this.patients.set([]);
          this.searched.set(false);
          this.searching.set(query.length >= 2);
          if (query.length < 2) return of(null);
          return timer(250).pipe(
            // Cancel the previous request as soon as the search text changes.
            switchMap(() => this.clinic.bookingPatients(query)),
            catchError((e) => {
              this.error.set(errorMessage(e));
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
        },
        error: (e) => this.error.set(errorMessage(e)),
      });
    this.clinic
      .services()
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (rows) => this.services.set(rows.filter((s) => s.active)),
        error: (e) => this.error.set(errorMessage(e)),
      });
    this.clinic
      .practitioners()
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (rows) => this.practitioners.set(rows.filter((p) => p.active)),
        error: (e) => this.error.set(errorMessage(e)),
      });
    void this.reload();
  }
  protected search(value: string): void {
    this.error.set('');
    this.patientQuery.set(value);
    this.query.next(value.trim());
  }
  protected toggleForm(trigger: HTMLElement): void {
    this.showForm.update((open) => !open);
    if (this.showForm()) {
      afterNextRender(() => this.patientSearch()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } else {
      trigger.focus();
    }
  }
  protected async refresh(heading: HTMLElement): Promise<void> {
    this.approvalError.set('');
    this.clearSelection();
    heading.focus();
    await this.reload();
  }
  protected async reload(page = this.page()): Promise<boolean> {
    const generation = ++this.reloadGeneration;
    this.loading.set(true);
    this.loadError.set('');
    try {
      const [entries, vacancies] = await Promise.all([
        firstValueFrom(this.api.list(page)),
        firstValueFrom(this.api.vacancies()),
      ]);
      if (generation !== this.reloadGeneration) return false;
      this.entries.set(entries.items);
      this.page.set(entries.page);
      this.totalPages.set(entries.totalPages);
      this.vacancies.set(vacancies);
      return true;
    } catch (e) {
      if (generation === this.reloadGeneration) this.loadError.set(errorMessage(e));
      return false;
    } finally {
      if (generation === this.reloadGeneration) this.loading.set(false);
    }
  }
  protected async add(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.success.set('');
    try {
      if (!this.patientId || !this.serviceId || !this.earliest || !this.latest)
        throw new Error('Complete os dados da lista de espera.');
      await firstValueFrom(
        this.api.add({
          patientId: this.patientId,
          serviceId: this.serviceId,
          preferredPractitionerId: this.practitionerId || null,
          earliestStart: toInstant(this.earliest, this.session.timeZone()),
          latestEnd: toInstant(this.latest, this.session.timeZone()),
        }),
      );
      this.success.set('Paciente adicionado à lista de espera.');
      this.search('');
      await this.reloadSelection(1);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async chooseVacancy(vacancy: Vacancy, heading?: HTMLElement): Promise<void> {
    const generation = ++this.generation;
    this.selectedVacancy.set(vacancy);
    this.selectedSuggestion.set(null);
    this.suggestions.set([]);
    this.loadingSuggestions.set(true);
    this.suggestionError.set('');
    heading?.focus();
    try {
      const rows = await firstValueFrom(this.api.suggestions(vacancy.id));
      if (generation === this.generation) this.suggestions.set(rows);
    } catch (e) {
      if (generation === this.generation) this.suggestionError.set(errorMessage(e));
    } finally {
      if (generation === this.generation) this.loadingSuggestions.set(false);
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
    if (await this.reload(page)) {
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
    this.bookedId.set(null);
    try {
      const appointment = await firstValueFrom(this.api.approve(suggestion, vacancy.id));
      this.bookedId.set(appointment.id);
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
        this.approvalError.set(errorMessage(e));
        afterNextRender(() => this.approveButton()?.nativeElement.focus(), {
          injector: this.injector,
        });
      }
    } finally {
      this.busy.set(false);
    }
  }
  protected async cancel(entry: WaitlistEntry, heading: HTMLElement): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.cancelError.set('');
    try {
      await firstValueFrom(this.api.cancel(entry));
      heading.focus();
      await this.reloadSelection();
    } catch (e) {
      this.cancelError.set(errorMessage(e));
      heading.focus();
    } finally {
      this.busy.set(false);
    }
  }
}
