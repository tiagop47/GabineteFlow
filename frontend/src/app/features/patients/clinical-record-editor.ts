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
import {
  ClinicalRecord,
  ClinicalRecordType,
  CLINICAL_RECORD_TYPE_LABELS,
  Practitioner,
} from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';

@Component({
  selector: 'gf-clinical-record-editor',
  imports: [Dialog, ReactiveFormsModule],
  templateUrl: './clinical-record-editor.html',
  styleUrls: ['./clinical-record-editor.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ClinicalRecordEditor implements OnInit {
  readonly patientId = input.required<string>();
  readonly initialRecord = input<ClinicalRecord | null>(null);
  readonly closed = output<void>();
  readonly saved = output<ClinicalRecord>();

  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);

  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly typeLabels = CLINICAL_RECORD_TYPE_LABELS;

  protected readonly form = this.fb.nonNullable.group({
    practitionerId: ['', [Validators.required]],
    type: ['Consultation' as ClinicalRecordType, [Validators.required]],
    title: ['', [Validators.required, Validators.maxLength(150)]],
    notes: ['', [Validators.required, Validators.maxLength(4000)]],
    diagnosis: ['', [Validators.maxLength(250)]],
    prescription: ['', [Validators.maxLength(1000)]],
    isConfidential: [false],
  });

  async ngOnInit(): Promise<void> {
    try {
      const list = await firstValueFrom(this.api.practitioners());
      const active = list.filter((p) => p.active);
      this.practitioners.set(active);

      const record = this.initialRecord();
      if (record) {
        this.form.patchValue({
          practitionerId: record.practitionerId,
          type: record.type,
          title: record.title,
          notes: record.notes,
          diagnosis: record.diagnosis ?? '',
          prescription: record.prescription ?? '',
          isConfidential: record.isConfidential,
        });
      } else if (active.length > 0) {
        this.form.controls.practitionerId.setValue(active[0].id);
      }
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }

  async submit(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;

    this.busy.set(true);
    this.error.set('');

    try {
      const v = this.form.getRawValue();
      const existing = this.initialRecord();

      let result: ClinicalRecord;
      if (existing) {
        result = await firstValueFrom(
          this.api.updateClinicalRecord(this.patientId(), existing.id, {
            version: existing.version,
            type: v.type,
            title: v.title.trim(),
            notes: v.notes.trim(),
            diagnosis: v.diagnosis.trim() || null,
            prescription: v.prescription.trim() || null,
            isConfidential: v.isConfidential,
          }),
        );
      } else {
        result = await firstValueFrom(
          this.api.addClinicalRecord(this.patientId(), {
            practitionerId: v.practitionerId,
            type: v.type,
            title: v.title.trim(),
            notes: v.notes.trim(),
            diagnosis: v.diagnosis.trim() || null,
            prescription: v.prescription.trim() || null,
            isConfidential: v.isConfidential,
          }),
        );
      }

      this.saved.emit(result);
    } catch (err) {
      this.error.set(errorMessage(err));
    } finally {
      this.busy.set(false);
    }
  }
}
