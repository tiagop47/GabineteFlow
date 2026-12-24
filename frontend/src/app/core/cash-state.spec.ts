import { TestBed } from '@angular/core/testing';
import { Subject, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { Session } from './auth';
import { CashState } from './cash-state';
import { ClinicApi } from './clinic-api';
import { CashOpeningStatus } from './models';

const opening = (date: string, opened: boolean): CashOpeningStatus => ({
  date,
  currentDate: date,
  opened,
  openedAmount: opened ? 100 : null,
  suggestedAmount: 100,
  difference: 0,
  lastCloseDate: null,
  movementsSinceLastClose: false,
});

describe('CashState', () => {
  it('coalesces concurrent non-forced loadOpening calls', async () => {
    const subject = new Subject<CashOpeningStatus>();
    const cashOpening = vi.fn(() => subject.asObservable());

    TestBed.configureTestingModule({
      providers: [{ provide: ClinicApi, useValue: { cashOpening } }],
    });

    const state = TestBed.inject(CashState);
    const first = state.loadOpening();
    const second = state.loadOpening();

    expect(cashOpening).toHaveBeenCalledTimes(1);
    expect(state.openingLoading()).toBe(true);

    subject.next(opening('2026-12-24', true));
    subject.complete();

    const [a, b] = await Promise.all([first, second]);
    expect(a?.opened).toBe(true);
    expect(b?.opened).toBe(true);
    expect(state.opening()?.date).toBe('2026-12-24');
    expect(state.cashClosedToday()).toBe(false);
    expect(state.openingLoading()).toBe(false);
  });

  it('never drops a forced loadOpening during an active read and discards the stale response', async () => {
    const stale = new Subject<CashOpeningStatus>();
    const fresh = new Subject<CashOpeningStatus>();
    const cashOpening = vi
      .fn()
      .mockReturnValueOnce(stale.asObservable())
      .mockReturnValueOnce(fresh.asObservable());

    TestBed.configureTestingModule({
      providers: [{ provide: ClinicApi, useValue: { cashOpening } }],
    });

    const state = TestBed.inject(CashState);
    const oldPromise = state.loadOpening();
    const forcedPromise = state.loadOpening({ force: true });

    expect(cashOpening).toHaveBeenCalledTimes(2);

    // Fresh response arrives first, then stale response arrives later and must be ignored.
    fresh.next(opening('2026-12-25', false));
    fresh.complete();
    await forcedPromise;

    stale.next(opening('2026-12-24', true));
    stale.complete();
    await oldPromise;

    expect(state.opening()?.date).toBe('2026-12-25');
    expect(state.cashClosedToday()).toBe(true);
    expect(state.openingReadFailed()).toBe(false);
  });

  it('clears state and ignores in-flight responses when contextEpoch changes', async () => {
    const inFlight = new Subject<CashOpeningStatus>();
    const cashOpening = vi.fn(() => inFlight.asObservable());

    TestBed.configureTestingModule({
      providers: [{ provide: ClinicApi, useValue: { cashOpening } }],
    });

    const session = TestBed.inject(Session);
    const state = TestBed.inject(CashState);
    TestBed.flushEffects();

    const pending = state.loadOpening();
    session.selectEstablishment('clinic-b');
    TestBed.flushEffects();

    inFlight.next(opening('2026-12-24', true));
    inFlight.complete();
    await pending;

    expect(state.opening()).toBeNull();
    expect(state.openingLoading()).toBe(false);
  });

  it('marks openingReadFailed on error and recovers on setOpening', async () => {
    const cashOpening = vi.fn(() => throwError(() => new Error('offline')));

    TestBed.configureTestingModule({
      providers: [{ provide: ClinicApi, useValue: { cashOpening } }],
    });

    const state = TestBed.inject(CashState);
    await state.loadOpening();

    expect(state.openingReadFailed()).toBe(true);
    expect(state.cashClosedToday()).toBe(false);

    state.setOpening(opening('2026-12-24', true));
    expect(state.openingReadFailed()).toBe(false);
    expect(state.opening()?.opened).toBe(true);
  });
});
