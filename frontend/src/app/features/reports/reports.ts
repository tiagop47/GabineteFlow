import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { CommonModule, DatePipe, DecimalPipe } from '@angular/common';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Temporal } from '@js-temporal/polyfill';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { today, weekStart } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { ActivityReport, BlindCashCloseResult } from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';
import { UiField } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-reports',
  imports: [
    CommonModule,
    ReactiveFormsModule,
    DatePipe,
    DecimalPipe,
    Icon,
    ThermalTicket,
    PageHeader,
    UiField,
  ],
  templateUrl: './reports.html',
  styleUrls: ['./reports.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reports {
  private readonly api = inject(ClinicApi);
  protected readonly session = inject(Session);

  protected readonly activeTab = signal<'cash-close' | 'activity'>('cash-close');
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  // Tab 1: Cash Close State
  protected readonly cashDate = signal<string>(today(this.session.timeZone()));
  protected readonly blindResult = signal<BlindCashCloseResult | null>(null);
  protected readonly showThermalClose = signal(false);
  protected readonly reopenReason = signal('');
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

  // Tab 2: Activity Report State
  protected readonly actFrom = signal<string>(
    Temporal.PlainDate.from(this.cashDate()).with({ day: 1 }).toString(),
  );
  protected readonly actTo = signal<string>(this.cashDate());
  private readonly activityResult = signal<{
    from: string;
    to: string;
    report: ActivityReport;
  } | null>(null);
  protected readonly activity = computed(() => {
    const result = this.activityResult();
    return result?.from === this.actFrom() && result.to === this.actTo() ? result : null;
  });
  protected readonly loadingActivity = signal(false);
  protected readonly activityError = signal('');
  private activityRequestVersion = 0;

  constructor() {
    effect(() => {
      if (this.session.hasModule('Reports') && this.activeTab() === 'activity') {
        untracked(() => {
          if (!this.activityResult() && !this.loadingActivity()) void this.loadActivity();
        });
      }
    });
    void this.loadCashClosure();
  }

  /** A day already closed shows its saved result instead of an empty count. */
  private async loadCashClosure(): Promise<void> {
    if (!this.session.hasModule('Reports')) return;
    const requestVersion = ++this.cashRequestVersion;
    try {
      const saved = await firstValueFrom(this.api.cashClosure(this.cashDate()));
      if (requestVersion === this.cashRequestVersion) this.blindResult.set(saved);
    } catch (err) {
      if (requestVersion === this.cashRequestVersion) this.error.set(errorMessage(err));
    }
  }

  async reopenCashClose(): Promise<void> {
    const reason = this.reopenReason().trim();
    if (!reason || this.busy()) return;
    const requestVersion = ++this.cashRequestVersion;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.api.reopenCashClosure(this.cashDate(), reason));
      if (requestVersion !== this.cashRequestVersion) return;
      this.blindResult.set(null);
      this.showThermalClose.set(false);
      this.reopenReason.set('');
      this.blindForm.reset();
    } catch (err) {
      if (requestVersion === this.cashRequestVersion) this.error.set(errorMessage(err));
    } finally {
      if (requestVersion === this.cashRequestVersion) this.busy.set(false);
    }
  }

  onCashDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value && input.value !== this.cashDate()) {
      // Invalidate in-flight responses, including a switch away from and back to the same date.
      this.cashRequestVersion++;
      this.cashDate.set(input.value);
      this.blindResult.set(null);
      this.showThermalClose.set(false);
      this.blindForm.reset();
      this.reopenReason.set('');
      this.error.set('');
      this.busy.set(false);
      void this.loadCashClosure();
    }
  }

  async submitBlindClose(): Promise<void> {
    if (this.blindForm.invalid || this.busy()) return;
    const { countedCash, countedCard, countedMbWay, notes } = this.blindForm.getRawValue();
    if (countedCash === null || countedCard === null || countedMbWay === null) return;
    const requestVersion = ++this.cashRequestVersion;
    this.busy.set(true);
    this.error.set('');
    this.blindResult.set(null);
    this.showThermalClose.set(false);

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
      if (requestVersion === this.cashRequestVersion) this.blindResult.set(res);
    } catch (err) {
      if (requestVersion === this.cashRequestVersion) this.error.set(errorMessage(err));
    } finally {
      if (requestVersion === this.cashRequestVersion) this.busy.set(false);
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
    if (this.activeTab() === 'cash-close' && (!this.blindResult() || this.busy())) return;
    if (this.activeTab() === 'activity' && !this.activity()) return;
    window.print();
  }

  openThermalClose(): void {
    if (!this.blindResult() || this.busy()) return;
    this.showThermalClose.set(true);
  }

  // Activity Report methods
  async loadActivity(): Promise<void> {
    const requestVersion = ++this.activityRequestVersion;
    const from = this.actFrom();
    const to = this.actTo();
    this.activityResult.set(null);
    this.loadingActivity.set(true);
    this.activityError.set('');
    try {
      const zone = this.session.timeZone();
      const start = Temporal.PlainDate.from(from).toZonedDateTime(zone).toInstant().toString();
      const end = Temporal.PlainDate.from(to)
        .add({ days: 1 })
        .toZonedDateTime(zone)
        .toInstant()
        .toString();
      const report = await firstValueFrom(this.api.activityReport(start, end));
      if (requestVersion === this.activityRequestVersion)
        this.activityResult.set({ from, to, report });
    } catch (err) {
      if (requestVersion === this.activityRequestVersion) this.activityError.set(errorMessage(err));
    } finally {
      if (requestVersion === this.activityRequestVersion) this.loadingActivity.set(false);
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
}
