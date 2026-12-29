import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { forkJoin, firstValueFrom, Subscription } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { injectClinicOperation } from '../../core/clinic-operation';
import { dateTimeLabel, today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { countLabel, euros } from '../../core/format';
import {
  AppointmentSeriesPreview,
  Practitioner,
  ScheduleAppointmentSeries,
  Service,
} from '../../core/models';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { ToastService } from '../../shared/ui/toast';
import {
  SeriesCadence,
  SeriesSlotDraft,
  draftToIsoInstant,
  generateSeriesDrafts,
} from './pack-series-schedule';

export interface PackSeriesBookingPack {
  id: string;
  name: string;
  serviceId: string | null;
  serviceName: string | null;
  remainingSessions: number;
}

/**
 * «Marcar série»: books several sessions of a session pack in one go. Slots are wall-clock
 * drafts (date + time) converted to instants in the clinic zone, previewed for conflicts and
 * committed with a stable Idempotency-Key per payload.
 */
@Component({
  selector: 'gf-pack-series-booking-dialog',
  imports: [Dialog, FormsModule, Icon, ...UI_PRIMITIVES],
  templateUrl: './pack-series-booking-dialog.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PackSeriesBookingDialog {
  readonly open = input(false);
  readonly patientId = input.required<string>();
  readonly pack = input<PackSeriesBookingPack | null>(null);
  readonly closed = output<void>();
  readonly scheduled = output<number>();

  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly catalogOperation = injectClinicOperation();
  private readonly previewOperation = injectClinicOperation();
  private readonly submitOperation = injectClinicOperation();

  protected readonly services = signal<Service[]>([]);
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly optionsLoading = signal(false);
  protected readonly optionsError = signal('');
  protected readonly serviceId = signal('');
  protected readonly practitionerId = signal('');
  protected readonly sessionCount = signal(1);
  protected readonly startDate = signal('');
  protected readonly startTime = signal('10:00');
  protected readonly cadence = signal<SeriesCadence>('weekly');
  protected readonly slots = signal<SeriesSlotDraft[]>([]);
  protected readonly notes = signal('');
  protected readonly preview = signal<AppointmentSeriesPreview | null>(null);
  protected readonly previewLoading = signal(false);
  protected readonly previewError = signal('');
  protected readonly submitting = signal(false);
  protected readonly error = signal('');

  protected readonly maxSessions = computed(() =>
    Math.min(Math.max(this.pack()?.remainingSessions ?? 1, 1), 24),
  );
  protected readonly serviceLocked = computed(() => !!this.pack()?.serviceId);
  protected readonly serviceName = computed(
    () =>
      this.services().find((s) => s.id === this.serviceId())?.name ??
      this.pack()?.serviceName ??
      '',
  );
  protected readonly previewByIndex = computed(() => {
    const map = new Map<number, AppointmentSeriesPreview['slots'][number]>();
    for (const slot of this.preview()?.slots ?? []) map.set(slot.index, slot);
    return map;
  });
  protected readonly canConfirm = computed(
    () =>
      !!this.preview()?.canCommit &&
      !this.optionsLoading() &&
      !this.optionsError() &&
      this.slots().length > 0,
  );
  protected readonly euros = euros;
  protected readonly countLabel = countLabel;
  protected readonly dateTimeLabel = dateTimeLabel;
  protected readonly timeZone = computed(() => this.session.timeZone());

  private attempt: { fingerprint: string; key: string } | null = null;
  private catalogSub: Subscription | null = null;

  private readonly previewBody = computed(() => {
    if (!this.open()) return null;
    const serviceId = this.serviceId();
    const practitionerId = this.practitionerId();
    if (!serviceId || !practitionerId) return null;
    const startsAt = this.slots().map((draft) => draftToIsoInstant(draft, this.session.timeZone()));
    if (startsAt.length === 0 || startsAt.some((iso) => iso === null)) return null;
    return {
      patientId: this.patientId(),
      serviceId,
      practitionerId,
      startsAt: startsAt as string[],
    };
  });

  constructor() {
    effect((onCleanup) => {
      if (!this.open()) return;
      this.resetForOpen();
      this.loadCatalogs();
      onCleanup(() => this.catalogSub?.unsubscribe());
    });

    effect((onCleanup) => {
      const body = this.previewBody();
      if (!body) {
        this.previewOperation.invalidate();
        this.preview.set(null);
        this.previewError.set('');
        this.previewLoading.set(false);
        return;
      }
      const ticket = this.previewOperation.begin();
      this.previewLoading.set(true);
      this.previewError.set('');
      const sub = this.api.previewAppointmentSeries(body).subscribe({
        next: (result) => {
          if (!ticket.current()) return;
          this.preview.set(result);
          this.previewLoading.set(false);
        },
        error: (e) => {
          if (!ticket.current()) return;
          this.preview.set(null);
          this.previewError.set(errorMessage(e));
          this.previewLoading.set(false);
        },
      });
      onCleanup(() => sub.unsubscribe());
    });
  }

  private resetForOpen(): void {
    const remaining = this.pack()?.remainingSessions ?? 0;
    const count = Math.max(1, Math.min(remaining, 6));
    this.serviceId.set(this.pack()?.serviceId ?? '');
    this.practitionerId.set('');
    this.sessionCount.set(count);
    this.startDate.set(today(this.session.timeZone()));
    this.startTime.set('10:00');
    this.cadence.set('weekly');
    this.notes.set('');
    this.slots.set(generateSeriesDrafts(this.startDate(), this.startTime(), count, 'weekly'));
    this.preview.set(null);
    this.previewError.set('');
    this.error.set('');
    this.attempt = null;
  }

  private prefillPractitioner(): void {
    if (this.practitionerId()) return;
    const own = this.session.user()?.practitionerId;
    if (own && this.practitioners().some((p) => p.id === own)) this.practitionerId.set(own);
  }

  private loadCatalogs(): void {
    const ticket = this.catalogOperation.begin();
    this.catalogSub?.unsubscribe();
    this.optionsLoading.set(true);
    this.optionsError.set('');
    this.catalogSub = forkJoin({
      services: this.api.services(),
      practitioners: this.api.practitioners(),
    }).subscribe({
      next: ({ services, practitioners }) => {
        if (!ticket.current()) return;
        this.services.set(services.filter((s) => s.active));
        this.practitioners.set(practitioners.filter((p) => p.active));
        this.prefillPractitioner();
        this.optionsLoading.set(false);
      },
      error: (e) => {
        if (!ticket.current()) return;
        this.optionsError.set(errorMessage(e));
        this.optionsLoading.set(false);
      },
    });
  }

  protected retryCatalogs(): void {
    if (this.optionsLoading() || this.destroyRef.destroyed) return;
    this.loadCatalogs();
  }

  protected onSessionCountChange(value: number | string | null): void {
    const parsed = Number(value);
    this.sessionCount.set(
      Number.isFinite(parsed)
        ? Math.min(Math.max(Math.trunc(parsed), 1), this.maxSessions())
        : 1,
    );
  }

  protected regenerate(): void {
    try {
      this.slots.set(
        generateSeriesDrafts(
          this.startDate(),
          this.startTime(),
          this.sessionCount(),
          this.cadence(),
        ),
      );
    } catch {
      this.slots.set([]);
    }
  }

  protected updateSlot(index: number, field: 'date' | 'time', value: string): void {
    this.slots.update((list) =>
      list.map((slot, i) => {
        if (i !== index) return slot;
        return field === 'date' ? { ...slot, date: value } : { ...slot, time: value };
      }),
    );
  }

  protected removeSlot(index: number): void {
    if (this.slots().length <= 1) return;
    this.slots.update((list) => list.filter((_, i) => i !== index));
  }

  protected slotStatus(index: number) {
    return this.previewByIndex().get(index) ?? null;
  }

  protected slotLabel(index: number): string {
    return `Marcação ${index + 1}`;
  }

  async submit(): Promise<void> {
    const body = this.previewBody();
    const preview = this.preview();
    if (!body || !preview?.canCommit || this.submitting() || this.previewLoading()) return;
    this.error.set('');
    const fingerprint = JSON.stringify({
      patientId: body.patientId,
      serviceId: body.serviceId,
      practitionerId: body.practitionerId,
      startsAt: body.startsAt,
      administrativeNotes: this.notes().trim(),
    });
    const attempt =
      this.attempt?.fingerprint === fingerprint
        ? this.attempt
        : (this.attempt = { fingerprint, key: crypto.randomUUID() });
    const payload: ScheduleAppointmentSeries = {
      ...body,
      expectedPrice: preview.expectedPrice,
      administrativeNotes: this.notes().trim() || null,
    };
    this.submitting.set(true);
    const ticket = this.submitOperation.begin();
    try {
      const result = await firstValueFrom(
        this.api.scheduleAppointmentSeries(payload, attempt.key),
      );
      if (!ticket.current()) return;
      this.attempt = null;
      const count = result.appointments?.length ?? body.startsAt.length;
      this.toast.show(`${countLabel(count, 'marcação criada', 'marcações criadas')} na agenda.`, {
        tone: 'success',
      });
      this.scheduled.emit(count);
      this.closed.emit();
    } catch (e) {
      if (!ticket.current()) return;
      this.error.set(errorMessage(e));
    } finally {
      if (!this.destroyRef.destroyed) this.submitting.set(false);
    }
  }
}
