import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  NgZone,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { finalize, of, Subscription, take } from 'rxjs';
import { Session } from '../../core/auth';
import { OperationalSync } from '../../core/operational-sync';
import { ClinicApi } from '../../core/clinic-api';
import {
  addDays,
  dateLabel,
  dateTimeLabel,
  dayRange,
  localDate,
  numericDateLabel,
  timeLabel,
} from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { TodayAppointment, TodayAttention, TodayAttentionKind, TodayView } from '../../core/models';
import { Icon } from '../../shared/icon';
import { StatusBadge } from '../../shared/status-badge';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { AppointmentDetail } from '../agenda/appointment-detail';
import { FirstSteps } from './first-steps';
import { countLabel } from '../../core/format';

interface AttentionPresentation {
  title: string;
  action: string;
  icon: 'calendar' | 'message' | 'people' | 'wallet';
  route: string;
}

const ATTENTION: Record<TodayAttentionKind, AttentionPresentation> = {
  'online-requests': {
    title: 'Pedidos de marcação online',
    action: 'Rever pedidos',
    icon: 'calendar',
    route: '/agenda',
  },
  'appointments-to-confirm': {
    title: 'Marcações por confirmar',
    action: 'Confirmar na agenda',
    icon: 'calendar',
    route: '/agenda',
  },
  'communication-problems': {
    title: 'Mensagens por resolver',
    action: 'Abrir comunicações',
    icon: 'message',
    route: '/comunicacoes',
  },
  'xd-contacts': {
    title: 'Contactos por confirmar no XD',
    action: 'Rever contactos',
    icon: 'people',
    route: '/pacientes',
  },
  'cash-not-open': {
    title: 'Caixa por abrir',
    action: 'Abrir caixa',
    icon: 'wallet',
    route: '/caixa',
  },
};

// Minimum gap between day-roll retries: a server clock still behind local midnight must not be polled every second.
const DAY_ROLL_RETRY_MS = 5_000;
const REFRESH_MS = 60_000;
// Minimum delay for approaching or overdue deadlines.
const MIN_TICK_MS = 100;

