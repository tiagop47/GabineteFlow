import {
  ChangeDetectionStrategy,
  Component,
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
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly countryCodes = COUNTRY_DIAL_CODES;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    countryCode: [DEFAULT_COUNTRY_CODE],
    phone: ['', Validators.maxLength(20)],
    taxNumber: ['', Validators.maxLength(30)],
  });
  protected readonly selectedPlaceholder = computed(() => {
    const code = this.form.controls.countryCode.value;
    return COUNTRY_DIAL_CODES.find((c) => c.code === code)?.placeholder || 'Número de telefone';
  });
  ngOnInit(): void {
    const patient = this.patient();
    if (patient) {
      const { code, number } = splitPhone(patient.phone);
      this.form.reset({
        name: patient.name,
        email: patient.email ?? '',
        countryCode: code,
        phone: number,
        taxNumber: patient.taxNumber ?? '',
      });
    } else {
      this.form.controls.name.setValue(this.initialName());
      this.form.controls.countryCode.setValue(DEFAULT_COUNTRY_CODE);
    }
  }
  async submit(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const v = this.form.getRawValue();
      const phone = formatInternationalPhone(v.countryCode, v.phone);
      const value = {
        name: v.name.trim(),
        email: v.email.trim() || null,
        phone,
        taxNumber: v.taxNumber.trim() || null,
      };
      const patient = this.patient();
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
