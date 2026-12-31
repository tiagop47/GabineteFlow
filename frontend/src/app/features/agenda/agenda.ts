import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  Injector,
  signal,
  afterEveryRender,
  afterNextRender,
  ElementRef,
  viewChild,
  ViewEncapsulation,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NgTemplateOutlet } from '@angular/common';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { of } from 'rxjs';
import { Session } from '../../core/auth';
import { Appointment, Practitioner, STATUS_LABELS } from '../../core/models';
import { dateLabel, localDate, timeLabel, today } from '../../core/clinic-time';
import { Icon } from '../../shared/icon';
import { StatusBadge } from '../../shared/status-badge';
import { BookingEditor } from './booking-editor';
import { AppointmentDetail } from './appointment-detail';
import { ListPages } from '../../shared/paged';
import { LoadError } from '../../shared/load-error';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import { Dialog } from '../../shared/dialog';
import { OnlineRequests } from './online-requests';
import { ReceptionActions } from './reception-actions';
import { countLabel } from '../../core/format';
import { AgendaLayout, AgendaStore } from './agenda.store';

type ToolbarPanel = 'search' | 'more';
/** Must match `grid-template-rows: 3.5rem repeat(96, 1.75rem)` in agenda.css. */
const QUARTER_ROW_REM = 1.75;

@Component({
  selector: 'gf-agenda',
  providers: [AgendaStore],
  imports: [
    Icon,
    NgTemplateOutlet,
    StatusBadge,
    BookingEditor,
    AppointmentDetail,
    Dialog,
    ListPages,
    LoadError,
    OnlineRequests,
    ReceptionActions,
    RouterLink,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './agenda.html',
  styleUrl: './agenda.css',
  encapsulation: ViewEncapsulation.None,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '(document:keydown)': 'onGlobalKeydown($event)',
  },
})
export class Agenda {
  protected readonly countLabel = countLabel;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly skeletonRows = [1, 2, 3, 4, 5, 6];
  protected readonly dateLabel = dateLabel;
  protected readonly localDate = localDate;
  protected readonly timeLabel = timeLabel;

  private readonly store = inject(AgendaStore);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly injector = inject(Injector);
  protected readonly session = inject(Session);

  // Store state projections for template bindings
  protected readonly date = this.store.date;
  protected readonly mode = this.store.mode;
  protected readonly narrow = this.store.narrow;
  protected readonly effectiveMode = this.store.effectiveMode;
  protected readonly narrowGrid = this.store.narrowGrid;
  protected readonly layout = this.store.layout;
  protected readonly unconfirmedOnly = this.store.unconfirmedOnly;
  protected readonly openRequests = this.store.openRequests;
  protected readonly practitioner = this.store.practitioner;
  protected readonly search = this.store.search;
  protected readonly mobilePractitioner = this.store.mobilePractitioner;
  protected readonly activeMobilePractitioner = this.store.activeMobilePractitioner;
  protected readonly canReadBoard = this.store.canReadBoard;
  protected readonly canReadRequests = this.store.canReadRequests;
  protected readonly isLeader = this.store.isLeader;
  protected readonly appointments = this.store.appointments;
  protected readonly practitioners = this.store.practitioners;
  protected readonly loading = this.store.loading;
  protected readonly refreshing = this.store.refreshing;
  protected readonly error = this.store.error;
  protected readonly staleSince = this.store.staleSince;
  protected readonly weekAllHours = this.store.weekAllHours;
  protected readonly refresh = this.store.refresh;
  protected readonly pollTick = this.store.pollTick;
  protected readonly start = this.store.start;
  protected readonly days = this.store.days;
  protected readonly periodLabel = this.store.periodLabel;
  protected readonly filtered = this.store.filtered;
  protected readonly resources = this.store.resources;
  protected readonly matching = this.store.matching;
  protected readonly receptionList = this.store.receptionList;
  protected readonly receptionPages = this.store.receptionPages;
  protected readonly searchCount = this.store.searchCount;
  protected readonly now = this.store.now;
  protected readonly todayDate = this.store.todayDate;
  protected readonly dayLoad = this.store.dayLoad;
  protected readonly nowMarker = this.store.nowMarker;
  protected readonly resourceGrid = this.store.resourceGrid;
  protected readonly bookableResources = this.store.bookableResources;
  protected readonly weekHourBounds = this.store.weekHourBounds;
  protected readonly hours = this.store.hours;
  protected readonly rows = this.store.rows;

