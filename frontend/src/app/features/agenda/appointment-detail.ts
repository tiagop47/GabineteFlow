import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Location } from '@angular/common';
import { WhatsappContact } from '../../shared/whatsapp-contact';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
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
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, interval, of } from 'rxjs';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { ToastService } from '../../shared/ui/toast';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import {
  AppointmentDetails,
  AppointmentNotice,
  CashMovement,
  CreateCashMovement,
  PaymentMethod,
  PAYMENT_METHOD_OPTIONS,
  Practitioner,
} from '../../core/models';
import { errorMessage } from '../../core/errors';
import { dateLabel, dateTimeLabel, localDate, localInput, timeLabel } from '../../core/clinic-time';
import { euros } from '../../core/format';
import { Dialog } from '../../shared/dialog';
import { StatusBadge } from '../../shared/status-badge';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { OwnClinicalRecords } from './own-clinical-records';
import { AppointmentPreIntake } from './appointment-pre-intake';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Icon } from '../../shared/icon';
import { buildWhatsAppConfirmationUrl } from './whatsapp-link';
import { focusFirstInvalidField, resolveAppointmentStart } from './appointment-form-validation';
import { formatAppointmentNotice, resolveNoticeContactLinks } from './appointment-notice';

type Action = 'confirm' | 'complete' | 'cancel' | 'no-show';

const actionAnnouncements: Record<Action, string> = {
  confirm: 'Presença confirmada.',
  complete: 'Marcação concluída.',
  cancel: 'Marcação cancelada.',
  'no-show': 'Falta registada.',
};

const attendanceAnnouncements = {
  Expected: 'Chegada anulada.',
  Arrived: 'Chegada registada.',
  InService: 'Atendimento iniciado.',
};

interface PatientSessionPackView {
  id: string;
  name: string;
  serviceId: string | null;
  serviceName?: string | null;
  grantedSessions: number;
  consumedSessions: number;
  remainingSessions: number;
  status: 'Active' | 'Exhausted' | 'Expired' | 'Voided';
  purchasedAtUtc: string;
  expiresAtUtc: string | null;
  lowBalance: boolean;
  version: number;
}

interface SettleWithPackResponse {
  appointmentId: string;
  packId: string;
  packName: string;
  remainingSessions: number;
  grantedSessions: number;
  consumedSessions: number;
}

/**
 * A rejected first write can be replaced. A refusal on replay cannot, by itself,
 * resolve an earlier attempt with an uncertain outcome.
 */
function definitivePaymentRejection(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status >= 400 &&
    error.status < 500 &&
    ![408, 412, 429].includes(error.status)
  );
}

function isEligibleForWhatsAppConfirmation(
  appointment: AppointmentDetails['appointment'],
): boolean {
  if (appointment.pendingApproval) return false;
  if (['Cancelled', 'Completed', 'NoShow'].includes(appointment.status)) return false;
  if (appointment.attendance === 'Arrived' || appointment.attendance === 'InService') return false;
  const now = Date.now();
  return (
    Date.parse(appointment.endsAt ?? appointment.startsAt) > now &&
    Date.parse(appointment.startsAt) > now
  );
}

