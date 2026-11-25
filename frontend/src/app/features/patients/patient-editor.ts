import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  input,
  OnInit,
  output,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';
import {
  COUNTRY_DIAL_CODES,
  DEFAULT_COUNTRY_CODE,
  formatInternationalPhone,
  splitPhone,
} from '../../core/phone';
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
  private latestPatient: Patient | null = null;
  private destroyed = false;
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly birthDateReadOnly = signal(false);
  protected readonly birthDateLoading = signal(false);
  protected readonly birthDateUnavailable = signal(false);
  protected readonly confirmDiscard = signal(false);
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
    birthDate: [''],
  });
  protected readonly selectedPlaceholder = computed(() => {
    const code = this.form.controls.countryCode.value;
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || 'Número de telefone';
  });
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
        this.latestPatient = current;
        this.form.controls.birthDate.setValue(current.birthDate ?? '');
        this.birthDateReadOnly.set(current.birthDateReadOnly ?? false);
        if (!current.birthDateReadOnly) this.form.controls.birthDate.enable();
      } catch {
        if (this.destroyed) return;
        this.birthDateUnavailable.set(true);
        this.error.set(
          'Não foi possível consultar a data de nascimento. Pode guardar os restantes dados.',
        );
      } finally {
        if (!this.destroyed) this.birthDateLoading.set(false);
      }
    } else {
      this.form.controls.name.setValue(this.initialName());
      this.form.controls.countryCode.setValue(DEFAULT_COUNTRY_CODE);
    }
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

  async submit(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy() || this.birthDateLoading()) return;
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
