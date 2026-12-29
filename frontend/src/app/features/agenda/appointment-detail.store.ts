import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, computed, inject, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, interval } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import {
  AppointmentDetails,
  AppointmentNotice,
  CashMovement,
  CreateCashMovement,
  PaymentMethod,
  Practitioner,
} from '../../core/models';
import { errorMessage } from '../../core/errors';
import { dateTimeLabel } from '../../core/clinic-time';
import { buildWhatsAppConfirmationUrl } from './whatsapp-link';
import { formatAppointmentNotice, resolveNoticeContactLinks } from './appointment-notice';
import {
  APPOINTMENT_ACTION_ANNOUNCEMENTS as actionAnnouncements,
  APPOINTMENT_ATTENDANCE_ANNOUNCEMENTS as attendanceAnnouncements,
  AppointmentAction as Action,
  AppointmentPacksApi,
  PatientSessionPackView,
  SettleWithPackResponse,
  isDefinitivePaymentRejection as definitivePaymentRejection,
  isEligibleForWhatsAppConfirmation,
} from './appointment-detail-helpers';

export interface PaymentTicketData {
  patientName: string;
  serviceName: string;
  amount: number;
  paymentMethod: PaymentMethod;
  notes: string;
  date: string;
  operator: string;
}

export interface AppointmentPaymentDraft {
  amount: number;
  method: PaymentMethod;
  notes: string;
}

/**
 * Local feature store for AppointmentDetail (scoped to the AppointmentDetail component).
 * Owns appointment loading, eligible packs, practitioners, transitions, and idempotent payment recovery.
 */
@Injectable()
export class AppointmentDetailStore {
  private readonly api = inject(ClinicApi);
  private readonly packsApi = inject(AppointmentPacksApi);
  private readonly session = inject(Session);
  private readonly destroyRef = inject(DestroyRef);

  readonly appointmentId = signal('');
  readonly data = signal<AppointmentDetails | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly notice = signal<AppointmentNotice | null>(null);
  readonly announcement = signal('');
  readonly practitioners = signal<Practitioner[]>([]);
  readonly practitionersLoading = signal(false);
  readonly practitionersError = signal('');
  readonly rescheduleConflict = signal<'reload' | 'confirm' | null>(null);
  readonly refresh = signal(0);
  readonly rescheduling = signal(false);
  readonly confirming = signal<Action | null>(null);
  readonly paying = signal(false);
  readonly paymentTicket = signal<PaymentTicketData | null>(null);
  readonly packs = signal<PatientSessionPackView[]>([]);
  readonly selectedPackId = signal('');
  readonly settlePackResult = signal<SettleWithPackResponse | null>(null);
  readonly packRefresh = signal(0);
  readonly acceptedPackReadFailure = signal(false);
  readonly packStatus = signal<'idle' | 'loading' | 'loaded' | 'failed' | 'noAccess'>('idle');

  /** The payment attempt in flight: one idempotency key per attempt, kept for retries. */
  private readonly paymentAttempt = signal<{ key: string; body: CreateCashMovement } | null>(null);
  private readonly now = signal(Date.now());
  private practitionersLoaded = false;
  private practitionersRequest = 0;
  private settlePackAttempt: { key: string; packId: string } | null = null;
  private lastAppointmentId = '';
  private loadGeneration = 0;
  private mutationSeq = 0;
  private destroyed = false;

  readonly hasUncertainPayment = computed(() => this.paymentAttempt() !== null);

  readonly noticeText = computed(() => {
    const current = this.notice();
    return current ? formatAppointmentNotice(current) : '';
  });

  readonly noticeLinks = computed(() => {
    const details = this.data();
    return resolveNoticeContactLinks(details?.contact, details?.appointment.patientPhone);
  });

  readonly canChoosePractitioner = computed(() => !this.session.ownAgendaOnly());

  readonly practitionerOptions = computed(() => {
    const current = this.data()?.appointment;
    const active = this.practitioners().filter((item) => item.active);
    if (!current || active.some((item) => item.id === current.practitionerId)) return active;
    return [
      { id: current.practitionerId, name: current.practitionerName, active: true },
      ...active,
    ];
  });