@Component({
  selector: 'gf-appointment-detail',
  imports: [
    Dialog,
    StatusBadge,
    ReactiveFormsModule,
    ThermalTicket,
    OwnClinicalRecords,
    AppointmentPreIntake,
    WhatsappContact,
    Icon,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './appointment-detail.html',
  styleUrl: './appointment-detail.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '(document:click)': 'dismissMoreActions($event)',
    '(keydown.escape)': 'escapeMoreActions($event)',
  },
})
export class AppointmentDetail {
  readonly id = input.required<string>();
  readonly closed = output<void>();
  readonly changed = output<void>();
  private readonly api = inject(ClinicApi);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly validationForm = viewChild<ElementRef<HTMLFormElement>>('validationForm');
  private readonly confirmationBack = viewChild<ElementRef<HTMLButtonElement>>('confirmationBack');
  private readonly errorMessageElement = viewChild<ElementRef<HTMLElement>>('errorMessageElement');
  private readonly detailHeading = viewChild<ElementRef<HTMLHeadingElement>>('detailHeading');
  protected readonly announcement = signal('');
  protected readonly session = inject(Session);
  protected readonly data = signal<AppointmentDetails | null>(null);
  protected readonly patientHref = computed(() => {
    const patientId = this.data()?.appointment.patientId;
    return patientId
      ? this.location.prepareExternalUrl(
          this.router.serializeUrl(this.router.createUrlTree(['/pacientes', patientId])),
        )
      : null;
  });
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal<AppointmentNotice | null>(null);
  protected readonly noticeText = computed(() => {
    const current = this.notice();
    return current ? formatAppointmentNotice(current) : '';
  });
  protected readonly noticeLinks = computed(() => {
    const details = this.data();
    return resolveNoticeContactLinks(details?.contact, details?.appointment.patientPhone);
  });
  protected readonly practitioners = signal<Practitioner[]>([]);
  protected readonly practitionersLoading = signal(false);
  protected readonly practitionersError = signal('');
  private practitionersLoaded = false;
  private practitionersRequest = 0;
  protected readonly canChoosePractitioner = computed(() => !this.session.ownAgendaOnly());
  protected readonly practitionerOptions = computed(() => {
    const current = this.data()?.appointment;
    const active = this.practitioners().filter((item) => item.active);
    if (!current || active.some((item) => item.id === current.practitionerId)) return active;
    return [
      { id: current.practitionerId, name: current.practitionerName, active: true },
      ...active,
    ];
  });
  protected readonly rescheduleConflict = signal<'reload' | 'confirm' | null>(null);
  protected readonly refresh = signal(0);
  private readonly now = signal(Date.now());
  protected readonly rescheduling = signal(false);
  protected readonly confirming = signal<Action | null>(null);
  protected readonly paying = signal(false);
  protected readonly moreOpen = signal(false);
  private readonly moreTrigger = viewChild<ElementRef<HTMLButtonElement>>('moreTrigger');
  private readonly moreActions = viewChild<ElementRef<HTMLElement>>('moreActions');

  protected toggleMoreActions(): void {
    this.moreOpen.update((open) => !open);
    if (!this.moreOpen()) return;
    afterNextRender(
      () => {
        if (this.moreOpen())
          this.moreActions()?.nativeElement.querySelector<HTMLElement>('button:enabled')?.focus();
      },
      { injector: this.injector },
    );
  }

  protected dismissMoreActions(event: Event): void {
    if (!(event.target instanceof Element) || !event.target.closest('[data-appointment-more]'))
      this.moreOpen.set(false);
  }

  protected leaveMoreActions(event: FocusEvent): void {
    if (!(event.currentTarget as HTMLElement).contains(event.relatedTarget as Node | null))
      this.moreOpen.set(false);
  }

  protected escapeMoreActions(event: Event): void {
    if (!this.moreOpen()) return;
    event.preventDefault();
    event.stopPropagation();
    this.moreOpen.set(false);
    this.moreTrigger()?.nativeElement.focus();
  }
  protected readonly confirmDiscard = signal(false);
  private readonly departure = new DraftDeparture();
  private readonly toast = inject(ToastService);
  private patientAfterDiscard: string | null = null;
  /** The payment attempt in flight: one idempotency key per attempt, kept for retries. */
  private readonly paymentAttempt = signal<{ key: string; body: CreateCashMovement } | null>(null);
  protected readonly hasUncertainPayment = computed(() => this.paymentAttempt() !== null);
  protected readonly paymentTicket = signal<{
    patientName: string;
    serviceName: string;
    amount: number;
    paymentMethod: PaymentMethod;
    notes: string;
    date: string;
    operator: string;
  } | null>(null);
  protected readonly paymentMethodOptions = PAYMENT_METHOD_OPTIONS;
  protected readonly euros = euros;
  protected readonly packs = signal<PatientSessionPackView[]>([]);
  protected readonly selectedPackId = signal('');
  protected readonly settlePackResult = signal<SettleWithPackResponse | null>(null);
  private settlePackAttempt: { key: string; packId: string } | null = null;
  private lastAppointmentId = '';
  private readonly packRefresh = signal(0);
  private readonly acceptedPackReadFailure = signal(false);
  protected readonly packStatus = signal<'idle' | 'loading' | 'loaded' | 'failed' | 'noAccess'>(
    'idle',
  );
  protected readonly whatsappConfirmationUrl = computed<string | null>(() => {
    this.now();
    const details = this.data();
    const appointment = details?.appointment;
    const phone = details?.contact?.phone ?? appointment?.patientPhone;
    if (!appointment || !phone || !isEligibleForWhatsAppConfirmation(appointment)) return null;
    return buildWhatsAppConfirmationUrl({
      phone,
      patientName: appointment.patientName,
      startsAt: appointment.startsAt,
      timeZone: this.session.timeZone(),
      clinicName: this.session.user()?.clinicName ?? null,
      kind: 'appointment',
    });
  });
  protected readonly canViewClinicalPreIntake = computed(() => {
    if (this.session.isAdmin()) return true;
    const user = this.session.user();
    const roles = user?.roles ?? [];
    if (!roles.includes('Practitioner') || roles.includes('Reception')) return false;
    const appointment = this.data()?.appointment;
    if (!appointment) return false;
    return (
      appointment.practitionerId === user?.practitionerId &&
      !appointment.pendingApproval &&
      appointment.status !== 'Cancelled' &&
      appointment.clinicalAccessAuthorized === true
    );
  });
  protected readonly canSettleWithPack = computed(() => {
    const roles = this.session.user()?.roles ?? [];
    if (!roles.includes('Admin') && !roles.includes('Reception')) return false;
    if (roles.includes('Practitioner')) return false;
    const a = this.data()?.appointment;
    if (!a) return false;
    return (
      !a.paymentRecorded &&
      !this.hasUncertainPayment() &&
      !a.pendingApproval &&
      (a.status === 'Scheduled' || a.status === 'Confirmed' || a.status === 'Completed') &&
      (a.expectedPrice ?? 0) > 0
    );
  });

