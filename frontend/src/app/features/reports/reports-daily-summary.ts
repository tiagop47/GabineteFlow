import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { today } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { euros } from '../../core/format';
import { DailySummaryClient, DailySummaryReport } from '../../core/models';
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
  selector: 'gf-reports-daily-summary',
  imports: [
    DatePipe,
    UiAlert,
    UiButton,
    UiCard,
    UiDonut,
    UiEmptyState,
    UiField,
    UiSkeleton,
    UiTable,
  ],
  templateUrl: './reports-daily-summary.html',
  styleUrls: ['./reports-daily-summary.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReportsDailySummary implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);
  protected readonly euros = euros;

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

  readonly canPrint = computed(
    () =>
      this.session.isAdmin() && this.dailySummary()?.version === this.dailySummaryRequestVersion(),
  );
  readonly printableDate = computed(() => this.dailySummary()?.report.date ?? null);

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

  ngOnInit(): void {
    if (
      this.session.isAdmin() &&
      this.session.hasModule('Reports') &&
      this.dailySummaryRequestVersion() === 0
    ) {
      void this.loadDailySummary();
    }
  }

  private nowFormatted(): string {
    return new Date().toLocaleString('pt-PT', { timeZone: this.session.timeZone() });
  }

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

  exportCsv(): void {
    const current = this.dailySummary();
    if (!current || !this.canPrint()) return;
    const clinicName = this.session.user()?.clinicName || 'GabineteFlow';
    const csv = buildDailySummaryCsv(current.report, clinicName);
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = `resumo-dia-${current.report.date}.csv`;
    try {
      document.body.appendChild(link);
      link.click();
    } finally {
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
  }
}
