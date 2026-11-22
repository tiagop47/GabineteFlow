import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import {
  dateLabel,
  euros,
  instantDateLabel,
  localDate,
  timeLabel,
  today,
} from '../../core/clinic-time';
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
import {
  UiAlert,
  UiBadge,
  UiButton,
  UiCard,
  UiEmptyState,
  UiField,
  UiSkeleton,
  UiTable,
} from '../../shared/ui/primitives';
import { CashMovementAttempt, CashMovementRecoveryStore } from './cash-movement-recovery';

type CashReadScope = { date: string; clinicId: string | null };

function noLongerAccessible(error: unknown): boolean {
  return error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status);
}

/** A 4xx answer (other than 408/429) means the server wrote nothing; anything else may have committed. */
function definitelyRejectedMovement(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status >= 400 &&
    error.status < 500 &&
    error.status !== 408 &&
    error.status !== 429
  );
}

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
    UiBadge,
    UiButton,
    UiCard,
    UiEmptyState,
    UiField,
    UiSkeleton,
    UiTable,
  ],
  templateUrl: './cash-register.html',
  styleUrls: ['./cash-register.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CashRegister {
  private readonly api = inject(ClinicApi);
  private readonly recoveryStore = inject(CashMovementRecoveryStore);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);

  // State
  protected readonly selectedDate = signal<string>(today(this.session.timeZone()));
  protected readonly loading = signal(true);
  private loadVersion = 0;
  private readScope: CashReadScope | undefined;
  private readonly clinicId = computed(
    () => this.session.establishmentId() ?? this.session.user()?.clinicId ?? null,
  );
  protected readonly loadError = signal('');
  protected readonly reconNeedsRefresh = signal(true);
  private destroyed = false;
  protected readonly skeletons = [1, 2, 3, 4];
  protected readonly reconLoading = signal(false);
  protected readonly reconError = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly movementError = signal('');
  protected readonly notice = signal('');
  protected readonly activeTab = signal<'movements' | 'reconciliation'>('movements');
  protected readonly pendingMovement = signal<CashMovementAttempt | null>(null);
  protected readonly movementRecoveryUnreadable = signal(false);
  private movementKey = crypto.randomUUID();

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

  protected movementTime(instant: string): string {
    return timeLabel(instant, this.session.timeZone());
  }

  private movementDateTime(instant: string): string {
    return instantDateLabel(instant, this.session.timeZone()) + ' · ' + this.movementTime(instant);
  }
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
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
    });
    this.restorePendingMovement();
    this.manualForm.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      if (!this.pendingMovement()) this.movementKey = crypto.randomUUID();
    });
    effect(() => {
      const date = this.selectedDate();
      const clinicId = this.clinicId();
      untracked(() => void this.loadData({ date, clinicId }));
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

  private isCurrentRead(scope: CashReadScope, version: number): boolean {
    return (
      !this.destroyed &&
      version === this.loadVersion &&
      scope.date === this.selectedDate() &&
      scope.clinicId === this.clinicId()
    );
  }

  async loadData(scope = { date: this.selectedDate(), clinicId: this.clinicId() }): Promise<void> {
    const version = ++this.loadVersion;
    this.loading.set(true);
    this.loadError.set('');
    if (this.readScope?.date !== scope.date || this.readScope.clinicId !== scope.clinicId) {
      this.summary.set(null);
      this.reconciliation.set(null);
      this.showSummaryTicket.set(false);
    }
    this.readScope = scope;
    this.reconNeedsRefresh.set(true);
    this.reconError.set('');
    this.reconLoading.set(false);
    void this.loadReconciliation();

    try {
      const result = await firstValueFrom(this.api.cashRegisterSummary(scope.date));
      if (this.isCurrentRead(scope, version)) this.summary.set(result);
    } catch (err) {
      if (!this.isCurrentRead(scope, version)) return;
      if (noLongerAccessible(err)) {
        this.summary.set(null);
        this.reconciliation.set(null);
        this.reconNeedsRefresh.set(true);
        this.showSummaryTicket.set(false);
      }
      this.loadError.set(errorMessage(err));
    } finally {
      if (this.isCurrentRead(scope, version)) this.loading.set(false);
    }
  }

  protected selectTab(tab: 'movements' | 'reconciliation'): void {
    this.activeTab.set(tab);
    if (this.reconNeedsRefresh()) void this.loadReconciliation();
  }

  protected async loadReconciliation(): Promise<void> {
    const scope = this.readScope;
    const version = this.loadVersion;
    if (
      this.activeTab() !== 'reconciliation' ||
      this.reconLoading() ||
      !scope ||
      !this.isCurrentRead(scope, version)
    ) {
      return;
    }
    this.reconNeedsRefresh.set(false);
    this.reconLoading.set(true);
    this.reconError.set('');
    try {
      const result = await firstValueFrom(this.api.cashReconciliation(scope.date));
      if (this.isCurrentRead(scope, version) && !this.reconNeedsRefresh()) {
        this.reconciliation.set(result);
      }
    } catch (err) {
      if (!this.isCurrentRead(scope, version) || this.reconNeedsRefresh()) return;
      if (noLongerAccessible(err)) this.reconciliation.set(null);
      this.reconError.set(errorMessage(err));
    } finally {
      if (this.isCurrentRead(scope, version)) this.reconLoading.set(false);
    }
  }

  onDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) {
      this.selectedDate.set(input.value);
    }
  }

  openManualModal(): void {
    if (this.movementRecoveryUnreadable()) return;
    this.movementError.set('');
    const pending = this.pendingMovement();
    if (pending) {
      this.manualForm.reset({
        type: pending.body.type,
        amount: pending.body.amount,
        paymentMethod: pending.body.method,
        notes: pending.body.description,
      });
    } else {
      this.manualForm.reset({
        type: 'Income',
        amount: 0,
        paymentMethod: 'Cash',
        notes: '',
      });
      this.movementKey = crypto.randomUUID();
    }
    this.showManualModal.set(true);
  }

  closeManualModal(): void {
    if (this.busy()) return;
    this.showManualModal.set(false);
  }

  async submitManualMovement(): Promise<void> {
    if (this.busy() || this.movementRecoveryUnreadable()) return;

    let attempt = this.pendingMovement();
    if (!attempt) {
      this.manualForm.markAllAsTouched();
      if (this.manualForm.invalid) return;
      const val = this.manualForm.getRawValue();
      attempt = {
        key: this.movementKey,
        body: {
          type: val.type,
          amount: val.amount,
          method: val.paymentMethod,
          description: val.notes,
        },
      };
      const context = this.recoveryContext();
      if (context) {
        try {
          // Persist the intention before sending so a lost response reuses the exact key and body.
          this.recoveryStore.save(context.userId, context.clinicId, attempt);
        } catch {
          this.movementError.set(
            'Não foi possível guardar o movimento para recuperação; nada foi enviado.',
          );
          return;
        }
      }
      this.pendingMovement.set(attempt);
    }

    this.busy.set(true);
    this.movementError.set('');
    try {
      const movement = await firstValueFrom(this.api.addCashMovement(attempt.body, attempt.key));
      this.clearPendingMovement(attempt.key);
      if (this.destroyed) return;
      this.showManualModal.set(false);
      this.notice.set(movement.notice || 'Movimento de caixa registado com sucesso.');

      // If it's an Income movement, offer to print receipt
      if (attempt.body.type === 'Income') {
        this.activeTicket.set({
          patientName: 'Venda a Balcão / Diversos',
          serviceName: attempt.body.description,
          amount: attempt.body.amount,
          paymentMethod: attempt.body.method,
          notes: attempt.body.description,
          date: this.movementDateTime(movement.createdAt),
        });
      }

      this.movementKey = crypto.randomUUID();
      await this.loadData();
    } catch (err) {
      if (definitelyRejectedMovement(err)) {
        this.clearPendingMovement(attempt.key);
        if (!this.destroyed) this.movementError.set(errorMessage(err));
      } else if (!this.destroyed) {
        this.movementError.set(
          'O resultado do movimento ficou por confirmar. Confirme se já aparece na caixa antes de repetir com a mesma chave ou descartar.',
        );
      }
    } finally {
      if (!this.destroyed) this.busy.set(false);
    }
  }

  protected async retryPendingMovement(): Promise<void> {
    if (!this.pendingMovement()) return;
    await this.submitManualMovement();
  }

  protected discardPendingMovement(): void {
    if (this.busy()) return;
    const context = this.recoveryContext();
    if (context) {
      try {
        this.recoveryStore.discard(context.userId, context.clinicId);
      } catch {
        /* Storage is unavailable; local state still resets cleanly. */
      }
    }
    this.pendingMovement.set(null);
    this.movementRecoveryUnreadable.set(false);
    this.movementError.set('');
    this.movementKey = crypto.randomUUID();
  }

  private recoveryContext(): { userId: string; clinicId: string } | null {
    const user = this.session.user();
    const clinicId = this.session.establishmentId() ?? user?.clinicId ?? null;
    return user?.id && clinicId ? { userId: user.id, clinicId } : null;
  }

  private restorePendingMovement(): void {
    const context = this.recoveryContext();
    if (!context) return;
    try {
      const attempt = this.recoveryStore.read(context.userId, context.clinicId);
      if (attempt) this.pendingMovement.set(attempt);
    } catch {
      this.movementRecoveryUnreadable.set(true);
    }
  }

  private clearPendingMovement(key: string): void {
    const context = this.recoveryContext();
    if (context && key) {
      try {
        this.recoveryStore.clear(context.userId, context.clinicId, key);
      } catch {
        /* Keep local clear even if browser storage fails. */
      }
    }
    if (this.pendingMovement()?.key === key) this.pendingMovement.set(null);
  }

  protected movementTone(type: CashMovementType): 'success' | 'info' | 'danger' | 'warning' {
    switch (type) {
      case 'Income':
        return 'success';
      case 'Float':
        return 'info';
      case 'Expense':
        return 'danger';
      case 'Withdrawal':
        return 'warning';
    }
  }

  printMovementReceipt(m: CashMovementView): void {
    this.activeTicket.set({
      patientName: m.patientName || 'Cliente Balcão',
      serviceName: m.description || this.movementTypeLabels[m.type],
      amount: m.amount,
      paymentMethod: m.method,
      notes: m.description || '',
      date: this.movementDateTime(m.createdAt),
    });
  }

  openSummaryTicket(): void {
    if (this.summary() && !this.loading() && !this.loadError()) this.showSummaryTicket.set(true);
  }

  closeSummaryTicket(): void {
    this.showSummaryTicket.set(false);
  }
}
