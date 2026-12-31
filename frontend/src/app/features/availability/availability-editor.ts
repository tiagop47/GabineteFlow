import { HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Practitioner } from '../../core/models';
import { numericDateLabel } from '../../core/clinic-time';
import { errorDetails } from '../../core/errors';
import { ErrorReference } from '../../shared/error-reference';
import { UiAlert, UiButton, UiField, UiSkeleton } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import { Availability, AvailabilityApi } from './availability-api';

interface WindowRow {
  dayOfWeek: number;
  start: string;
  end: string;
}

interface RowError {
  start?: string;
  end?: string;
}

type PendingUndo =
  | { kind: 'window'; index: number; row: WindowRow; message: string }
  | { kind: 'closedDate'; date: string; message: string };

const compareStrings = (a: string, b: string): number => (a < b ? -1 : a > b ? 1 : 0);

@Component({
  selector: 'gf-availability-editor',
  imports: [FormsModule, Dialog, ErrorReference, UiAlert, UiButton, UiField, UiSkeleton],
  templateUrl: './availability-editor.html',
  styleUrl: './availability-editor.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AvailabilityEditor {
  readonly practitioner = input.required<Practitioner>();
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly api = inject(AvailabilityApi);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);
  private readonly injector = inject(Injector);
  private readonly heading = viewChild.required<ElementRef<HTMLHeadingElement>>('heading');
  private readonly keepEditingBtn = viewChild<ElementRef<HTMLButtonElement>>('keepEditingBtn');
  private readonly cancelPresetBtn = viewChild<ElementRef<HTMLButtonElement>>('cancelPresetBtn');
  private generation = 0;
  private loadedPractitionerId: string | null = null;
  private readonly practitionerId = computed(() => this.practitioner().id);
  private readonly reloadTick = signal(0);
  protected readonly schedule = signal<Availability | null>(null);
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly closing = signal(false);
  protected readonly confirmingPreset = signal(false);
  protected readonly conflict = signal<'reload' | 'confirm' | null>(null);
  protected readonly error = signal('');
  protected readonly errorRef = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly rowErrors = signal<Record<number, RowError>>({});
  protected readonly closedDateError = signal('');
  protected readonly pendingUndo = signal<PendingUndo | null>(null);
  protected readonly days = [
    { value: 1, label: 'Segunda-feira' },
    { value: 2, label: 'Terça-feira' },
    { value: 3, label: 'Quarta-feira' },
    { value: 4, label: 'Quinta-feira' },
    { value: 5, label: 'Sexta-feira' },
    { value: 6, label: 'Sábado' },
    { value: 0, label: 'Domingo' },
  ];
  protected readonly enforced = signal(false);
  protected readonly rows = signal<WindowRow[]>([]);
  protected readonly closedDates = signal<string[]>([]);
  protected readonly newClosedDate = signal('');

  constructor() {
    effect((cleanup) => {
      const id = this.practitionerId();
      this.reloadTick();
      const switchingPractitioner = this.loadedPractitionerId !== id;
      // Preserve proposed edits across reloads while any 412 conflict state is active.
      const preservingDraft = !switchingPractitioner && untracked(this.conflict) !== null;
      this.generation++;
      this.saving.set(false);
      this.closing.set(false);
      this.confirmingPreset.set(false);
      this.loading.set(true);
      this.error.set('');
      this.errorRef.set(null);
      this.notice.set('');
      if (switchingPractitioner) {
        this.loadedPractitionerId = id;
        this.conflict.set(null);
        this.schedule.set(null);
        this.rowErrors.set({});
        this.closedDateError.set('');
        this.newClosedDate.set('');
        this.pendingUndo.set(null);
      }
      const subscription = this.api.get(id).subscribe({
        next: (value) => {
          if (preservingDraft) {
            // Keep proposed windows and closed dates intact so the operator can review against the newer server version.
            this.schedule.set(value);
            this.conflict.set('confirm');
          } else {
            this.conflict.set(null);
            this.apply(value);
          }
          this.loading.set(false);
        },
        error: (error) => {
          const details = errorDetails(error);
          this.error.set(details.message);
          this.errorRef.set(details.reference);
          this.loading.set(false);
        },
      });
      cleanup(() => subscription.unsubscribe());
    });
  }

  private apply(value: Availability): void {
    this.schedule.set(value);
    this.enforced.set(value.enforced);
    this.rows.set(
      value.windows.map((w) => ({
        dayOfWeek: w.dayOfWeek,
        start: this.time(w.startMinute),
        end: this.time(w.endMinute),
      })),
    );
    this.closedDates.set([...value.closedDates]);
    this.newClosedDate.set('');
    this.rowErrors.set({});
    this.closedDateError.set('');
    this.pendingUndo.set(null);
  }
  private time(minutes: number): string {
    return `${Math.floor(minutes / 60)
      .toString()
      .padStart(2, '0')}:${(minutes % 60).toString().padStart(2, '0')}`;
  }
  private minutes(value: string): number {
    if (!/^\d{2}:\d{2}$/.test(value)) return Number.NaN;
    const [hours, minutes] = value.split(':').map(Number);
    if (hours > 24 || minutes > 59 || (hours === 24 && minutes !== 0)) return Number.NaN;
    return hours * 60 + minutes;
  }
  private validateRow(row: WindowRow): RowError {
    const startMinute = this.minutes(row.start);
    const endMinute = this.minutes(row.end);
    const rowError: RowError = {};
    if (!Number.isFinite(startMinute)) {
      rowError.start = 'Indique uma hora de início válida (HH:mm).';
    }
    if (!Number.isFinite(endMinute)) {
      rowError.end = 'Indique uma hora de fim válida (HH:mm ou 24:00).';
    } else if (Number.isFinite(startMinute) && endMinute <= startMinute) {
      rowError.end = 'A hora de fim deve ser posterior à hora de início.';
    }
    return rowError;
  }
  protected formatDate(iso: string): string {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(iso)) return iso;
    try {
      return numericDateLabel(iso);
    } catch {
      return iso;
    }
  }
  protected serverSummary(value: Availability): string {
    const dayName = (dayOfWeek: number) =>
      this.days.find((d) => d.value === dayOfWeek)?.label ?? String(dayOfWeek);
    const windowsText =
      value.windows.length === 0
        ? 'sem intervalos semanais'
        : value.windows
            .slice(0, 4)
            .map(
              (w) =>
                `${dayName(w.dayOfWeek)} ${this.time(w.startMinute)}–${this.time(w.endMinute)}`,
            )
            .join(', ') + (value.windows.length > 4 ? ` (+${value.windows.length - 4})` : '');
    const datesText =
      value.closedDates.length === 0
        ? 'sem ausências'
        : 'ausências: ' +
          value.closedDates
            .slice(0, 4)
            .map((d) => this.formatDate(d))
            .join(', ') +
          (value.closedDates.length > 4 ? ` (+${value.closedDates.length - 4})` : '');
    const enforcedText = value.enforced ? 'ativo nas sugestões' : 'inativo nas sugestões';
    return `${enforcedText}; ${windowsText}; ${datesText}`;
  }
  protected useServerVersion(): void {
    const value = this.schedule();
    if (!value || this.saving() || this.loading()) return;
    this.conflict.set(null);
    this.error.set('');
    this.errorRef.set(null);
    this.apply(value);
  }
  private validateClosedDate(raw: string): { date: string; error: string | null } {
    const date = raw.trim();
    const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
    if (!match) {
      return { date, error: 'Indique uma data válida.' };
    }
    const year = Number(match[1]);
    const month = Number(match[2]);
    const day = Number(match[3]);
    const parsed = new Date(Date.UTC(year, month - 1, day));
    if (
      parsed.getUTCFullYear() !== year ||
      parsed.getUTCMonth() !== month - 1 ||
      parsed.getUTCDate() !== day
    ) {
      return { date, error: 'Indique uma data válida.' };
    }
    if (year < 2000 || year > 2100) {
      return { date, error: 'Indique uma data entre 2000 e 2100.' };
    }
    if (this.closedDates().includes(date)) {
      return { date, error: 'Esta data de ausência já foi adicionada.' };
    }
    if (this.closedDates().length >= 400) {
      return { date, error: 'Pode indicar no máximo 400 dias de ausência.' };
    }
    return { date, error: null };
  }
  protected rowError(index: number): RowError | undefined {
    return this.rowErrors()[index];
  }
  protected onDraftEdited(): void {
    this.pendingUndo.set(null);
  }
  focusHeading(): void {
    const heading = this.heading().nativeElement;
    heading.focus({ preventScroll: true });
    heading.scrollIntoView?.({ block: 'nearest' });
  }
  protected normalizeEndTime(index: number): void {
    const row = this.rows()[index];
    if (!row) return;
    const value = row.end.trim();
    let normalized = value;
    if (/^\d{1,2}$/.test(value)) {
      normalized = `${value.padStart(2, '0')}:00`;
    } else if (/^\d{3,4}$/.test(value)) {
      const digits = value.padStart(4, '0');
      normalized = `${digits.slice(0, 2)}:${digits.slice(2)}`;
    }
    if (normalized === row.end) return;
    this.updateRow(index, { end: normalized });
    this.onRowTimeChange(index);
  }
  private updateRow(index: number, patch: Partial<WindowRow>): void {
    this.rows.update((rows) => rows.map((row, i) => (i === index ? { ...row, ...patch } : row)));
  }
  protected onRowFieldChange(index: number, field: 'start' | 'end', value: string): void {
    this.updateRow(index, field === 'start' ? { start: value } : { end: value });
    this.onRowTimeChange(index);
  }
  protected onRowDayChange(index: number, value: number): void {
    this.updateRow(index, { dayOfWeek: value });
    this.onDraftEdited();
  }
  protected onRowTimeChange(index: number): void {
    this.pendingUndo.set(null);
    const current = this.rowErrors();
    if (!current[index]) return;
    const row = this.rows()[index];
    if (!row) return;
    const recalculated = this.validateRow(row);
    const next = { ...current };
    if (!recalculated.start && !recalculated.end) delete next[index];
    else next[index] = recalculated;
    this.rowErrors.set(next);
  }
  protected onEnforcedChange(value: boolean): void {
    this.enforced.set(value);
    this.onDraftEdited();
  }
  protected onClosedDateChange(value: string): void {
    this.newClosedDate.set(value);
    this.pendingUndo.set(null);
    if (this.closedDateError()) this.closedDateError.set('');
  }
  protected addWindow(): void {
    this.pendingUndo.set(null);
    this.rows.update((rows) => [...rows, { dayOfWeek: 1, start: '09:00', end: '13:00' }]);
  }
  protected removeWindow(index: number): void {
    if (this.saving() || this.loading()) return;
    const removed = this.rows()[index];
    if (!removed) return;
    this.rows.update((rows) => rows.filter((_, i) => i !== index));
    this.rowErrors.set({});
    this.pendingUndo.set({
      kind: 'window',
      index,
      row: { ...removed },
      message: 'Última remoção: intervalo.',
    });
  }
  protected requestUseWeekdays(): void {
    if (this.saving() || this.loading()) return;
    if (this.rows().length > 0) {
      this.confirmingPreset.set(true);
      afterNextRender(() => this.cancelPresetBtn()?.nativeElement.focus(), {
        injector: this.injector,
      });
      return;
    }
    this.applyWeekdays();
  }
  protected confirmUseWeekdays(): void {
    this.confirmingPreset.set(false);
    this.applyWeekdays();
  }
  private applyWeekdays(): void {
    this.pendingUndo.set(null);
    this.rows.set(
      [1, 2, 3, 4, 5].flatMap((dayOfWeek) => [
        { dayOfWeek, start: '09:00', end: '13:00' },
        { dayOfWeek, start: '14:00', end: '18:00' },
      ]),
    );
    this.rowErrors.set({});
  }
  protected addClosedDate(): boolean {
    if (this.saving() || this.loading()) return false;
    if (!this.newClosedDate().trim()) return false;
    const { date, error } = this.validateClosedDate(this.newClosedDate());
    if (error) {
      this.closedDateError.set(error);
      afterNextRender(
        () => this.host.nativeElement.querySelector<HTMLElement>('#closed-date')?.focus(),
        { injector: this.injector },
      );
      return false;
    }
    this.pendingUndo.set(null);
    this.closedDateError.set('');
    this.closedDates.update((dates) => [...dates, date].sort(compareStrings));
    this.newClosedDate.set('');
    return true;
  }
  protected removeClosedDate(date: string): void {
    if (this.saving() || this.loading()) return;
    if (!this.closedDates().includes(date)) return;
    this.closedDates.update((dates) => dates.filter((x) => x !== date));
    this.pendingUndo.set({
      kind: 'closedDate',
      date,
      message: `Última remoção: ausência de ${this.formatDate(date)}.`,
    });
  }
  protected undoRemoval(): void {
    if (this.saving() || this.loading()) return;
    const undo = this.pendingUndo();
    if (!undo) return;
    this.pendingUndo.set(null);
    if (undo.kind === 'window') {
      const restored = [...this.rows()];
      restored.splice(Math.min(undo.index, restored.length), 0, undo.row);
      this.rows.set(restored);
      this.rowErrors.set({});
    } else if (!this.closedDates().includes(undo.date)) {
      this.closedDates.update((dates) => [...dates, undo.date].sort(compareStrings));
    }
  }

  /** Closing is only silent when nothing differs from the schedule that was read. */
  protected close(): void {
    if (this.saving()) return;
    if (this.hasUnsavedChanges()) {
      this.closing.set(true);
      afterNextRender(() => this.keepEditingBtn()?.nativeElement.focus(), {
        injector: this.injector,
      });
    } else {
      this.pendingUndo.set(null);
      this.closed.emit();
    }
  }

  protected discard(): void {
    this.closing.set(false);
    this.pendingUndo.set(null);
    this.closed.emit();
  }

  /** Also used by the list of practitioners, which would otherwise replace this editor. */
  hasUnsavedChanges(): boolean {
    const value = this.schedule();
    if (!value) return false;
    if (this.enforced() !== value.enforced) return true;
    if (this.newClosedDate().trim()) return true;
    const current = this.rows()
      .map((w) => `${w.dayOfWeek}|${w.start}|${w.end}`)
      .sort(compareStrings);
    const saved = value.windows
      .map((w) => `${w.dayOfWeek}|${this.time(w.startMinute)}|${this.time(w.endMinute)}`)
      .sort(compareStrings);
    if (current.length !== saved.length) return true;
    if (current.some((row, index) => row !== saved[index])) return true;
    return (
      [...this.closedDates()].sort(compareStrings).join(',') !==
      [...value.closedDates].sort(compareStrings).join(',')
    );
  }

  protected reload(): void {
    if (this.saving() || this.loading()) return;
    this.pendingUndo.set(null);
    this.reloadTick.update((value) => value + 1);
  }

  protected async save(confirmConflict = false): Promise<void> {
    const schedule = this.schedule();
    if (!this.canSaveSchedule(schedule, confirmConflict)) return;
    const generation = this.generation;
    const practitionerId = this.practitioner().id;
    this.error.set('');
    this.errorRef.set(null);
    this.notice.set('');
    const { windows, errors, firstInvalidId: firstRowInvalid } = this.validateScheduleRows();
    this.rowErrors.set(errors);
    const { pendingDate, invalidId: closedDateInvalid } = this.resolvePendingClosedDate();
    const firstInvalidId = firstRowInvalid ?? closedDateInvalid;

    if (firstInvalidId) {
      this.reportValidationFailure(errors, firstInvalidId);
      return;
    }

    this.pendingUndo.set(null);
    if (pendingDate) {
      this.closedDates.update((dates) => [...dates, pendingDate].sort(compareStrings));
      this.newClosedDate.set('');
    }

    this.saving.set(true);
    try {
      const value = await firstValueFrom(
        this.api.update(practitionerId, {
          enforced: this.enforced(),
          windows,
          closedDates: this.closedDates(),
          version: schedule.version,
        }),
      );
      if (generation !== this.generation) return;
      this.conflict.set(null);
      this.apply(value);
      this.notice.set('Horário guardado.');
      this.saved.emit();
    } catch (error) {
      if (generation === this.generation) {
        if (error instanceof HttpErrorResponse && error.status === 412) {
          this.conflict.set('reload');
        }
        const details = errorDetails(error);
        this.error.set(details.message);
        this.errorRef.set(details.reference);
      }
    } finally {
      if (generation === this.generation) this.saving.set(false);
    }
  }

  private canSaveSchedule(
    schedule: Availability | null,
    confirmConflict: boolean,
  ): schedule is Availability {
    const currentConflict = this.conflict();
    return !(
      !schedule ||
      this.saving() ||
      this.loading() ||
      currentConflict === 'reload' ||
      (currentConflict === 'confirm' && !confirmConflict)
    );
  }

  private validateScheduleRows() {
    const errors: Record<number, RowError> = {};
    let firstInvalidId: string | null = null;
    const windows = this.rows().map((row, index) => {
      const startMinute = this.minutes(row.start);
      const endMinute = this.minutes(row.end);
      const rowError = this.validateRow(row);
      if (rowError.start) firstInvalidId ??= `start-${index}`;
      if (rowError.end) firstInvalidId ??= `end-${index}`;
      if (rowError.start || rowError.end) errors[index] = rowError;
      return { dayOfWeek: +row.dayOfWeek, startMinute, endMinute };
    });
    return { windows, errors, firstInvalidId };
  }

  private resolvePendingClosedDate(): { pendingDate: string | null; invalidId: string | null } {
    if (!this.newClosedDate().trim()) {
      this.closedDateError.set('');
      return { pendingDate: null, invalidId: null };
    }
    const check = this.validateClosedDate(this.newClosedDate());
    if (check.error) {
      this.closedDateError.set(check.error);
      return { pendingDate: null, invalidId: 'closed-date' };
    }
    this.closedDateError.set('');
    return { pendingDate: check.date, invalidId: null };
  }

  private reportValidationFailure(errors: Record<number, RowError>, targetId: string): void {
    this.error.set(
      Object.keys(errors).length > 0
        ? 'Indique uma hora de início e de fim válidas em cada intervalo.'
        : this.closedDateError(),
    );
    afterNextRender(
      () => this.host.nativeElement.querySelector<HTMLElement>(`#${targetId}`)?.focus(),
      { injector: this.injector },
    );
  }
}
