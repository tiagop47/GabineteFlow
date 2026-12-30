import { computed, signal, type WritableSignal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { CashState } from '../../core/cash-state';
import { ClinicOperation, OperationTicket } from '../../core/clinic-operation';
import { errorMessage } from '../../core/errors';
import { dateLabel, today } from '../../core/clinic-time';
import { CashOpeningStatus } from '../../core/models';

const MAX_OPENING_AMOUNT = 999_999.99;

export interface CashOpeningDeps {
  api: ClinicApi;
  cashState: CashState;
  busy: WritableSignal<boolean>;
  notice: WritableSignal<string>;
  selectedDate: WritableSignal<string>;
  clinicId: () => string | null;
  timeZone: () => string;
  reload: () => Promise<void>;
  op: ClinicOperation;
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

/** Opening dialog state and the confirm/day-rollover flow for the cash register. */
export class CashOpeningFlow {
  readonly showOpening = signal(false);
  readonly confirmOpeningDiscard = signal(false);
  readonly openingAmount = signal<number | null>(null);
  readonly openingFieldError = signal('');
  readonly openingError = signal('');
  readonly openingDayNotice = signal('');
  private readonly openingBaseline = signal<number | null>(null);
  readonly openingDirty = computed(() => this.openingAmount() !== this.openingBaseline());

  constructor(private readonly deps: CashOpeningDeps) {}

  startOpening(status: CashOpeningStatus): void {
    this.openingAmount.set(status.suggestedAmount || null);
    this.openingBaseline.set(this.openingAmount());
    this.confirmOpeningDiscard.set(false);
    this.openingFieldError.set('');
    this.openingError.set('');
    this.showOpening.set(true);
  }

  requestCloseOpening(): void {
    if (this.deps.busy()) return;
    if (this.openingDirty()) {
      this.confirmOpeningDiscard.set(true);
      return;
    }
    this.closeOpening();
  }

  discardOpening(): void {
    if (this.deps.busy()) return;
    this.confirmOpeningDiscard.set(false);
    this.closeOpening();
  }

  closeOpening(): void {
    if (this.deps.busy()) return;
    this.showOpening.set(false);
    this.openingError.set('');
  }

  updateOpeningAmount(input: HTMLInputElement): void {
    this.openingAmount.set(Number.isFinite(input.valueAsNumber) ? input.valueAsNumber : null);
    this.openingFieldError.set('');
  }

  openingDifference(status: CashOpeningStatus): number {
    const amount = this.openingAmount();
    return status.suggestedAmount == null || amount == null
      ? 0
      : Math.round((amount - status.suggestedAmount) * 100) / 100;
  }

  async confirmOpening(): Promise<void> {
    const status = this.deps.cashState.opening();
    if (this.deps.busy() || !this.showOpening() || !status || status.opened) return;
    const { date } = status;
    const amount = this.openingAmount();
    if (!isValidOpeningAmount(amount)) {
      this.openingFieldError.set(
        'Indique um valor entre 0 e 999 999,99 €, com até duas casas decimais.',
      );
      return;
    }
    this.openingFieldError.set('');
    const op = this.deps.op.begin();
    this.deps.busy.set(true);
    this.openingError.set('');
    this.openingDayNotice.set('');
    this.deps.notice.set('');
    const clinicId = this.deps.clinicId();
    try {
      const opened = await firstValueFrom(this.deps.api.openCashRegister(amount, date));
      if (!this.isActiveContext(op, clinicId)) return;
      if (date !== today(this.deps.timeZone())) {
        await this.refreshAfterOpeningDayChange(date, opened, op, clinicId);
        return;
      }
      this.deps.cashState.setOpening(opened);
      this.showOpening.set(false);
      this.deps.notice.set('Caixa aberta.');
      await this.deps.reload();
    } catch (err) {
      await this.recoverFromOpeningError(date, err, op, clinicId);
    } finally {
      if (op.ownsBusy()) this.deps.busy.set(false);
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
      (refreshed?.currentDate ?? today(this.deps.timeZone())) !== date ||
      (err instanceof HttpErrorResponse &&
        err.status === 409 &&
        err.error?.code === 'CashOpeningDateChanged');
    if (dayChanged) {
      await this.refreshAfterOpeningDayChange(date, refreshed, op, clinicId);
      return;
    }
    if (!refreshed) return;
    this.deps.cashState.setOpening(refreshed);
    if (refreshed.opened) {
      this.openingError.set('');
      await this.deps.reload();
    }
  }

  private async readOpeningDay(date: string): Promise<CashOpeningStatus | null> {
    try {
      const status = await firstValueFrom(this.deps.api.cashOpening(date));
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
    await this.deps.cashState.loadOpening({ force: true });
    if (!this.isActiveContext(op, clinicId)) return;
    const current = this.deps.cashState.opening();
    if (current) this.deps.selectedDate.set(current.date);
    if (current?.date === date && previous?.opened) {
      this.deps.notice.set('Caixa aberta.');
      await this.deps.reload();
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

  private isActiveContext(op: OperationTicket, clinicId: string | null): boolean {
    return op.current() && this.deps.clinicId() === clinicId;
  }
}
