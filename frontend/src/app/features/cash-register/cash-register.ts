import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  HostListener,
  computed,
  DestroyRef,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, FormsModule, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ReloadProtection } from '../../core/app-update';
import { injectClinicOperation, type OperationTicket } from '../../core/clinic-operation';
import { firstValueFrom, of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { CashState } from '../../core/cash-state';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { errorMessage } from '../../core/errors';
import { dateLabel, instantDateLabel, localDate, timeLabel, today } from '../../core/clinic-time';
import { euros } from '../../core/format';
import { Dialog } from '../../shared/dialog';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../domain/thermal-ticket';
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
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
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
import { ToastService } from '../../shared/ui/toast';
import { CashMovementAttempt, CashMovementRecoveryStore } from './cash-movement-recovery';

const MAX_OPENING_AMOUNT = 999_999.99;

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
    FormsModule,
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
    UnsavedLeaveDialog,
  ],
  templateUrl: './cash-register.html',
  styleUrls: ['./cash-register.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CashRegister {
  private readonly api = inject(ClinicApi);
  private readonly cashState = inject(CashState);
  private readonly recoveryStore = inject(CashMovementRecoveryStore);
  private readonly destroyRef = inject(DestroyRef);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(Session);
  protected readonly departure = new DraftDeparture();
  private readonly openingOp = injectClinicOperation();
  private readonly movementOp = injectClinicOperation();
  private readonly summaryOp = injectClinicOperation();
  private readonly reconciliationOp = injectClinicOperation();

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
  protected readonly reconLoading = signal(false);
  protected readonly reconError = signal('');
  protected readonly busy = signal(false);
  protected readonly openingError = signal('');
  protected readonly openingReadFailed = this.cashState.openingReadFailed;
  protected readonly openingLoading = this.cashState.openingLoading;
  protected readonly openingDayNotice = signal('');
  protected readonly recoveryError = signal('');
  protected readonly movementError = signal('');
  protected readonly notice = signal('');
  protected readonly activeTab = signal<'movements' | 'reconciliation'>('movements');
  protected readonly moreActionsOpen = signal(false);
  private readonly moreActionsToggle =
    viewChild<ElementRef<HTMLButtonElement>>('moreActionsToggle');
  protected readonly pendingMovement = signal<CashMovementAttempt | null>(null);
  protected readonly movementRecoveryUnreadable = signal(false);
  protected readonly showDiscardConfirm = signal(false);
  private movementKey = crypto.randomUUID();
  private pendingMovementContext: { userId: string; clinicId: string } | null = null;
  private manualDraftContext: { userId: string; clinicId: string } | null = null;

  // Data
  protected readonly summary = signal<CashRegisterSummary | null>(null);
  protected readonly reconciliation = signal<CashReconciliationReport | null>(null);
  protected readonly movementPages = paged(() => this.summary()?.movements ?? [], {
    resetWhen: () => this.selectedDate(),
  });
  protected readonly opening = this.cashState.opening;
  protected readonly showOpening = signal(false);
  protected readonly confirmOpeningDiscard = signal(false);
  protected readonly openingAmount = signal<number | null>(null);
  private readonly openingBaseline = signal<number | null>(null);
  private readonly openingDirty = computed(() => this.openingAmount() !== this.openingBaseline());
  protected readonly openingFieldError = signal('');
  protected readonly ticketReconciliation = computed(() => {
    if (this.reconNeedsRefresh() || this.reconLoading() || this.reconError()) return null;
    const summary = this.summary();
    const report = this.reconciliation();
    // The endpoints can read different totals if a movement arrives between them.
    return summary &&
      report?.date === summary.date &&
      report.gabineteSummary.totalIncome === summary.totalIncome
      ? report
      : null;
  });

  // Modals & Thermal Tickets
  protected readonly showManualModal = signal(false);
  protected readonly confirmManualDiscard = signal(false);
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

  hasUnsavedChanges(): boolean {
    return (
      this.busy() ||
      !!this.pendingMovement() ||
      this.movementRecoveryUnreadable() ||
      (this.showManualModal() && this.manualForm.dirty) ||
      (this.showOpening() && this.openingDirty())
    );
  }

  requestLeaveConfirmation() {
    if (this.busy()) {
      this.toast.show('Aguarde o fim da gravação', { duration: 4000 });
      return of(false);
    }
    return this.departure.request();
  }

  constructor() {
    inject(ReloadProtection).register(() => this.hasUnsavedChanges(), this.destroyRef);
    this.restorePendingMovement();
    this.manualForm.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      if (!this.pendingMovement()) this.movementKey = crypto.randomUUID();
    });
    effect(() => {
      const date = this.selectedDate();
      const clinicId = this.clinicId();
      untracked(() => void this.loadData({ date, clinicId }));
    });
    let lastContextEpoch = this.session.contextEpoch();
    effect(() => {
      const epoch = this.session.contextEpoch();
      if (epoch === lastContextEpoch) return;
      lastContextEpoch = epoch;
      untracked(() => {
        this.showManualModal.set(false);
        this.manualDraftContext = null;
        if (!this.pendingMovement()) this.movementKey = crypto.randomUUID();
      });
    });
    void this.loadOpening();
  }

  // Never blocks the screen: the cash register works the same if this cannot be read.
  protected async loadOpening(force = true): Promise<void> {
    await this.cashState.loadOpening({ force });
  }

  protected startOpening(status: CashOpeningStatus): void {
    this.openingAmount.set(status.suggestedAmount || null);
    this.openingBaseline.set(this.openingAmount());
    this.confirmOpeningDiscard.set(false);
    this.openingFieldError.set('');
    this.openingError.set('');
    this.showOpening.set(true);
  }

  protected requestCloseOpening(): void {
    if (this.busy()) return;
    if (this.openingDirty()) {
      this.confirmOpeningDiscard.set(true);
      return;
    }
    this.closeOpening();
  }

  protected discardOpening(): void {
    if (this.busy()) return;
    this.confirmOpeningDiscard.set(false);
    this.closeOpening();
  }

  protected closeOpening(): void {
    if (this.busy()) return;
    this.showOpening.set(false);
    this.openingError.set('');
  }

  protected updateOpeningAmount(input: HTMLInputElement): void {
    this.openingAmount.set(Number.isFinite(input.valueAsNumber) ? input.valueAsNumber : null);
    this.openingFieldError.set('');
  }

  protected openingDifference(status: CashOpeningStatus): number {
    const amount = this.openingAmount();
    return status.suggestedAmount == null || amount == null
      ? 0
      : Math.round((amount - status.suggestedAmount) * 100) / 100;
  }

  protected async confirmOpening(): Promise<void> {
    const status = this.opening();
    if (this.busy() || !this.showOpening() || !status || status.opened) return;
    const { date } = status;
    const amount = this.openingAmount();
    if (!isValidOpeningAmount(amount)) {
      this.openingFieldError.set(
        'Indique um valor entre 0 e 999 999,99 €, com até duas casas decimais.',
      );
      return;
    }
    this.openingFieldError.set('');
    const op = this.openingOp.begin();
    this.busy.set(true);
    this.openingError.set('');
    this.openingDayNotice.set('');
    this.notice.set('');
    const clinicId = this.currentClinicId();
    try {
      const opened = await firstValueFrom(this.api.openCashRegister(amount, date));
      if (!this.isActiveContext(op, clinicId)) return;
      if (date !== today(this.session.timeZone())) {
        await this.refreshAfterOpeningDayChange(date, opened, op, clinicId);
        return;
      }
      this.cashState.setOpening(opened);
      this.showOpening.set(false);
      this.notice.set('Caixa aberta.');
      await this.loadData();
    } catch (err) {
      await this.recoverFromOpeningError(date, err, op, clinicId);
    } finally {
      if (op.ownsBusy()) this.busy.set(false);
    }
  }

  private async recoverFromOpeningError(
    date: string,
    err: unknown,
    op: OperationTicket,
    clinicId: string | null,
  ): Promise<void> {
    if (!this.isActiveContext(op, clinicId)) return;
    this.openingError.set(errorMessage(err));
    const refreshed = await this.readOpeningDay(date);
    if (!this.isActiveContext(op, clinicId)) return;
    const dayChanged =
      (refreshed?.currentDate ?? today(this.session.timeZone())) !== date ||
      (err instanceof HttpErrorResponse &&
        err.status === 409 &&
        err.error?.code === 'CashOpeningDateChanged');
    if (dayChanged) {
      await this.refreshAfterOpeningDayChange(date, refreshed, op, clinicId);
      return;
    }
    if (!refreshed) return;
    this.cashState.setOpening(refreshed);
    if (refreshed.opened) {
      this.openingError.set('');
      await this.loadData();
    }
  }

  private async readOpeningDay(date: string): Promise<CashOpeningStatus | null> {
    try {
      const status = await firstValueFrom(this.api.cashOpening(date));
      return status.date === date ? status : null;
    } catch {
      return null;
    }
  }

  private async refreshAfterOpeningDayChange(
    date: string,
    previous: CashOpeningStatus | null,
    op: OperationTicket,
    clinicId: string | null,
  ): Promise<void> {
    this.showOpening.set(false);
    this.openingAmount.set(null);
    this.openingError.set('');
    await this.loadOpening(true);
    if (!this.isActiveContext(op, clinicId)) return;
    const current = this.opening();
    if (current) this.selectedDate.set(current.date);
    if (current?.date === date && previous?.opened) {
      this.notice.set('Caixa aberta.');
      await this.loadData();
      return;
    }
    const previousStatus = previous?.opened
      ? `A caixa de ${dateLabel(date)} está aberta. `
      : previous
        ? `A caixa de ${dateLabel(date)} não tem abertura registada. `
        : `Não foi possível verificar a abertura de ${dateLabel(date)}. `;
    this.openingDayNotice.set(
      previousStatus + 'O dia da caixa mudou. Conte a gaveta e confirme a abertura do novo dia.',
    );
  }

  private isCurrentRead(
    scope: CashReadScope,
    version: number,
    op: OperationTicket,
  ): boolean {
    return (
      op.current() &&
      version === this.loadVersion &&
      scope.date === this.selectedDate() &&
      scope.clinicId === this.clinicId()
    );
  }

  private ownsRead(scope: CashReadScope, version: number, op: OperationTicket): boolean {
    return (
      op.ownsBusy() &&
      version === this.loadVersion &&
      scope.date === this.selectedDate() &&
      scope.clinicId === this.clinicId()
    );
  }

  private currentClinicId(): string | null {
    return this.clinicId();
  }

  private isActiveContext(op: OperationTicket, clinicId: string | null): boolean {
    return op.current() && this.currentClinicId() === clinicId;
  }

  async loadData(scope = { date: this.selectedDate(), clinicId: this.clinicId() }): Promise<void> {
    const version = ++this.loadVersion;
    const op = this.summaryOp.begin();
    this.loading.set(true);
    this.showSummaryTicket.set(false);
    if (this.readScope?.date !== scope.date || this.readScope.clinicId !== scope.clinicId) {
      this.loadError.set('');
      this.notice.set('');
      this.summary.set(null);
      this.reconciliation.set(null);
    }
    this.readScope = scope;
    this.reconNeedsRefresh.set(true);
    this.reconError.set('');
    this.reconLoading.set(false);
    void this.loadReconciliation();

    try {
      const result = await firstValueFrom(this.api.cashRegisterSummary(scope.date));
      if (this.isCurrentRead(scope, version, op)) {
        this.summary.set(result);
        this.loadError.set('');
      }
    } catch (err) {
      if (!this.isCurrentRead(scope, version, op)) return;
      if (noLongerAccessible(err)) {
        this.summary.set(null);
        this.reconciliation.set(null);
        this.reconNeedsRefresh.set(true);
        this.showSummaryTicket.set(false);
      }
      this.loadError.set(errorMessage(err));
    } finally {
      if (this.ownsRead(scope, version, op)) this.loading.set(false);
    }
  }

  protected selectTab(tab: 'movements' | 'reconciliation'): void {
    this.activeTab.set(tab);
    if (this.reconNeedsRefresh()) void this.loadReconciliation();
  }

  protected toggleMoreActions(): void {
    this.moreActionsOpen.update((open) => !open);
  }

  protected closeMoreActions(restoreFocus = false): void {
    if (!this.moreActionsOpen()) return;
    this.moreActionsOpen.set(false);
    if (restoreFocus) {
      setTimeout(() => this.moreActionsToggle()?.nativeElement.focus());
    }
  }

  protected onMoreActionsFocusOut(event: FocusEvent): void {
    const container = event.currentTarget as HTMLElement | null;
    if (
      this.moreActionsOpen() &&
      container &&
      !container.contains(event.relatedTarget as Node | null)
    ) {
      this.moreActionsOpen.set(false);
    }
  }

  @HostListener('document:keydown.escape')
  protected onDocumentEscape(): void {
    if (!this.moreActionsOpen()) return;
    const container = this.moreActionsToggle()?.nativeElement.parentElement;
    // Only answer Escape aimed at the disclosure; dialogs handle their own.
    if (container?.contains(container.ownerDocument.activeElement)) {
      this.closeMoreActions(true);
    }
  }

  protected navigateTabs(
    event: KeyboardEvent,
    movements: HTMLButtonElement,
    reconciliation: HTMLButtonElement,
  ): void {
    const tab = this.activeTab();
    switch (event.key) {
      case 'ArrowLeft':
      case 'ArrowRight':
        (tab === 'movements' ? reconciliation : movements).focus();
        this.selectTab(tab === 'movements' ? 'reconciliation' : 'movements');
        break;
      case 'Home':
        movements.focus();
        this.selectTab('movements');
        break;
      case 'End':
        reconciliation.focus();
        this.selectTab('reconciliation');
        break;
      default:
        return;
    }
    event.preventDefault();
  }

  protected async loadReconciliation(): Promise<void> {
    const scope = this.readScope;
    const version = this.loadVersion;
    if (
      this.activeTab() !== 'reconciliation' ||
      this.reconLoading() ||
      !scope ||
      this.destroyRef.destroyed ||
      scope.date !== this.selectedDate() ||
      scope.clinicId !== this.clinicId()
    ) {
      return;
    }
    const op = this.reconciliationOp.begin();
    this.reconNeedsRefresh.set(false);
    this.reconLoading.set(true);
    try {
      const result = await firstValueFrom(this.api.cashReconciliation(scope.date));
      if (this.isCurrentRead(scope, version, op) && !this.reconNeedsRefresh()) {
        this.reconciliation.set(result);
        this.reconError.set('');
      }
    } catch (err) {
      if (!this.isCurrentRead(scope, version, op) || this.reconNeedsRefresh()) return;
      if (noLongerAccessible(err)) this.reconciliation.set(null);
      this.reconError.set(errorMessage(err));
    } finally {
      if (this.ownsRead(scope, version, op)) this.reconLoading.set(false);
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
    this.confirmManualDiscard.set(false);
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
    this.manualDraftContext = this.recoveryContext();
    this.showManualModal.set(true);
  }

  protected requestCloseManualModal(): void {
    if (this.busy()) return;
    if (!this.pendingMovement() && this.manualForm.dirty) {
      this.confirmManualDiscard.set(true);
      return;
    }
    this.closeManualModal();
  }

  protected discardManualModal(): void {
    if (this.busy()) return;
    this.confirmManualDiscard.set(false);
    this.manualForm.reset();
    this.closeManualModal();
  }

  closeManualModal(): void {
    if (this.busy()) return;
    this.showManualModal.set(false);
  }

  async submitManualMovement(): Promise<void> {
    if (this.busy() || this.movementRecoveryUnreadable()) return;

    const existing = this.pendingMovement();
    const retry = existing !== null;
    const error = this.showManualModal() ? this.movementError : this.recoveryError;
    if (retry && this.pendingMovementContextMismatch()) {
      error.set('Volte ao gabinete do movimento anterior para recuperar o registo.');
      return;
    }
    if (!retry && this.manualDraftContextMismatch()) {
      error.set('Volte ao gabinete original antes de registar o movimento.');
      return;
    }
    const attempt = existing ?? this.prepareManualMovementAttempt();
    if (!attempt) return;

    const op = this.movementOp.begin();
    this.busy.set(true);
    this.notice.set('');
    error.set('');
    this.recoveryError.set('');
    const clinicId = this.currentClinicId();
    try {
      const movement = await firstValueFrom(this.api.addCashMovement(attempt.body, attempt.key));
      this.clearPendingMovement(attempt.key);
      if (!this.isActiveContext(op, clinicId)) {
        this.showManualModal.set(false);
        this.manualDraftContext = null;
        this.movementKey = crypto.randomUUID();
        return;
      }
      this.completeManualMovement(attempt, movement);
      await this.loadData();
    } catch (err) {
      this.reportManualMovementFailure(attempt, retry, err, error, op, clinicId);
    } finally {
      if (op.ownsBusy()) this.busy.set(false);
    }
  }

  private pendingMovementContextMismatch(): boolean {
    const pending = this.pendingMovementContext;
    if (!pending) return false;
    const current = this.recoveryContext();
    return !current || current.userId !== pending.userId || current.clinicId !== pending.clinicId;
  }

  private manualDraftContextMismatch(): boolean {
    const draft = this.manualDraftContext;
    if (!draft) return false;
    const current = this.recoveryContext();
    return !current || current.userId !== draft.userId || current.clinicId !== draft.clinicId;
  }

  private prepareManualMovementAttempt() {
    this.manualForm.markAllAsTouched();
    if (this.manualForm.invalid) return null;
    const val = this.manualForm.getRawValue();
    const attempt = {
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
        return null;
      }
    }
    this.pendingMovementContext = context;
    this.pendingMovement.set(attempt);
    return attempt;
  }

  private completeManualMovement(
    attempt: {
      body: {
        type: CashMovementType;
        amount: number;
        method: PaymentMethod;
        description: string;
      };
    },
    movement: { notice?: string | null; createdAt: string },
  ): void {
    this.showManualModal.set(false);
    this.manualDraftContext = null;
    this.notice.set(movement.notice || 'Movimento de caixa registado com sucesso.');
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
  }

  private reportManualMovementFailure(
    attempt: { key: string },
    retry: boolean,
    err: unknown,
    error: ReturnType<typeof signal<string>>,
    op: OperationTicket,
    clinicId: string | null,
  ): void {
    const active = this.isActiveContext(op, clinicId);
    if (definitelyRejectedMovement(err)) {
      if (!retry) this.clearPendingMovement(attempt.key);
      if (!active) return;
      error.set(
        retry
          ? errorMessage(err) + ' O resultado da tentativa anterior continua por confirmar.'
          : errorMessage(err),
      );
      return;
    }
    if (active) {
      error.set(
        'O resultado do movimento ficou por confirmar. Repita com a mesma chave para recuperar o registo sem o duplicar.',
      );
    }
  }

  protected async retryPendingMovement(): Promise<void> {
    if (!this.pendingMovement()) return;
    await this.submitManualMovement();
  }

  protected requestDiscardPendingMovement(): void {
    if (this.busy()) return;
    if (!this.pendingMovement() && !this.movementRecoveryUnreadable()) return;
    this.showDiscardConfirm.set(true);
  }

  protected cancelDiscardPendingMovement(): void {
    if (this.busy()) return;
    this.showDiscardConfirm.set(false);
  }

  protected confirmDiscardPendingMovement(): void {
    if (this.busy()) return;
    this.discardPendingMovement();
    this.showDiscardConfirm.set(false);
  }

  protected discardPendingMovement(): void {
    if (this.busy()) return;
    const context = this.pendingMovementContext ?? this.recoveryContext();
    if (context) {
      try {
        this.recoveryStore.discard(context.userId, context.clinicId);
      } catch {
        /* Storage is unavailable; local state still resets cleanly. */
      }
    }
    this.pendingMovement.set(null);
    this.pendingMovementContext = null;
    this.movementRecoveryUnreadable.set(false);
    this.movementError.set('');
    this.recoveryError.set('');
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
      if (attempt) {
        this.pendingMovement.set(attempt);
        this.pendingMovementContext = context;
      }
    } catch {
      this.pendingMovementContext = context;
      this.movementRecoveryUnreadable.set(true);
    }
  }

  private clearPendingMovement(key: string): void {
    const context = this.pendingMovementContext ?? this.recoveryContext();
    if (context && key) {
      try {
        this.recoveryStore.clear(context.userId, context.clinicId, key);
      } catch {
        /* Keep local clear even if browser storage fails. */
      }
    }
    if (this.pendingMovement()?.key === key) {
      this.pendingMovement.set(null);
      this.pendingMovementContext = null;
    }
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

  protected readonly printSummaryTitle = computed(() => {
    if (this.loading()) return 'A carregar o resumo do dia.';
    if (this.loadError()) {
      return 'Atualize os movimentos antes de imprimir: os valores apresentados estão desatualizados.';
    }
    if (!this.summary()) return 'Sem resumo disponível para imprimir.';
    return null;
  });

  openSummaryTicket(): void {
    if (this.summary() && !this.loading() && !this.loadError()) this.showSummaryTicket.set(true);
  }

  closeSummaryTicket(): void {
    this.showSummaryTicket.set(false);
  }
}

function isValidOpeningAmount(amount: number | null): amount is number {
  return (
    amount != null &&
    Number.isFinite(amount) &&
    amount >= 0 &&
    amount <= MAX_OPENING_AMOUNT &&
    Math.round(amount * 100) / 100 === amount
  );
}
