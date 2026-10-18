import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { AppointmentDetails } from '../../core/models';
import { errorMessage } from '../../core/errors';
import {
  dateLabel,
  euros,
  localDate,
  localInput,
  timeLabel,
  toInstant,
} from '../../core/clinic-time';
import { Dialog } from '../../shared/dialog';
import { StatusBadge } from '../../shared/status-badge';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { PaymentMethod, PAYMENT_METHOD_OPTIONS } from '../../core/models';

type Action = 'confirm' | 'complete' | 'cancel' | 'no-show';

@Component({
  selector: 'gf-appointment-detail',
  imports: [Dialog, StatusBadge, RouterLink, ReactiveFormsModule, ThermalTicket],
  templateUrl: './appointment-detail.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppointmentDetail {
  readonly id = input.required<string>();
  readonly closed = output<void>();
  readonly changed = output<void>();
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);
  protected readonly data = signal<AppointmentDetails | null>(null);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly refresh = signal(0);
  protected readonly rescheduling = signal(false);
  protected readonly confirming = signal<Action | null>(null);
  protected readonly paying = signal(false);
  protected readonly paymentTicket = signal<{
    patientName: string;
    serviceName: string;
    amount: number;
    paymentMethod: PaymentMethod;
    notes: string;
    date: string;
  } | null>(null);
  protected readonly paymentMethodOptions = PAYMENT_METHOD_OPTIONS;
  protected readonly euros = euros;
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
    effect((onCleanup) => {
      const id = this.id();
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      this.confirming.set(null);
      const subscription = this.api.appointment(id).subscribe({
        next: (data) => {
          this.data.set(data);
          this.form.patchValue({
            startsAt: localInput(data.appointment.startsAt, this.session.timeZone()),
            durationMinutes: Math.round(
              (Date.parse(data.appointment.endsAt) - Date.parse(data.appointment.startsAt)) / 60000,
            ),
          });
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.loading.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }
  started(): boolean {
    return Date.parse(this.data()?.appointment.startsAt ?? '') <= Date.now();
  }
  reload(): void {
    this.refresh.update((value) => value + 1);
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
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
  async reschedule(): Promise<void> {
    this.form.markAllAsTouched();
    if (!this.session.can('Appointments.Manage') || this.busy() || this.form.invalid || !this.data()) return;
    this.error.set('');
    try {
      const values = this.form.getRawValue();
      const start = toInstant(values.startsAt, this.session.timeZone());
      this.busy.set(true);
      const appointment = await firstValueFrom(
        this.api.reschedule(this.data()!.appointment, start, values.durationMinutes),
      );
      this.data.update((data) => (data ? { ...data, appointment } : data));
      this.rescheduling.set(false);
      this.changed.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  startPayment(): void {
    if (!this.session.can('Finance.Read')) return;
    const appt = this.data()?.appointment;
    if (!appt) return;
    this.paymentForm.patchValue({
      amount: appt.expectedPrice ?? 0,
      method: 'Cash',
      notes: `Consulta: ${appt.serviceName}`,
    });
    this.paying.set(true);
  }

  cancelPayment(): void {
    this.paying.set(false);
  }

  async submitPayment(): Promise<void> {
    this.paymentForm.markAllAsTouched();
    if (!this.session.can('Finance.Read') || this.busy() || this.paymentForm.invalid || !this.data()) return;
    this.error.set('');
    this.busy.set(true);
    try {
      const val = this.paymentForm.getRawValue();
      const appt = this.data()!.appointment;
      await firstValueFrom(
        this.api.addCashMovement({
          type: 'Income',
          amount: val.amount,
          method: val.method,
          patientId: appt.patientId,
          appointmentId: appt.id,
          description: val.notes || `Consulta: ${appt.serviceName}`,
        }),
      );
      this.paymentTicket.set({
        patientName: appt.patientName,
        serviceName: appt.serviceName,
        amount: val.amount,
        paymentMethod: val.method,
        notes: val.notes,
        date: new Date().toLocaleString('pt-PT'),
      });
      this.paying.set(false);
      this.changed.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
