import { HttpClient, HttpErrorResponse } from '@angular/common/http';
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
import { RouterLink } from '@angular/router';
import { firstValueFrom, interval } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { AppointmentDetails } from '../../core/models';
import { errorMessage } from '../../core/errors';
import { dateLabel, euros, localDate, localInput, timeLabel } from '../../core/clinic-time';
import { Dialog } from '../../shared/dialog';
import { StatusBadge } from '../../shared/status-badge';
import { ThermalTicket } from '../../shared/thermal-ticket';
import {
  CashMovement,
  CreateCashMovement,
  PaymentMethod,
  PAYMENT_METHOD_OPTIONS,
} from '../../core/models';
import { OwnClinicalRecords } from './own-clinical-records';
import { AppointmentPreIntake } from './appointment-pre-intake';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Icon } from '../../shared/icon';
import { buildWhatsAppConfirmationUrl } from './whatsapp-link';
import { focusFirstInvalidField, resolveAppointmentStart } from './appointment-form-validation';

type Action = 'confirm' | 'complete' | 'cancel' | 'no-show';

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
 * A 4xx reply (except 408/429 and the 409/412 replay cases) means the server wrote nothing:
 * the next attempt is a new payment and gets a new key.
 */
function definitivePaymentRejection(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status >= 400 &&
    error.status < 500 &&
    ![408, 409, 412, 429].includes(error.status)
  );
}

