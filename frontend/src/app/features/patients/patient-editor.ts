import { UiButton } from '../../shared/ui/primitives';
import { HttpErrorResponse } from '@angular/common/http';
import { Temporal } from '@js-temporal/polyfill';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  ElementRef,
  Injector,
  computed,
  inject,
  input,
  OnInit,
  output,
  signal,
  untracked,
} from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { today } from '../../core/clinic-time';
import { Patient } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { focusFirstInvalidAfterRender } from './patient-editor.focus';
import {
  COUNTRY_DIAL_CODES,
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
} from '../../core/phone';
let nextEditorId = 0;

const contactLabels = {
  name: 'Nome',
  email: 'Email',
  phone: 'Telefone / Telemóvel',
  taxNumber: 'NIF',
};
type ContactField = keyof typeof contactLabels;
type ReconciledField = ContactField | 'birthDate';

@Component({
  selector: 'gf-patient-editor',
  imports: [UiButton, Dialog, ReactiveFormsModule],
  templateUrl: './patient-editor.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientEditor implements OnInit {
  readonly patient = input<Patient | null>(null);
  readonly initialName = input('');
  readonly initialPhone = input('');
  readonly initialTaxNumber = input('');
  readonly cancelLabel = input('Cancelar');
  readonly contextMessage = input('');
  readonly closed = output<void>();
  readonly saved = output<Patient>();
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  /** Several editors can coexist (list + detail); ids must be unique per instance. */
  private readonly uid = `pe-${++nextEditorId}`;
  constructor() {
    const onVisibilityChange = () => {
      if (document.visibilityState === 'visible') this.dayTick.update((n) => n + 1);
    };
    document.addEventListener('visibilitychange', onVisibilityChange);
    this.destroyRef.onDestroy(() =>
      document.removeEventListener('visibilitychange', onVisibilityChange),
    );
  }
  protected readonly domId = (name: string) => `${this.uid}-${name}`;
  private latestPatient: Patient | null = null;
  protected readonly contactConflict = signal<{
    patient: Patient;
    fields: ReconciledField[];
  } | null>(null);
  protected readonly contactLabels = { ...contactLabels, birthDate: 'Data de nascimento' };
  protected readonly refreshRequired = signal(false);
  protected readonly refreshNotice = signal('');
  private destroyed = false;
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly birthDateReadOnly = signal(false);
  protected readonly birthDateLoading = signal(false);
  protected readonly birthDateUnavailable = signal(false);
  protected readonly confirmDiscard = signal(false);
  protected readonly submitLabel = computed(() => {
    if (this.busy()) return 'A guardar…';
    if (this.birthDateLoading()) return 'A consultar a data…';
    return this.patient() ? 'Guardar alterações' : 'Criar cliente';
  });
  protected readonly birthDateHelp = computed(() => {
    if (this.birthDateLoading()) return 'A consultar a origem da data…';
    if (this.birthDateUnavailable()) return 'Data por confirmar. Pode guardar os restantes dados.';
    if (this.birthDateReadOnly()) return 'Data fornecida pelo XD. Altere-a no XD.';
    return 'Usada no SMS de aniversário, se não houver recusa.';
  });
  // Bumped at each clinic-local midnight (and when the tab becomes visible again) so `today()`
  // never goes stale while the editor stays open across the day boundary.
  private readonly dayTick = signal(0);
  protected readonly today = computed(() => {
    this.dayTick();
    return today(this.session.timeZone());
  });
  private readonly midnightTimer = effect((onCleanup) => {
    this.dayTick();
    const zone = this.session.timeZone();
    const nextMidnight = Temporal.Now.zonedDateTimeISO(zone)
      .toPlainDate()
      .add({ days: 1 })
      .toZonedDateTime(zone)
      .toInstant().epochMilliseconds;
    const delay = Math.min(Math.max(1_000, nextMidnight - Date.now()), 2_147_483_647);
    const handle = setTimeout(() => this.dayTick.update((n) => n + 1), delay);
    onCleanup(() => clearTimeout(handle));
  });
  private readonly revalidateOnDayChange = effect(() => {
    this.today();
    untracked(() => this.form.controls.birthDate.updateValueAndValidity({ emitEvent: false }));
  });
  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    phone: ['', Validators.maxLength(20)],
    taxNumber: ['', Validators.maxLength(30)],
    birthDate: [
      '',
      (control: AbstractControl<string>) => {
        const original = this.latestPatient?.birthDate ?? '';
        if (control.value && control.value === original) return null;
        return control.value > this.today() ? { futureDate: true } : null;
      },
    ],
  });
  protected selectedPlaceholder(): string {
    const code = this.form.controls.countryCode.value;
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || 'Número de telefone';
  }
  protected invalidPhone(): boolean {
    const { countryCode, phone } = this.form.controls;
    const value = phone.value.trim();
    if (!value) return false;
    const { code, number } = /^(\+|00)/.test(value)
      ? splitPhone(formatInternationalPhone(countryCode.value, value))
      : { code: countryCode.value, number: value };
    return !isValidNationalPhone(code, number);
  }
  ngOnInit(): void {
    void this.initialize();
  }

  private async initialize(): Promise<void> {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
    });
    const patient = this.patient();
    this.latestPatient = patient;
    if (patient) {
      const { code, number } = splitPhone(patient.phone);
      this.form.reset({
        name: patient.name,
        email: patient.email ?? '',
        countryCode: code,
        phone: number,
        taxNumber: patient.taxNumber ?? '',
        birthDate: patient.birthDate ?? '',
      });
      this.birthDateReadOnly.set(true);
      this.birthDateLoading.set(true);
      this.form.controls.birthDate.disable();
      try {
        const current = await firstValueFrom(this.api.patient(patient.id));
        if (this.destroyed) return;
        this.reconcileContacts(patient, current);
      } catch {
        if (this.destroyed) return;
        this.birthDateUnavailable.set(true);
      } finally {
        if (!this.destroyed) this.birthDateLoading.set(false);
      }
    } else {
      this.form.controls.name.setValue(this.initialName());
      const { code, number } = splitPhone(this.initialPhone());
      this.form.patchValue({
        countryCode: code,
        phone: number,
        taxNumber: this.initialTaxNumber(),
      });
    }
  }
  private reconcileContacts(initial: Patient, current: Patient): void {
    const fields: ReconciledField[] = [];
    for (const field of Object.keys(contactLabels) as ContactField[]) {
      if (this.reconcileContactField(field, initial, current)) fields.push(field);
    }
    if (this.reconcileBirthDate(initial, current)) fields.push('birthDate');
    if (fields.length) this.contactConflict.set({ patient: current, fields });
    else {
      this.latestPatient = current;
      this.form.controls.birthDate.updateValueAndValidity({ emitEvent: false });
    }
  }

  private reconcileContactField(field: ContactField, initial: Patient, current: Patient): boolean {
    if ((initial[field] ?? '') === (current[field] ?? '')) return false;
    const controls = this.form.controls;
    const edited = controls[field].dirty || (field === 'phone' && controls.countryCode.dirty);
    const draft =
      field === 'phone'
        ? formatInternationalPhone(controls.countryCode.value, controls.phone.value)
        : controls[field].value.trim();
    const hasConflict =
      edited &&
      (draft ?? '') !== (initial[field] ?? '') &&
      (draft ?? '') !== (current[field] ?? '');
    if (!hasConflict) this.applyContact(field, current);
    return hasConflict;
  }

  private reconcileBirthDate(initial: Patient, current: Patient): boolean {
    const birthDate = this.form.controls.birthDate;
    const serverBirthDate = current.birthDate ?? '';
    const originalBirthDate = initial.birthDate ?? '';
    const edited = birthDate.dirty && birthDate.value !== originalBirthDate;
    this.birthDateUnavailable.set(false);
    this.birthDateReadOnly.set(current.birthDateReadOnly ?? false);
    if (this.birthDateReadOnly()) birthDate.disable();
    else birthDate.enable();
    if (this.birthDateReadOnly() || !edited) {
      birthDate.setValue(serverBirthDate);
      return false;
    }
    return serverBirthDate !== originalBirthDate && birthDate.value !== serverBirthDate;
  }

  private applyContact(field: ReconciledField, patient: Patient): void {
    if (field === 'phone') {
      const { code, number } = splitPhone(patient.phone);
      this.form.patchValue({ countryCode: code, phone: number });
    } else {
      this.form.controls[field].setValue(patient[field] ?? '');
    }
  }

  protected resolveContacts(useServer: boolean): void {
    const conflict = this.contactConflict();
    if (!conflict) return;
    if (useServer) {
      for (const field of conflict.fields) this.applyContact(field, conflict.patient);
    }
    this.latestPatient = conflict.patient;
    this.form.controls.birthDate.updateValueAndValidity({ emitEvent: false });
    this.contactConflict.set(null);
  }

  hasUnsavedChanges(): boolean {
    return this.form.dirty;
  }

  protected requestClose(): void {
    if (this.busy()) return;
    if (this.hasUnsavedChanges()) {
      this.confirmDiscard.set(true);
      return;
    }
    this.closed.emit();
  }

  protected discardAndClose(): void {
    if (this.busy()) return;
    this.confirmDiscard.set(false);
    this.closed.emit();
  }

  protected fieldError(name: ContactField): string {
    const control = this.form.controls[name];
    if (name === 'name') {
      return control.hasError('required')
        ? 'Indique o nome do cliente.'
        : 'O nome não pode exceder 100 caracteres.';
    }
    if (name === 'email') {
      return control.hasError('email')
        ? 'Indique um email válido.'
        : 'O email não pode exceder 254 caracteres.';
    }
    return name === 'phone'
      ? 'O telefone não pode exceder 20 caracteres.'
      : 'O NIF não pode exceder 30 caracteres.';
  }

  async submit(): Promise<void> {
    if (this.busy() || this.birthDateLoading() || this.contactConflict() || this.refreshRequired())
      return;
    this.form.markAllAsTouched();
    if (this.form.invalid) {
      focusFirstInvalidAfterRender(this.host.nativeElement, this.injector);
      return;
    }
    this.busy.set(true);
    this.error.set('');
    this.refreshNotice.set('');
    const patient = this.latestPatient ?? this.patient();
    try {
      const value = this.buildPatientPayload(patient);
      const saved = await firstValueFrom(
        patient ? this.api.updatePatient(patient, value) : this.api.createPatient(value),
      );
      this.form.markAsPristine();
      this.saved.emit(saved);
    } catch (error) {
      if (patient && error instanceof HttpErrorResponse && error.status === 412) {
        this.refreshRequired.set(true);
        await this.readLatestPatient(patient);
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.busy.set(false);
    }
  }

  private buildPatientPayload(patient: Patient | null) {
    const v = this.form.getRawValue();
    const originalBirthDate = patient?.birthDate ?? '';
    const sendBirthDate =
      !this.birthDateReadOnly() &&
      (patient ? v.birthDate !== originalBirthDate : Boolean(v.birthDate));
    return {
      name: v.name.trim(),
      email: v.email.trim() || null,
      phone: formatInternationalPhone(v.countryCode, v.phone),
      taxNumber: v.taxNumber.trim() || null,
      ...(sendBirthDate ? { birthDate: v.birthDate || null } : {}),
    };
  }

  protected async retryPatientRefresh(): Promise<void> {
    if (this.busy() || !this.refreshRequired() || !this.latestPatient) return;
    this.busy.set(true);
    try {
      await this.readLatestPatient(this.latestPatient);
    } finally {
      this.busy.set(false);
    }
  }

  private async readLatestPatient(patient: Patient): Promise<void> {
    try {
      const current = await firstValueFrom(this.api.patient(patient.id));
      if (this.destroyed) return;
      this.reconcileContacts(patient, current);
      this.refreshRequired.set(false);
      this.error.set('');
      if (!this.contactConflict())
        this.refreshNotice.set('A ficha foi atualizada. Reveja os dados e volte a guardar.');
    } catch (error) {
      if (!this.destroyed)
        this.error.set('Não foi possível atualizar a ficha. ' + errorMessage(error));
    }
  }
}