  private readonly packPatientId = computed(() => {
    const appointment = this.data()?.appointment;
    return !this.loading() && this.canSettleWithPack() && appointment?.id === this.id()
      ? appointment.patientId
      : null;
  });

  protected readonly paymentBlockedByPack = computed(() => {
    if (this.hasUncertainPayment() || !this.canSettleWithPack()) return false;
    const status = this.packStatus();
    return (
      status === 'idle' ||
      status === 'loading' ||
      (status === 'failed' && !this.acceptedPackReadFailure())
    );
  });

  protected readonly eligiblePacks = computed(() => {
    const a = this.data()?.appointment;
    if (!a) return [];
    return this.packs().filter(
      (pack) =>
        pack.status === 'Active' &&
        pack.remainingSessions > 0 &&
        (!pack.serviceId || pack.serviceId === a.serviceId),
    );
  });

  protected readonly selectedEligiblePack = computed(() => {
    const eligible = this.eligiblePacks();
    if (eligible.length === 0) return null;
    return eligible.find((pack) => pack.id === this.selectedPackId()) ?? eligible[0];
  });

  protected readonly dateLabel = dateLabel;
  protected readonly localDate = localDate;
  protected readonly timeLabel = timeLabel;
  protected readonly actionNames: Record<Action, string> = {
    confirm: 'Confirmar presença',
    complete: 'Concluir marcação',
    cancel: 'Cancelar marcação',
    'no-show': 'Registar falta',
  };

