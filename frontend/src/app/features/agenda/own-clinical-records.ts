import { ChangeDetectionStrategy, Component, effect, inject, input, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { defer } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { CLINICAL_RECORD_TYPE_LABELS, ClinicalRecord } from '../../core/models';
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ClinicalRecordEditor } from '../patients/clinical-record-editor';

/** Clinical records of the patient of a practitioner's own appointment. The server limits the list to patients
 * the practitioner treats and hides colleagues' confidential notes; only the practitioner's records are editable. */
@Component({
  selector: 'gf-own-clinical-records',
  imports: [DatePipe, ClinicalRecordEditor, ListPages, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      class="mt-4 flex flex-col gap-3 border-t border-line pt-4"
      aria-labelledby="own-clinical-title"
    >
      <div class="flex items-center justify-between gap-2">
        <h4 id="own-clinical-title" class="m-0 text-sm font-semibold">Registos clínicos</h4>
        <button gfButton variant="secondary" (click)="edit(null)">Novo registo</button>
      </div>
      @if (error(); as message) {
        <gf-alert tone="danger">
          <p class="m-0">{{ message }}</p>
          <button gfButton variant="secondary" class="mt-2" (click)="retry()">
            Tentar novamente
          </button>
        </gf-alert>
      }
      @if (loading() && !records().length) {
        <p class="sr-only" role="status">A carregar registos clínicos.</p>
        <gf-skeleton width="three-quarters" />
      }
      @for (record of recordPages.items(); track record.id) {
        <article class="rounded-sm border border-line p-3 text-sm">
          <div class="flex flex-wrap items-baseline justify-between gap-2">
            <strong>{{ record.title }}</strong>
            <span class="text-xs text-muted"
              >{{ typeLabels[record.type] || record.type }} ·
              {{ record.recordedAt | date: 'short' }} · {{ record.practitionerName
              }}{{ record.isConfidential ? ' · confidencial' : '' }}</span
            >
          </div>
          <p class="m-0 mt-1 whitespace-pre-wrap">{{ record.notes }}</p>
          @if (record.diagnosis) {
            <div class="mt-2 rounded-sm bg-subtle p-2">
              <strong class="block text-xs">Diagnóstico</strong>
              <p class="m-0 whitespace-pre-wrap">{{ record.diagnosis }}</p>
            </div>
          }
          @if (record.prescription) {
            <div class="mt-2 rounded-sm bg-subtle p-2">
              <strong class="block text-xs">Prescrição / Recomendações</strong>
              <p class="m-0 whitespace-pre-wrap">{{ record.prescription }}</p>
            </div>
          }
          @if (record.practitionerId === practitionerId()) {
            <button gfButton variant="quiet" class="mt-1" (click)="edit(record)">Editar</button>
          }
        </article>
      } @empty {
        @if (!loading() && !error()) {
          <gf-empty-state title="Sem registos clínicos" />
        }
      }
      <gf-list-pages [list]="recordPages" label="Páginas de registos" />
    </section>
    @if (editing() !== undefined) {
      <gf-clinical-record-editor
        [patientId]="patientId()"
        [initialRecord]="editing() ?? null"
        (closed)="editing.set(undefined)"
        (saved)="saved()"
      />
    }
  `,
})
export class OwnClinicalRecords {
  private readonly api = inject(ClinicApi);
  private readonly refresh = signal(0);
  private loadedPatientId = '';
  readonly patientId = input.required<string>();
  readonly practitionerId = input.required<string>();
  protected readonly typeLabels = CLINICAL_RECORD_TYPE_LABELS;
  protected readonly records = signal<ClinicalRecord[]>([]);
  protected readonly recordPages = paged(() => this.records());
  protected readonly error = signal<string | null>(null);
  protected readonly loading = signal(true);
  /** undefined = closed; null = new record. */
  protected readonly editing = signal<ClinicalRecord | null | undefined>(undefined);

  constructor() {
    effect((onCleanup) => {
      const patientId = this.patientId();
      this.refresh();
      if (patientId !== this.loadedPatientId) {
        this.records.set([]);
        this.loadedPatientId = patientId;
      }
      this.error.set(null);
      this.loading.set(true);
      const subscription = defer(() => this.api.clinicalTimeline(patientId)).subscribe({
        next: (records) => {
          this.records.set(records);
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.loading.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }

  protected edit(record: ClinicalRecord | null): void {
    this.editing.set(record);
  }

  protected saved(): void {
    this.editing.set(undefined);
    this.refresh.update((value) => value + 1);
  }

  protected retry(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.refresh.update((value) => value + 1);
  }
}
