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
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { forkJoin, interval, map } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Appointment, Practitioner, STATUS_LABELS } from '../../core/models';
import {
  addDays,
  dateLabel,
  localDate,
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
import { ListPages, paged } from '../../shared/paged';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PageHeader } from '../../shared/ui/page-header';
import { ToastService } from '../../shared/ui/toast';
import { Dialog } from '../../shared/dialog';
import { placeAgendaEntries } from './agenda-layout';
import { OnlineRequests } from './online-requests';
import { ReceptionActions } from './reception-actions';
@Component({
  selector: 'gf-agenda',
  imports: [
    Icon,
    StatusBadge,
    BookingEditor,
    AppointmentDetail,
    Dialog,
    ListPages,
    OnlineRequests,
    ReceptionActions,
    PageHeader,
    RouterLink,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './agenda.html',
  styleUrl: './agenda.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Agenda {
  private readonly api = inject(ClinicApi);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);
  protected readonly date = signal(today(this.session.timeZone()));
  protected readonly mode = signal<'day' | 'week'>('day');
  private readonly narrow = signal(false);
  protected readonly effectiveMode = computed(() => (this.narrow() ? 'day' : this.mode()));
  protected readonly filtersOpen = signal(false);
  protected readonly practitioner = signal('');
  protected readonly search = signal('');
  private searchTimer: ReturnType<typeof setTimeout> | undefined;
  protected readonly editorPractitioner = signal('');
  protected readonly preview = signal<Appointment | null>(null);
  protected readonly cancelledGroup = signal<Appointment[]>([]);
  private readonly scroll = viewChild<ElementRef<HTMLElement>>('resourceScroll');
  private readonly weekScroll = viewChild<ElementRef<HTMLElement>>('weekScroll');
  private scrollKey = '';
  private lastScrollElement?: HTMLElement;
  private loadedRange = '';
  protected readonly canReadBoard = computed(
    () => this.session.can('Agenda.ReadTeam') || this.session.can('Agenda.ReadBoard'),
  );
  protected readonly appointments = signal<Appointment[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly loading = signal(true);
  protected readonly refreshing = signal(false);
  protected readonly error = signal('');
  /** A refresh failed: the board keeps what was last loaded for this period, from this instant. */
  protected readonly staleSince = signal<string | null>(null);
  protected readonly receptionOpen = signal(false);
  protected readonly weekAllHours = signal(false);
  private lastLoadedAt = '';
  protected readonly refresh = signal(0);
  protected readonly editor = signal<string | null>(null);
  protected readonly detail = signal<string | null>(null);
  /** Keyboard entry point of the day grid: one tab stop instead of one per 15 minutes and professional. */
  protected readonly slotCursor = signal<{
    day: string;
    practitioner: string;
    minute: number;
  } | null>(null);
  private readonly weekSlotCursor = signal<{ day: string; hour: number } | null>(null);
  protected readonly activeWeekSlot = computed(() => {
    const hours = this.hours();
    const minHour = hours[0] ?? 0;
    const maxHour = hours[hours.length - 1] ?? 23;
    const stored = this.weekSlotCursor();
    if (stored && this.days().includes(stored.day) && hours.includes(stored.hour)) return stored;
    const defaultHour = Math.min(
      maxHour,
      Math.max(minHour, Math.floor(this.defaultSlotMinute() / 60)),
    );
    return { day: this.date(), hour: defaultHour };
  });
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly skeletonRows = [1, 2, 3, 4, 5, 6];
  protected readonly dateLabel = dateLabel;
  protected readonly localDate = localDate;
  protected readonly timeLabel = timeLabel;
  protected readonly start = computed(() =>
    this.effectiveMode() === 'week' ? weekStart(this.date()) : this.date(),
  );
  protected readonly days = computed(() =>
    Array.from({ length: this.effectiveMode() === 'week' ? 7 : 1 }, (_, i) =>
      addDays(this.start(), i),
    ),
  );
  protected readonly filtered = computed(() =>
    this.appointments().filter((a) =>
      !this.canReadBoard() && this.session.ownAgendaOnly()
        ? a.practitionerId === this.session.user()?.practitionerId
        : !this.practitioner() || a.practitionerId === this.practitioner(),
    ),
  );
  protected readonly resources = computed(() => {
    if (this.error()) return [];
    const all = new Map(
      this.practitioners()
        .filter((p) => p.active)
        .map((p) => [p.id, p]),
    );
    // A profile that takes no bookings still gets its column while it has appointments; the board tells why
    // (inactive, or nobody in the team owns it), so the known entry is kept instead of a bare one.
    const known = new Map(this.practitioners().map((p) => [p.id, p]));
    for (const appointment of this.filtered()) {
      if (!all.has(appointment.practitionerId))
        all.set(
          appointment.practitionerId,
          known.get(appointment.practitionerId) ?? {
            id: appointment.practitionerId,
            name: appointment.practitionerName,
            active: false,
          },
        );
    }
    if (!this.canReadBoard() && this.session.user()?.practitionerId) {
      const id = this.session.user()!.practitionerId!;
      if (!all.has(id)) all.set(id, { id, name: this.session.user()!.name, active: true });
    }
    return [...all.values()].filter((p) =>
      !this.canReadBoard() && this.session.ownAgendaOnly()
        ? p.id === this.session.user()?.practitionerId
        : !this.practitioner() || p.id === this.practitioner(),
    );
  });
  protected readonly matching = computed(() => this.filtered().filter((a) => this.matches(a)));
  /** Cancelled bookings stay visible on the board but are noise in the reception list. */
  protected readonly receptionList = computed(() =>
    this.matching().filter((a) => a.status !== 'Cancelled'),
  );
  protected readonly receptionPages = paged(() => this.receptionList(), {
    resetWhen: () => [this.date(), this.effectiveMode(), this.search()].join('|'),
  });
  /** Ticks every minute (with the refresh timer) so the "now" line moves. */
  protected readonly now = signal(Date.now());
  /** Appointments that still occupy each professional on the selected day (cancelled ones free the slot). */
  protected readonly dayLoad = computed(() => {
    const range = dayRange(this.date(), 1, this.session.timeZone());
    const from = Date.parse(range.from),
      to = Date.parse(range.to);
    const load = new Map<string, number>();
    for (const a of this.filtered())
      if (a.status !== 'Cancelled' && Date.parse(a.startsAt) < to && Date.parse(a.endsAt) > from)
        load.set(a.practitionerId, (load.get(a.practitionerId) ?? 0) + 1);
    return load;
  });
  /** Where the current time falls in the day grid, only when the selected day is today. */
  protected readonly nowMarker = computed(() => {
    const instant = new Date(this.now()).toISOString();
    if (this.date() !== today(this.session.timeZone())) return null;
    const minute = this.localMinute(instant);
    return {
      row: Math.floor(minute / 15) + 2,
      offset: ((minute % 15) / 15) * 100,
      label: this.minuteLabel(minute),
    };
  });
  protected readonly isLeader = computed(() => this.session.user()?.organizationRole === 'Leader');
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
      entries: placeAgendaEntries(
        entries
          .map((a) => ({
            appointment: a,
            cancelled: a.status === 'Cancelled',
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
  /** Columns that accept a new booking and can be reached from the keyboard. */
  protected readonly bookableResources = computed(() =>
    this.resourceGrid().resources.filter(
      (person) => person.active && this.canManageResource(person.id),
    ),
  );
  /** The one slot that owns Tab; arrows move this cursor and focus follows it. */
  protected readonly activeSlot = computed(() => {
    const bookable = this.bookableResources();
    if (!bookable.length) return null;
    const stored = this.slotCursor();
    const sameDay = stored?.day === this.date() ? stored : null;
    const practitioner =
      sameDay && bookable.some((person) => person.id === sameDay.practitioner)
        ? sameDay.practitioner
        : bookable[0].id;
    const minute = sameDay
      ? Math.min(1425, Math.max(0, Math.round(sameDay.minute / 15) * 15))
      : this.defaultSlotMinute();
    return { practitioner, minute };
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
  protected readonly weekHourBounds = computed(() => {
    if (this.weekAllHours()) return { first: 0, last: 23 };
    let first = 8;
    let last = 20;
    const zone = this.session.timeZone();
    for (const appointment of this.filtered()) {
      const startLocal = localInput(appointment.startsAt, zone);
      const endLocal = localInput(appointment.endsAt, zone);
      const startHour = Number(startLocal.slice(11, 13));
      const endMinute = Number(endLocal.slice(11, 13)) * 60 + Number(endLocal.slice(14, 16));
      const endHour =
        endLocal.slice(0, 10) > startLocal.slice(0, 10)
          ? 23
          : endMinute > startHour * 60
            ? Math.floor((endMinute - 1) / 60)
            : startHour;
      if (startHour < first) first = startHour;
      if (endHour > last) last = Math.min(23, endHour);
    }
    return { first, last };
  });
  protected readonly hours = computed(() => {
    const { first, last } = this.weekHourBounds();
    return Array.from({ length: last - first + 1 }, (_, index) => first + index);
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
    const columns = this.days().map((day) => ({ day, label: dateLabel(day) }));
    return this.hours().map((hour) => ({
      hour,
      label: this.minuteLabel(hour * 60),
      cells: columns.map(({ day, label }) => ({
        day,
        label,
        appointments: bySlot.get(`${day}T${String(hour).padStart(2, '0')}`) ?? [],
      })),
    }));
  });
  constructor() {
    effect(() => {
      this.date();
      this.effectiveMode();
      this.practitioner();
      this.session.user();
      this.cancelledGroup.set([]);
    });
    effect(() => {
      this.receptionOpen.set(this.readReceptionOpen(this.session.user()?.id));
    });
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
      // .day-rows fixes each quarter-hour row at 2.75rem (44px) in agenda.css.
      element.scrollTop = ((first ? this.localMinute(first.startsAt) : 480) / 15) * 44;
      if (this.search().trim() && first) {
        const index = this.resources().findIndex((p) => p.id === first.practitionerId);
        const width = element.querySelector<HTMLElement>('.resource-heading')?.offsetWidth || 240;
        element.scrollLeft = Math.max(0, index * width);
      }
    });
    const destroyRef = inject(DestroyRef);
    const screen = window.matchMedia?.('(width < 768px)');
    if (screen) {
      this.narrow.set(screen.matches);
      const update = (event: MediaQueryListEvent) => this.narrow.set(event.matches);
      screen.addEventListener('change', update);
      destroyRef.onDestroy(() => screen.removeEventListener('change', update));
    }
    destroyRef.onDestroy(() => {
      if (this.searchTimer) clearTimeout(this.searchTimer);
    });
    const tick = () => {
      if (typeof document !== 'undefined' && document.hidden) return;
      this.now.set(Date.now());
      if (
        !this.refreshing() &&
        !this.editor() &&
        !this.detail() &&
        !this.preview() &&
        !this.cancelledGroup().length
      )
        this.refresh.update((value) => value + 1);
    };
    interval(60000).pipe(takeUntilDestroyed(destroyRef)).subscribe(tick);
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', tick);
      destroyRef.onDestroy(() => document.removeEventListener('visibilitychange', tick));
    }
    if (this.session.user()?.staffProfileRequired) {
      this.loading.set(false);
      return;
    }
    effect((onCleanup) => {
      const range = dayRange(this.start(), this.days().length, this.session.timeZone());
      this.refresh();
      const user = this.session.user();
      const team = this.canReadBoard();
      const clinic = this.session.establishmentId() ?? user?.clinicId;
      const scope = JSON.stringify([user?.id, clinic, team, range.from, range.to]);
      if (this.loadedRange !== scope) {
        this.loadedRange = '';
        this.loading.set(true);
        this.staleSince.set(null);
        this.appointments.set([]);
        this.practitioners.set([]);
        this.preview.set(null);
        this.detail.set(null);
      }
      this.error.set('');
      this.refreshing.set(true);
      const appointments = () => this.api.appointments(range.from, range.to);
      const source = team
        ? this.api.teamAgenda(range.from, range.to)
        : this.session.can('Appointments.Manage')
          ? forkJoin({ appointments: appointments(), resources: this.api.practitioners() })
          : appointments().pipe(map((items) => ({ appointments: items, resources: [] })));
      const subscription = source.subscribe({
        next: (board) => {
          this.loadedRange = scope;
          this.practitioners.set(board.resources);
          this.lastLoadedAt = new Date().toISOString();
          this.staleSince.set(null);
          this.appointments.set(board.appointments);
          this.loading.set(false);
          this.refreshing.set(false);
        },
        error: (error) => {
          const transient =
            error instanceof HttpErrorResponse &&
            (error.status === 0 ||
              error.status === 408 ||
              error.status === 429 ||
              error.status >= 500);
          if (transient && this.loadedRange === scope) {
            this.staleSince.set(this.lastLoadedAt);
          } else {
            this.loadedRange = '';
            this.staleSince.set(null);
            this.appointments.set([]);
            this.practitioners.set([]);
            this.preview.set(null);
            this.detail.set(null);
            this.cancelledGroup.set([]);
            this.error.set(errorMessage(error));
          }
          this.loading.set(false);
          this.refreshing.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }
  private localMinute(instant: string): number {
    const local = localInput(instant, this.session.timeZone());
    return Number(local.slice(11, 13)) * 60 + Number(local.slice(14, 16));
  }
  /** Start the grid at 08:00, or at the current time when the day is today. */
  private defaultSlotMinute(): number {
    if (this.date() !== today(this.session.timeZone())) return 480;
    return Math.min(
      1425,
      Math.floor(this.localMinute(new Date(this.now()).toISOString()) / 15) * 15,
    );
  }
  protected minuteLabel(minute: number): string {
    return `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`;
  }
  /** The grid re-evaluates every slot binding per keystroke: commit the query after a pause. */
  protected onSearchInput(event: Event): void {
    const value = (event.target as HTMLInputElement).value;
    if (this.searchTimer) clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => this.search.set(value), 250);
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
  /** One status language for day and week: the left edge tells the state, the card stays neutral.
   * Tailwind utilities are !important in this project, so the status is expressed with them, not in CSS. */
  protected statusEdge(status: Appointment['status']): string {
    return {
      Scheduled: 'border-l-warning',
      Confirmed: 'border-l-info',
      Completed: 'border-l-success',
      Cancelled: 'border-l-line-strong',
      NoShow: 'border-l-danger',
    }[status];
  }
  /** Cancelled cards read as history: muted text plus the struck-through name in agenda.css. */
  protected statusTone(status: Appointment['status']): string {
    return status === 'Cancelled' ? 'text-muted' : 'text-ink';
  }
  /** active: takes bookings; unlinked: old profile without a team member; inactive: member or profile off. */
  protected resourceState(person: Practitioner): 'active' | 'unlinked' | 'inactive' {
    return person.active ? 'active' : person.linked === false ? 'unlinked' : 'inactive';
  }
  protected initials(name: string): string {
    const words = name
      .replace(/\(.*?\)/g, '')
      .split(/\s+/)
      .filter((w) => /^\p{L}/u.test(w) && !/^(dr|dra|de|da|do|dos|das|e)\.?$/i.test(w));
    return (
      (words[0]?.[0] ?? '?') + (words.length > 1 ? words[words.length - 1][0] : '')
    ).toUpperCase();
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
  protected groupMatches(entries: { appointment: Appointment }[]): boolean {
    return entries.some((entry) => this.matches(entry.appointment));
  }
  protected openCancelledGroup(entries: { appointment: Appointment }[]): void {
    this.cancelledGroup.set(entries.map((entry) => entry.appointment));
  }
  protected openResourceSlot(id: string, minute: number): void {
    if (!this.canManageResource(id)) return;
    this.editorPractitioner.set(id);
    this.editor.set(`${this.date()}T${this.minuteLabel(minute)}`);
  }
  /** Which slot is the grid's single Tab stop (-1 for every other one). */
  protected slotTabIndex(personId: string, minute: number): number {
    const active = this.activeSlot();
    return active?.practitioner === personId && active.minute === minute ? 0 : -1;
  }
  /** A mouse or Tab focus also becomes the cursor, so leaving and returning keeps the place. */
  protected rememberSlot(personId: string, minute: number): void {
    const current = this.slotCursor();
    if (
      current?.day === this.date() &&
      current.practitioner === personId &&
      current.minute === minute
    )
      return;
    this.slotCursor.set({ day: this.date(), practitioner: personId, minute });
  }
  protected onSlotKeydown(event: KeyboardEvent, personId: string, minute: number): void {
    const bookable = this.bookableResources();
    if (!bookable.length) return;
    const index = Math.max(
      0,
      bookable.findIndex((person) => person.id === personId),
    );
    const cursor = this.activeSlot();
    const base = cursor?.practitioner === personId ? cursor.minute : minute;
    let practitioner = bookable[index]?.id ?? personId;
    let next = base;
    switch (event.key) {
      case 'ArrowDown':
        next = Math.min(1425, base + 15);
        break;
      case 'ArrowUp':
        next = Math.max(0, base - 15);
        break;
      case 'ArrowLeft':
        practitioner = bookable[Math.max(0, index - 1)]?.id ?? practitioner;
        break;
      case 'ArrowRight':
        practitioner = bookable[Math.min(bookable.length - 1, index + 1)]?.id ?? practitioner;
        break;
      case 'Home':
        next = 0;
        break;
      case 'End':
        next = 1425;
        break;
      default:
        return;
    }
    event.preventDefault();
    this.rememberSlot(practitioner, next);
    this.scroll()
      ?.nativeElement.querySelector<HTMLElement>(`[data-slot="${practitioner}:${next}"]`)
      ?.focus();
  }
  protected previousDayAppointments(day: string): Appointment[] {
    const boundary = Date.parse(dayRange(day, 1, this.session.timeZone()).from);
    return this.filtered().filter(
      (a) => Date.parse(a.startsAt) < boundary && Date.parse(a.endsAt) > boundary,
    );
  }
  protected rememberWeekSlot(day: string, hour: number): void {
    this.weekSlotCursor.set({ day, hour });
  }
  protected onWeekSlotKeydown(event: KeyboardEvent, day: string, hour: number): void {
    const days = this.days();
    const hours = this.hours();
    const minHour = hours[0] ?? 0;
    const maxHour = hours[hours.length - 1] ?? 23;
    let column = days.indexOf(day);
    switch (event.key) {
      case 'ArrowDown':
        hour = Math.min(maxHour, hour + 1);
        break;
      case 'ArrowUp':
        hour = Math.max(minHour, hour - 1);
        break;
      case 'ArrowLeft':
        column = Math.max(0, column - 1);
        break;
      case 'ArrowRight':
        column = Math.min(days.length - 1, column + 1);
        break;
      case 'Home':
        hour = minHour;
        break;
      case 'End':
        hour = maxHour;
        break;
      default:
        return;
    }
    event.preventDefault();
    this.weekScroll()
      ?.nativeElement.querySelector<HTMLButtonElement>(`[data-week-slot="${days[column]}:${hour}"]`)
      ?.focus();
  }
  private receptionStorageKey(userId: string | undefined): string {
    return `gf.agenda.receptionListOpen.${userId || 'anon'}`;
  }
  private readReceptionOpen(userId: string | undefined): boolean {
    try {
      return localStorage.getItem(this.receptionStorageKey(userId)) === '1';
    } catch {
      return false;
    }
  }
  protected toggleReceptionOpen(): void {
    const next = !this.receptionOpen();
    this.receptionOpen.set(next);
    try {
      localStorage.setItem(this.receptionStorageKey(this.session.user()?.id), next ? '1' : '0');
    } catch {
      // Storage unavailable.
    }
  }
  protected move(direction: number): void {
    this.date.update((d) => addDays(d, direction * (this.effectiveMode() === 'week' ? 7 : 1)));
  }
  protected setDate(value: string): void {
    if (/^\d{4}-\d{2}-\d{2}$/.test(value)) this.date.set(value);
  }
  protected goToday(): void {
    this.date.set(today(this.session.timeZone()));
  }
  protected openSlot(day: string, hour: number): void {
    this.openSlotMinute(day, hour * 60);
  }
  /** "Nova marcação" starts at the next quarter hour when the day is today, like the grid cursor. */
  protected openNewBooking(): void {
    const minute =
      this.date() === today(this.session.timeZone())
        ? Math.min(1425, Math.ceil(this.localMinute(new Date(this.now()).toISOString()) / 15) * 15)
        : 9 * 60;
    this.openSlotMinute(this.date(), minute);
  }
  private openSlotMinute(day: string, minute: number): void {
    if (!this.session.can('Appointments.Manage')) return;
    this.editorPractitioner.set(
      this.session.ownAgendaOnly()
        ? (this.session.user()?.practitionerId ?? '')
        : this.practitioner(),
    );
    this.editor.set(`${day}T${this.minuteLabel(minute)}`);
  }
  protected saved(): void {
    this.editor.set(null);
    this.toast.show('Marcação guardada.', { tone: 'success' });
    this.reload();
  }
  protected retry(): void {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.reload();
  }
  protected reload(): void {
    this.refresh.update((v) => v + 1);
  }
}
