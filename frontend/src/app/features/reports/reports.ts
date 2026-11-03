import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { CommonModule, DatePipe, DecimalPipe } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Temporal } from '@js-temporal/polyfill';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { ThermalTicket } from '../../shared/thermal-ticket';
import { ActivityReport, BlindCashCloseResult } from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';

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
  protected readonly cashDate = signal<string>(new Date().toISOString().substring(0, 10));
  protected readonly blindResult = signal<BlindCashCloseResult | null>(null);
  protected readonly showThermalClose = signal(false);
  protected readonly reopenReason = signal('');
  private cashRequestVersion = 0;

  protected readonly blindForm = inject(FormBuilder).nonNullable.group({
    countedCash: [0, [Validators.required, Validators.min(0)]],
    countedCard: [
      0,
      [Validators.required, Validators.min(-999999999.99), Validators.max(999999999.99)],
    ],
    countedMbWay: [
      0,
      [Validators.required, Validators.min(-999999999.99), Validators.max(999999999.99)],
    ],
    notes: [''],
  });

  // Tab 2: Activity Report State
  protected readonly actFrom = signal<string>(
    new Date(new Date().getFullYear(), new Date().getMonth(), 1).toISOString().substring(0, 10),
  );
  protected readonly actTo = signal<string>(new Date().toISOString().substring(0, 10));
  protected readonly activity = signal<ActivityReport | null>(null);
  protected readonly loadingActivity = signal(false);

  constructor() {
    effect(() => {
      // Auto-load activity when switching to activity tab if empty
      if (
        this.session.hasModule('Reports') &&
        this.activeTab() === 'activity' &&
        !this.activity()
      ) {
        void this.loadActivity();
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
    const requestVersion = ++this.cashRequestVersion;
    this.busy.set(true);
    this.error.set('');
    this.blindResult.set(null);
    this.showThermalClose.set(false);

    try {
      const val = this.blindForm.getRawValue();
      const res = await firstValueFrom(
        this.api.blindCashClose({
          date: this.cashDate(),
          countedCash: val.countedCash,
          countedCard: val.countedCard,
          countedMbWay: val.countedMbWay,
          notes: val.notes,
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
    return new Date().toLocaleString('pt-PT');
  }

  printA4(): void {
    if (this.activeTab() === 'cash-close' && (!this.blindResult() || this.busy())) return;
    window.print();
  }

  openThermalClose(): void {
    if (!this.blindResult() || this.busy()) return;
    this.showThermalClose.set(true);
  }

  // Activity Report methods
  async loadActivity(): Promise<void> {
    this.loadingActivity.set(true);
    this.error.set('');
    try {
      const zone = this.session.timeZone();
      const start = Temporal.PlainDate.from(this.actFrom())
        .toZonedDateTime(zone)
        .toInstant()
        .toString();
      const end = Temporal.PlainDate.from(this.actTo())
        .add({ days: 1 })
        .toZonedDateTime(zone)
        .toInstant()
        .toString();
      const rep = await firstValueFrom(this.api.activityReport(start, end));
      this.activity.set(rep);
    } catch (err) {
      this.error.set(errorMessage(err));
    } finally {
      this.loadingActivity.set(false);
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
    const today = new Date().toISOString().substring(0, 10);
    this.actFrom.set(today);
    this.actTo.set(today);
    void this.loadActivity();
  }

  setRangeThisWeek(): void {
    const now = new Date();
    const day = now.getDay() || 7;
    const monday = new Date(now);
    monday.setDate(now.getDate() - day + 1);
    this.actFrom.set(monday.toISOString().substring(0, 10));
    this.actTo.set(now.toISOString().substring(0, 10));
    void this.loadActivity();
  }

  setRangeThisMonth(): void {
    const now = new Date();
    const firstDay = new Date(now.getFullYear(), now.getMonth(), 1).toISOString().substring(0, 10);
    this.actFrom.set(firstDay);
    this.actTo.set(now.toISOString().substring(0, 10));
    void this.loadActivity();
  }
}
