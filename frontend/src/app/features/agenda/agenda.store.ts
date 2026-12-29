import { DestroyRef, Injectable, computed, effect, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { forkJoin, interval, map } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { OperationalSync } from '../../core/operational-sync';
import { Appointment, Practitioner } from '../../core/models';
import {
  addDays,
  dateLabel,
  dayRange,
  localDate,
  localInput,
  today,
  weekStart,
} from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { paged } from '../../shared/paged';
import {
  buildAgendaResourceGrid,
  buildAgendaResources,
  computeAgendaDayLoad,
} from './agenda-board-model';

export type AgendaLayout = 'grid' | 'list';

const OPENING_HOUR = 8;
const shortDate = new Intl.DateTimeFormat('pt-PT', {
  day: '2-digit',
  month: '2-digit',
  timeZone: 'UTC',
});

/**
 * Local feature store for the Agenda screen (scoped to the Agenda component).
 * Owns date/mode/filter/search state, periodic & OperationalSync data loading, and board projections.
 */
@Injectable()
export class AgendaStore {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly operationalSync = inject(OperationalSync);
  private readonly destroyRef = inject(DestroyRef);

  readonly date = signal(today(this.session.timeZone()));
  readonly mode = signal<'day' | 'week'>('day');
  readonly narrow = signal(false);
  readonly effectiveMode = computed(() => (this.narrow() ? 'day' : this.mode()));
  readonly narrowGrid = computed(() => this.narrow() && this.layout() === 'grid');
  private readonly chosenLayout = signal<{ key: string; layout: AgendaLayout } | null>(null);
  readonly linkedList = signal(false);
  readonly unconfirmedOnly = signal(false);
  readonly openRequests = signal(false);

  readonly practitioner = signal('');
  readonly search = signal('');
  readonly mobilePractitioner = signal('');
  readonly weekAllHours = signal(false);

  readonly appointments = signal<Appointment[]>([]);
  readonly practitioners = signal<Practitioner[]>([]);
  readonly loading = signal(true);
  readonly refreshing = signal(false);
  readonly error = signal('');
  /** A refresh failed: the board keeps what was last loaded for this period, from this instant. */
  readonly staleSince = signal<string | null>(null);
  readonly refresh = signal(0);
  /** Ticks with the periodic refresh only, so the online requests count stays current. */
  readonly pollTick = signal(0);
  /** Ticks every minute (with the refresh timer) so the "now" line moves. */
  readonly now = signal(Date.now());

  private loadedRange = '';
  private lastLoadedAt = '';
  private isModalOpenPredicate: () => boolean = () => false;
  private onBoardClearedCallback: () => void = () => undefined;

  readonly canReadBoard = computed(
    () => this.session.can('Agenda.ReadTeam') || this.session.can('Agenda.ReadBoard'),
  );
  readonly canReadRequests = computed(
    () =>
      this.session.hasModule('OnlineBooking') &&
      (this.session.isAdmin() || this.session.user()?.roles?.includes('Reception')),
  );
  readonly isLeader = computed(() => this.session.user()?.organizationRole === 'Leader');

  readonly layout = computed<AgendaLayout>(() => {
    if (this.linkedList()) return 'list';
    const key = this.layoutKey();
    const choice = this.chosenLayout();
    if (choice?.key === key) return choice.layout;
    try {
      const saved = localStorage.getItem(key);
      if (saved === '1') return 'list';
      if (saved === '0') return 'grid';
    } catch {
      // Storage unavailable.
    }
    return this.narrow() ? 'list' : 'grid';
  });

  readonly start = computed(() =>
    this.effectiveMode() === 'week' ? weekStart(this.date()) : this.date(),
  );
  readonly days = computed(() =>
    Array.from({ length: this.effectiveMode() === 'week' ? 7 : 1 }, (_, i) =>
      addDays(this.start(), i),
    ),
  );
  readonly periodLabel = computed(() => {
    const days = this.days();
    return this.effectiveMode() === 'week'
      ? `${shortDate.format(new Date(days[0]))} — ${shortDate.format(new Date(days[6]))}`
      : dateLabel(days[0], true);
  });

  readonly filtered = computed(() =>
    this.appointments().filter((a) =>
      !this.canReadBoard() && this.session.ownAgendaOnly()
        ? a.practitionerId === this.session.user()?.practitionerId
        : !this.practitioner() || a.practitionerId === this.practitioner(),
    ),
  );

  readonly resources = computed(() =>
    buildAgendaResources({
      hasError: !!this.error(),
      practitioners: this.practitioners(),
      appointments: this.filtered(),
      canReadBoard: this.canReadBoard(),
      ownAgendaOnly: this.session.ownAgendaOnly(),
      user: this.session.user(),
      selectedPractitioner: this.practitioner(),
    }),
  );

  readonly matching = computed(() => this.filtered().filter((a) => this.matchesQuery(a)));

  /** Ids of `matching`, so per-slot template lookups are O(1) instead of re-running the query per appointment. */
  readonly matchingIds = computed<ReadonlySet<string>>(
    () => new Set(this.matching().map((a) => a.id)),
  );

  readonly activeMobilePractitioner = computed(() => {
    const available = this.resources();
    const chosen = this.mobilePractitioner();
    if (available.some((person) => person.id === chosen)) return chosen;
    const match = this.search().trim() && this.matching()[0]?.practitionerId;
    return available.find((person) => person.id === match)?.id ?? available[0]?.id;
  });

  /** Cancelled bookings stay visible on the board but are noise in the reception list. */
  readonly receptionList = computed(() =>
    this.matching().filter((a) =>
      this.unconfirmedOnly() ? a.status === 'Scheduled' : a.status !== 'Cancelled',
    ),
  );

  readonly receptionPages = paged(() => this.receptionList(), {
    compact: 6,
    resetWhen: () =>
      [
        this.date(),
        this.effectiveMode(),
        this.search(),
        this.practitioner(),
        this.unconfirmedOnly(),
      ].join('|'),
  });

  readonly searchCount = computed(() =>
    this.layout() === 'list' ? this.receptionPages.total() : this.matching().length,
  );

  /** Current calendar date in the clinic timezone; updates automatically on minute ticks. */
  readonly todayDate = computed(() => {
    this.now();
    return today(this.session.timeZone());
  });

  /** Appointments that still occupy each professional on the selected day (cancelled ones free the slot). */
  readonly dayLoad = computed(() =>
    computeAgendaDayLoad(this.filtered(), this.date(), this.session.timeZone()),
  );

  /** Where the current time falls in the day grid, only when the selected day is today. */
  readonly nowMarker = computed(() => {
    const instant = new Date(this.now()).toISOString();
    if (this.date() !== today(this.session.timeZone())) return null;
    const minute = this.localMinute(instant);
    return {
      row: Math.floor(minute / 15) + 2,
      offset: ((minute % 15) / 15) * 100,
      label: this.minuteLabel(minute),
    };
  });

  readonly resourceGrid = computed(() =>
    buildAgendaResourceGrid({
      date: this.date(),
      timeZone: this.session.timeZone(),
      appointments: this.filtered(),
      availableResources: this.resources(),
      narrowGrid: this.narrowGrid(),
      activeMobilePractitioner: this.activeMobilePractitioner(),
      localMinute: (instant) => this.localMinute(instant),
    }),
  );

  /** Columns that accept a new booking and can be reached from the keyboard. */
  readonly bookableResources = computed(() =>
    this.resourceGrid().resources.filter(
      (person) => person.active && this.canManageResource(person.id),
    ),
  );

  readonly weekHourBounds = computed(() => {
    if (this.weekAllHours()) return { first: 0, last: 23 };
    let first = OPENING_HOUR;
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

  readonly hours = computed(() => {
    const { first, last } = this.weekHourBounds();
    return Array.from({ length: last - first + 1 }, (_, index) => first + index);
  });

  readonly rows = computed(() => {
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
    const tick = () => {
      if (typeof document !== 'undefined' && document.hidden) return;
      this.now.set(Date.now());
      this.pollTick.update((value) => value + 1);
      if (!this.refreshing() && !this.isModalOpenPredicate()) {
        this.refresh.update((value) => value + 1);
      }
    };
    interval(60000).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(tick);
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', tick);
      this.destroyRef.onDestroy(() => document.removeEventListener('visibilitychange', tick));
    }

    if (this.session.user()?.staffProfileRequired) {
      this.loading.set(false);
      return;
    }

    effect((onCleanup) => {
      const range = dayRange(this.start(), this.days().length, this.session.timeZone());
      this.refresh();
      this.operationalSync.appointmentsRevision();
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
        this.onBoardClearedCallback();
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
        error: (err) => {
          const transient =
            err instanceof HttpErrorResponse &&
            (err.status === 0 || err.status === 408 || err.status === 429 || err.status >= 500);
          if (transient && this.loadedRange === scope) {
            this.staleSince.set(this.lastLoadedAt);
          } else {
            this.loadedRange = '';
            this.staleSince.set(null);
            this.appointments.set([]);
            this.practitioners.set([]);
            this.onBoardClearedCallback();
            this.error.set(errorMessage(err));
          }
          this.loading.set(false);
          this.refreshing.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }

  connectUiHooks(hooks: { isModalOpen: () => boolean; onBoardCleared: () => void }): void {
    this.isModalOpenPredicate = hooks.isModalOpen;
    this.onBoardClearedCallback = hooks.onBoardCleared;
  }

  localMinute(instant: string): number {
    const local = localInput(instant, this.session.timeZone());
    return Number(local.slice(11, 13)) * 60 + Number(local.slice(14, 16));
  }

  /** Start the grid at 08:00, or at the current time when the day is today. */
  defaultSlotMinute(): number {
    const instant = new Date(this.now()).toISOString();
    const zone = this.session.timeZone();
    const localNow = this.localMinute(instant);
    const opening = OPENING_HOUR * 60;
    return this.days().includes(localDate(instant, zone)) &&
      localNow >= opening &&
      localNow < 21 * 60
      ? Math.floor(localNow / 15) * 15
      : opening;
  }

  minuteLabel(minute: number): string {
    return `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`;
  }

  matches(appointment: Appointment): boolean {
    if (!this.search().trim()) return true;
    return this.matchingIds().has(appointment.id);
  }

  private matchesQuery(appointment: Appointment): boolean {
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

  canManageResource(id: string): boolean {
    return (
      this.session.can('Appointments.Manage') &&
      (!this.session.ownAgendaOnly() || id === this.session.user()?.practitionerId)
    );
  }

  previousDayAppointments(day: string): Appointment[] {
    const boundary = Date.parse(dayRange(day, 1, this.session.timeZone()).from);
    return this.filtered().filter(
      (a) => Date.parse(a.startsAt) < boundary && Date.parse(a.endsAt) > boundary,
    );
  }

  private layoutKey(): string {
    const user = this.session.user()?.id ?? 'anon';
    // The old desktop key meant "reception table expanded", not "open in Lista": ignore it.
    return this.narrow() ? `gf.agenda.mobileList.${user}` : `gf.agenda.layout.desktop.${user}`;
  }

  setLayout(layout: AgendaLayout): void {
    const key = this.layoutKey();
    this.linkedList.set(false);
    if (layout === 'grid') this.unconfirmedOnly.set(false);
    this.chosenLayout.set({ key, layout });
    try {
      localStorage.setItem(key, layout === 'list' ? '1' : '0');
    } catch {
      // Storage unavailable.
    }
  }

  /** «Ver todas»: keep the list open for this visit without saving it as the preferred layout. */
  showAll(): void {
    this.unconfirmedOnly.set(false);
    this.linkedList.set(false);
    this.chosenLayout.set({ key: this.layoutKey(), layout: 'list' });
  }

  move(direction: number): void {
    this.date.update((d) => addDays(d, direction * (this.effectiveMode() === 'week' ? 7 : 1)));
  }

  setDate(value: string): void {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value < '2000-01-01' || value > '2100-12-31') return;
    const parsed = new Date(value);
    if (!Number.isNaN(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value)
      this.date.set(value);
  }

  goToday(): void {
    this.date.set(today(this.session.timeZone()));
  }

  retry(): void {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.reload();
  }

  reload(): void {
    this.refresh.update((v) => v + 1);
  }
}
