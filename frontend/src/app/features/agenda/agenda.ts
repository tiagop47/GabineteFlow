import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  signal,
  afterEveryRender,
  ElementRef,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { interval, map } from 'rxjs';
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
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import { arrangeAgendaEntries } from './agenda-layout';
import { OnlineRequests } from './online-requests';
@Component({
  selector: 'gf-agenda',
  imports: [
    Icon,
    StatusBadge,
    BookingEditor,
    AppointmentDetail,
    PageHeader,
    Dialog,
    OnlineRequests,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './agenda.html',
  styleUrl: './agenda.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Agenda {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);
  protected readonly date = signal(today(this.session.timeZone()));
  protected readonly mode = signal<'day' | 'week'>('day');
  protected readonly practitioner = signal('');
  protected readonly search = signal('');
  protected readonly editorPractitioner = signal('');
  protected readonly preview = signal<Appointment | null>(null);
  private readonly scroll = viewChild<ElementRef<HTMLElement>>('resourceScroll');
  private scrollKey = '';
  private lastScrollElement?: HTMLElement;
  private loadedRange = '';
  protected readonly canReadBoard = computed(
    () => this.session.can('Agenda.ReadTeam') || this.session.can('Agenda.ReadBoard'),
  );
  protected readonly appointments = signal<Appointment[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly refresh = signal(0);
  protected readonly editor = signal<string | null>(null);
  protected readonly detail = signal<string | null>(null);
  protected readonly dateLabel = dateLabel;
  protected readonly timeLabel = timeLabel;
  protected readonly start = computed(() =>
    this.mode() === 'week' ? weekStart(this.date()) : this.date(),
  );
  protected readonly days = computed(() =>
    Array.from({ length: this.mode() === 'week' ? 7 : 1 }, (_, i) => addDays(this.start(), i)),
  );
  protected readonly filtered = computed(() =>
    this.appointments().filter((a) =>
      !this.canReadBoard() && this.session.ownAgendaOnly()
        ? a.practitionerId === this.session.user()?.practitionerId
        : !this.practitioner() || a.practitionerId === this.practitioner(),
    ),
  );
  protected readonly resources = computed(() => {
    const all = new Map(
      this.practitioners()
        .filter((p) => p.active)
        .map((p) => [p.id, p]),
    );
    for (const appointment of this.filtered()) {
      if (!all.has(appointment.practitionerId))
        all.set(appointment.practitionerId, {
          id: appointment.practitionerId,
          name: appointment.practitionerName,
          active: false,
        });
    }
    if (!this.canReadBoard() && this.session.user()?.practitionerId) {
      const id = this.session.user()!.practitionerId!;
      if (!all.has(id)) all.set(id, { id, name: this.session.user()!.name, active: true });
    }
    return [...all.values()].filter((p) => !this.practitioner() || p.id === this.practitioner());
  });
  protected readonly matching = computed(() => this.filtered().filter((a) => this.matches(a)));
  protected readonly resourceGrid = computed(() => {
    const zone = this.session.timeZone();
    const range = dayRange(this.date(), 1, zone);
    const from = Date.parse(range.from),
      to = Date.parse(range.to);
    const entries = this.filtered().filter(
      (a) => Date.parse(a.startsAt) < to && Date.parse(a.endsAt) > from,
    );
    const startMinute = (a: Appointment) =>
      Date.parse(a.startsAt) < from ? 0 : this.localMinute(a.startsAt);
    const endMinute = (a: Appointment) =>
      Date.parse(a.endsAt) >= to ? 1440 : this.localMinute(a.endsAt);
    const first = 0;
    const last = 1440;
    const slots = Array.from({ length: (last - first) / 15 }, (_, index) => first + index * 15);
    const resources = this.resources();
    return {
      slots,
      resources,
      entries: arrangeAgendaEntries(
        entries
          .map((a) => ({
            appointment: a,
            column: resources.findIndex((p) => p.id === a.practitionerId) + 2,
            row: Math.floor((startMinute(a) - first) / 15) + 2,
            span: Math.max(
              1,
              Math.ceil((endMinute(a) - first) / 15) - Math.floor((startMinute(a) - first) / 15),
            ),
          }))
          .filter((entry) => entry.column >= 2),
      ),
    };
  });
  protected readonly counts = computed(() => {
    const all = this.filtered();
    return {
      total: all.length,
      completed: all.filter((a) => a.status === 'Completed').length,
      cancelled: all.filter((a) => a.status === 'Cancelled').length,
      noShow: all.filter((a) => a.status === 'NoShow').length,
    };
  });
  protected readonly hours = computed(() => Array.from({ length: 24 }, (_, hour) => hour));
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
  constructor() {
    afterEveryRender(() => {
      const element = this.scroll()?.nativeElement;
      const key = `${this.date()}:${this.practitioner()}:${this.search()}`;
      if (
        !element ||
        this.loading() ||
        (key === this.scrollKey && element === this.lastScrollElement)
      )
        return;
      this.scrollKey = key;
      this.lastScrollElement = element;
      const first = this.matching()[0];
      element.scrollTop = ((first ? this.localMinute(first.startsAt) : 480) / 15) * 44;
      if (this.search().trim() && first) {
        const index = this.resources().findIndex((p) => p.id === first.practitionerId);
        const width = element.querySelector<HTMLElement>('.resource-heading')?.offsetWidth || 240;
        element.scrollLeft = Math.max(0, index * width);
      }
    });
    const destroyRef = inject(DestroyRef);
    interval(60000)
      .pipe(takeUntilDestroyed(destroyRef))
      .subscribe(() => {
        if (!this.editor() && !this.detail() && !this.preview())
          this.refresh.update((value) => value + 1);
      });
    if (this.session.user()?.staffProfileRequired) {
      this.loading.set(false);
      return;
    }
    if (!this.canReadBoard() && !this.session.ownAgendaOnly())
      this.api
        .practitioners()
        .pipe(takeUntilDestroyed(destroyRef))
        .subscribe({
          next: (p) => this.practitioners.set(p),
          error: (e) => this.error.set(errorMessage(e)),
        });
    effect((onCleanup) => {
      const range = dayRange(this.start(), this.days().length, this.session.timeZone());
      this.refresh();
      if (this.loadedRange !== range.from + range.to) this.loading.set(true);
      this.error.set('');
      const source = this.canReadBoard()
        ? this.api.teamAgenda(range.from, range.to).pipe(
            map((board) => {
              this.practitioners.set(board.resources);
              return board.appointments;
            }),
          )
        : this.api.appointments(range.from, range.to);
      const subscription = source.subscribe({
        next: (a) => {
          this.loadedRange = range.from + range.to;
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
  private localMinute(instant: string): number {
    const local = localInput(instant, this.session.timeZone());
    return Number(local.slice(11, 13)) * 60 + Number(local.slice(14, 16));
  }
  protected minuteLabel(minute: number): string {
    return `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`;
  }
  protected matches(appointment: Appointment): boolean {
    const query = this.search().trim();
    if (!query) return true;
    const normalize = (text: string) =>
      text
        .normalize('NFD')
        .replace(/[\u0300-\u036f]/g, '')
        .toLocaleLowerCase('pt-PT');
    const digits = query.replace(/\D/g, '');
    return (
      normalize(appointment.patientName).includes(normalize(query)) ||
      (digits.length >= 3 && (appointment.patientPhone ?? '').replace(/\D/g, '').includes(digits))
    );
  }
  protected canManageResource(id: string): boolean {
    return (
      this.session.can('Appointments.Manage') &&
      (!this.session.ownAgendaOnly() || id === this.session.user()?.practitionerId)
    );
  }
  protected selectAppointment(appointment: Appointment): void {
    if (
      !this.session.ownAgendaOnly() ||
      appointment.practitionerId === this.session.user()?.practitionerId
    )
      this.detail.set(appointment.id);
    else this.preview.set(appointment);
  }
  protected openResourceSlot(id: string, minute: number): void {
    if (!this.canManageResource(id)) return;
    this.editorPractitioner.set(id);
    this.editor.set(`${this.date()}T${this.minuteLabel(minute)}`);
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
    this.editorPractitioner.set(
      this.session.ownAgendaOnly()
        ? (this.session.user()?.practitionerId ?? '')
        : this.practitioner(),
    );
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
