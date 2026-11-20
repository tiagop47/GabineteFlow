import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Practitioner } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { UiAlert, UiField, UiSkeleton } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import { Availability, AvailabilityApi } from './availability-api';

interface WindowRow {
  dayOfWeek: number;
  start: string;
  end: string;
}

@Component({
  selector: 'gf-availability-editor',
  imports: [FormsModule, Dialog, UiAlert, UiField, UiSkeleton],
  templateUrl: './availability-editor.html',
  styleUrl: './availability-editor.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AvailabilityEditor {
  readonly practitioner = input.required<Practitioner>();
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly api = inject(AvailabilityApi);
  private generation = 0;
  private readonly reloadTick = signal(0);
  protected readonly schedule = signal<Availability | null>(null);
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly closing = signal(false);
  protected readonly stale = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly days = [
    { value: 1, label: 'Segunda-feira' },
    { value: 2, label: 'Terça-feira' },
    { value: 3, label: 'Quarta-feira' },
    { value: 4, label: 'Quinta-feira' },
    { value: 5, label: 'Sexta-feira' },
    { value: 6, label: 'Sábado' },
    { value: 0, label: 'Domingo' },
  ];
  protected enforced = false;
  protected rows: WindowRow[] = [];
  protected closedDates: string[] = [];
  protected newClosedDate = '';

  constructor() {
    effect((cleanup) => {
      const id = this.practitioner().id;
      this.reloadTick();
      this.generation++;
      this.saving.set(false);
      this.closing.set(false);
      this.stale.set(false);
      this.schedule.set(null);
      this.loading.set(true);
      this.error.set('');
      this.notice.set('');
      const subscription = this.api.get(id).subscribe({
        next: (value) => {
          this.apply(value);
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.loading.set(false);
        },
      });
      cleanup(() => subscription.unsubscribe());
    });
  }

  private apply(value: Availability): void {
    this.schedule.set(value);
    this.enforced = value.enforced;
    this.rows = value.windows.map((w) => ({
      dayOfWeek: w.dayOfWeek,
      start: this.time(w.startMinute),
      end: this.time(w.endMinute),
    }));
    this.closedDates = [...value.closedDates];
  }
  private time(minutes: number): string {
    return `${Math.floor(minutes / 60)
      .toString()
      .padStart(2, '0')}:${(minutes % 60).toString().padStart(2, '0')}`;
  }
  private minutes(value: string): number {
    if (!/^\d{2}:\d{2}$/.test(value)) return NaN;
    const [hours, minutes] = value.split(':').map(Number);
    if (hours > 24 || minutes > 59 || (hours === 24 && minutes !== 0)) return NaN;
    return hours * 60 + minutes;
  }
  protected addWindow(): void {
    this.rows = [...this.rows, { dayOfWeek: 1, start: '09:00', end: '13:00' }];
  }
  protected removeWindow(index: number): void {
    this.rows = this.rows.filter((_, i) => i !== index);
  }
  protected useWeekdays(): void {
    this.rows = [1, 2, 3, 4, 5].flatMap((dayOfWeek) => [
      { dayOfWeek, start: '09:00', end: '13:00' },
      { dayOfWeek, start: '14:00', end: '18:00' },
    ]);
  }
  protected addClosedDate(): void {
    if (this.newClosedDate && !this.closedDates.includes(this.newClosedDate)) {
      this.closedDates = [...this.closedDates, this.newClosedDate].sort();
      this.newClosedDate = '';
    }
  }
  protected removeClosedDate(date: string): void {
    this.closedDates = this.closedDates.filter((x) => x !== date);
  }

  /** Closing is only silent when nothing differs from the schedule that was read. */
  protected close(): void {
    if (this.saving()) return;
    if (this.hasUnsavedChanges()) this.closing.set(true);
    else this.closed.emit();
  }

  protected discard(): void {
    this.closing.set(false);
    this.closed.emit();
  }

  /** Also used by the list of practitioners, which would otherwise replace this editor. */
  hasUnsavedChanges(): boolean {
    const value = this.schedule();
    if (!value) return false;
    if (this.enforced !== value.enforced) return true;
    const current = this.rows.map((w) => `${w.dayOfWeek}|${w.start}|${w.end}`).sort();
    const saved = value.windows
      .map((w) => `${w.dayOfWeek}|${this.time(w.startMinute)}|${this.time(w.endMinute)}`)
      .sort();
    if (current.length !== saved.length) return true;
    if (current.some((row, index) => row !== saved[index])) return true;
    return [...this.closedDates].sort().join(',') !== [...value.closedDates].sort().join(',');
  }

  protected reload(): void {
    if (this.saving()) return;
    this.reloadTick.update((value) => value + 1);
  }

  protected async save(): Promise<void> {
    const schedule = this.schedule();
    if (!schedule || this.saving()) return;
    const generation = this.generation;
    const practitionerId = this.practitioner().id;
    this.error.set('');
    this.stale.set(false);
    this.notice.set('');
    const windows = this.rows.map((row) => ({
      dayOfWeek: +row.dayOfWeek,
      startMinute: this.minutes(row.start),
      endMinute: this.minutes(row.end),
    }));
    if (
      windows.some(
        (w) =>
          !Number.isFinite(w.startMinute) ||
          !Number.isFinite(w.endMinute) ||
          w.endMinute <= w.startMinute,
      )
    ) {
      this.error.set('Indique uma hora de início e de fim válidas em cada intervalo.');
      return;
    }
    if (this.newClosedDate) this.addClosedDate();
    this.saving.set(true);
    try {
      const value = await firstValueFrom(
        this.api.update(practitionerId, {
          enforced: this.enforced,
          windows,
          closedDates: this.closedDates,
          version: schedule.version,
        }),
      );
      if (generation !== this.generation) return;
      this.apply(value);
      this.notice.set('Horário guardado.');
      this.saved.emit();
    } catch (error) {
      if (generation === this.generation) {
        if (error instanceof HttpErrorResponse && error.status === 412) {
          this.stale.set(true);
        }
        this.error.set(errorMessage(error));
      }
    } finally {
      if (generation === this.generation) this.saving.set(false);
    }
  }
}