@Component({
  selector: 'gf-appointment-detail',
  imports: [
    Dialog,
    StatusBadge,
    RouterLink,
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
})
export class AppointmentDetail {
  readonly id = input.required<string>();
  readonly closed = output<void>();
  readonly changed = output<void>();
  private readonly api = inject(ClinicApi);
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly validationForm = viewChild<ElementRef<HTMLFormElement>>('validationForm');
  private readonly confirmationBack = viewChild<ElementRef<HTMLButtonElement>>('confirmationBack');
  private readonly errorMessageElement = viewChild<ElementRef<HTMLElement>>('errorMessageElement');
  protected readonly session = inject(Session);
  protected readonly data = signal<AppointmentDetails | null>(null);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly rescheduleConflict = signal<'reload' | 'confirm' | null>(null);
  protected readonly refresh = signal(0);
  private readonly now = signal(Date.now());
  protected readonly rescheduling = signal(false);
  protected readonly confirming = signal<Action | null>(null);
  protected readonly paying = signal(false);
  /** The payment attempt in flight: one idempotency key per attempt, kept for retries. */
  private paymentAttempt: { key: string; body: CreateCashMovement } | null = null;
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
  private lastPackKey = '';
  protected readonly whatsappConfirmationUrl = computed<string | null>(() => {
    this.now();
    const details = this.data();
    const a = details?.appointment;
    const phone = details?.contact?.phone ?? a?.patientPhone;
    if (!a || !phone || a.pendingApproval) return null;
    if (['Cancelled', 'Completed', 'NoShow'].includes(a.status)) return null;
    if (a.attendance === 'Arrived' || a.attendance === 'InService') return null;
    if (!(Date.parse(a.endsAt ?? a.startsAt) > Date.now())) return null;
    if (!(Date.parse(a.startsAt) > Date.now())) return null;
    return buildWhatsAppConfirmationUrl({
      phone,
      patientName: a.patientName,
      startsAt: a.startsAt,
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
      !a.pendingApproval &&
      (a.status === 'Scheduled' || a.status === 'Confirmed' || a.status === 'Completed') &&
      (a.expectedPrice ?? 0) > 0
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
    complete: 'Concluir consulta',
    cancel: 'Cancelar marcação',
    'no-show': 'Registar falta',
  };

  protected readonly form = inject(FormBuilder).nonNullable.group({
    startsAt: ['', Validators.required],
    durationMinutes: [45, [Validators.required, Validators.min(5), Validators.max(480)]],
  });
  protected readonly paymentForm = inject(FormBuilder).nonNullable.group({
    amount: [0, [Validators.required, Validators.min(0.01)]],
    method: ['Cash' as PaymentMethod, Validators.required],
    notes: [''],
  });
  protected readonly xdLabels: Record<string, string> = {
    NotLinked: 'Paciente ainda sem ligação ao XD.',
    Available: 'Cliente XD verificado.',
    Inactive: 'O cliente está inativo no XD.',
    Missing: 'Cliente não encontrado no XD.',
    Unavailable: 'XD indisponível. A marcação continua acessível.',
    NotConfigured: 'A ligação XD ainda não foi configurada.',
    ConnectionMismatch: 'A ligação XD precisa de revisão.',
    IdentityMismatch: 'A identificação XD precisa de revisão.',
  };
  constructor() {
    interval(15000)
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.now.set(Date.now()));
    effect((onCleanup) => {
      const id = this.id();
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      const conflict = this.lastAppointmentId === id ? untracked(this.rescheduleConflict) : null;
      this.rescheduleConflict.set(conflict ? 'reload' : null);
      this.confirming.set(null);
      this.packs.set([]);
      this.selectedPackId.set('');
      this.lastPackKey = '';
      if (this.lastAppointmentId !== id) {
        this.settlePackResult.set(null);
        this.settlePackAttempt = null;
        this.lastAppointmentId = id;
      }
      const subscription = this.api.appointment(id).subscribe({
        next: (data) => {
          this.data.set(data);
          if (conflict) this.rescheduleConflict.set('confirm');
          else
            this.form.patchValue({
              startsAt: localInput(data.appointment.startsAt, this.session.timeZone()),
              durationMinutes: Math.round(
                (Date.parse(data.appointment.endsAt) - Date.parse(data.appointment.startsAt)) /
                  60000,
              ),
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
      const currentId = this.id();
      const refresh = this.refresh();
      const appointment = this.data()?.appointment;
      const patientId = appointment?.patientId;
      const serviceId = appointment?.serviceId;
      const canSettle = this.canSettleWithPack();
      const eligibleToFetch =
        !this.loading() && canSettle && appointment?.id === currentId && !!patientId;
      const key = eligibleToFetch ? `${refresh}|${patientId}|${serviceId ?? ''}` : `${refresh}|`;
      if (key === this.lastPackKey) return;
      this.lastPackKey = key;
      if (!eligibleToFetch || !patientId || !appointment || appointment.id !== currentId) {
        this.packs.set([]);
        this.selectedPackId.set('');
        return;
      }
      const sub = this.http
        .get<PatientSessionPackView[]>(`/api/session-packs/patients/${patientId}`)
        .subscribe({
          next: (packs) => {
            if (this.id() !== currentId) return;
            this.packs.set(packs);
            const eligible = packs.filter(
              (pack) =>
                pack.status === 'Active' &&
                pack.remainingSessions > 0 &&
                (!pack.serviceId || pack.serviceId === serviceId),
            );
            const current = this.selectedPackId();
            this.selectedPackId.set(
              eligible.some((pack) => pack.id === current) ? current : (eligible[0]?.id ?? ''),
            );
          },
          error: (err) => {
            if (this.id() !== currentId) return;
            if (err instanceof HttpErrorResponse && [403, 404].includes(err.status)) {
              this.packs.set([]);
              this.selectedPackId.set('');
              return;
            }
            this.packs.set([]);
            this.selectedPackId.set('');
          },
        });
      onCleanup(() => sub.unsubscribe());
    });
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
  async recordAttendance(state: 'Arrived' | 'InService'): Promise<void> {
    if (!this.session.can('Appointments.Manage') || this.busy() || !this.data()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const appointment = await firstValueFrom(
        this.api.attendance(this.data()!.appointment, state),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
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
    try {
      const appointment = await firstValueFrom(
        this.api.transition(this.data()!.appointment, action),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.confirming.set(null);
      this.changed.emit();
    } catch (error) {
      this.showError(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
  async reschedule(confirmConflict = false): Promise<void> {
    const conflict = this.rescheduleConflict();
    const current = this.data()?.appointment;
    this.form.markAllAsTouched();
    if (
      !this.session.can('Appointments.Manage') ||
      this.busy() ||
      this.loading() ||
      conflict === 'reload' ||
      (conflict === 'confirm' && !confirmConflict) ||
      current?.id !== this.id() ||
      (current.status !== 'Scheduled' && current.status !== 'Confirmed')
    )
      return;
    if (this.form.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    this.error.set('');
    try {
      const values = this.form.getRawValue();
      const start = resolveAppointmentStart(this.form.controls.startsAt, this.session.timeZone());
      if (!start) {
        focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
        return;
      }
      this.busy.set(true);
      const appointment = await firstValueFrom(
        this.api.reschedule(current, start, values.durationMinutes),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.rescheduleConflict.set(null);
      this.rescheduling.set(false);
      this.changed.emit();
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412 && current.id === this.id()) {
        this.rescheduleConflict.set('reload');
        this.reload();
      } else {
        this.showError(errorMessage(error));
      }
    } finally {
      this.busy.set(false);
    }
  }

  startPayment(): void {
    if (!this.session.can('Finance.Read')) return;
    const appt = this.data()?.appointment;
    if (!appt || this.data()?.payment || appt.paymentRecorded || this.busy()) return;
    if (appt.expectedPrice === 0) {
      void this.settleFree();
      return;
    }
    this.paymentForm.patchValue({
      amount: appt.expectedPrice ?? 0,
      method: 'Cash',
      notes: `Consulta: ${appt.serviceName}`,
    });
    this.paying.set(true);
  }

  async settleFree(): Promise<void> {
    if (!this.session.can('Finance.Read') || this.busy() || !this.data()) return;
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
    const packId = this.selectedPackId() || this.eligiblePacks()[0]?.id;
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
            this.showError('A consulta já está liquidada ou não pode ser liquidada com pack.');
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

  async submitPayment(): Promise<void> {
    this.paymentForm.markAllAsTouched();
    if (!this.session.can('Finance.Read') || this.busy() || this.data()?.payment || !this.data())
      return;
    if (this.paymentForm.invalid) {
      focusFirstInvalidField(this.validationForm()?.nativeElement, this.injector);
      return;
    }
    const val = this.paymentForm.getRawValue();
    const appt = this.data()!.appointment;
    const body: CreateCashMovement = {
      type: 'Income',
      amount: val.amount,
      method: val.method,
      patientId: appt.patientId,
      appointmentId: appt.id,
      description: val.notes || `Consulta: ${appt.serviceName}`,
    };
    if (!this.paymentAttempt || JSON.stringify(this.paymentAttempt.body) !== JSON.stringify(body)) {
      // One key per attempt: editing the payment data or a confirmed rejection starts a new one.
      this.paymentAttempt = { key: crypto.randomUUID(), body };
    }
    this.error.set('');
    this.busy.set(true);
    try {
      const payment = await firstValueFrom(
        this.api.addCashMovement(body, this.paymentAttempt!.key),
      );
      this.paymentAttempt = null;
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
    } catch (error) {
      if (definitivePaymentRejection(error)) {
        // The write was not committed: the next attempt is a new payment.
        this.paymentAttempt = null;
        this.error.set(errorMessage(error));
      } else {
        // Uncertain outcome: keep the dialog open and let the retry reuse the same key.
        this.error.set('O resultado do pagamento ficou por confirmar. Repita a operação.');
      }
      // A lost response or a competing operator may already have committed the receipt.
      try {
        const data = await firstValueFrom(this.api.appointment(this.id()));
        this.data.set(data);
        if (data.payment) {
          // The replay was confirmed by the reconciliation read: handled as success.
          this.error.set('');
          this.paying.set(false);
        }
      } catch {
        /* Keep the original payment error when reconciliation is unavailable. */
      }
      if (this.error()) this.focusError();
    } finally {
      this.busy.set(false);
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
  private showPaymentTicket(payment: CashMovement): void {
    const appointment = this.data()!.appointment;
    this.paymentTicket.set({
      patientName: appointment.patientName,
      serviceName: appointment.serviceName,
      amount: payment.amount,
      paymentMethod: payment.method,
      notes: payment.description,
      date: new Date(payment.createdAt).toLocaleString('pt-PT', {
        timeZone: this.session.timeZone(),
      }),
      operator: this.session.operatorName(payment.createdBy),
    });
  }
}