/** Default screen: the clinic day, the next appointments and what needs a person now. */
@Component({
  selector: 'gf-today',
  imports: [
    RouterLink,
    Icon,
    StatusBadge,
    PageHeader,
    AppointmentDetail,
    FirstSteps,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './today.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Today {
  protected readonly countLabel = countLabel;
  private readonly api = inject(ClinicApi);
  private readonly operationalSync = inject(OperationalSync);
  private readonly zone = inject(NgZone);
  protected readonly session = inject(Session);
  private readonly editorDraft = viewChild(AppointmentDetail);

  hasUnsavedChanges(): boolean {
    return this.editorDraft()?.hasUnsavedChanges() ?? false;
  }

  requestLeaveConfirmation() {
    return this.editorDraft()?.requestLeaveConfirmation() ?? of(true);
  }

  protected readonly selectedAppointment = signal<string | null>(null);
  private readonly snapshot = signal<TodayView | null>(null);
  private owner: ReturnType<Session['user']> = null;
  private establishment: string | null = null;
  private request?: Subscription;
  private pendingReload = false;
  private timer?: ReturnType<typeof setTimeout>;
  private destroyed = false;
  private denied = false;
  private anchor = 0;
  private clockCarry = 0;
  private lastRequest = 0;
  private lastDayRoll = Number.NEGATIVE_INFINITY;
  private requestedDate = '';
  protected readonly now = signal(0);
  protected readonly refreshing = signal(false);
  protected readonly data = computed(() => (this.currentContext() ? this.snapshot() : null));
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly skeletons = [1, 2, 3, 4];
  protected readonly profileRequired = computed(
    () => this.session.user()?.staffProfileRequired === true,
  );
  protected readonly previousDay = computed(() => {
    const data = this.data();
    return !!data && localDate(new Date(this.now()).toISOString(), data.timeZone) !== data.date;
  });
  protected readonly updatedLabel = computed(() => {
    const data = this.data();
    if (!data) return '';
    const time = timeLabel(data.now, data.timeZone);
    if (!this.previousDay()) return `Atualizado às ${time}`;
    const day = numericDateLabel(localDate(data.now, data.timeZone));
    return `Atualizado em ${day} às ${time}`;
  });
  protected readonly summaryDate = computed(() => {
    const data = this.data();
    // The full date disambiguates the summary across a year boundary.
    return data ? `${this.dayLabel()} de ${data.date.slice(0, 4)}` : '';
  });
  protected readonly description = computed(() =>
    this.data() && !this.previousDay() ? this.dayLabel() : 'Marcações, avisos e tarefas do dia.',
  );
  protected readonly attendanceTotals = computed(() => {
    const appointments = this.data()?.agenda.appointments ?? [];
    return {
      cancelled: appointments.filter((appointment) => appointment.status === 'Cancelled').length,
      noShow: appointments.filter((appointment) => appointment.status === 'NoShow').length,
    };
  });
  protected readonly attention = computed(() => {
    const data = this.data();
    if (!data || this.previousDay()) return [];
    return data.attention.flatMap((item) => {
      if (!this.visible(item.kind)) return [];
      const presentation = ATTENTION[item.kind];
      return presentation
        ? [
            {
              ...item,
              ...presentation,
              detail: this.detail(item),
              queryParams: this.attentionParams(item.kind, data.date),
            },
          ]
        : [];
    });
  });
  protected readonly expiringPacks = computed(() => {
    const data = this.data();
    if (!data || this.previousDay()) return null;
    const packs = data.expiringPacks;
    return packs && packs.count > 0 ? packs : null;
  });
  protected readonly nextAppointments = computed(() => {
    const data = this.data();
    if (!data || this.previousDay()) return [];
    const now = this.now();
    return data.agenda.appointments
      .filter(
        (appointment) =>
          appointment.status !== 'Cancelled' &&
          appointment.status !== 'Completed' &&
          appointment.status !== 'NoShow' &&
          Date.parse(appointment.endsAt) > now,
      )
      .sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
      .slice(0, 5);
  });

  constructor() {
    effect((onCleanup) => {
      const user = this.session.user();
      const establishment = this.session.establishmentId();
      untracked(() => {
        this.request?.unsubscribe();
        this.stopTimer();
        this.owner = user;
        this.establishment = establishment;
        this.snapshot.set(null);
        this.selectedAppointment.set(null);
        this.error.set('');
        this.loading.set(false);
        this.refreshing.set(false);
        this.pendingReload = false;
        this.denied = false;
        this.clockCarry = 0;
        this.lastDayRoll = Number.NEGATIVE_INFINITY;
        this.requestedDate = '';
        if (this.currentContext() && !this.profileRequired()) this.load();
      });
      onCleanup(() => {
        this.request?.unsubscribe();
        this.stopTimer();
      });
    });
    document.addEventListener('visibilitychange', this.visibilityChanged);
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.stopTimer();
      this.request?.unsubscribe();
      document.removeEventListener('visibilitychange', this.visibilityChanged);
    });
  }

  protected closeAppointment(): void {
    this.selectedAppointment.set(null);
    this.tick();
  }

  protected reloadAfterAppointmentChange(): void {
    this.operationalSync.notifyAppointmentsChanged();
    if (this.refreshing()) this.pendingReload = true;
    else this.load();
  }

  protected load(): void {
    if (
      this.destroyed ||
      !this.currentContext() ||
      this.profileRequired() ||
      document.visibilityState === 'hidden' ||
      this.refreshing()
    )
      return;
    const user = this.owner;
    const establishment = this.establishment;
    const current = () =>
      !this.destroyed &&
      this.currentContext() &&
      this.owner === user &&
      this.establishment === establishment;
    this.denied = false;
    this.loading.set(!this.data());
    this.refreshing.set(true);
    this.lastRequest = performance.now();
    const data = this.data();
    if (data) {
      this.requestedDate = localDate(new Date(this.now()).toISOString(), data.timeZone);
      this.scheduleTick();
    }
    this.request = this.api
      .today()
      .pipe(
        take(1),
        finalize(() => {
          if (current()) {
            this.loading.set(false);
            this.refreshing.set(false);
            this.scheduleTick();
            if (this.pendingReload) {
              this.pendingReload = false;
              // Let the current subscription finish before replacing it.
              queueMicrotask(() => {
                if (current() && !this.denied) this.load();
              });
            }
          }
        }),
      )
      .subscribe({
        next: (day) => {
          if (!current()) return;
          const serverNow = Date.parse(day.now);
          if (!Number.isFinite(serverNow)) {
            this.error.set(errorMessage(new Error('Invalid server timestamp')));
            return;
          }
          // A late response must not move the estimated clock back (e.g. across midnight):
          // keep the lead it already had over the server timestamp.
          const data = this.data();
          const estimated = data
            ? Date.parse(data.now) + Math.max(0, performance.now() - this.anchor) + this.clockCarry
            : 0;
          this.anchor = performance.now();
          this.clockCarry = Math.max(0, estimated - serverNow);
          this.now.set(serverNow + this.clockCarry);
          this.snapshot.set(day);
          this.requestedDate = day.date;
          this.error.set('');
        },
        error: (error: unknown) => {
          if (!current()) return;
          if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) {
            this.snapshot.set(null);
            this.denied = true;
          }
          this.error.set(errorMessage(error));
        },
      });
  }

  private currentContext(): boolean {
    const user = this.session.user();
    const establishment = this.session.establishmentId();
    return (
      !!user &&
      user === this.owner &&
      establishment === this.establishment &&
      (!establishment || establishment === user.clinicId)
    );
  }

  private readonly visibilityChanged = () => {
    this.stopTimer();
    if (document.visibilityState !== 'hidden') {
      const data = this.data();
      if (data) this.now.set(this.estimatedNow(data));
      if (this.refreshing()) this.scheduleTick();
      else if (!this.denied) this.load();
    }
  };

  private stopTimer(): void {
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
  }

  /** Wakes only at the next change the screen can show or the refresh deadline, never at 1 Hz. */
  private scheduleTick(): void {
    this.stopTimer();
    if (
      this.destroyed ||
      !this.currentContext() ||
      this.profileRequired() ||
      document.visibilityState === 'hidden' ||
      (this.denied && !this.data())
    )
      return;
    const next = this.nextTickDelay();
    const delay = Number.isFinite(next)
      ? Math.min(Math.max(next, MIN_TICK_MS), 2_147_483_647)
      : REFRESH_MS;
    this.zone.runOutsideAngular(() => {
      this.timer = setTimeout(() => {
        this.timer = undefined;
        this.zone.run(() => this.tick());
      }, delay);
    });
  }

  private estimatedNow(data: TodayView): number {
    return Date.parse(data.now) + Math.max(0, performance.now() - this.anchor) + this.clockCarry;
  }

  private canAutoRefresh(): boolean {
    return !this.selectedAppointment() && !this.denied && !this.refreshing();
  }

  private nextTickDelay(): number {
    const canRefresh = this.canAutoRefresh();
    let next = canRefresh
      ? REFRESH_MS - (performance.now() - this.lastRequest)
      : Number.POSITIVE_INFINITY;
    const data = this.data();
    if (!data) return next;
    const estimated = this.estimatedNow(data);
    const zone = data.timeZone;
    for (const appointment of data.agenda.appointments) {
      for (const instant of [appointment.startsAt, appointment.endsAt]) {
        const delay = Date.parse(instant) - estimated;
        if (delay > 0) next = Math.min(next, delay);
      }
    }
    // «O dia mudou» and the dated summary flip at the next clinic-local midnight.
    const localToday = localDate(new Date(estimated).toISOString(), zone);
    next = Math.min(next, Date.parse(dayRange(addDays(localToday, 1), 1, zone).from) - estimated);
    if (canRefresh && localToday !== this.requestedDate) {
      const retryAt =
        this.lastDayRoll === Number.NEGATIVE_INFINITY
          ? performance.now() + 1_000
          : this.lastDayRoll + DAY_ROLL_RETRY_MS;
      next = Math.min(next, retryAt - performance.now());
    }
    return next;
  }

  private tick(): void {
    if (!this.currentContext() || this.profileRequired() || document.visibilityState === 'hidden')
      return;
    const data = this.data();
    if (data) this.now.set(this.estimatedNow(data));
    const date = data ? localDate(new Date(this.now()).toISOString(), data.timeZone) : '';
    const rolled = !!date && date !== this.requestedDate;
    if (
      this.canAutoRefresh() &&
      (performance.now() - this.lastRequest >= REFRESH_MS ||
        (rolled && performance.now() - this.lastDayRoll >= DAY_ROLL_RETRY_MS))
    ) {
      if (rolled) this.lastDayRoll = performance.now();
      this.load();
      return;
    }
    this.scheduleTick();
  }

  protected expiresLabel(instant: string): string {
    return dateTimeLabel(instant, this.data()?.timeZone ?? this.session.timeZone());
  }

  protected time(instant: string): string {
    return timeLabel(instant, this.data()?.timeZone ?? this.session.timeZone());
  }

  /** Same labels and tones as the Agenda; the time window alone only says the slot is under way. */
  protected attendanceBadge(
    appointment: TodayAppointment,
  ): { label: string; tone: 'info' | 'success' } | null {
    if (appointment.status !== 'Scheduled' && appointment.status !== 'Confirmed') return null;
    if (appointment.attendance === 'Arrived') return { label: 'Na receção · Chegou', tone: 'info' };
    if (appointment.attendance === 'InService') return { label: 'Em atendimento', tone: 'success' };
    return null;
  }

  protected isScheduledNow(appointment: TodayAppointment): boolean {
    const data = this.data();
    // Only appointments still expected; a finished, cancelled or missed one is not "in progress".
    if (!data || (appointment.status !== 'Scheduled' && appointment.status !== 'Confirmed'))
      return false;
    const now = this.now();
    return Date.parse(appointment.startsAt) <= now && Date.parse(appointment.endsAt) > now;
  }

  private visible(kind: TodayAttentionKind): boolean {
    switch (kind) {
      case 'online-requests':
        return this.session.can('Agenda.ReadTeam') && this.session.hasModule('OnlineBooking');
      case 'appointments-to-confirm':
        return this.session.canReadAgenda();
      case 'communication-problems':
        return (
          this.session.can('Communications.Manage') && this.session.hasModule('Communications')
        );
      case 'xd-contacts':
        return this.session.can('Patients.Manage');
      case 'cash-not-open':
        return this.session.can('Finance.Read');
      default:
        return false;
    }
  }

  private detail(item: TodayAttention): string {
    switch (item.kind) {
      case 'online-requests':
        return countLabel(item.count, 'pedido por aceitar', 'pedidos por aceitar');
      case 'appointments-to-confirm':
        return countLabel(item.count, 'marcação por confirmar', 'marcações por confirmar');
      case 'communication-problems':
        return countLabel(item.count, 'mensagem por resolver', 'mensagens por resolver');
      case 'xd-contacts':
        return countLabel(
          item.count,
          'contacto por confirmar no XD',
          'contactos por confirmar no XD',
        );
      case 'cash-not-open':
        return 'A caixa de hoje ainda não foi aberta';
    }
  }

  private attentionParams(kind: TodayAttentionKind, date: string) {
    switch (kind) {
      case 'appointments-to-confirm':
        return { date, view: 'list', status: 'unconfirmed' };
      case 'communication-problems':
        return { tab: 'logs' };
      case 'online-requests':
        return { requests: 'open' };
      default:
        return null;
    }
  }

  private dayLabel(): string {
    const data = this.data();
    if (!data) return '';
    const label = dateLabel(data.date);
    return label.charAt(0).toUpperCase() + label.slice(1);
  }
}
