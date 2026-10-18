import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  signal,
} from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { interval } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment, Practitioner } from '../../core/models';
import {
  addDays,
  dateLabel,
  dayRange,
  localInput,
  timeLabel,
  today,
  weekStart,
} from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { StatusBadge } from '../../shared/status-badge';
import { BookingEditor } from './booking-editor';
import { AppointmentDetail } from './appointment-detail';
@Component({
  selector: 'gf-agenda',
  imports: [Icon, StatusBadge, BookingEditor, AppointmentDetail, RouterLink],
  templateUrl: './agenda.html',
  styleUrl: './agenda.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Agenda {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);
  protected readonly isToday = inject(ActivatedRoute).snapshot.data['today'] === true;
  protected readonly date = signal(today(this.session.timeZone()));
  protected readonly mode = signal<'day' | 'week'>('day');
  protected readonly practitioner = signal('');
  protected readonly appointments = signal<Appointment[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly refresh = signal(0);
  protected readonly editor = signal<string | null>(null);
  protected readonly detail = signal<string | null>(null);
  protected readonly now = signal(Date.now());
  protected readonly dateLabel = dateLabel;
  protected readonly timeLabel = timeLabel;
  protected readonly start = computed(() =>
    this.mode() === 'week' ? weekStart(this.date()) : this.date(),
  );
  protected readonly days = computed(() =>
    Array.from({ length: this.mode() === 'week' ? 7 : 1 }, (_, i) => addDays(this.start(), i)),
  );
  protected readonly filtered = computed(() =>
    this.appointments().filter(
      (a) => this.session.ownAgendaOnly()
        ? a.practitionerId === this.session.user()?.practitionerId
        : !this.practitioner() || a.practitionerId === this.practitioner(),
    ),
  );
  protected readonly counts = computed(() => {
    const all = this.filtered();
    return {
      total: all.length,
      completed: all.filter((a) => a.status === 'Completed').length,
      cancelled: all.filter((a) => a.status === 'Cancelled').length,
      noShow: all.filter((a) => a.status === 'NoShow').length,
    };
  });
  protected readonly next = computed(() =>
    this.filtered().find(
      (a) => ['Scheduled', 'Confirmed'].includes(a.status) && Date.parse(a.endsAt) > this.now(),
    ),
  );
  protected readonly hours = computed(() => {
    const hours = this.filtered().map((a) =>
      Number(localInput(a.startsAt, this.session.timeZone()).slice(11, 13)),
    );
    return Array.from(
      { length: Math.max(19, ...hours) - Math.min(8, ...hours) + 1 },
      (_, i) => Math.min(8, ...hours) + i,
    );
  });
  protected readonly rows = computed(() => {
    const bySlot = new Map<string, Appointment[]>();
    for (const appointment of this.filtered()) {
      const local = localInput(appointment.startsAt, this.session.timeZone());
      const key = local.slice(0, 13);
      const slot = bySlot.get(key) ?? [];
      slot.push(appointment);
      bySlot.set(key, slot);
    }
    return this.hours().map((hour) => ({
      hour,
      cells: this.days().map((day) => ({
        day,
        appointments: bySlot.get(`${day}T${String(hour).padStart(2, '0')}`) ?? [],
      })),
    }));
  });
  protected readonly mobileDays = computed(() =>
    this.days().map((date) => {
      const range = dayRange(date, 1, this.session.timeZone());
      return {
        date,
        appointments: this.filtered().filter(
          (a) =>
            Date.parse(a.startsAt) < Date.parse(range.to) &&
            Date.parse(a.endsAt) > Date.parse(range.from),
        ),
      };
    }),
  );
  constructor() {
    const destroyRef = inject(DestroyRef);
    interval(60000)
      .pipe(takeUntilDestroyed(destroyRef))
      .subscribe(() => {
        this.now.set(Date.now());
        if (this.isToday) this.date.set(today(this.session.timeZone()));
      });
    if (this.session.user()?.staffProfileRequired) {
      this.loading.set(false);
      return;
    }
    if (!this.session.ownAgendaOnly()) this.api
      .practitioners()
      .pipe(takeUntilDestroyed(destroyRef))
      .subscribe({
        next: (p) => this.practitioners.set(p),
        error: (e) => this.error.set(errorMessage(e)),
      });
    effect((onCleanup) => {
      const range = dayRange(this.start(), this.days().length, this.session.timeZone());
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      const subscription = this.api.appointments(range.from, range.to).subscribe({
        next: (a) => {
          this.appointments.set(a);
          this.loading.set(false);
        },
        error: (e) => {
          this.appointments.set([]);
          this.error.set(errorMessage(e));
          this.loading.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }
  protected previousDayAppointments(day: string): Appointment[] {
    const boundary = Date.parse(dayRange(day, 1, this.session.timeZone()).from);
    return this.filtered().filter(
      (a) => Date.parse(a.startsAt) < boundary && Date.parse(a.endsAt) > boundary,
    );
  }
  protected move(direction: number): void {
    this.date.update((d) => addDays(d, direction * (this.mode() === 'week' ? 7 : 1)));
  }
  protected setDate(value: string): void {
    if (/^\d{4}-\d{2}-\d{2}$/.test(value)) this.date.set(value);
  }
  protected goToday(): void {
    this.date.set(today(this.session.timeZone()));
  }
  protected openSlot(day: string, hour: number): void {
    if (!this.session.can('Appointments.Manage')) return;
    this.editor.set(`${day}T${String(hour).padStart(2, '0')}:00`);
  }
  protected saved(): void {
    this.editor.set(null);
    this.notice.set('Marcação guardada. Já está na agenda.');
    this.refresh.update((v) => v + 1);
  }
  protected reload(): void {
    this.refresh.update((v) => v + 1);
  }
}
