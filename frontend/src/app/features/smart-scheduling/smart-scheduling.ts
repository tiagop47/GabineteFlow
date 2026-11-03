import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  Subject,
  catchError,
  debounceTime,
  distinctUntilChanged,
  firstValueFrom,
  of,
  switchMap,
} from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, Practitioner, Service } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { toInstant } from '../../core/clinic-time';
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { WhatsappContact } from '../../shared/whatsapp-contact';
import { SmartSchedulingApi, Suggestion, Vacancy, WaitlistEntry } from './smart-scheduling-api';

@Component({
  selector: 'gf-smart-scheduling',
  imports: [FormsModule, RouterLink, WhatsappContact, ListPages, ...UI_PRIMITIVES],
  templateUrl: './smart-scheduling.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SmartScheduling {
  protected readonly session = inject(Session);
  private readonly api = inject(SmartSchedulingApi);
  private readonly clinic = inject(ClinicApi);
  private readonly destroy = inject(DestroyRef);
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
  protected readonly success = signal('');
  protected readonly busy = signal(false);
  protected readonly loadingSuggestions = signal(false);
  protected readonly page = signal(1);
  protected readonly totalPages = signal(1);
  protected readonly bookedId = signal<string | null>(null);
  protected readonly query = new Subject<string>();
  protected patientId = '';
  protected serviceId = '';
  protected practitionerId = '';
  protected earliest = '';
  protected latest = '';
  private generation = 0;
  protected label(value: string): string {
    return new Intl.DateTimeFormat('pt-PT', {
      timeZone: this.session.timeZone(),
      dateStyle: 'short',
      timeStyle: 'short',
    }).format(new Date(value));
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
        debounceTime(250),
        distinctUntilChanged(),
        switchMap((query) =>
          this.clinic.bookingPatients(query.trim()).pipe(
            catchError((e) => {
              this.error.set(errorMessage(e));
              return of([] as Patient[]);
            }),
          ),
        ),
        takeUntilDestroyed(this.destroy),
      )
      .subscribe({
        next: (patients) => {
          this.patients.set(patients);
          this.patientId = '';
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
  protected async reload(page = this.page()): Promise<void> {
    try {
      const [entries, vacancies] = await Promise.all([
        firstValueFrom(this.api.list(page)),
        firstValueFrom(this.api.vacancies()),
      ]);
      this.entries.set(entries.items);
      this.page.set(entries.page);
      this.totalPages.set(entries.totalPages);
      this.vacancies.set(vacancies);
    } catch (e) {
      this.error.set(errorMessage(e));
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
      this.success.set('Paciente adicionado à lista de espera. Nenhuma mensagem enviada.');
      this.patientId = '';
      this.patients.set([]);
      await this.reload(1);
      if (this.selectedVacancy()) await this.chooseVacancy(this.selectedVacancy()!);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async chooseVacancy(vacancy: Vacancy): Promise<void> {
    const generation = ++this.generation;
    this.selectedVacancy.set(vacancy);
    this.selectedSuggestion.set(null);
    this.suggestions.set([]);
    this.loadingSuggestions.set(true);
    this.error.set('');
    try {
      const rows = await firstValueFrom(this.api.suggestions(vacancy.id));
      if (generation === this.generation) this.suggestions.set(rows);
    } catch (e) {
      if (generation === this.generation) this.error.set(errorMessage(e));
    } finally {
      if (generation === this.generation) this.loadingSuggestions.set(false);
    }
  }
  protected async approve(): Promise<void> {
    const suggestion = this.selectedSuggestion(),
      vacancy = this.selectedVacancy();
    if (this.busy() || !suggestion || !vacancy) return;
    this.busy.set(true);
    this.error.set('');
    this.success.set('');
    try {
      const appointment = await firstValueFrom(this.api.approve(suggestion, vacancy.id));
      this.bookedId.set(appointment.id);
      this.success.set('Marcação criada. A vaga foi ocupada e a entrada ficou tratada.');
      this.selectedVacancy.set(null);
      this.selectedSuggestion.set(null);
      this.suggestions.set([]);
      await this.reload();
    } catch (e) {
      this.error.set(errorMessage(e));
      this.selectedSuggestion.set(null);
      await this.reload();
    } finally {
      this.busy.set(false);
    }
  }
  protected async cancel(entry: WaitlistEntry): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.api.cancel(entry));
      await this.reload();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