  readonly whatsappConfirmationUrl = computed<string | null>(() => {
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

  readonly canViewClinicalPreIntake = computed(() => {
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

  readonly canSettleWithPack = computed(() => {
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

  readonly packPatientId = computed(() => {
    const appointment = this.data()?.appointment;
    return !this.loading() && this.canSettleWithPack() && appointment?.id === this.appointmentId()
      ? appointment.patientId
      : null;
  });

  readonly paymentBlockedByPack = computed(() => {
    if (this.hasUncertainPayment() || !this.canSettleWithPack()) return false;
    const status = this.packStatus();
    return (
      status === 'idle' ||
      status === 'loading' ||
      (status === 'failed' && !this.acceptedPackReadFailure())
    );
  });

  readonly eligiblePacks = computed(() => {
    const a = this.data()?.appointment;
    if (!a) return [];
    return this.packs().filter(
      (pack) =>
        pack.status === 'Active' &&
        pack.remainingSessions > 0 &&
        (!pack.serviceId || pack.serviceId === a.serviceId),
    );
  });

  readonly selectedEligiblePack = computed(() => {
    const eligible = this.eligiblePacks();
    if (eligible.length === 0) return null;
    return eligible.find((pack) => pack.id === this.selectedPackId()) ?? eligible[0];
  });

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
    });
    const tick = () => {
      if (typeof document !== 'undefined' && document.hidden) return;
      this.now.set(Date.now());
    };
    interval(15000).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(tick);
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', tick);
      this.destroyRef.onDestroy(() => document.removeEventListener('visibilitychange', tick));
    }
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

  retryPacks(): void {
    if (this.packStatus() === 'failed') {
      this.packStatus.set('loading');
      this.packRefresh.update((value) => value + 1);
    }
  }

  loadAppointment(
    id: string,
    callbacks: {
      onLoaded: (data: AppointmentDetails, hadConflict: boolean) => void;
      onError: (message: string) => void;
    },
  ): () => void {
    this.appointmentId.set(id);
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
      this.paymentTicket.set(null);
      this.rescheduling.set(false);
      this.rescheduleConflict.set(null);
      this.confirming.set(null);
      this.busy.set(false);
      this.lastAppointmentId = id;
      this.loadGeneration += 1;
    }
    const subscription = this.api.appointment(id).subscribe({
      next: (data) => {
        this.data.set(data);
        if (data.payment || data.appointment.paymentRecorded) {
          this.paymentAttempt.set(null);
          this.paying.set(false);
        } else if (data.appointment.status === 'Cancelled' && untracked(this.hasUncertainPayment)) {
          this.closeCancelledPayment();
        }
        if (conflict) this.rescheduleConflict.set('confirm');
        callbacks.onLoaded(data, conflict !== null);
        this.loading.set(false);
      },
      error: (err) => {
        this.data.set(null);
        const message = errorMessage(err);
        this.error.set(message);
        callbacks.onError(message);
        this.loading.set(false);
      },
    });
    return () => subscription.unsubscribe();
  }

  loadPatientPacks(patientId: string | null): () => void {
    this.packs.set([]);
    this.acceptedPackReadFailure.set(false);
    if (!patientId) {
      this.packStatus.set('idle');
      return () => undefined;
    }
    this.packStatus.set('loading');
    const sub = this.packsApi.listPatientPacks(patientId).subscribe({
      next: (packs) => {
        this.packs.set(packs);
        const selected = untracked(this.selectedPackId);
        if (selected && !untracked(this.eligiblePacks).some((pack) => pack.id === selected)) {
          this.selectedPackId.set('');
        }
        this.packStatus.set('loaded');
      },
      error: (err) => {
        const noAccess = err instanceof HttpErrorResponse && [403, 404].includes(err.status);
        this.packStatus.set(noAccess ? 'noAccess' : 'failed');
      },
    });
    return () => sub.unsubscribe();
  }

  ensurePractitionersLoaded(): void {
    if (this.canChoosePractitioner() && !this.practitionersLoaded) {
      void this.loadPractitioners();
    }
  }

  retryPractitioners(): void {
    if (this.practitionersLoading()) return;
    void this.loadPractitioners();
  }

  private async loadPractitioners(): Promise<void> {
    if (!this.api.practitioners) return;
    const request = ++this.practitionersRequest;
    const epoch = this.session.contextEpoch();
    const isCurrent = () =>
      !this.destroyed &&
      request === this.practitionersRequest &&
      this.session.contextEpoch() === epoch;
    this.practitionersLoading.set(true);
    this.practitionersError.set('');
    try {
      const items = await firstValueFrom(this.api.practitioners());
      if (!isCurrent()) return;
      this.practitioners.set(items);
      this.practitionersLoaded = true;
    } catch (err) {
      if (isCurrent()) {
        this.practitionersError.set(errorMessage(err));
      }
    } finally {
      if (!this.destroyed && request === this.practitionersRequest) {
        this.practitionersLoading.set(false);
      }
    }
  }

  private isCurrentAppointment(targetId: string, generation: number, epoch: number): boolean {
    return (
      !this.destroyed &&
      this.appointmentId() === targetId &&
      this.loadGeneration === generation &&
      this.session.contextEpoch() === epoch
    );
  }

  private isBusyOrUnauthorized(permission: 'Appointments.Manage' | 'Finance.Read'): boolean {
    return !this.session.can(permission) || this.busy() || !this.data();
  }

  async recordAttendance(
    state: 'Expected' | 'Arrived' | 'InService',
    onAnnounce?: (message: string) => void,
  ): Promise<{ ok: boolean; error?: string }> {
    if (this.isBusyOrUnauthorized('Appointments.Manage')) return { ok: false };
    const targetId = this.data()!.appointment.id;
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.error.set('');
    this.notice.set(null);
    this.announcement.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.attendance(this.data()!.appointment, state),
      );
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: true };
      this.data.update((data) => (data ? { ...data, appointment } : data));
      onAnnounce?.(attendanceAnnouncements[state]);
      return { ok: true };
    } catch (err) {
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: false };
      const message = errorMessage(err);
      this.error.set(message);
      return { ok: false, error: message };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  async executeAction(
    action: Action,
    onAnnounce?: (message: string) => void,
  ): Promise<{ ok: boolean; error?: string }> {
    if (this.isBusyOrUnauthorized('Appointments.Manage')) return { ok: false };
    const targetId = this.data()!.appointment.id;
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.error.set('');
    this.notice.set(null);
    this.announcement.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.transition(this.data()!.appointment, action),
      );
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: true };
      this.data.update((data) => (data ? { ...data, appointment } : data));
      if (action === 'cancel') {
        this.settlePackResult.set(null);
        this.notice.set(appointment.notice ?? null);
      }
      this.confirming.set(null);
      onAnnounce?.(actionAnnouncements[action]);
      return { ok: true };
    } catch (err) {
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: false };
      const message = errorMessage(err);
      this.error.set(message);
      return { ok: false, error: message };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  canSubmitReschedule(
    current: AppointmentDetails['appointment'] | undefined,
    confirmConflict: boolean,
  ): current is AppointmentDetails['appointment'] {
    if (!this.session.can('Appointments.Manage') || this.busy() || this.loading()) return false;
    const conflict = this.rescheduleConflict();
    if (conflict === 'reload' || (conflict === 'confirm' && !confirmConflict)) return false;
    if (current?.id !== this.appointmentId()) return false;
    return current.status === 'Scheduled' || current.status === 'Confirmed';
  }

  async executeReschedule(
    current: AppointmentDetails['appointment'],
    start: string,
    durationMinutes: number,
    practitionerId: string,
    onAnnounce?: (message: string) => void,
  ): Promise<{ ok: boolean; changed: boolean; error?: string }> {
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.error.set('');
    this.notice.set(null);
    this.busy.set(true);
    try {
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
      if (!this.isCurrentAppointment(current.id, generation, epoch)) {
        return { ok: true, changed: true };
      }
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.notice.set(appointment.notice ?? null);
      this.rescheduleConflict.set(null);
      this.rescheduling.set(false);
      onAnnounce?.('Marcação reagendada.');
      return { ok: true, changed: true };
    } catch (err) {
      if (!this.isCurrentAppointment(current.id, generation, epoch)) {
        return { ok: false, changed: false };
      }
      if (err instanceof HttpErrorResponse && err.status === 412) {
        this.rescheduleConflict.set('reload');
        this.reload();
        return { ok: false, changed: false };
      }
      const message = errorMessage(err);
      this.error.set(message);
      return { ok: false, changed: false, error: message };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  async settleFree(): Promise<{ ok: boolean; error?: string }> {
    if (this.isBusyOrUnauthorized('Finance.Read') || this.hasUncertainPayment()) {
      return { ok: false };
    }
    const appt = this.data()?.appointment;
    if (!appt || this.data()?.payment || appt.paymentRecorded) return { ok: false };
    const targetId = appt.id;
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.error.set('');
    try {
      const appointment = await firstValueFrom(this.api.settleFreeAppointment(appt));
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: true };
      this.data.update((data) => (data ? { ...data, appointment } : data));
      return { ok: true };
    } catch (err) {
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: false };
      const message = errorMessage(err);
      this.error.set(message);
      return { ok: false, error: message };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  settleWithPack(callbacks: { onChanged: () => void; onError: (message: string) => void }): void {
    const appointment = this.data()?.appointment;
    const packId = this.selectedEligiblePack()?.id;
    if (!appointment || !packId || this.busy() || !this.canSettleWithPack()) return;
    if (!this.settlePackAttempt || this.settlePackAttempt.packId !== packId) {
      this.settlePackAttempt = { key: crypto.randomUUID(), packId };
    }
    const targetId = appointment.id;
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    const isCurrent = () =>
      !this.destroyed &&
      this.appointmentId() === targetId &&
      this.loadGeneration === generation &&
      this.session.contextEpoch() === epoch;
    const releaseBusy = () => {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    };
    const attemptKey = this.settlePackAttempt.key;
    this.busy.set(true);
    this.error.set('');
    this.packsApi
      .settleAppointmentWithPack(targetId, packId, attemptKey)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (result) => {
          if (!isCurrent()) return;
          this.settlePackAttempt = null;
          this.settlePackResult.set(result);
          this.packs.set([]);
          this.selectedPackId.set('');
          releaseBusy();
          this.reload();
          callbacks.onChanged();
        },
        error: (err) => {
          if (!isCurrent()) return;
          const message =
            err instanceof HttpErrorResponse && err.status === 409
              ? 'A marcação já está liquidada ou não pode ser liquidada com pack.'
              : errorMessage(err);
          if (err instanceof HttpErrorResponse && err.status === 409) {
            this.settlePackAttempt = null;
          }
          this.error.set(message);
          callbacks.onError(message);
          releaseBusy();
        },
      });
  }

  async authorizeClinicalAccess(): Promise<{ ok: boolean; error?: string }> {
    if (this.session.ownAgendaOnly() || this.busy() || !this.data()) return { ok: false };
    const targetId = this.data()!.appointment.id;
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.busy.set(true);
    this.error.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.authorizeClinicalAccess(this.data()!.appointment),
      );
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: true };
      this.data.update((data) => (data ? { ...data, appointment } : data));
      return { ok: true };
    } catch (err) {
      if (!this.isCurrentAppointment(targetId, generation, epoch)) return { ok: false };
      const message = errorMessage(err);
      this.error.set(message);
      return { ok: false, error: message };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  canSubmitPayment(): boolean {
    const details = this.data();
    if (!details || !this.session.can('Finance.Read')) return false;
    if (this.paymentBlockedByPack() || this.busy()) return false;
    return !details.payment && !details.appointment.paymentRecorded;
  }

  async submitPayment(
    draft: AppointmentPaymentDraft,
  ): Promise<{ changed: boolean; focusError: boolean }> {
    const appointment = this.data()!.appointment;
    const { attempt, isRetry } = this.resolvePaymentAttempt(appointment, draft);
    const generation = this.loadGeneration;
    const epoch = this.session.contextEpoch();
    const seq = ++this.mutationSeq;
    this.paymentAttempt.set(attempt);
    this.error.set('');
    this.busy.set(true);
    try {
      const payment = await firstValueFrom(this.api.addCashMovement(attempt.body, attempt.key));
      if (!this.isCurrentAppointment(appointment.id, generation, epoch)) {
        return { changed: true, focusError: false };
      }
      this.applyPaymentSuccess(payment);
      await this.refreshAppointmentAfterPayment(appointment.id, payment, generation, epoch);
      return { changed: true, focusError: false };
    } catch (err) {
      const focusError = await this.handlePaymentFailure(
        err,
        appointment.id,
        isRetry,
        generation,
        epoch,
      );
      return { changed: false, focusError };
    } finally {
      if (!this.destroyed && seq === this.mutationSeq) this.busy.set(false);
    }
  }

  closePaymentTicket(): void {
    this.paymentTicket.set(null);
    this.paying.set(false);
  }

  reprintPayment(): void {
    const payment = this.data()?.payment;
    if (this.session.can('Finance.Read') && payment) this.showPaymentTicket(payment);
  }

  private resolvePaymentAttempt(
    appointment: AppointmentDetails['appointment'],
    draft: AppointmentPaymentDraft,
  ): {
    attempt: { key: string; body: CreateCashMovement };
    isRetry: boolean;
  } {
    const previousAttempt = this.paymentAttempt();
    if (previousAttempt) return { attempt: previousAttempt, isRetry: true };
    const body: CreateCashMovement = {
      type: 'Income',
      amount: draft.amount,
      method: draft.method,
      patientId: appointment.patientId,
      appointmentId: appointment.id,
      description: draft.notes || `Marcação: ${appointment.serviceName}`,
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
  }

  private async refreshAppointmentAfterPayment(
    appointmentId: string,
    payment: CashMovement,
    generation: number,
    epoch: number,
  ): Promise<void> {
    if (!this.isCurrentAppointment(appointmentId, generation, epoch)) return;
    // Cash payment increments the appointment version on the server; refresh quietly so
    // subsequent modal actions do not fail with a stale 412 while keeping the open receipt.
    try {
      const fresh = await firstValueFrom(this.api.appointment(appointmentId));
      if (!this.isCurrentAppointment(appointmentId, generation, epoch)) return;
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
    err: unknown,
    appointmentId: string,
    isRetry: boolean,
    generation: number,
    epoch: number,
  ): Promise<boolean> {
    if (!this.isCurrentAppointment(appointmentId, generation, epoch)) return false;
    const refused = definitivePaymentRejection(err);
    const rejected = refused && !isRetry;
    const conflict = rejected && err instanceof HttpErrorResponse && err.status === 409;
    if (rejected) this.paymentAttempt.set(null);
    if (conflict) this.paying.set(false);
    this.error.set(
      refused
        ? errorMessage(err)
        : 'O resultado do pagamento ficou por confirmar. Para verificar, use a mesma referência no registo de pagamento.',
    );
    await this.reconcilePaymentAfterFailure(appointmentId, conflict, generation, epoch);
    return Boolean(this.error());
  }

  private async reconcilePaymentAfterFailure(
    appointmentId: string,
    conflict: boolean,
    generation: number,
    epoch: number,
  ): Promise<void> {
    if (!this.isCurrentAppointment(appointmentId, generation, epoch)) return;
    // A lost response or a competing operator may already have committed the receipt.
    try {
      const data = await firstValueFrom(this.api.appointment(appointmentId));
      if (!this.isCurrentAppointment(appointmentId, generation, epoch)) return;
      this.data.set(data);
      if (data.payment || data.appointment.paymentRecorded) {
        this.paymentAttempt.set(null);
        this.error.set('');
        this.paying.set(false);
      } else if (data.appointment.status === 'Cancelled' && this.hasUncertainPayment()) {
        this.closeCancelledPayment();
      }
    } catch {
      if (conflict && this.isCurrentAppointment(appointmentId, generation, epoch)) {
        this.data.set(null);
      }
    }
  }

  private closeCancelledPayment(): void {
    this.paymentAttempt.set(null);
    this.paying.set(false);
    this.error.set('A marcação foi cancelada. Não existe um pagamento registado.');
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
