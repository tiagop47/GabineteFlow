import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { dateLabel, euros, localDate, today } from '../../core/clinic-time';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import {
  CashMovementType,
  CashMovementView,
  CashOpeningStatus,
  CashReconciliationReport,
  CashRegisterSummary,
  CASH_MOVEMENT_TYPE_LABELS,
  CASH_MOVEMENT_TYPE_OPTIONS,
  PaymentMethod,
  PAYMENT_METHOD_LABELS,
  PAYMENT_METHOD_OPTIONS,
} from '../../core/models';
import { ListPages, paged } from '../../shared/paged';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiButton, UiEmptyState, UiField, UiSkeleton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-cash-register',
  imports: [
    CommonModule,
    ReactiveFormsModule,
    RouterLink,
    Dialog,
    Icon,
    ListPages,
    ThermalTicket,
    PageHeader,
    UiAlert,
    UiButton,
    UiEmptyState,
    UiField,
    UiSkeleton,
  ],
  templateUrl: './cash-register.html',
  styleUrls: ['./cash-register.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CashRegister {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);

  // State
  protected readonly selectedDate = signal<string>(today(this.session.timeZone()));
  protected readonly loading = signal(true);
  private loadVersion = 0;
  private manualMovementKey = '';
  protected readonly skeletons = [1, 2, 3, 4];
  protected readonly reconLoading = signal(false);
  protected readonly reconError = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly movementError = signal('');
  protected readonly notice = signal('');
  protected readonly activeTab = signal<'movements' | 'reconciliation'>('movements');

  // Data
  protected readonly summary = signal<CashRegisterSummary | null>(null);
  protected readonly reconciliation = signal<CashReconciliationReport | null>(null);
  protected readonly movementPages = paged(() => this.summary()?.movements ?? [], {
    resetWhen: () => this.selectedDate(),
  });
  protected readonly opening = signal<CashOpeningStatus | null>(null);
  protected readonly showOpening = signal(false);
  protected readonly openingAmount = signal(0);

  // Modals & Thermal Tickets
  protected readonly showManualModal = signal(false);
  protected readonly showSummaryTicket = signal(false);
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
  protected readonly dateLabel = dateLabel;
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
    void this.loadOpening();
  }

  // Never blocks the screen: the cash register works the same if this cannot be read.
  private async loadOpening(): Promise<void> {
    try {
      this.opening.set(await firstValueFrom(this.api.cashOpening()));
    } catch {
      this.opening.set(null);
    }
  }

  protected startOpening(status: CashOpeningStatus): void {
    this.openingAmount.set(status.suggestedAmount ?? 0);
    this.error.set('');
    this.showOpening.set(true);
  }

  protected openingDifference(status: CashOpeningStatus): number {
    return status.suggestedAmount == null
      ? 0
      : Math.round((this.openingAmount() - status.suggestedAmount) * 100) / 100;
  }

  protected async confirmOpening(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const status = await firstValueFrom(this.api.openCashRegister(this.openingAmount()));
      this.opening.set(status);
      this.showOpening.set(false);
      this.notice.set('Caixa aberta.');
      await this.loadData();
    } catch (err) {
      this.error.set(errorMessage(err));
      this.showOpening.set(false);
      await this.loadOpening();
    } finally {
      this.busy.set(false);
    }
  }

  async loadData(dateStr?: string): Promise<void> {
    const targetDate = dateStr ?? this.selectedDate();
    const version = ++this.loadVersion;
    this.loading.set(true);
    this.error.set('');
    this.summary.set(null);
    this.reconciliation.set(null);
    this.reconError.set('');
    this.reconLoading.set(false);
    try {
      const result = await firstValueFrom(this.api.cashRegisterSummary(targetDate));
      if (version !== this.loadVersion) return;
      this.summary.set(result);
      if (this.activeTab() === 'reconciliation') void this.loadReconciliation();
    } catch (err) {
      if (version === this.loadVersion) this.error.set(errorMessage(err));
    } finally {
      if (version === this.loadVersion) this.loading.set(false);
    }
  }

  protected selectTab(tab: 'movements' | 'reconciliation'): void {
    this.activeTab.set(tab);
    if (tab === 'reconciliation' && !this.reconciliation()) void this.loadReconciliation();
  }
  protected async loadReconciliation(): Promise<void> {
    if (this.reconLoading() || !this.summary()) return;
    const version = this.loadVersion;
    this.reconLoading.set(true);
    this.reconError.set('');
    try {
      const result = await firstValueFrom(this.api.cashReconciliation(this.selectedDate()));
      if (version === this.loadVersion) this.reconciliation.set(result);
    } catch (err) {
      if (version === this.loadVersion) this.reconError.set(errorMessage(err));
    } finally {
      if (version === this.loadVersion) this.reconLoading.set(false);
    }
  }

  onDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) {
      this.selectedDate.set(input.value);
    }
  }

  openManualModal(): void {
    this.movementError.set('');
    this.manualMovementKey = crypto.randomUUID();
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
    this.movementError.set('');
    try {
      const val = this.manualForm.getRawValue();
      const key = this.manualMovementKey || (this.manualMovementKey = crypto.randomUUID());
      const movement = await firstValueFrom(
        this.api.addCashMovement(
          {
            type: val.type,
            amount: val.amount,
            method: val.paymentMethod,
            description: val.notes,
          },
          key,
        ),
      );
      this.manualMovementKey = '';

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
      this.movementError.set(errorMessage(err));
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

  openSummaryTicket(): void {
    if (this.summary() && !this.loading()) this.showSummaryTicket.set(true);
  }

  closeSummaryTicket(): void {
    this.showSummaryTicket.set(false);
  }
}
