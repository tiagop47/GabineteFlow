import {
  ChangeDetectionStrategy,
  Component,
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
@Component({
  selector: 'gf-patient-editor',
  imports: [Dialog, ReactiveFormsModule],
  templateUrl: './patient-editor.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientEditor implements OnInit {
  readonly initialName = input('');
  readonly cancelLabel = input('Cancelar');
  readonly contextMessage = input('');
  readonly closed = output<void>();
  readonly saved = output<Patient>();
  private readonly api = inject(ClinicApi);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    phone: ['', Validators.maxLength(30)],
    taxNumber: ['', Validators.maxLength(30)],
  });
  ngOnInit(): void {
    this.form.controls.name.setValue(this.initialName());
  }
  async submit(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const v = this.form.getRawValue();
      this.saved.emit(
        await firstValueFrom(
          this.api.createPatient({
            name: v.name.trim(),
            email: v.email.trim() || null,
            phone: v.phone.trim() || null,
            taxNumber: v.taxNumber.trim() || null,
          }),
        ),
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
