import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  computed,
  inject,
  input,
  OnInit,
  output,
  signal,
} from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import { focusFirstInvalidAfterRender } from './patient-editor.focus';
import {
  COUNTRY_DIAL_CODES,
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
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

@Component({
  selector: 'gf-patient-editor',
  imports: [Dialog, ReactiveFormsModule],
  templateUrl: './patient-editor.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientEditor implements OnInit {
  readonly patient = input<Patient | null>(null);
  readonly initialName = input('');
  readonly cancelLabel = input('Cancelar');
  readonly contextMessage = input('');
  readonly closed = output<void>();
  readonly saved = output<Patient>();
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  /** Several editors can coexist (list + detail); ids must be unique per instance. */
  private readonly uid = `pe-${++nextEditorId}`;
  protected readonly domId = (name: string) => `${this.uid}-${name}`;
  private latestPatient: Patient | null = null;
  protected readonly contactConflict = signal<{ patient: Patient; fields: ContactField[] } | null>(
    null,
  );
  protected readonly contactLabels = contactLabels;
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
    return this.patient() ? 'Guardar alterações' : 'Criar paciente';
  });
  protected readonly birthDateHelp = computed(() => {
    if (this.birthDateLoading()) return 'A consultar a origem da data…';
    if (this.birthDateUnavailable()) return 'Data por confirmar. Pode guardar os restantes dados.';
    if (this.birthDateReadOnly()) return 'Data fornecida pelo XD. Altere-a no XD.';
    return 'Usada no SMS de aniversário, se não houver recusa.';
  });
  protected readonly today = new Date().toISOString().slice(0, 10);
  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    phone: ['', Validators.maxLength(20)],
    taxNumber: ['', Validators.maxLength(30)],
    birthDate: [
      '',
      (control: AbstractControl<string>) =>
        control.value > this.today ? { futureDate: true } : null,
    ],
  });
  protected selectedPlaceholder(): string {
    const code = this.form.controls.countryCode.value;
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || 'Número de telefone';
  }
  async ngOnInit(): Promise<void> {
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
        this.form.controls.birthDate.setValue(current.birthDate ?? '');
        this.birthDateReadOnly.set(current.birthDateReadOnly ?? false);
        if (!current.birthDateReadOnly) this.form.controls.birthDate.enable();
      } catch {
        if (this.destroyed) return;
        this.birthDateUnavailable.set(true);
      } finally {
        if (!this.destroyed) this.birthDateLoading.set(false);
      }
    } else {
      this.form.controls.name.setValue(this.initialName());
      this.form.controls.countryCode.setValue(DEFAULT_COUNTRY_CODE);
    }
  }
  private reconcileContacts(initial: Patient, current: Patient): void {
    const fields: ContactField[] = [];
    const controls = this.form.controls;
    for (const field of Object.keys(contactLabels) as ContactField[]) {
      if ((initial[field] ?? '') === (current[field] ?? '')) continue;
      const edited = controls[field].dirty || (field === 'phone' && controls.countryCode.dirty);
      const draft =
        field === 'phone'
          ? formatInternationalPhone(controls.countryCode.value, controls.phone.value)
          : controls[field].value.trim();
      if (edited && (draft ?? '') !== (current[field] ?? '')) fields.push(field);
      else this.applyContact(field, current);
    }
    if (fields.length) this.contactConflict.set({ patient: current, fields });
    else this.latestPatient = current;
  }

  private applyContact(field: ContactField, patient: Patient): void {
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
    this.contactConflict.set(null);
  }

  protected requestClose(): void {
    if (this.busy()) return;
    if (this.form.dirty) {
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
        ? 'Indique o nome do paciente.'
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
    if (this.busy() || this.birthDateLoading() || this.contactConflict()) return;
    this.form.markAllAsTouched();
    if (this.form.invalid) {
      focusFirstInvalidAfterRender(this.host.nativeElement, this.injector);
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      const v = this.form.getRawValue();
      const phone = formatInternationalPhone(v.countryCode, v.phone);
      const patient = this.latestPatient ?? this.patient();
      const value = {
        name: v.name.trim(),
        email: v.email.trim() || null,
        phone,
        taxNumber: v.taxNumber.trim() || null,
        ...(!this.birthDateReadOnly() && (v.birthDate || patient)
          ? { birthDate: v.birthDate || null }
          : {}),
      };
      this.saved.emit(
        await firstValueFrom(
          patient ? this.api.updatePatient(patient, value) : this.api.createPatient(value),
        ),
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
