import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { euros, localDate } from '../../core/clinic-time';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import {
  CashMovementType,
  CashMovementView,
  CashReconciliationReport,
  CashRegisterSummary,
  CASH_MOVEMENT_TYPE_LABELS,
  CASH_MOVEMENT_TYPE_OPTIONS,
  PaymentMethod,
  PAYMENT_METHOD_LABELS,
  PAYMENT_METHOD_OPTIONS,
} from '../../core/models';

@Component({
  selector: 'gf-cash-register',
  imports: [CommonModule, ReactiveFormsModule, Dialog, Icon, ThermalTicket],
  templateUrl: './cash-register.html',
  styleUrls: ['./cash-register.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CashRegister {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);

  // State
  protected readonly selectedDate = signal<string>(new Date().toISOString().substring(0, 10));
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly activeTab = signal<'movements' | 'reconciliation'>('movements');

  // Data
  protected readonly summary = signal<CashRegisterSummary | null>(null);
  protected readonly reconciliation = signal<CashReconciliationReport | null>(null);

  // Modals & Thermal Tickets
  protected readonly showManualModal = signal(false);
  protected readonly showCloseTicket = signal(false);
  protected readonly activeTicket = signal<{
    patientName: string;
    serviceName: string;
    amount: number;
    paymentMethod: PaymentMethod;
    notes: string;
    date: string;
  } | null>(null);

  // Labels & Helpers
  protected readonly euros = euros;
  protected readonly localDate = localDate;
  protected readonly movementTypeLabels = CASH_MOVEMENT_TYPE_LABELS;
  protected readonly movementTypeOptions = CASH_MOVEMENT_TYPE_OPTIONS;
  protected readonly paymentMethodLabels = PAYMENT_METHOD_LABELS;
  protected readonly paymentMethodOptions = PAYMENT_METHOD_OPTIONS;

  // Manual Movement Form
  protected readonly manualForm = inject(FormBuilder).nonNullable.group({
    type: ['Income' as CashMovementType, Validators.required],
    amount: [0, [Validators.required, Validators.min(0.01)]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    notes: ['', [Validators.required, Validators.maxLength(200)]],
  });

  constructor() {
    effect(() => {
      const date = this.selectedDate();
      this.loadData(date);
    });
  }

  async loadData(dateStr?: string): Promise<void> {
    const targetDate = dateStr ?? this.selectedDate();
    this.loading.set(true);
    this.error.set('');
    this.notice.set('');

    try {
      const [summaryRes, reconRes] = await Promise.all([
        firstValueFrom(this.api.cashRegisterSummary(targetDate)),
        firstValueFrom(this.api.cashReconciliation(targetDate)),
      ]);
      this.summary.set(summaryRes);
      this.reconciliation.set(reconRes);
    } catch (err) {
      this.error.set(errorMessage(err));
    } finally {
      this.loading.set(false);
    }
  }

  onDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) {
      this.selectedDate.set(input.value);
    }
  }

  openManualModal(): void {
    this.manualForm.reset({
      type: 'Income',
      amount: 0,
      paymentMethod: 'Cash',
      notes: '',
    });
    this.showManualModal.set(true);
  }

  closeManualModal(): void {
    this.showManualModal.set(false);
  }

  async submitManualMovement(): Promise<void> {
    this.manualForm.markAllAsTouched();
    if (this.manualForm.invalid || this.busy()) return;

    this.busy.set(true);
    this.error.set('');
    try {
      const val = this.manualForm.getRawValue();
      const movement = await firstValueFrom(
        this.api.addCashMovement({
          type: val.type,
          amount: val.amount,
          method: val.paymentMethod,
          description: val.notes,
        }),
      );

      this.closeManualModal();
      this.notice.set('Movimento de caixa registado com sucesso.');

      // If it's an Income movement, offer to print receipt
      if (val.type === 'Income') {
        this.activeTicket.set({
          patientName: 'Venda a Balcão / Diversos',
          serviceName: val.notes,
          amount: val.amount,
          paymentMethod: val.paymentMethod,
          notes: val.notes,
          date: new Date(movement.createdAt).toLocaleString('pt-PT'),
        });
      }

      await this.loadData();
    } catch (err) {
      this.error.set(errorMessage(err));
    } finally {
      this.busy.set(false);
    }
  }

  printMovementReceipt(m: CashMovementView): void {
    this.activeTicket.set({
      patientName: m.patientName || 'Cliente Balcão',
      serviceName: m.description || this.movementTypeLabels[m.type],
      amount: m.amount,
      paymentMethod: m.method,
      notes: m.description || '',
      date: new Date(m.createdAt).toLocaleString('pt-PT'),
    });
  }

  openCloseTicket(): void {
    this.showCloseTicket.set(true);
  }

  closeCloseTicket(): void {
    this.showCloseTicket.set(false);
  }
}