  // Component-owned UI, toolbar, modal, scroll & keyboard cursor state
  protected readonly compactToolbar = signal(false);
  protected readonly toolbarPanel = signal<ToolbarPanel | null>(null);
  protected readonly filtersOpen = signal(false);
  protected searchText = '';
  private searchTimer: ReturnType<typeof setTimeout> | undefined;
  protected readonly editorPractitioner = signal('');
  protected readonly editor = signal<string | null>(null);
  protected readonly detail = signal<string | null>(null);
  protected readonly preview = signal<Appointment | null>(null);
  protected readonly cancelledGroup = signal<Appointment[]>([]);
  /** Keyboard entry point of the day grid: one tab stop instead of one per 15 minutes and professional. */
  protected readonly slotCursor = signal<{
    day: string;
    practitioner: string;
    minute: number;
  } | null>(null);
  private readonly weekSlotCursor = signal<{ day: string; hour: number } | null>(null);

  private readonly searchTrigger = viewChild<ElementRef<HTMLButtonElement>>('searchTrigger');
  private readonly searchField = viewChild<ElementRef<HTMLInputElement>>('searchField');
  private readonly moreTrigger = viewChild<ElementRef<HTMLButtonElement>>('moreTrigger');
  private readonly morePanel = viewChild<ElementRef<HTMLElement>>('morePanel');
  private readonly onlineRequests = viewChild(OnlineRequests);
  private readonly bookingEditor = viewChild(BookingEditor);
  private readonly appointmentDetail = viewChild(AppointmentDetail);
  private readonly scroll = viewChild<ElementRef<HTMLElement>>('resourceScroll');
  private readonly weekScroll = viewChild<ElementRef<HTMLElement>>('weekScroll');
  private scrollKey = '';
  private lastScrollElement?: HTMLElement;

