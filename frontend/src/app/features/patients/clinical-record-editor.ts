import { UiButton } from '../../shared/ui/primitives';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  Injector,
  inject,
  input,
  OnInit,
  output,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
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
import { focusFirstInvalidAfterRender } from './patient-editor.focus';

type RecordDraft = {
  type: ClinicalRecordType;
  title: string;
  notes: string;
  diagnosis: string;
  prescription: string;
  isConfidential: boolean;
};

let nextEditorId = 0;

type CreateAttempt = {
  key: string;
  record: CreateClinicalRecord;
  patientId: string;
  actorId: string | undefined;
  clinicId: string | null;
};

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

@Component({
  selector: 'gf-clinical-record-editor',
  imports: [UiButton, Dialog, ReactiveFormsModule],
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
  private readonly session = inject(Session);
  private readonly injector = inject(Injector);
  private readonly fb = inject(FormBuilder);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  /** Several editors can coexist; ids must be unique per instance. */
  private readonly uid = `cr-${++nextEditorId}`;
  protected readonly domId = (name: string) => `${this.uid}-${name}`;

  protected readonly busy = signal(false);
  protected readonly error = signal('');
  private readonly practitionerCatalog = signal<Practitioner[]>([]);
  private readonly clinicId = computed(
    () => this.session.establishmentId() ?? this.session.user()?.clinicId ?? null,
  );
  protected readonly practitioners = computed(() => {
    const user = this.session.user();
    const active = this.practitionerCatalog().filter((p) => p.active);
    if (user?.roles.includes('Admin')) return active;
    if (!user?.roles.includes('Practitioner') || user.roles.includes('Reception')) return [];
    return active.filter((p) => p.id === user.practitionerId);
  });
  protected readonly practitionersLoading = signal(false);
  protected readonly canChoosePractitioner = computed(
    () => !this.practitionersLoading() && this.practitioners().length > 0,
  );
  protected readonly practitionersError = signal('');
  /** Latest server version after a 412, kept until the conflict is resolved. */
  protected readonly conflict = signal<ClinicalRecord | null>(null);
  /** Draft kept in memory while the user inspects the server version. */
  protected readonly keptDraft = signal<RecordDraft | null>(null);
  /** A create whose response was lost; it cannot be retried automatically. */
  protected readonly unknownOutcome = signal(false);
  protected readonly submitLabel = computed(() => {
    if (this.busy()) return this.unknownOutcome() ? 'A confirmar…' : 'A guardar…';
    if (this.unknownOutcome()) return 'Repetir o mesmo pedido';
    if (this.conflict()) return 'Guardar a minha versão';
    return this.initialRecord() ? 'Atualizar Registo' : 'Guardar Registo';
  });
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
    const record = this.initialRecord();
    if (record) this.applyRecord(record);
    else await this.loadPractitioners();
  }

  protected async loadPractitioners(): Promise<void> {
    if (this.practitionersLoading()) return;
    this.practitionersLoading.set(true);
    this.practitionersError.set('');
    try {
      const list = await firstValueFrom(this.api.practitioners());
      this.practitionerCatalog.set(list);
      const active = this.practitioners();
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
    } finally {
      this.practitionersLoading.set(false);
    }
  }

  protected fieldError(
    name: 'practitionerId' | 'title' | 'notes' | 'diagnosis' | 'prescription',
  ): string {
    const control = this.form.controls[name];
    if (name === 'practitionerId') return 'Escolha o profissional de saúde.';
    if (name === 'title') {
      return control.hasError('required')
        ? 'Indique o título.'
        : 'O título não pode exceder 150 caracteres.';
    }
    if (name === 'notes') {
      return control.hasError('required')
        ? 'Indique as notas clínicas.'
        : 'As notas clínicas não podem exceder 4000 caracteres.';
    }
    if (name === 'diagnosis') return 'O diagnóstico não pode exceder 250 caracteres.';
    if (name === 'prescription') return 'A prescrição não pode exceder 1000 caracteres.';
    return '';
  }

  async submit(): Promise<void> {
    if (this.busy()) return;
    if (this.unknownOutcome()) {
      await this.retryCreate();
      return;
    }
    const existing = this.initialRecord();
    if (!existing && !this.canChoosePractitioner()) return;
    this.form.markAllAsTouched();
    if (this.form.invalid) {
      focusFirstInvalidAfterRender(this.host.nativeElement, this.injector);
      return;
    }

    if (
      !existing &&
      !this.practitioners().some((p) => p.id === this.form.controls.practitionerId.value)
    ) {
      this.error.set(
        'Escolha um profissional de saúde com acesso a este registo. As alterações continuam por guardar.',
      );
      return;
    }
    const draft = this.currentDraft();
    this.busy.set(true);
    this.error.set('');

    try {
      const result = existing
        ? await this.updateExistingRecord(existing, draft)
        : await this.createNewRecord(draft);
      this.saved.emit(result);
    } catch (err) {
      await this.handleFailure(err, existing, draft);
    } finally {
      this.busy.set(false);
    }
  }

  private updateExistingRecord(existing: ClinicalRecord, draft: RecordDraft) {
    return firstValueFrom(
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
  }

  private async createNewRecord(draft: RecordDraft) {
    const record: CreateClinicalRecord = {
      practitionerId: this.form.controls.practitionerId.value,
      type: draft.type,
      title: draft.title.trim(),
      notes: draft.notes.trim(),
      diagnosis: draft.diagnosis.trim() || null,
      prescription: draft.prescription.trim() || null,
      isConfidential: draft.isConfidential,
    };
    const attempt = {
      key: crypto.randomUUID(),
      record,
      patientId: this.patientId(),
      actorId: this.session.user()?.id,
      clinicId: this.clinicId(),
    };
    this.createAttempt = attempt;
    const result = await firstValueFrom(
      this.api.addClinicalRecord(attempt.patientId, attempt.record, attempt.key),
    );
    this.createAttempt = null;
    return result;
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
      this.unknownOutcome.set(true);
      return;
    }
    if (!existing) this.createAttempt = null;
    this.showSaveError(err);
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

  private showSaveError(error: unknown): void {
    this.error.set(
      error instanceof HttpErrorResponse && error.status === 403
        ? 'O pedido foi recusado. Verifique se ainda tem acesso clínico a este cliente. ' +
            (this.unknownOutcome()
              ? 'O pedido original continua por confirmar.'
              : 'As alterações continuam por guardar.')
        : errorMessage(error),
    );
  }

  private async retryCreate(): Promise<void> {
    const attempt = this.createAttempt;
    if (!attempt) return;
    if (
      attempt.patientId !== this.patientId() ||
      attempt.actorId !== this.session.user()?.id ||
      attempt.clinicId !== this.clinicId()
    ) {
      this.error.set('A sessão ou o gabinete mudou. Este pedido continua por confirmar.');
      return;
    }

    this.busy.set(true);
    this.error.set('');
    try {
      const result = await firstValueFrom(
        this.api.addClinicalRecord(attempt.patientId, attempt.record, attempt.key),
      );
      this.createAttempt = null;
      this.unknownOutcome.set(false);
      this.saved.emit(result);
    } catch (error) {
      this.showSaveError(error);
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
    this.form.markAsDirty();
    this.keptDraft.set(null);
    this.error.set('');
  }

  hasUnsavedChanges(): boolean {
    return this.unknownOutcome() || this.form.dirty || !!this.keptDraft();
  }

  protected requestClose(): void {
    if (this.busy()) return;
    if (this.hasUnsavedChanges()) {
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
