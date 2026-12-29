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
import { HttpErrorResponse } from '@angular/common/http';
import { finalize, of, Subscription, take } from 'rxjs';
import { Session } from '../../core/auth';
import { OperationalSync } from '../../core/operational-sync';
import { ClinicApi } from '../../core/clinic-api';
import { localInput, timeLabel } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import {
  EquipmentBoard,
  EquipmentBoardItem,
  EquipmentBoardSession,
  EquipmentBoardStatus,
} from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { BookingEditor } from '../agenda/booking-editor';
import { countLabel } from '../../core/format';

type Tone = 'neutral' | 'success' | 'warning' | 'danger' | 'info';

const STATUS: Record<EquipmentBoardStatus, { label: string; tone: Tone }> = {
  Free: { label: 'Livre', tone: 'success' },
  InSession: { label: 'Em sessão', tone: 'info' },
  Cleaning: { label: 'Em limpeza', tone: 'warning' },
  Maintenance: { label: 'Em manutenção', tone: 'danger' },
  Inactive: { label: 'Inativa', tone: 'neutral' },
};

const REFRESH_MS = 60_000;

/**
 * Reception board of the clinic's machines. Statuses and times come from the server; the countdowns
 * only add the monotonic time elapsed since that reading, never the browser's civil clock.
 */
