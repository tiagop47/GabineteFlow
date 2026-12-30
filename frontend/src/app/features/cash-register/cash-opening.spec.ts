import { signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { CashState } from '../../core/cash-state';
import { ClinicOperation } from '../../core/clinic-operation';
import { CashOpeningStatus } from '../../core/models';
import { today } from '../../core/clinic-time';
import { CashOpeningFlow } from './cash-opening';

const ZONE = 'Europe/Lisbon';

function closedDay(date: string, opened = false): CashOpeningStatus {
  return {
    date,
    opened,
    openedAmount: opened ? 45 : null,
    suggestedAmount: 50,
    difference: opened ? -5 : null,
    lastCloseDate: '2026-10-16',
    movementsSinceLastClose: false,
  };
}

function tracker(): ClinicOperation {
  let seq = 0;
  return {
    begin() {
      const mine = ++seq;
      return {
        current: () => mine === seq,
        ownsBusy: () => mine === seq,
      };
    },
    invalidate() {
      seq += 1;
    },
  };
}

function setup(status: CashOpeningStatus) {
  const opening = signal<CashOpeningStatus | null>(status);
  const api = { openCashRegister: vi.fn(), cashOpening: vi.fn() };
  const cashState = {
    opening,
    setOpening: vi.fn((next: CashOpeningStatus | null) => opening.set(next)),
    loadOpening: vi.fn(async () => opening()),
  };
  const busy = signal(false);
  const notice = signal('');
  const selectedDate = signal(status.date);
  const clinicId = signal<string | null>('clinic-1');
  const reload = vi.fn(async () => {});
  const op = tracker();
  const flow = new CashOpeningFlow({
    api: api as unknown as ClinicApi,
    cashState: cashState as unknown as CashState,
    busy,
    notice,
    selectedDate,
    clinicId: () => clinicId(),
    timeZone: () => ZONE,
    reload,
    op,
  });
  return { flow, api, cashState, busy, notice, selectedDate, clinicId, reload };
}

describe('CashOpeningFlow', () => {
  it('rejects blank, negative, fractional-cent and out-of-range amounts without calling the API', async () => {
    const date = today(ZONE);
    const { flow, api } = setup(closedDay(date));
    flow.startOpening(closedDay(date));
    for (const amount of [null, -1, 0.001, 1_000_000]) {
      flow.openingAmount.set(amount);
      await flow.confirmOpening();
      expect(flow.openingFieldError()).toContain('duas casas decimais');
    }
    expect(api.openCashRegister).not.toHaveBeenCalled();
  });

  it('opens the day, records the opening and reloads on success', async () => {
    const date = today(ZONE);
    const status = closedDay(date);
    const { flow, api, cashState, busy, notice, reload } = setup(status);
    const opened = { ...status, opened: true, openedAmount: 0 };
    api.openCashRegister.mockReturnValue(of(opened));
    flow.startOpening(status);
    flow.openingAmount.set(0);

    await flow.confirmOpening();

    expect(api.openCashRegister).toHaveBeenCalledExactlyOnceWith(0, date);
    expect(cashState.setOpening).toHaveBeenCalledWith(opened);
    expect(flow.showOpening()).toBe(false);
    expect(notice()).toBe('Caixa aberta.');
    expect(reload).toHaveBeenCalledOnce();
    expect(busy()).toBe(false);
  });

  it('asks for confirmation before discarding a dirty draft and closes when clean', () => {
    const date = today(ZONE);
    const status = closedDay(date);
    const { flow } = setup(status);

    flow.startOpening(status);
    flow.openingAmount.set(45.5);
    flow.requestCloseOpening();
    expect(flow.showOpening()).toBe(true);
    expect(flow.confirmOpeningDiscard()).toBe(true);
    flow.discardOpening();
    expect(flow.showOpening()).toBe(false);
    expect(flow.confirmOpeningDiscard()).toBe(false);
    expect(flow.openingError()).toBe('');

    flow.startOpening(status);
    flow.requestCloseOpening();
    expect(flow.showOpening()).toBe(false);
    expect(flow.confirmOpeningDiscard()).toBe(false);
  });

  it('moves to the new cash day when the opened date is no longer today', async () => {
    const oldDay = '2020-01-01';
    const newDay = closedDay(today(ZONE), true);
    const { flow, api, cashState, selectedDate, notice, reload } = setup(closedDay(oldDay));
    api.openCashRegister.mockReturnValue(
      of({ ...closedDay(oldDay), opened: true, openedAmount: 50 }),
    );
    cashState.loadOpening.mockImplementation(async () => {
      cashState.opening.set(newDay);
      return newDay;
    });
    flow.startOpening(closedDay(oldDay));

    await flow.confirmOpening();

    expect(cashState.loadOpening).toHaveBeenCalledWith({ force: true });
    expect(selectedDate()).toBe(newDay.date);
    expect(flow.showOpening()).toBe(false);
    expect(flow.openingAmount()).toBeNull();
    expect(flow.openingDayNotice()).toContain('O dia da caixa mudou');
    expect(notice()).toBe('');
    expect(reload).not.toHaveBeenCalled();
  });

  it('confirms an already-opened day after a lost POST response without refreshing twice', async () => {
    const date = today(ZONE);
    const status = closedDay(date);
    const opened = { ...status, opened: true, openedAmount: 27.25, currentDate: date };
    const { flow, api, cashState, reload } = setup(status);
    api.openCashRegister.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 408 })));
    api.cashOpening.mockReturnValue(of(opened));
    flow.startOpening(status);

    await flow.confirmOpening();

    expect(api.cashOpening).toHaveBeenCalledExactlyOnceWith(date);
    expect(cashState.setOpening).toHaveBeenCalledWith(opened);
    expect(flow.openingError()).toBe('');
    expect(flow.showOpening()).toBe(true);
    expect(reload).toHaveBeenCalledOnce();
  });

  it('ignores a late POST completion after the clinic changes mid-flight', async () => {
    const date = today(ZONE);
    const status = closedDay(date);
    const post = new Subject<CashOpeningStatus>();
    const { flow, api, cashState, busy, notice, clinicId } = setup(status);
    api.openCashRegister.mockReturnValue(post);
    flow.startOpening(status);
    const confirmation = flow.confirmOpening();
    await Promise.resolve();
    expect(busy()).toBe(true);

    clinicId.set('clinic-2');
    post.next({ ...status, opened: true });
    post.complete();
    await confirmation;

    expect(cashState.setOpening).not.toHaveBeenCalled();
    expect(notice()).toBe('');
    expect(flow.showOpening()).toBe(true);
    expect(busy()).toBe(false);
  });
});
