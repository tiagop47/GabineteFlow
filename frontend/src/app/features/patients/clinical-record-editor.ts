import { HttpErrorResponse } from '@angular/common/http';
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
  CreateClinicalRecord,
  Practitioner,
} from '../../core/models';
import { errorMessage } from '../../core/errors';
import { Dialog } from '../../shared/dialog';

/** Server clocks may differ from the browser by a few seconds. */
const UNKNOWN_OUTCOME_SKEW_MS = 5 * 60 * 1000;

type RecordDraft = {
  type: ClinicalRecordType;
  title: string;
  notes: string;
  diagnosis: string;
  prescription: string;
  isConfidential: boolean;
};

type CreateAttempt = { key: string; record: CreateClinicalRecord; submittedAt: number };

function isStaleVersion(error: unknown): boolean {
  return error instanceof HttpErrorResponse && error.status === 412;
}

/** The response never arrived, so the write may or may not have happened. */
function isUnknownOutcome(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    (error.status === 0 || error.status === 408 || error.status >= 500)
  );
}

function sameCreateRecord(a: CreateClinicalRecord, b: CreateClinicalRecord): boolean {
  return (
    a.practitionerId === b.practitionerId &&
    a.type === b.type &&
    a.title === b.title &&
    a.notes === b.notes &&
    (a.diagnosis ?? null) === (b.diagnosis ?? null) &&
    (a.prescription ?? null) === (b.prescription ?? null) &&
    a.isConfidential === b.isConfidential
  );
}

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
  protected readonly practitionersError = signal('');
  /** Latest server version after a 412, kept until the conflict is resolved. */
  protected readonly conflict = signal<ClinicalRecord | null>(null);
  /** Draft kept in memory while the user inspects the server version. */
  protected readonly keptDraft = signal<RecordDraft | null>(null);
  /** A create whose response was lost; it cannot be retried automatically. */
  protected readonly unknownOutcome = signal(false);
  protected readonly closing = signal(false);
  protected readonly typeLabels = CLINICAL_RECORD_TYPE_LABELS;

  private latestVersion = signal<number | null>(null);
  private createAttempt: CreateAttempt | null = null;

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
    // Fill the record before any await: a slow practitioner list must not
    // replace what the user already typed.
    const record = this.initialRecord();
    if (record) this.applyRecord(record);
    await this.loadPractitioners();
  }

  protected async loadPractitioners(): Promise<void> {
    this.practitionersError.set('');
    try {
      const list = await firstValueFrom(this.api.practitioners());
      const active = list.filter((p) => p.active);
      this.practitioners.set(active);
      if (
        !this.initialRecord() &&
        active.length > 0 &&
        this.form.controls.practitionerId.pristine &&
        !this.form.controls.practitionerId.value
      ) {
        this.form.controls.practitionerId.setValue(active[0].id);
      }
    } catch (e) {
      this.practitionersError.set(errorMessage(e));
    }
  }

  async submit(): Promise<void> {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;

    const existing = this.initialRecord();
    const draft = this.currentDraft();
    this.busy.set(true);
    this.error.set('');
    this.unknownOutcome.set(false);

    try {
      if (existing) {
        const result = await firstValueFrom(
          this.api.updateClinicalRecord(this.patientId(), existing.id, {
            version: this.latestVersion() ?? existing.version,
            type: draft.type,
            title: draft.title.trim(),
            notes: draft.notes.trim(),
            diagnosis: draft.diagnosis.trim() || null,
            prescription: draft.prescription.trim() || null,
            isConfidential: draft.isConfidential,
          }),
        );
        this.saved.emit(result);
      } else {
        const record: CreateClinicalRecord = {
          practitionerId: this.form.controls.practitionerId.value,
          type: draft.type,
          title: draft.title.trim(),
          notes: draft.notes.trim(),
          diagnosis: draft.diagnosis.trim() || null,
          prescription: draft.prescription.trim() || null,
          isConfidential: draft.isConfidential,
        };
        const key =
          this.createAttempt && sameCreateRecord(this.createAttempt.record, record)
            ? this.createAttempt.key
            : crypto.randomUUID();
        this.createAttempt = { key, record, submittedAt: Date.now() };
        const result = await firstValueFrom(
          this.api.addClinicalRecord(this.patientId(), record, key),
        );
        this.createAttempt = null;
        this.saved.emit(result);
      }
    } catch (err) {
      await this.handleFailure(err, existing, draft);
    } finally {
      this.busy.set(false);
    }
  }

  private async handleFailure(
    err: unknown,
    existing: ClinicalRecord | null,
    draft: RecordDraft,
  ): Promise<void> {
    if (existing && isStaleVersion(err)) {
      await this.loadConflict(existing, draft);
      return;
    }
    if (!existing && isUnknownOutcome(err) && this.createAttempt) {
      const match = await this.findCreatedRecord(this.createAttempt);
      if (match) {
        this.createAttempt = null;
        this.saved.emit(match);
        return;
      }
      this.unknownOutcome.set(true);
      return;
    }
    if (!existing) this.createAttempt = null;
    this.error.set(errorMessage(err));
  }

  private async loadConflict(existing: ClinicalRecord, draft: RecordDraft): Promise<void> {
    try {
      const records = await firstValueFrom(this.api.clinicalTimeline(this.patientId()));
      const latest = records.find((r) => r.id === existing.id) ?? null;
      if (!latest) {
        this.error.set(
          'Este registo foi alterado por outra pessoa e já não está disponível. Feche e reabra a ficha para ver o estado atual.',
        );
        return;
      }
      // A 412 after a lost response is often our own write: the version moved
      // but the content is exactly what this editor submitted.
      if (this.sameContent(latest, draft)) {
        this.saved.emit(latest);
        return;
      }
      this.latestVersion.set(latest.version);
      this.conflict.set(latest);
      this.error.set('');
    } catch (e) {
      this.error.set(
        `Este registo foi alterado por outra pessoa, mas não foi possível obter a versão atual. ${errorMessage(e)}`,
      );
    }
  }

  private sameContent(record: ClinicalRecord, draft: RecordDraft): boolean {
    return (
      record.type === draft.type &&
      record.title === draft.title.trim() &&
      record.notes === draft.notes.trim() &&
      (record.diagnosis ?? '') === draft.diagnosis.trim() &&
      (record.prescription ?? '') === draft.prescription.trim() &&
      record.isConfidential === draft.isConfidential
    );
  }

  /** Re-reads the server before any retry, so a lost response is not written twice. */
  private async findCreatedRecord(attempt: CreateAttempt): Promise<ClinicalRecord | null> {
    try {
      const records = await firstValueFrom(this.api.clinicalTimeline(this.patientId()));
      const expected = attempt.record;
      const since = attempt.submittedAt - UNKNOWN_OUTCOME_SKEW_MS;
      const matches = records
        .filter(
          (r) =>
            r.practitionerId === expected.practitionerId &&
            r.type === expected.type &&
            r.title === expected.title &&
            r.notes === expected.notes &&
            Date.parse(r.createdAt) >= since,
        )
        .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
      return matches[0] ?? null;
    } catch {
      return null;
    }
  }

  protected async verifyUnknownOutcome(): Promise<void> {
    const attempt = this.createAttempt;
    if (this.busy() || !attempt) return;

    this.busy.set(true);
    this.error.set('');
    try {
      const match = await this.findCreatedRecord(attempt);
      if (match) {
        this.createAttempt = null;
        this.saved.emit(match);
        return;
      }
      this.error.set(
        'A verificação não encontrou o registo no servidor. Se guardar novamente, pode criar uma segunda entrada com o mesmo texto.',
      );
    } finally {
      this.busy.set(false);
    }
  }

  protected useServerVersion(): void {
    const latest = this.conflict();
    if (!latest) return;
    this.keptDraft.set(this.currentDraft());
    this.applyRecord(latest);
    this.form.markAsPristine();
    this.conflict.set(null);
    this.error.set('');
  }

  protected restoreDraft(): void {
    const draft = this.keptDraft();
    if (!draft) return;
    this.form.patchValue(draft);
    this.keptDraft.set(null);
    this.error.set('');
  }

  protected requestClose(): void {
    if (this.busy()) return;
    if (this.unknownOutcome() || this.form.dirty || this.keptDraft()) {
      this.closing.set(true);
      return;
    }
    this.closed.emit();
  }

  protected discardAndClose(): void {
    this.closing.set(false);
    this.createAttempt = null;
    this.closed.emit();
  }

  private applyRecord(record: ClinicalRecord): void {
    this.form.patchValue({
      practitionerId: record.practitionerId,
      type: record.type,
      title: record.title,
      notes: record.notes,
      diagnosis: record.diagnosis ?? '',
      prescription: record.prescription ?? '',
      isConfidential: record.isConfidential,
    });
  }

  private currentDraft(): RecordDraft {
    return this.form.getRawValue();
  }
}