@Component({
  selector: 'gf-equipment-board',
  imports: [PageHeader, BookingEditor, ...UI_PRIMITIVES],
  templateUrl: './equipment-board.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EquipmentBoardPage {
  protected readonly countLabel = countLabel;
  private readonly api = inject(ClinicApi);
  private readonly operationalSync = inject(OperationalSync);
  private readonly zone = inject(NgZone);
  protected readonly session = inject(Session);
  protected readonly data = signal<EquipmentBoard | null>(null);
  protected readonly loading = signal(true);
  protected readonly refreshing = signal(false);
  protected readonly error = signal('');
  private readonly editorDraft = viewChild(BookingEditor);

  hasUnsavedChanges(): boolean {
    return this.editorDraft()?.hasUnsavedChanges() ?? false;
  }

  requestLeaveConfirmation() {
    return this.editorDraft()?.requestLeaveConfirmation() ?? of(true);
  }

  protected readonly selectedId = signal<string | null>(null);
  protected readonly editor = signal<{
    local: string;
    service: string;
    practitioner: string;
  } | null>(null);
  protected readonly now = signal(0);
  protected readonly skeletons = [1, 2, 3];
  private anchor = 0;
  private lastRequest = Number.NEGATIVE_INFINITY;
  private denied = false;
  private destroyed = false;
  private pendingReload = false;
  private request?: Subscription;
  private timer?: ReturnType<typeof setTimeout>;
  private establishment: string | null = null;

  protected readonly selected = computed(
    () => this.data()?.items.find((item) => item.id === this.selectedId()) ?? null,
  );
  protected readonly updatedAt = computed(() => {
    const data = this.data();
    return data ? timeLabel(data.nowUtc, data.timeZone) : '';
  });
  protected readonly canBook = computed(() => this.session.can('Appointments.Manage'));

  constructor() {
    effect(() => {
      const establishment = this.session.establishmentId();
      untracked(() => {
        // A different clinic must never show the previous clinic's machines.
        if (establishment === this.establishment && this.data()) return;
        this.establishment = establishment;
        this.request?.unsubscribe();
        this.refreshing.set(false);
        this.data.set(null);
        this.selectedId.set(null);
        this.editor.set(null);
        this.denied = false;
        this.load();
      });
    });
    effect(() => {
      const revision = this.operationalSync.equipmentRevision();
      untracked(() => {
        if (revision === 0 || !this.data()) return;
        this.requestReload();
      });
    });
    this.scheduleTick();
    document.addEventListener('visibilitychange', this.visibilityChanged);
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.clearTimer();
      this.request?.unsubscribe();
      document.removeEventListener('visibilitychange', this.visibilityChanged);
    });
  }

  protected load(): void {
    if (this.destroyed || this.refreshing() || document.visibilityState === 'hidden') return;
    const establishment = this.establishment;
    this.loading.set(!this.data());
    this.refreshing.set(true);
    this.lastRequest = performance.now();
    this.request = this.api
      .equipmentBoard()
      .pipe(
        take(1),
        finalize(() => {
          if (establishment !== this.establishment) return;
          this.loading.set(false);
          this.refreshing.set(false);
          if (this.pendingReload) {
            this.pendingReload = false;
            queueMicrotask(() => {
              if (!this.destroyed && !this.denied && establishment === this.establishment) {
                this.load();
              }
            });
          }
        }),
      )
      .subscribe({
        next: (board) => {
          if (establishment !== this.establishment) return;
          this.anchor = performance.now();
          this.now.set(Date.parse(board.nowUtc));
          this.data.set(board);
          this.error.set('');
          this.denied = false;
          this.scheduleTick();
        },
        error: (error: unknown) => {
          if (establishment !== this.establishment) return;
          // Lost access removes the board and disarms the poll timer; a transient
          // failure keeps the last snapshot and keeps polling.
          if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) {
            this.data.set(null);
            this.denied = true;
            this.clearTimer();
          }
          this.error.set(errorMessage(error));
        },
      });
  }

  private readonly visibilityChanged = () => {
    if (document.visibilityState === 'hidden') {
      this.clearTimer();
      return;
    }
    if (!this.denied) this.tick();
  };

  private clearTimer(): void {
    if (this.timer !== undefined) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }

  /** Wakes only at the next whole-minute countdown change or the refresh deadline, never at 1 Hz. */
  private scheduleTick(): void {
    this.clearTimer();
    if (this.destroyed || this.denied || document.visibilityState === 'hidden') return;
    const delay = this.nextTickDelay();
    this.zone.runOutsideAngular(() => {
      this.timer = setTimeout(() => {
        this.timer = undefined;
        this.zone.run(() => this.tick());
      }, delay);
    });
  }

  private nextTickDelay(): number {
    const now = this.now();
    let next = REFRESH_MS;
    for (const item of this.data()?.items ?? []) {
      const instant =
        item.status === 'InSession'
          ? item.currentEndsAtUtc
          : item.status === 'Cleaning'
            ? item.busyUntilUtc
            : null;
      if (!instant) continue;
      const remaining = Date.parse(instant) - now;
      if (remaining <= 0) continue;
      // The displayed minutes drop each time the remaining time crosses a whole minute.
      next = Math.min(next, remaining % 60_000 || 60_000);
    }
    const msUntilRefresh = Math.max(0, REFRESH_MS - (performance.now() - this.lastRequest));
    return Math.min(Math.max(Math.min(next, msUntilRefresh), 1_000), 2_147_483_647);
  }

  private tick(): void {
    if (this.destroyed || this.denied || document.visibilityState === 'hidden') return;
    const data = this.data();
    if (data) this.now.set(Date.parse(data.nowUtc) + Math.max(0, performance.now() - this.anchor));
    if (!this.denied && !this.refreshing() && performance.now() - this.lastRequest >= REFRESH_MS)
      this.load();
    this.scheduleTick();
  }

  protected status(item: EquipmentBoardItem) {
    return STATUS[item.status];
  }

  protected time(instant: string): string {
    return timeLabel(instant, this.data()?.timeZone ?? this.session.timeZone());
  }

  /** Whole minutes left until the instant, never below zero; the server status is not re-derived. */
  protected minutesUntil(instant: string | null): number {
    if (!instant) return 0;
    return Math.max(0, Math.ceil((Date.parse(instant) - this.now()) / 60_000));
  }

  protected countdown(item: EquipmentBoardItem): string {
    if (item.status === 'InSession' && item.currentEndsAtUtc) {
      const left = this.minutesUntil(item.currentEndsAtUtc);
      return left > 0 ? `Termina dentro de ${left} min` : 'A terminar';
    }
    if (item.status === 'Cleaning' && item.busyUntilUtc) {
      const left = this.minutesUntil(item.busyUntilUtc);
      return left > 0 ? `Limpeza: livre dentro de ${left} min` : 'Limpeza a terminar';
    }
    return '';
  }

  /** Avoids repeating the duration when the service name already includes it (e.g. «Solário 20 min»). */
  protected nextFreeServiceLabel(item: EquipmentBoardItem): string {
    const name = item.nextFreeServiceName?.trim();
    if (!name) return '';
    const minutes = item.nextFreeDurationMinutes;
    if (!minutes || minutes <= 0) return name;
    const alreadyMentionsDuration = new RegExp(`\\b${minutes}\\s*(?:min|minutos?)\\b`, 'i').test(
      name,
    );
    return alreadyMentionsDuration ? name : `${name} (${minutes} min)`;
  }

  /** «10:00–10:20 · Ana Silva · Solário 20 min · +5 min limpeza»; a colleague's session the
   * employee may not identify collapses to a single «Ocupada» next to its times. */
  protected sessionLine(session: EquipmentBoardSession): string {
    const cleanup = Math.round(
      (Date.parse(session.busyUntilUtc) - Date.parse(session.endsAtUtc)) / 60_000,
    );
    const details =
      session.patientName == null && session.serviceName == null
        ? ['Ocupada']
        : [
            session.patientName ?? 'Cliente de outro profissional',
            session.serviceName ?? 'Ocupada',
          ];
    return [
      `${this.time(session.startsAtUtc)}–${this.time(session.endsAtUtc)}`,
      ...details,
      ...(cleanup > 0 ? [`+${cleanup} min limpeza`] : []),
    ].join(' · ');
  }

  protected select(item: EquipmentBoardItem): void {
    this.selectedId.set(this.selectedId() === item.id ? null : item.id);
  }

  protected bookNow(item: EquipmentBoardItem): void {
    const data = this.data();
    if (!data || !item.nextFreeStartsAtUtc || !item.nextFreeServiceId) return;
    this.editor.set({
      local: localInput(item.nextFreeStartsAtUtc, data.timeZone),
      service: item.nextFreeServiceId,
      practitioner: item.nextFreePractitionerId ?? '',
    });
  }

  private requestReload(): void {
    this.lastRequest = Number.NEGATIVE_INFINITY;
    if (this.refreshing()) this.pendingReload = true;
    else this.load();
  }

  protected saved(): void {
    this.editor.set(null);
    this.operationalSync.notifyAppointmentsChanged();
    this.requestReload();
  }
}
