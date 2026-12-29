import { DatePipe, DecimalPipe } from '@angular/common';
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
import { Temporal } from '@js-temporal/polyfill';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { today, weekStart } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { euros } from '../../core/format';
import { ActivityReport } from '../../core/models';
import { UiAlert, UiButton, UiCard, UiSkeleton } from '../../shared/ui/primitives';

interface ActivityPeriod {
  from: string;
  to: string;
}

function accessDenied(error: unknown): boolean {
  return error instanceof HttpErrorResponse && (error.status === 401 || error.status === 403);
}

@Component({
  selector: 'gf-reports-activity',
  imports: [DatePipe, DecimalPipe, UiAlert, UiButton, UiCard, UiSkeleton],
  templateUrl: './reports-activity.html',
  styleUrls: ['./reports-activity.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReportsActivity implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly session = inject(Session);
  protected readonly euros = euros;

  protected averagePrice(revenue: number, count: number): string {
    return euros(count > 0 ? revenue / count : 0);
  }

  private readonly initialDate = today(this.session.timeZone());
  protected readonly actFrom = signal<string>(
    Temporal.PlainDate.from(this.initialDate).with({ day: 1 }).toString(),
  );
  protected readonly actTo = signal<string>(this.initialDate);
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

  readonly canPrint = computed(() => this.activity()?.version === this.activityRequestVersion());
  readonly printablePeriod = computed<ActivityPeriod | null>(() => {
    const result = this.activity();
    return result ? { from: result.from, to: result.to } : null;
  });

  ngOnInit(): void {
    if (this.session.hasModule('Reports') && this.activityRequestVersion() === 0) {
      void this.loadActivity();
    }
  }

  private isSelectedPeriod(period: ActivityPeriod): boolean {
    return period.from === this.actFrom() && period.to === this.actTo();
  }

  private nowFormatted(): string {
    return new Date().toLocaleString('pt-PT', { timeZone: this.session.timeZone() });
  }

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
}
