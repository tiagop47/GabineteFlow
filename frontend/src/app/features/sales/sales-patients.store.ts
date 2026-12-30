import {
  DestroyRef,
  Injectable,
  Signal,
  WritableSignal,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Subject, catchError, firstValueFrom, switchMap, timer } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import {
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
} from '../../core/phone';
import { Patient } from '../../core/models';

/**
 * Parent-owned state the patient unit cannot own: the shared busy flag, the sale
 * freeze and the patient choice itself (which rotates the sale key upstream).
 */
export interface PatientSelectionHost {
  readonly busy: WritableSignal<boolean>;
  readonly frozen: Signal<boolean>;
  choose(patient: Patient | null): void;
}

/**
 * Patient picker state for the POS: dialog draft, debounced search and inline
 * creation. Sale-level concerns (busy, frozen, key rotation) go through the host.
 */
@Injectable()
export class SalesPatientsStore {
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  private host: PatientSelectionHost | null = null;
  private readonly patientSearch = new Subject<string>();

  readonly patient = signal<Patient | null>(null);
  readonly choosingPatient = signal(false);
  readonly confirmPatientDiscard = signal(false);
  readonly searchingPatients = signal(false);
  readonly patientResults = signal<Patient[]>([]);
  readonly patientQuery = signal('');
  readonly patientError = signal('');
  readonly creatingPatient = signal(false);
  readonly newPatient = signal({ name: '', phone: '', taxNumber: '' });

  readonly invalidNewPatientPhone = computed(() => {
    const phone = this.newPatient().phone.trim();
    if (!phone) return false;
    const { code, number } = splitPhone(formatInternationalPhone(DEFAULT_COUNTRY_CODE, phone));
    return !isValidNationalPhone(code, number);
  });

  constructor() {
    this.patientSearch
      .pipe(
        switchMap((query) =>
          query.length < 2
            ? EMPTY
            : timer(250).pipe(
                switchMap(() => this.api.patients(query)),
                catchError((error) => {
                  this.patientError.set(errorMessage(error));
                  this.searchingPatients.set(false);
                  return EMPTY;
                }),
              ),
        ),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((found) => {
        this.patientResults.set(found.filter((patient) => patient.active));
        this.searchingPatients.set(false);
      });
  }

  attach(host: PatientSelectionHost): void {
    this.host = host;
  }

  /** Applies a chosen patient and closes the dialog; key rotation stays with the host. */
  select(patient: Patient | null): void {
    this.patient.set(patient);
    this.resetDialog();
  }

  searchPatients(query: string): void {
    this.patientQuery.set(query);
    this.patientResults.set([]);
    this.patientError.set('');
    this.searchingPatients.set(query.trim().length >= 2);
    this.patientSearch.next(query.trim());
  }

  chooseSearchResult(patient: Patient): void {
    if (this.choosingPatient() && this.patientResults().includes(patient)) {
      this.host?.choose(patient);
    }
  }

  backToPatientSearch(): void {
    this.creatingPatient.set(false);
    this.searchPatients(this.patientQuery());
  }

  startNewPatient(): void {
    const typed = this.patientQuery().trim();
    this.newPatient.set({ name: /\p{L}/u.test(typed) ? typed : '', phone: '', taxNumber: '' });
    this.searchPatients('');
    this.patientQuery.set(typed);
    this.creatingPatient.set(true);
  }

  changeNewPatient(field: 'name' | 'phone' | 'taxNumber', value: string): void {
    this.newPatient.update((current) => ({ ...current, [field]: value }));
  }

  async createPatient(): Promise<void> {
    const host = this.host;
    const { name, phone, taxNumber } = this.newPatient();
    if (!host || host.busy() || !name.trim()) return;
    host.busy.set(true);
    this.patientError.set('');
    try {
      host.choose(
        await firstValueFrom(
          this.api.createPatient({
            name: name.trim(),
            email: null,
            phone: formatInternationalPhone(DEFAULT_COUNTRY_CODE, phone),
            taxNumber: taxNumber.trim() || null,
            birthDate: null,
          }),
        ),
      );
    } catch (error) {
      this.patientError.set(errorMessage(error));
    } finally {
      host.busy.set(false);
    }
  }

  openPatientDialog(): void {
    const host = this.host;
    if (!host || host.frozen() || host.busy()) return;
    this.patientError.set('');
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(true);
  }

  hasPatientDialogDraft(): boolean {
    return this.creatingPatient()
      ? Object.values(this.newPatient()).some((value) => value.trim().length > 0)
      : false;
  }

  requestClosePatientDialog(): void {
    const host = this.host;
    if (!host || host.busy()) return;
    if (this.hasPatientDialogDraft()) {
      this.confirmPatientDiscard.set(true);
      return;
    }
    this.closePatientDialog();
  }

  discardPatientDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.closePatientDialog();
  }

  closePatientDialog(): void {
    const host = this.host;
    if (!host || host.busy()) return;
    this.resetDialog();
  }

  private resetDialog(): void {
    this.confirmPatientDiscard.set(false);
    this.choosingPatient.set(false);
    this.creatingPatient.set(false);
    this.searchPatients('');
  }
}
