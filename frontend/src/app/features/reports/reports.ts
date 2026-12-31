import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  OnInit,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { ReloadProtection } from '../../core/app-update';
import { firstValueFrom, of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { CashState } from '../../core/cash-state';
import { timeLabel, today, localDate } from '../../core/clinic-time';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { ToastService } from '../../shared/ui/toast';
import { errorMessage } from '../../core/errors';
import { euros } from '../../core/format';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../domain/thermal-ticket';
import { Dialog } from '../../shared/dialog';
import { BlindCashCloseResult } from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';
import { UiAlert, UiButton, UiCard, UiField, UiSkeleton } from '../../shared/ui/primitives';
import { ReportsActivity } from './reports-activity';
import { ReportsDailySummary } from './reports-daily-summary';

function accessDenied(error: unknown): boolean {
  return error instanceof HttpErrorResponse && (error.status === 401 || error.status === 403);
}

@Component({
  selector: 'gf-reports',
  imports: [
    UiCard,
    CommonModule,
    ReactiveFormsModule,
    DatePipe,
    Icon,
    ThermalTicket,
    Dialog,
    PageHeader,
    UiAlert,
    UiButton,
    UiField,
    UiSkeleton,
    ReportsActivity,
    ReportsDailySummary,
  ],
  templateUrl: './reports.html',
  styleUrls: ['./reports.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reports implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly cashState = inject(CashState);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);

  protected readonly activeTab = signal<'cash-close' | 'activity' | 'daily-summary'>('cash-close');
  protected readonly busy = signal(false);
  protected readonly cashError = signal<{ message: string; canRetry: boolean } | null>(null);
  protected readonly departure = new DraftDeparture();
  private readonly toast = inject(ToastService);

  // Tab 1: Cash Close State
  protected readonly cashDate = signal<string>(today(this.session.timeZone()));
  protected readonly blindResult = signal<BlindCashCloseResult | null>(null);
  // The count form only opens after the API confirms the day has no saved close.
  protected readonly cashRead = signal<'loading' | 'closed' | 'absent' | 'error'>('loading');
  protected readonly showThermalClose = signal(false);
  protected readonly reopenReason = signal('');
  protected readonly cashConfirmed = computed(
    () => this.cashRead() === 'closed' && !!this.blindResult() && !this.busy(),
  );
  private cashRequestVersion = 0;

  protected readonly blindForm = inject(FormBuilder).nonNullable.group({
    countedCash: new FormControl<number | null>(null, [
      Validators.required,
      Validators.min(0),
      Validators.max(999999999.99),
    ]),
    countedCard: new FormControl<number | null>(null, [
      Validators.required,
      Validators.min(-999999999.99),
      Validators.max(999999999.99),
    ]),
    countedMbWay: new FormControl<number | null>(null, [
      Validators.required,
      Validators.min(-999999999.99),
      Validators.max(999999999.99),
    ]),
    notes: [''],
  });
  private readonly cashDrafts = new Map<string, ReturnType<typeof this.blindForm.getRawValue>>();

  // Child tab references for header actions and printable summary metadata
  protected readonly activityTab = viewChild(ReportsActivity);
  protected readonly dailySummaryTab = viewChild(ReportsDailySummary);

  protected readonly canPrintActivity = computed(() => this.activityTab()?.canPrint() ?? false);
  protected readonly activityPrintPeriod = computed(
    () => this.activityTab()?.printablePeriod() ?? null,
  );
  protected readonly canPrintDailySummary = computed(
    () => this.session.isAdmin() && (this.dailySummaryTab()?.canPrint() ?? false),
  );
  protected readonly dailySummaryPrintDate = computed(
    () => this.dailySummaryTab()?.printableDate() ?? null,
  );
  protected readonly canPrintActiveTab = computed(() => {
    const tab = this.activeTab();
    if (tab === 'cash-close') return this.cashConfirmed();
    if (tab === 'daily-summary') return this.canPrintDailySummary();
    return this.canPrintActivity();
  });

  constructor() {
    inject(ReloadProtection).register(() => this.hasUnsavedChanges(), this.destroyRef);
    effect(() => {
      if (this.activeTab() === 'daily-summary' && !this.session.isAdmin()) {
        untracked(() => {
          this.activeTab.set('cash-close');
        });
      }
    });
  }

  ngOnInit(): void {
    void this.loadCashClosure();
  }

  hasUnsavedChanges(): boolean {
    return (
      this.busy() ||
      this.blindForm.dirty ||
      this.cashDrafts.size > 0 ||
      !!this.reopenReason().trim()
    );
  }

  requestLeaveConfirmation() {
    if (this.busy()) {
      this.toast.show('Aguarde o fim da gravação', { duration: 4000 });
      return of(false);
    }
    return this.departure.request();
  }

  protected readonly euros = euros;

  protected signedEuros(value: number): string {
    const clean = Math.abs(value) < 0.005 ? 0 : value;
    return `${clean >= 0 ? '+' : ''}${euros(clean)}`;
  }

  protected closedAtLabel(instant: string): string {
    const zone = this.session.timeZone();
    const date = localDate(instant, zone).split('-').reverse().join('/');
    return `${date} ${timeLabel(instant, zone)}`;
  }

  /** A day already closed shows its saved result instead of an empty count. */
  private async loadCashClosure(): Promise<void> {
    if (!this.session.hasModule('Reports')) return;
    const requestVersion = ++this.cashRequestVersion;
    this.cashRead.set('loading');
    this.cashError.set(null);
    try {
      const saved = await firstValueFrom(this.api.cashClosure(this.cashDate()));
      if (requestVersion !== this.cashRequestVersion) return;
      this.setCashClosure(saved);
    } catch (err) {
      if (requestVersion !== this.cashRequestVersion) return;
      this.setCashError(err);
    }
  }

  private setCashClosure(saved: BlindCashCloseResult | null): void {
    this.blindResult.set(saved);
    this.cashRead.set(saved ? 'closed' : 'absent');
    if (saved) {
      this.cashDrafts.delete(this.cashDate());
      this.blindForm.reset();
    } else {
      this.reopenReason.set('');
    }
  }

  private setCashError(err: unknown, afterWrite = false): void {
    if (afterWrite && err instanceof HttpErrorResponse && err.status === 400) {
      this.cashError.set({ message: errorMessage(err), canRetry: false });
      return;
    }
    this.blindResult.set(null);
    this.cashRead.set('error');
    const canRetry = !accessDenied(err);
    const unknown =
      !(err instanceof HttpErrorResponse) ||
      err.status === 0 ||
      err.status === 408 ||
      err.status >= 500;
    const recovery =
      afterWrite && unknown ? ' Consulte o fecho guardado para confirmar o estado deste dia.' : '';
    this.cashError.set({ message: errorMessage(err) + recovery, canRetry });
  }

  retryCashRead(): void {
    if (this.cashRead() === 'error' && this.cashError()?.canRetry && !this.busy()) {
      void this.loadCashClosure();
    }
  }

  async reopenCashClose(): Promise<void> {
    const reason = this.reopenReason().trim();
    if (!reason || !this.cashConfirmed() || !this.session.isAdmin()) return;
    this.busy.set(true);
    this.cashError.set(null);
    this.showThermalClose.set(false);
    try {
      await firstValueFrom(this.api.reopenCashClosure(this.cashDate(), reason));
      this.setCashClosure(null);
      void this.cashState.loadOpening({ force: true });
    } catch (err) {
      this.setCashError(err, true);
    } finally {
      this.busy.set(false);
    }
  }

  onCashDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    const date = this.cashDate();
    if (this.busy() || !input.value) {
      input.value = date;
      return;
    }
    if (input.value === date) return;
    if (this.blindForm.dirty) this.cashDrafts.set(date, this.blindForm.getRawValue());
    this.cashDate.set(input.value);
    this.blindResult.set(null);
    this.showThermalClose.set(false);
    const draft = this.cashDrafts.get(input.value);
    this.blindForm.reset(draft);
    if (draft) this.blindForm.markAsDirty();
    this.reopenReason.set('');
    void this.loadCashClosure();
  }

  /** Only new closures are blocked: one stored by mistake must stay readable so it can be reopened. */
  protected isFutureCashDate(): boolean {
    return this.cashDate() > today(this.session.timeZone());
  }

  async submitBlindClose(): Promise<void> {
    if (this.cashRead() !== 'absent' || this.busy() || this.isFutureCashDate()) return;
    this.cashError.set(null);
    this.blindForm.markAllAsTouched();
    if (this.blindForm.invalid) return;
    const { countedCash, countedCard, countedMbWay, notes } = this.blindForm.getRawValue();
    if (countedCash === null || countedCard === null || countedMbWay === null) return;
    this.busy.set(true);

    try {
      const res = await firstValueFrom(
        this.api.blindCashClose({
          date: this.cashDate(),
          countedCash,
          countedCard,
          countedMbWay,
          notes,
        }),
      );
      this.setCashClosure(res);
      void this.cashState.loadOpening({ force: true });
    } catch (err) {
      this.setCashError(err, true);
    } finally {
      this.busy.set(false);
    }
  }

  getXdMethodAmount(methodKeyword: string): number {
    const totals = this.blindResult()?.reconciliation?.xdTotalsByMethod || [];
    const match = totals.find((t) =>
      t.methodName.toLowerCase().includes(methodKeyword.toLowerCase()),
    );
    return match ? match.total : 0;
  }

  nowFormatted(): string {
    return new Date().toLocaleString('pt-PT', { timeZone: this.session.timeZone() });
  }

  printA4(): void {
    if (!this.canPrintActiveTab()) return;
    window.print();
  }

  openThermalClose(): void {
    if (!this.cashConfirmed()) return;
    this.showThermalClose.set(true);
  }

  exportDailySummaryCsv(): void {
    this.dailySummaryTab()?.exportCsv();
  }
}