  protected readonly form = inject(FormBuilder).nonNullable.group({
    startsAt: ['', Validators.required],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
    practitionerId: [''],
  });
  protected readonly paymentForm = inject(FormBuilder).nonNullable.group({
    amount: [0, [Validators.required, Validators.min(0.01)]],
    method: ['Cash' as PaymentMethod, Validators.required],
    notes: [''],
  });
  protected readonly xdLabels: Record<string, string> = {
    NotLinked: 'Cliente ainda sem ligação ao XD.',
    Available: 'Cliente XD verificado.',
    Inactive: 'O cliente está inativo no XD.',
    Missing: 'Cliente não encontrado no XD.',
    Unavailable: 'XD indisponível. A marcação continua acessível.',
    NotConfigured: 'A ligação XD ainda não foi configurada.',
    ConnectionMismatch: 'A ligação XD precisa de revisão.',
    IdentityMismatch: 'A identificação XD precisa de revisão.',
  };
  constructor() {
    const destroyRef = inject(DestroyRef);
    const tick = () => {
      if (typeof document !== 'undefined' && document.hidden) return;
      this.now.set(Date.now());
    };
    interval(15000).pipe(takeUntilDestroyed(destroyRef)).subscribe(tick);
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', tick);
      destroyRef.onDestroy(() => document.removeEventListener('visibilitychange', tick));
    }
    effect((onCleanup) => {
      const id = this.id();
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      const conflict = this.lastAppointmentId === id ? untracked(this.rescheduleConflict) : null;
      this.rescheduleConflict.set(conflict ? 'reload' : null);
      this.confirming.set(null);
      this.packs.set([]);
      if (this.lastAppointmentId !== id) {
        this.selectedPackId.set('');
        this.paymentAttempt.set(null);
        this.paying.set(false);
        this.settlePackResult.set(null);
        this.settlePackAttempt = null;
        this.notice.set(null);
        this.lastAppointmentId = id;
      }
      const subscription = this.api.appointment(id).subscribe({
        next: (data) => {
          this.data.set(data);
          if (data.payment || data.appointment.paymentRecorded) {
            this.paymentAttempt.set(null);
            this.paying.set(false);
          } else if (
            data.appointment.status === 'Cancelled' &&
            untracked(this.hasUncertainPayment)
          ) {
            this.closeCancelledPayment();
          }
          if (conflict) this.rescheduleConflict.set('confirm');
          else
            this.form.patchValue({
              startsAt: localInput(data.appointment.startsAt, this.session.timeZone()),
              durationMinutes: Math.round(
                (Date.parse(data.appointment.endsAt) - Date.parse(data.appointment.startsAt)) /
                  60000,
              ),
              practitionerId: data.appointment.practitionerId,
            });
          this.loading.set(false);
        },
        error: (error) => {
          this.data.set(null);
          this.showError(errorMessage(error));
          this.loading.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
    effect((onCleanup) => {
      this.id();
      const patientId = this.packPatientId();
      this.refresh();
      this.packRefresh();
      this.packs.set([]);
      this.acceptedPackReadFailure.set(false);
      if (!patientId) {
        this.packStatus.set('idle');
        return;
      }
      this.packStatus.set('loading');
      const sub = this.http
        .get<PatientSessionPackView[]>(`/api/session-packs/patients/${patientId}`)
        .subscribe({
          next: (packs) => {
            this.packs.set(packs);
            const selected = untracked(this.selectedPackId);
            if (selected && !untracked(this.eligiblePacks).some((pack) => pack.id === selected)) {
              this.selectedPackId.set('');
            }
            this.packStatus.set('loaded');
          },
          error: (error) => {
            const noAccess =
              error instanceof HttpErrorResponse && [403, 404].includes(error.status);
            this.packStatus.set(noAccess ? 'noAccess' : 'failed');
          },
        });
      onCleanup(() => sub.unsubscribe());
    });
  }

  protected retryPacks(): void {
    if (this.packStatus() === 'failed') {
      this.packStatus.set('loading');
      this.packRefresh.update((value) => value + 1);
    }
  }

  protected chargeWithoutPack(): void {
    if (this.packStatus() !== 'failed' || this.busy() || !this.session.can('Finance.Read')) return;
    this.acceptedPackReadFailure.set(true);
    this.startPayment();
  }

  started(): boolean {
    return Date.parse(this.data()?.appointment.startsAt ?? '') < this.now();
  }
  endsEarly(): boolean {
    return this.started() && this.now() < Date.parse(this.data()?.appointment.endsAt ?? '');
  }
  reload(): void {
    this.refresh.update((value) => value + 1);
  }
  protected startConfirmation(action: Action): void {
    if (this.busy()) return;
    this.confirming.set(action);
    afterNextRender(() => this.confirmationBack()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }
  private showError(message: string): void {
    this.error.set(message);
    this.focusError();
  }
  private focusError(): void {
    if (this.destroyRef.destroyed) return;
    afterNextRender(() => this.errorMessageElement()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }
  protected startReschedule(): void {
    if (this.busy()) return;
    this.rescheduling.set(true);
    if (this.canChoosePractitioner() && !this.practitionersLoaded) {
      void this.loadPractitioners();
    }
  }

  protected retryPractitioners(): void {
    if (this.practitionersLoading()) return;
    void this.loadPractitioners();
  }

  private async loadPractitioners(): Promise<void> {
    if (!this.api.practitioners) return;
    const request = ++this.practitionersRequest;
    this.practitionersLoading.set(true);
    this.practitionersError.set('');
    try {
      const items = await firstValueFrom(this.api.practitioners());
      if (request !== this.practitionersRequest) return;
      this.practitioners.set(items);
      this.practitionersLoaded = true;
    } catch (error) {
      if (request === this.practitionersRequest) {
        this.practitionersError.set(errorMessage(error));
      }
    } finally {
      if (request === this.practitionersRequest) this.practitionersLoading.set(false);
    }
  }

  async recordAttendance(state: 'Expected' | 'Arrived' | 'InService'): Promise<void> {
    if (!this.session.can('Appointments.Manage') || this.busy() || !this.data()) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set(null);
    this.announcement.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.attendance(this.data()!.appointment, state),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.announceChange(attendanceAnnouncements[state]);
      this.changed.emit();
    } catch (error) {
      this.showError(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
  async action(action: Action): Promise<void> {
    if (!this.session.can('Appointments.Manage') || this.busy() || !this.data()) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set(null);
    this.announcement.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.transition(this.data()!.appointment, action),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      if (action === 'cancel') {
        this.settlePackResult.set(null);
        this.notice.set(appointment.notice ?? null);
      }
      this.confirming.set(null);
      this.announceChange(actionAnnouncements[action]);
      this.changed.emit();
    } catch (error) {
      this.showError(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  private announceChange(message: string): void {
    this.announcement.set(message);
    afterNextRender(() => this.detailHeading()?.nativeElement.focus(), { injector: this.injector });
  }
  async reschedule(confirmConflict = false): Promise<void> {
    const current = this.data()?.appointment;
    this.form.markAllAsTouched();
    if (!this.canSubmitReschedule(current, confirmConflict)) return;
    if (this.form.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    this.error.set('');
    this.notice.set(null);
    try {
      const start = resolveAppointmentStart(this.form.controls.startsAt, this.session.timeZone());
      if (!start) {
        focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
        return;
      }
      this.busy.set(true);
      const { durationMinutes, practitionerId } = this.form.getRawValue();
      const targetPractitioner =
        this.canChoosePractitioner() && practitionerId && practitionerId !== current.practitionerId
          ? practitionerId
          : undefined;
      const appointment = await firstValueFrom(
        targetPractitioner
          ? this.api.reschedule(current, start, durationMinutes, targetPractitioner)
          : this.api.reschedule(current, start, durationMinutes),
      );
      // The detail may have switched to another appointment while the request was in flight.
      if (this.id() !== current.id) {
        this.changed.emit();
        return;
      }
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.notice.set(appointment.notice ?? null);
      this.rescheduleConflict.set(null);
      this.rescheduling.set(false);
      this.announceChange('Marcação reagendada.');
      this.changed.emit();
    } catch (error) {
      this.handleRescheduleError(error, current.id);
    } finally {
      this.busy.set(false);
    }
  }

  private canSubmitReschedule(
    current: AppointmentDetails['appointment'] | undefined,
    confirmConflict: boolean,
  ): current is AppointmentDetails['appointment'] {
    if (!this.session.can('Appointments.Manage') || this.busy() || this.loading()) return false;
    const conflict = this.rescheduleConflict();
    if (conflict === 'reload' || (conflict === 'confirm' && !confirmConflict)) return false;
    if (current?.id !== this.id()) return false;
    return current.status === 'Scheduled' || current.status === 'Confirmed';
  }

  private handleRescheduleError(error: unknown, appointmentId: string): void {
    if (error instanceof HttpErrorResponse && error.status === 412 && appointmentId === this.id()) {
      this.rescheduleConflict.set('reload');
      this.reload();
      return;
    }
    this.showError(errorMessage(error));
  }

  startPayment(): void {
    if (!this.session.can('Finance.Read') || this.paymentBlockedByPack()) return;
    const appt = this.data()?.appointment;
    if (!appt || this.data()?.payment || appt.paymentRecorded || this.busy()) return;
    if (appt.expectedPrice === 0) {
      void this.settleFree();
      return;
    }
    if (!this.hasUncertainPayment()) {
      this.paymentForm.patchValue({
        amount: appt.expectedPrice ?? 0,
        method: 'Cash',
        notes: `Marcação: ${appt.serviceName}`,
      });
    }
    this.paying.set(true);
  }

  async settleFree(): Promise<void> {
    if (
      !this.session.can('Finance.Read') ||
      this.busy() ||
      this.hasUncertainPayment() ||
      !this.data()
    )
      return;
    const appt = this.data()?.appointment;
    if (!appt || this.data()?.payment || appt.paymentRecorded) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const appointment = await firstValueFrom(this.api.settleFreeAppointment(appt));
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.changed.emit();
    } catch (error) {
      this.showError(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  settleWithPack(): void {
    const appointment = this.data()?.appointment;
    const packId = this.selectedEligiblePack()?.id;
    if (!appointment || !packId || this.busy() || !this.canSettleWithPack()) return;
    if (!this.settlePackAttempt || this.settlePackAttempt.packId !== packId) {
      this.settlePackAttempt = { key: crypto.randomUUID(), packId };
    }
    const targetId = appointment.id;
    const attemptKey = this.settlePackAttempt.key;
    this.busy.set(true);
    this.error.set('');
    this.http
      .post<SettleWithPackResponse>(
        `/api/appointments/${targetId}/settle-pack`,
        { packId },
        { headers: { 'Idempotency-Key': attemptKey } },
      )
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (result) => {
          if (this.id() !== targetId) return;
          this.settlePackAttempt = null;
          this.settlePackResult.set(result);
          this.packs.set([]);
          this.selectedPackId.set('');
          this.busy.set(false);
          this.reload();
          this.changed.emit();
        },
        error: (err) => {
          if (this.id() !== targetId) return;
          if (err instanceof HttpErrorResponse && err.status === 409) {
            this.settlePackAttempt = null;
            this.showError('A marcação já está liquidada ou não pode ser liquidada com pack.');
          } else {
            this.showError(errorMessage(err));
          }
          this.busy.set(false);
        },
      });
  }

  async authorizeClinicalAccess(): Promise<void> {
    if (this.session.ownAgendaOnly() || this.busy() || !this.data()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.authorizeClinicalAccess(this.data()!.appointment),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.changed.emit();
    } catch (error) {
      this.showError(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  cancelPayment(): void {
    this.paying.set(false);
  }

  protected openPatient(event: MouseEvent, patientId: string): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    this.requestClose(patientId);
  }

  hasUnsavedChanges(): boolean {
    const rescheduleDraft = this.rescheduling() && this.form.dirty;
    const paymentDraft = this.hasUncertainPayment() || (this.paying() && this.paymentForm.dirty);
    return this.busy() || rescheduleDraft || paymentDraft;
  }

  requestLeaveConfirmation() {
    if (this.busy()) {
      this.toast.show('Aguarde o fim da gravação', { duration: 4000 });
      return of(false);
    }
    this.patientAfterDiscard = null;
    this.confirmDiscard.set(true);
    return this.departure.request(() => this.confirmDiscard.set(false));
  }

  protected requestClose(patientId: string | null = null): void {
    if (this.busy()) return;
    if (this.hasUnsavedChanges()) {
      this.patientAfterDiscard = patientId;
      this.confirmDiscard.set(true);
      return;
    }
    this.closeDetail(patientId);
  }

  protected dismissDiscard(): void {
    this.departure.answer(false);
    this.patientAfterDiscard = null;
    this.confirmDiscard.set(false);
  }

  protected discardAndClose(): void {
    if (this.busy()) return;
    if (this.departure.pending()) {
      this.confirmDiscard.set(false);
      this.departure.answer(true);
      return;
    }
    const patientId = this.patientAfterDiscard;
    this.dismissDiscard();
    this.closeDetail(patientId);
  }

  private closeDetail(patientId: string | null): void {
    this.closed.emit();
    if (patientId) void this.router.navigate(['/pacientes', patientId]);
  }

  async submitPayment(): Promise<void> {
    this.paymentForm.markAllAsTouched();
    if (!this.canSubmitPayment()) return;
    if (this.paymentForm.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    const appointment = this.data()!.appointment;
    const { attempt, isRetry } = this.resolvePaymentAttempt(appointment);
    this.paymentAttempt.set(attempt);
    this.error.set('');
    this.busy.set(true);
    try {
      const payment = await firstValueFrom(this.api.addCashMovement(attempt.body, attempt.key));
      if (this.id() !== appointment.id) {
        this.changed.emit();
        return;
      }
      this.applyPaymentSuccess(payment);
      await this.refreshAppointmentAfterPayment(appointment.id, payment);
    } catch (error) {
      await this.handlePaymentFailure(error, appointment.id, isRetry);
    } finally {
      this.busy.set(false);
    }
  }

  private canSubmitPayment(): boolean {
    const details = this.data();
    if (!details || !this.session.can('Finance.Read')) return false;
    if (this.paymentBlockedByPack() || this.busy()) return false;
    return !details.payment && !details.appointment.paymentRecorded;
  }

  private resolvePaymentAttempt(appointment: AppointmentDetails['appointment']): {
    attempt: { key: string; body: CreateCashMovement };
    isRetry: boolean;
  } {
    const previousAttempt = this.paymentAttempt();
    if (previousAttempt) return { attempt: previousAttempt, isRetry: true };
    const value = this.paymentForm.getRawValue();
    const body: CreateCashMovement = {
      type: 'Income',
      amount: value.amount,
      method: value.method,
      patientId: appointment.patientId,
      appointmentId: appointment.id,
      description: value.notes || `Marcação: ${appointment.serviceName}`,
    };
    return { attempt: { key: crypto.randomUUID(), body }, isRetry: false };
  }

  private applyPaymentSuccess(payment: CashMovement): void {
    this.paymentAttempt.set(null);
    this.data.update((data) =>
      data
        ? {
            ...data,
            appointment: { ...data.appointment, paymentRecorded: true },
            payment,
          }
        : data,
    );
    this.showPaymentTicket(payment);
    this.paying.set(false);
    this.changed.emit();
  }

  private async refreshAppointmentAfterPayment(
    appointmentId: string,
    payment: CashMovement,
  ): Promise<void> {
    // Cash payment increments the appointment version on the server; refresh quietly so
    // subsequent modal actions do not fail with a stale 412 while keeping the open receipt.
    try {
      const fresh = await firstValueFrom(this.api.appointment(appointmentId));
      if (this.id() !== appointmentId) return;
      this.data.set({
        ...fresh,
        appointment: { ...fresh.appointment, paymentRecorded: true },
        payment: fresh.payment
          ? { ...fresh.payment, notice: fresh.payment.notice ?? payment.notice }
          : payment,
      });
    } catch {
      // Keep the optimistic payment state and ticket if the follow-up read fails.
    }
  }

  private async handlePaymentFailure(
    error: unknown,
    appointmentId: string,
    isRetry: boolean,
  ): Promise<void> {
    if (this.id() !== appointmentId) return;
    const refused = definitivePaymentRejection(error);
    const rejected = refused && !isRetry;
    const conflict = rejected && error instanceof HttpErrorResponse && error.status === 409;
    if (rejected) this.paymentAttempt.set(null);
    if (conflict) this.paying.set(false);
    this.error.set(
      refused
        ? errorMessage(error)
        : 'O resultado do pagamento ficou por confirmar. Para verificar, use a mesma referência no registo de pagamento.',
    );
    await this.reconcilePaymentAfterFailure(appointmentId, conflict);
    if (this.error()) this.focusError();
  }

  private async reconcilePaymentAfterFailure(
    appointmentId: string,
    conflict: boolean,
  ): Promise<void> {
    // A lost response or a competing operator may already have committed the receipt.
    try {
      const data = await firstValueFrom(this.api.appointment(appointmentId));
      if (this.id() !== appointmentId) return;
      this.data.set(data);
      if (data.payment || data.appointment.paymentRecorded) {
        this.paymentAttempt.set(null);
        this.error.set('');
        this.paying.set(false);
      } else if (data.appointment.status === 'Cancelled' && this.hasUncertainPayment()) {
        this.closeCancelledPayment();
      }
    } catch {
      if (conflict && this.id() === appointmentId) this.data.set(null);
    }
  }

  private closeCancelledPayment(): void {
    this.paymentAttempt.set(null);
    this.paying.set(false);
    this.error.set('A marcação foi cancelada. Não existe um pagamento registado.');
  }
  closePaymentTicket(): void {
    this.paymentTicket.set(null);
    this.paying.set(false);
  }
  reprintPayment(): void {
    const payment = this.data()?.payment;
    if (this.session.can('Finance.Read') && payment) this.showPaymentTicket(payment);
  }
  private showPaymentTicket(payment: CashMovement): void {
    const appointment = this.data()!.appointment;
    this.paymentTicket.set({
      patientName: appointment.patientName,
      serviceName: appointment.serviceName,
      amount: payment.amount,
      paymentMethod: payment.method,
      notes: payment.description,
      date: dateTimeLabel(payment.createdAt, this.session.timeZone()),
      operator: this.session.operatorName(payment.createdBy),
    });
  }
}
