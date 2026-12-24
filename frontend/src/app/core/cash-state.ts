import { computed, effect, inject, Injectable, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Session } from './auth';
import { ClinicApi } from './clinic-api';
import { CashOpeningStatus } from './models';

/**
 * Central clinic-scoped financial/cash state shared across Cash Register, POS (Sales),
 * Sales History, and Reports so cash opening/closing status stays consistent and day-rollover
 * refreshes are never dropped by an in-flight read.
 */
@Injectable({ providedIn: 'root' })
export class CashState {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);

  readonly opening = signal<CashOpeningStatus | null>(null);
  readonly openingLoading = signal(false);
  readonly openingReadFailed = signal(false);
  readonly cashClosedToday = computed(() => {
    const status = this.opening();
    return status !== null && !status.opened;
  });
  /** Monotonic revision incremented on any cash open/close/reopen, movement, sale, or void. */
  readonly financeRevision = signal(0);

  private openingVersion = 0;
  private inFlightOpening: { epoch: number; promise: Promise<CashOpeningStatus | null> } | null =
    null;
  private lastContextKey: string | null = null;

  constructor() {
    effect(() => {
      // Reset clinic-scoped financial cache only when the active user/establishment actually changes.
      const key = `${this.currentEpoch()}:${this.currentEstablishment() ?? ''}`;
      untracked(() => {
        if (this.lastContextKey !== null && this.lastContextKey !== key) {
          this.reset();
        }
        this.lastContextKey = key;
      });
    });
  }

  private currentEpoch(): number {
    return typeof this.session.contextEpoch === 'function' ? this.session.contextEpoch() : 0;
  }

  private currentEstablishment(): string | null {
    return typeof this.session.establishmentId === 'function'
      ? this.session.establishmentId()
      : null;
  }

  reset(): void {
    this.openingVersion++;
    this.inFlightOpening = null;
    this.opening.set(null);
    this.openingLoading.set(false);
    this.openingReadFailed.set(false);
  }

  /**
   * Loads today's cash opening status.
   * - Concurrent non-forced calls coalesce onto the active request.
   * - Forced calls (e.g. after day rollover or close/reopen) always issue a fresh read and
   *   supersede any older in-flight response via monotonic versioning.
   */
  loadOpening(options?: { force?: boolean }): Promise<CashOpeningStatus | null> {
    if (typeof this.api.cashOpening !== 'function') {
      return Promise.resolve(null);
    }
    const epoch = this.currentEpoch();
    if (!options?.force && this.inFlightOpening && this.inFlightOpening.epoch === epoch) {
      return this.inFlightOpening.promise;
    }

    const version = ++this.openingVersion;
    this.openingLoading.set(true);

    const promise = this.runOpeningLoad(version, epoch);
    this.inFlightOpening = { epoch, promise };
    return promise;
  }

  private async runOpeningLoad(version: number, epoch: number): Promise<CashOpeningStatus | null> {
    try {
      const status = await firstValueFrom(this.api.cashOpening());
      if (this.openingVersion === version && this.currentEpoch() === epoch) {
        this.opening.set(status);
        this.openingReadFailed.set(false);
      }
      return status;
    } catch {
      if (this.openingVersion === version && this.currentEpoch() === epoch) {
        this.opening.set(null);
        this.openingReadFailed.set(true);
      }
      return null;
    } finally {
      if (this.openingVersion === version && this.currentEpoch() === epoch) {
        this.openingLoading.set(false);
      }
      if (this.inFlightOpening?.epoch === epoch && this.openingVersion === version) {
        this.inFlightOpening = null;
      }
    }
  }

  setOpening(status: CashOpeningStatus | null): void {
    this.openingVersion++;
    this.inFlightOpening = null;
    this.opening.set(status);
    this.openingReadFailed.set(false);
    this.openingLoading.set(false);
  }

  notifyFinancialMutation(): void {
    this.financeRevision.update((v) => v + 1);
  }
}