  protected readonly pendingOnlineCount = computed(
    () => this.onlineRequests()?.pendingCount() ?? 0,
  );
  protected readonly moreOptionsLabel = computed(() => {
    const count = this.pendingOnlineCount();
    if (!count) return null;
    return `Mais opções, ${countLabel(count, 'pedido online por responder', 'pedidos online por responder')}`;
  });
  protected readonly activeWeekSlot = computed(() => {
    const hours = this.hours();
    const minHour = hours[0] ?? 0;
    const maxHour = hours[hours.length - 1] ?? 23;
    const stored = this.weekSlotCursor();
    if (stored && this.days().includes(stored.day) && hours.includes(stored.hour)) return stored;
    const defaultHour = Math.min(
      maxHour,
      Math.max(minHour, Math.floor(this.store.defaultSlotMinute() / 60)),
    );
    return { day: this.date(), hour: defaultHour };
  });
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
      : this.store.defaultSlotMinute();
    return { practitioner, minute };
  });

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.store.connectUiHooks({
      isModalOpen: () =>
        Boolean(this.editor() || this.detail() || this.preview() || this.cancelledGroup().length),
      onBoardCleared: () => {
        this.preview.set(null);
        this.detail.set(null);
        this.cancelledGroup.set([]);
      },
    });
    effect(() => {
      this.date();
      this.effectiveMode();
      this.practitioner();
      this.session.user();
      this.cancelledGroup.set([]);
    });
    afterEveryRender(() => this.positionGrid());

    const screen = window.matchMedia?.('(width < 768px)');
    if (screen) {
      this.narrow.set(screen.matches);
      const update = (event: MediaQueryListEvent) => this.narrow.set(event.matches);
      screen.addEventListener('change', update);
      destroyRef.onDestroy(() => screen.removeEventListener('change', update));
    }
    const toolbarScreen = window.matchMedia?.('(width <= 640px)');
    if (toolbarScreen) {
      this.compactToolbar.set(toolbarScreen.matches);
      const update = (event: MediaQueryListEvent) => {
        this.compactToolbar.set(event.matches);
        const requestsOpen = this.morePanel()?.nativeElement.querySelector('dialog[open]');
        this.toolbarPanel.set(event.matches && requestsOpen ? 'more' : null);
      };
      toolbarScreen.addEventListener('change', update);
      destroyRef.onDestroy(() => toolbarScreen.removeEventListener('change', update));
    }

    // A link's date applies once; the reception may move away from it afterwards.
    let linkedDate: string | null = null;
    this.route.queryParamMap.pipe(takeUntilDestroyed(destroyRef)).subscribe((params) => {
      const unconfirmed = params.get('status') === 'unconfirmed';
      const linkedList = unconfirmed || params.get('view') === 'list';
      this.store.linkedList.set(linkedList);
      this.unconfirmedOnly.set(unconfirmed);
      this.openRequests.set(params.get('requests') === 'open');
      if (this.openRequests() && this.canReadRequests() && this.compactToolbar()) {
        this.toolbarPanel.set('more');
      }
      if (linkedList) this.mode.set('day');
      const date = params.get('date');
      if (date !== linkedDate) {
        linkedDate = date;
        if (date) this.setDate(date);
      }
    });
    destroyRef.onDestroy(() => {
      if (this.searchTimer) clearTimeout(this.searchTimer);
    });
  }

  private positionGrid(): void {
    const day = this.scroll()?.nativeElement;
    const week = this.weekScroll()?.nativeElement;
    const element = day ?? week;
    const key = [this.date(), this.practitioner(), this.search(), this.weekAllHours()].join('|');
    if (
      !element ||
      this.loading() ||
      (element === this.lastScrollElement && key === this.scrollKey)
    )
      return;
    this.lastScrollElement = element;
    this.scrollKey = key;

    const first = this.search().trim() ? this.matching()[0] : undefined;
    const minute = first ? this.store.localMinute(first.startsAt) : this.store.defaultSlotMinute();
    if (week) {
      this.scrollWeekGridToMinute(week, minute);
    } else {
      this.scrollDayGridToTarget(element, minute, first);
    }
  }

  private scrollWeekGridToMinute(week: HTMLElement, minute: number): void {
    const { first: start, last: end } = this.weekHourBounds();
    const hour = Math.min(end, Math.max(start, Math.floor(minute / 60)));
    const row = week.querySelector<HTMLElement>(`[data-week-hour="${hour}"]`);
    const header = week.querySelector<HTMLElement>('.week-heading');
    week.scrollTop = Math.max(0, (row?.offsetTop ?? 0) - (header?.offsetHeight ?? 0));
  }

  private scrollDayGridToTarget(grid: HTMLElement, minute: number, match?: Appointment): void {
    // Keep the offset in the same units as the quarter-hour rows.
    const rootSize =
      Number.parseFloat(getComputedStyle(grid.ownerDocument.documentElement).fontSize) || 16;
    const firstQuarter = match ? Math.floor(minute / 15) : Math.floor(minute / 60) * 4;
    grid.scrollTop = firstQuarter * QUARTER_ROW_REM * rootSize;
    if (!match) return;
    const index = this.resourceGrid().resources.findIndex(
      (person) => person.id === match.practitionerId,
    );
    const width = grid.querySelector<HTMLElement>('.resource-heading')?.offsetWidth ?? 0;
    grid.scrollLeft = Math.max(0, index * width);
  }

  protected minuteLabel(minute: number): string {
    return this.store.minuteLabel(minute);
  }

  protected openDatePicker(input: HTMLInputElement): void {
    if (typeof input.showPicker === 'function') {
      try {
        input.showPicker();
        return;
      } catch {
        // Embedded browsers can block the picker. The focused date field stays editable.
      }
    }
    input.focus();
  }

  protected appointmentTime(appointment: Appointment): string {
    const zone = this.session.timeZone();
    return `${timeLabel(appointment.startsAt, zone)}–${timeLabel(appointment.endsAt, zone)}`;
  }

  protected weekAppointmentTitle(appointment: Appointment): string {
    return [
      this.appointmentTime(appointment),
      appointment.patientName,
      appointment.serviceName,
      appointment.practitionerName,
      this.statusLabels[appointment.status],
    ].join(' · ');
  }

  /** The grid re-evaluates every slot binding per keystroke: commit the query after a pause. */
  protected onSearchInput(event: Event): void {
    const value = (event.target as HTMLInputElement).value;
    this.searchText = value;
    if (this.searchTimer) clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => {
      this.mobilePractitioner.set('');
      this.search.set(value);
    }, 250);
  }

  protected toggleToolbarPanel(panel: ToolbarPanel): void {
    if (this.toolbarPanel() === panel) {
      this.closeToolbarPanel();
      return;
    }
    this.toolbarPanel.set(panel);
    afterNextRender(
      () => {
        const content = panel === 'search' ? this.searchField() : this.morePanel();
        content?.nativeElement.focus({ preventScroll: true });
      },
      { injector: this.injector },
    );
  }

  protected closeToolbarPanel(event?: Event): void {
    if ((event?.target as HTMLElement | null)?.closest('dialog')) return;
    const panel = this.toolbarPanel();
    if (panel === null) return;
    event?.preventDefault();
    this.toolbarPanel.set(null);
    const trigger = panel === 'search' ? this.searchTrigger() : this.moreTrigger();
    trigger?.nativeElement.focus();
  }

  protected chooseToolbarLayout(layout: AgendaLayout): void {
    this.setLayout(layout);
    if (this.compactToolbar()) this.closeToolbarPanel();
  }

  protected matches(appointment: Appointment): boolean {
    return this.store.matches(appointment);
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
      .replace(/\([^()\r\n\u2028\u2029]*\)/g, '')
      .split(/\s+/)
      .filter((w) => /^\p{L}/u.test(w) && !/^(dr|dra|de|da|do|dos|das|e)\.?$/i.test(w));
    return (
      (words[0]?.[0] ?? '?') + (words.length > 1 ? words[words.length - 1][0] : '')
    ).toUpperCase();
  }

  protected canManageResource(id: string): boolean {
    return this.store.canManageResource(id);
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
    const target = this.nextSlotTarget(event.key, bookable, index, base);
    if (!target) return;
    event.preventDefault();
    this.rememberSlot(target.practitioner, target.minute);
    this.scroll()
      ?.nativeElement.querySelector<HTMLElement>(
        `[data-slot="${target.practitioner}:${target.minute}"]`,
      )
      ?.focus();
  }

  private nextSlotTarget(
    key: string,
    bookable: readonly { id: string }[],
    index: number,
    baseMinute: number,
  ): { practitioner: string; minute: number } | null {
    const practitioner = bookable[index].id;
    switch (key) {
      case 'ArrowDown':
        return { practitioner, minute: Math.min(1425, baseMinute + 15) };
      case 'ArrowUp':
        return { practitioner, minute: Math.max(0, baseMinute - 15) };
      case 'ArrowLeft':
        return { practitioner: bookable[Math.max(0, index - 1)].id, minute: baseMinute };
      case 'ArrowRight':
        return {
          practitioner: bookable[Math.min(bookable.length - 1, index + 1)].id,
          minute: baseMinute,
        };
      case 'Home':
        return { practitioner, minute: 0 };
      case 'End':
        return { practitioner, minute: 1425 };
      default:
        return null;
    }
  }

  protected previousDayAppointments(day: string): Appointment[] {
    return this.store.previousDayAppointments(day);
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

  protected setLayout(layout: AgendaLayout): void {
    this.store.setLayout(layout);
    this.clearLinkParams(['status', 'view', 'requests', 'date']);
  }

  /** «Ver todas»: keep the list open for this visit without saving it as the preferred layout. */
  protected showAll(): void {
    this.store.showAll();
    this.clearLinkParams(['status', 'view', 'requests', 'date']);
  }

  protected requestsClosed(): void {
    this.clearLinkParams(['requests', 'date']);
  }

  /** Links from Today apply once: drop them so reload/back does not reapply them and the same link works again. */
  private clearLinkParams(names: string[]): void {
    const current = this.route.snapshot.queryParamMap;
    if (!names.some((name) => current.has(name))) return;
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: Object.fromEntries(names.map((name) => [name, null])),
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }

  protected move(direction: number): void {
    this.store.move(direction);
  }

  protected setDate(value: string): void {
    this.store.setDate(value);
  }

  protected goToday(): void {
    this.store.goToday();
  }

  private readonly shortcutActions: Record<string, () => boolean> = {
    t: () => {
      this.goToday();
      return true;
    },
    n: () => {
      if (!this.session.can('Appointments.Manage')) return false;
      this.openNewBooking();
      return true;
    },
    d: () => {
      if (this.narrow()) return false;
      this.mode.set('day');
      return true;
    },
    w: () => {
      if (this.narrow()) return false;
      this.mode.set('week');
      return true;
    },
    g: () => {
      this.setLayout('grid');
      return true;
    },
    l: () => {
      this.setLayout('list');
      return true;
    },
    k: () => {
      this.move(-1);
      return true;
    },
    '[': () => {
      this.move(-1);
      return true;
    },
    j: () => {
      this.move(1);
      return true;
    },
    ']': () => {
      this.move(1);
      return true;
    },
    '/': () => {
      this.focusSearch();
      return true;
    },
  };

  /** Keyboard shortcuts (Google Calendar style) active only when no dialog or text input is focused. */
  protected onGlobalKeydown(event: KeyboardEvent): void {
    if (this.shouldIgnoreShortcut(event)) return;
    const action = this.shortcutActions[event.key.toLowerCase()];
    if (action?.()) event.preventDefault();
  }

  private shouldIgnoreShortcut(event: KeyboardEvent): boolean {
    return (
      event.defaultPrevented ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey ||
      Boolean(this.session.user()?.staffProfileRequired) ||
      this.isEditableTarget(event.target) ||
      this.hasOpenDialog()
    );
  }

  private focusSearch(): void {
    if (this.compactToolbar()) {
      if (this.toolbarPanel() !== 'search') {
        this.toggleToolbarPanel('search');
        return;
      }
    }
    this.searchField()?.nativeElement.focus();
  }

  private isEditableTarget(target: EventTarget | null): boolean {
    if (!(target instanceof HTMLElement)) return false;
    const tag = target.tagName;
    return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
  }

  private hasOpenDialog(): boolean {
    return (
      Boolean(this.editor() || this.detail() || this.preview() || this.cancelledGroup().length) ||
      (typeof document !== 'undefined' && Boolean(document.querySelector('dialog[open]')))
    );
  }

  protected openSlot(day: string, hour: number): void {
    this.openSlotMinute(day, hour * 60);
  }

  private activeDraft() {
    return [this.bookingEditor(), this.appointmentDetail()].find((editor) =>
      editor?.hasUnsavedChanges(),
    );
  }

  hasUnsavedChanges(): boolean {
    return !!this.activeDraft();
  }

  requestLeaveConfirmation() {
    return this.activeDraft()?.requestLeaveConfirmation() ?? of(true);
  }

  /** "Nova marcação" starts at the next quarter hour when the day is today, like the grid cursor. */
  protected openNewBooking(): void {
    const minute =
      this.date() === today(this.session.timeZone())
        ? Math.min(
            1425,
            Math.ceil(this.store.localMinute(new Date(this.now()).toISOString()) / 15) * 15,
          )
        : 9 * 60;
    this.openSlotMinute(this.date(), minute);
  }

  private openSlotMinute(day: string, minute: number): void {
    if (!this.session.can('Appointments.Manage')) return;
    this.editorPractitioner.set(
      this.session.ownAgendaOnly()
        ? (this.session.user()?.practitionerId ?? '')
        : this.narrowGrid()
          ? (this.activeMobilePractitioner() ?? '')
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
    this.store.retry();
  }

  protected reload(): void {
    this.store.reload();
  }
}
