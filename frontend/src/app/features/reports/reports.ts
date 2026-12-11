import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { CommonModule, CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { ReloadProtection } from '../../core/app-update';
import { firstValueFrom, of, Subject, takeUntil } from 'rxjs';
import { Temporal } from '@js-temporal/polyfill';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { timeLabel, today, weekStart, localDate } from '../../core/clinic-time';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { ToastService } from '../../shared/ui/toast';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { Dialog } from '../../shared/dialog';
import {
  ActivityReport,
  BlindCashCloseResult,
  DailySummaryClient,
  DailySummaryReport,
} from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';
import { DonutSlice, UiDonut } from '../../shared/ui/donut';
import {
  UiAlert,
  UiButton,
  UiCard,
  UiEmptyState,
  UiField,
  UiSkeleton,
  UiTable,
} from '../../shared/ui/primitives';

interface ActivityPeriod {
  from: string;
  to: string;
}

function accessDenied(error: unknown): boolean {
  return error instanceof HttpErrorResponse && (error.status === 401 || error.status === 403);
}

function escapeCsvCell(raw: string, protectFormula = true): string {
  const safe = protectFormula && /^[=+\-@\t\r]/.test(raw) ? `'${raw}` : raw;
  return /[;"\r\n]/.test(safe) ? `"${safe.replaceAll('"', '""')}"` : safe;
}

function formatCsvAmount(value: number): string {
  return value.toFixed(2).replace('.', ',');
}

export function sortDailySummaryClients(
  clients: readonly DailySummaryClient[],
): DailySummaryClient[] {
  const named = clients.filter((c) => c.patientId !== null);
  const anonymous = clients.filter((c) => c.patientId === null);
  return [...named, ...anonymous];
}

export function buildDailySummaryCsv(report: DailySummaryReport, clinicName: string): string {
  const header = ['Data', 'Gabinete', 'Cliente', 'Conteúdo', 'Valor (€)']
    .map((h) => escapeCsvCell(h))
    .join(';');

  const rows = sortDailySummaryClients(report.byClient).map((client) => {
    const content = client.lines.map((line) => `${line.description} ×${line.quantity}`).join(' | ');
    return [
      escapeCsvCell(report.date, false),
      escapeCsvCell(clinicName),
      escapeCsvCell(client.patientName),
      escapeCsvCell(content),
      escapeCsvCell(formatCsvAmount(client.total), false),
    ].join(';');
  });

  const totalRow = [
    escapeCsvCell(report.date, false),
    escapeCsvCell(clinicName),
    escapeCsvCell('Total do dia'),
    '',
    escapeCsvCell(formatCsvAmount(report.revenue.total), false),
  ].join(';');

  return `\uFEFF${[header, ...rows, totalRow].join('\r\n')}\r\n`;
}

@Component({
  selector: 'gf-reports',
  imports: [
    UiCard,
    CommonModule,
    ReactiveFormsModule,
    CurrencyPipe,
    DatePipe,
    DecimalPipe,
    Icon,
    ThermalTicket,
    Dialog,
    PageHeader,
    UiAlert,
    UiButton,
    UiDonut,
    UiEmptyState,
    UiField,
    UiSkeleton,
    UiTable,
  ],
  templateUrl: './reports.html',
  styleUrls: ['./reports.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reports {
  private readonly api = inject(ClinicApi);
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

  // Tab 2: Activity Report State
  protected readonly actFrom = signal<string>(
    Temporal.PlainDate.from(this.cashDate()).with({ day: 1 }).toString(),
  );
  protected readonly actTo = signal<string>(this.cashDate());
  private readonly activityResult = signal<
    | (ActivityPeriod & {
        report: ActivityReport;
        updatedAt: string;
        version: number;
      })
    | null
  >(null);
  protected readonly activity = computed(() => {
    const result = this.activityResult();
    return result && this.isSelectedPeriod(result) ? result : null;
  });
  private readonly pendingActivity = signal<ActivityPeriod | null>(null);
  protected readonly loadingActivity = computed(() => {
    const pending = this.pendingActivity();
    return !!pending && this.isSelectedPeriod(pending);
  });
  private readonly activityFailure = signal<
    | (ActivityPeriod & {
        message: string;
        canRetry: boolean;
      })
    | null
  >(null);
  protected readonly activityError = computed(() => {
    const failure = this.activityFailure();
    return failure && this.isSelectedPeriod(failure) ? failure : null;
  });
  private readonly activityRequestVersion = signal(0);
  private readonly replaceActivityRequest = new Subject<void>();
  protected readonly canPrintActivity = computed(
    () => this.activity()?.version === this.activityRequestVersion(),
  );

  // Tab 3: Daily Summary State (Admin only)
  protected readonly dailyDate = signal<string>(today(this.session.timeZone()));
  private readonly dailySummaryResult = signal<{
    date: string;
    report: DailySummaryReport;
    updatedAt: string;
    version: number;
  } | null>(null);
  protected readonly dailySummary = computed(() => {
    const result = this.dailySummaryResult();
    return result && result.date === this.dailyDate() ? result : null;
  });
  private readonly pendingDailySummary = signal<string | null>(null);
  protected readonly loadingDailySummary = computed(
    () => this.pendingDailySummary() === this.dailyDate(),
  );
  private readonly dailySummaryFailure = signal<{
    date: string;
    message: string;
    canRetry: boolean;
  } | null>(null);
  protected readonly dailySummaryError = computed(() => {
    const failure = this.dailySummaryFailure();
    return failure && failure.date === this.dailyDate() ? failure : null;
  });
  private readonly dailySummaryRequestVersion = signal(0);
  private readonly replaceDailySummaryRequest = new Subject<void>();
  protected readonly canPrintDailySummary = computed(
    () =>
      this.session.isAdmin() && this.dailySummary()?.version === this.dailySummaryRequestVersion(),
  );
  protected readonly dailyClients = computed(() =>
    sortDailySummaryClients(this.dailySummary()?.report.byClient ?? []),
  );
  protected readonly dailyNamedClientsCount = computed(
    () => this.dailyClients().filter((client) => client.patientId !== null).length,
  );
  protected readonly dailyHasAnonymousClient = computed(() =>
    this.dailyClients().some((client) => client.patientId === null),
  );
  protected readonly dailyRevenueSlices = computed<DonutSlice[]>(() => {
    const rev = this.dailySummary()?.report.revenue;
    if (!rev) return [];
    const slices: DonutSlice[] = [
      { label: 'Artigos', value: rev.articles, tone: 'brand' },
      { label: 'Sessões', value: rev.sessions, tone: 'info' },
    ];
    if (rev.other > 0) {
      slices.push({ label: 'Outros', value: rev.other, tone: 'warning' });
    }
    return slices;
  });
  protected readonly dailySessionsSlices = computed<DonutSlice[]>(() => {
    const sess = this.dailySummary()?.report.sessions;
    if (!sess) return [];
    return [
      { label: 'Avulsas', value: sess.individual, tone: 'brand' },
      { label: 'Packs', value: sess.pack, tone: 'info' },
    ];
  });
  protected readonly canPrintActiveTab = computed(() => {
    const tab = this.activeTab();
    if (tab === 'cash-close') return this.cashConfirmed();
    if (tab === 'daily-summary') return this.canPrintDailySummary();
    return this.canPrintActivity();
  });

  constructor() {
    inject(ReloadProtection).register(() => this.hasUnsavedChanges(), this.destroyRef);
    effect(() => {
      if (this.session.hasModule('Reports') && this.activeTab() === 'activity') {
        untracked(() => {
          if (!this.activityResult() && !this.pendingActivity() && !this.activityFailure()) {
            void this.loadActivity();
          }
        });
      }
    });
    effect(() => {
      if (this.activeTab() === 'daily-summary') {
        if (!this.session.isAdmin()) {
          untracked(() => {
            this.dailySummaryResult.set(null);
            this.dailySummaryFailure.set(null);
            this.activeTab.set('cash-close');
          });
          return;
        }
        if (this.session.hasModule('Reports')) {
          untracked(() => {
            if (!this.dailySummary() && !this.loadingDailySummary() && !this.dailySummaryError()) {
              void this.loadDailySummary();
            }
          });
        }
      }
    });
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

  private isSelectedPeriod(period: ActivityPeriod): boolean {
    return period.from === this.actFrom() && period.to === this.actTo();
  }

  // Activity Report methods
  async loadActivity(): Promise<void> {
    if (this.loadingActivity()) return;
    const version = this.activityRequestVersion() + 1;
    this.activityRequestVersion.set(version);
    this.replaceActivityRequest.next();
    const from = this.actFrom();
    const to = this.actTo();
    this.pendingActivity.set({ from, to });
    this.activityFailure.set(null);
    try {
      const zone = this.session.timeZone();
      const start = Temporal.PlainDate.from(from).toZonedDateTime(zone).toInstant().toString();
      const end = Temporal.PlainDate.from(to)
        .add({ days: 1 })
        .toZonedDateTime(zone)
        .toInstant()
        .toString();
      const report = await firstValueFrom(
        this.api
          .activityReport(start, end)
          .pipe(takeUntil(this.replaceActivityRequest), takeUntilDestroyed(this.destroyRef)),
        { defaultValue: null },
      );
      if (version === this.activityRequestVersion() && report) {
        this.activityResult.set({ from, to, report, updatedAt: this.nowFormatted(), version });
      }
    } catch (err) {
      if (version !== this.activityRequestVersion()) return;
      const denied = accessDenied(err);
      if (denied) this.activityResult.set(null);
      this.activityFailure.set({ from, to, message: errorMessage(err), canRetry: !denied });
    } finally {
      if (version === this.activityRequestVersion()) this.pendingActivity.set(null);
    }
  }

  onActFromChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) this.actFrom.set(input.value);
  }

  onActToChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) this.actTo.set(input.value);
  }

  setRangeToday(): void {
    const date = today(this.session.timeZone());
    this.actFrom.set(date);
    this.actTo.set(date);
    void this.loadActivity();
  }

  setRangeThisWeek(): void {
    const date = today(this.session.timeZone());
    this.actFrom.set(weekStart(date));
    this.actTo.set(date);
    void this.loadActivity();
  }

  setRangeThisMonth(): void {
    const date = today(this.session.timeZone());
    this.actFrom.set(Temporal.PlainDate.from(date).with({ day: 1 }).toString());
    this.actTo.set(date);
    void this.loadActivity();
  }

  // Daily Summary methods (Admin only)
  async loadDailySummary(): Promise<void> {
    if (!this.session.isAdmin() || !this.session.hasModule('Reports')) return;
    if (this.loadingDailySummary()) return;
    const version = this.dailySummaryRequestVersion() + 1;
    this.dailySummaryRequestVersion.set(version);
    this.replaceDailySummaryRequest.next();
    const date = this.dailyDate();
    this.pendingDailySummary.set(date);
    this.dailySummaryFailure.set(null);
    this.dailySummaryResult.set(null);
    try {
      const report = await firstValueFrom(
        this.api
          .dailySummary(date)
          .pipe(takeUntil(this.replaceDailySummaryRequest), takeUntilDestroyed(this.destroyRef)),
        { defaultValue: null },
      );
      if (version === this.dailySummaryRequestVersion() && report) {
        this.dailySummaryResult.set({ date, report, updatedAt: this.nowFormatted(), version });
      }
    } catch (err) {
      if (version !== this.dailySummaryRequestVersion()) return;
      this.dailySummaryResult.set(null);
      this.dailySummaryFailure.set({
        date,
        message: errorMessage(err),
        canRetry: !accessDenied(err),
      });
    } finally {
      if (version === this.dailySummaryRequestVersion()) this.pendingDailySummary.set(null);
    }
  }

  onDailyDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    const current = this.dailyDate();
    if (!input.value) {
      input.value = current;
      return;
    }
    if (input.value === current) return;
    this.dailyDate.set(input.value);
    this.dailySummaryResult.set(null);
    this.dailySummaryFailure.set(null);
    void this.loadDailySummary();
  }

  exportDailySummaryCsv(): void {
    const current = this.dailySummary();
    if (!current || !this.canPrintDailySummary()) return;
    const clinicName = this.session.user()?.clinicName || 'GabineteFlow';
    const csv = buildDailySummaryCsv(current.report, clinicName);
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = `resumo-dia-${current.report.date}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }
}
