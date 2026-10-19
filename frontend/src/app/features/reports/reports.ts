import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { CommonModule, DatePipe, DecimalPipe } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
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

  protected readonly blindForm = inject(FormBuilder).nonNullable.group({
    countedCash: [0, [Validators.required, Validators.min(0)]],
    countedCard: [0, [Validators.required, Validators.min(0)]],
    countedMbWay: [0, [Validators.required, Validators.min(0)]],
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

    // Auto-trigger initial cash reconciliation view
    effect(() => {
      const date = this.cashDate();
      if (this.session.hasModule('Reports')) {
        void this.loadInitialReconciliation(date);
      }
    });
  }

  async loadInitialReconciliation(date: string): Promise<void> {
    this.busy.set(true);
    try {
      // Run blind close with 0 to get expected figures ready
      const res = await firstValueFrom(
        this.api.blindCashClose({
          date,
          countedCash: this.blindForm.controls.countedCash.value,
          countedCard: this.blindForm.controls.countedCard.value,
          countedMbWay: this.blindForm.controls.countedMbWay.value,
          notes: this.blindForm.controls.notes.value,
        }),
      );
      this.blindResult.set(res);
    } catch (err) {
      this.error.set(errorMessage(err));
    } finally {
      this.busy.set(false);
    }
  }

  onCashDateChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.value) {
      this.cashDate.set(input.value);
    }
  }

  async submitBlindClose(): Promise<void> {
    if (this.blindForm.invalid || this.busy()) return;
    this.busy.set(true);
    this.error.set('');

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
      this.blindResult.set(res);
    } catch (err) {
      this.error.set(errorMessage(err));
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
    return new Date().toLocaleString('pt-PT');
  }

  printA4(): void {
    window.print();
  }

  openThermalClose(): void {
    this.showThermalClose.set(true);
  }

  // Activity Report methods
  async loadActivity(): Promise<void> {
    this.loadingActivity.set(true);
    this.error.set('');
    try {
      const start = `${this.actFrom()}T00:00:00Z`;
      const end = `${this.actTo()}T23:59:59Z`;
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
