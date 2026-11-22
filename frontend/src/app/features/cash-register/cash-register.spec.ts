import { registerLocaleData } from '@angular/common';
import localePt from '@angular/common/locales/pt';
import { LOCALE_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { CashReconciliationReport, CashRegisterSummary } from '../../core/models';
import { CashRegister } from './cash-register';

registerLocaleData(localePt);

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');

const summary = (date: string): CashRegisterSummary => ({
  date,
  totalFloat: 20,
  totalCashIncome: 30,
  totalCardIncome: 0,
  totalMbWayIncome: 0,
  totalBankTransferIncome: 0,
  totalOtherIncome: 0,
  totalIncome: 30,
  totalExpense: 0,
  totalWithdrawal: 0,
  expectedCashDrawer: 50,
  movements: [],
});

describe('Cash register availability', () => {
  const api = {
    cashRegisterSummary: vi.fn(),
    cashReconciliation: vi.fn(),
    cashOpening: vi.fn(),
    openCashRegister: vi.fn(),
    addCashMovement: vi.fn(),
    workspace: vi.fn(),
  };
  beforeEach(() => {
    vi.resetAllMocks();
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: vi.fn(),
    });
    api.workspace.mockReturnValue(of({ ticketWidthMm: 80 }));
    api.cashRegisterSummary.mockReturnValue(of(summary('2026-10-17')));
    api.cashOpening.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    TestBed.configureTestingModule({
      imports: [CashRegister],
      providers: [
        provideRouter([]),
        Session,
        { provide: LOCALE_ID, useValue: 'pt-PT' },
        { provide: ClinicApi, useValue: api },
      ],
    });
  });

  afterEach(() => {
    sessionStorage.clear();
    vi.restoreAllMocks();
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });

  it('usa o fuso do gabinete para a tabela e ambos os talões, incluindo a mudança de dia', async () => {
    TestBed.inject(Session).user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Asia/Tokyo',
    });
    const movement = {
      id: 'movement',
      type: 'Income' as const,
      method: 'Cash' as const,
      amount: 12,
      description: 'Material',
      createdAt: '2026-10-17T20:45:00Z',
      createdBy: 'op-1',
      appointmentId: null,
      patientId: null,
      patientName: null,
    };
    api.cashRegisterSummary.mockReturnValue(
      of({ ...summary('2026-10-18'), movements: [movement] }),
    );
    api.addCashMovement.mockReturnValue(of(movement));
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector('td[data-label="Hora"]')?.textContent).toContain('05:45');

    const page = fixture.componentInstance;
    page.openManualModal();
    page['manualForm'].setValue({
      type: 'Income',
      amount: 12,
      paymentMethod: 'Cash',
      notes: 'Material',
    });
    await page.submitManualMovement();
    const issued = page['activeTicket']()?.date;
    expect(issued).toMatch(/18.*05:45/);

    page['activeTicket'].set(null);
    page.printMovementReceipt(movement);
    expect(page['activeTicket']()?.date).toBe(issued);
  });

  it('identifies the printed document as a summary, not a recorded cash closure', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const print = Array.from(page.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Imprimir resumo do dia'),
    );
    expect(print).toBeDefined();
    print!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('gf-thermal-ticket')?.textContent).toContain('RESUMO DE CAIXA');
    expect(page.textContent).not.toContain('FECHO DE CAIXA DIÁRIO');
    expect(api.addCashMovement).not.toHaveBeenCalled();
    expect(api.openCashRegister).not.toHaveBeenCalled();
  });

  it('keeps a failed movement and its error inside the open dialog, and clears it on reopen', async () => {
    api.addCashMovement.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    const component = fixture.componentInstance;
    component.openManualModal();
    fixture.detectChanges();
    const form = (fixture.nativeElement as HTMLElement).querySelector('gf-dialog form')!;
    const amount = form.querySelector<HTMLInputElement>('[formControlName="amount"]')!;
    const notes = form.querySelector<HTMLInputElement>('[formControlName="notes"]')!;
    amount.value = '12.50';
    amount.dispatchEvent(new Event('input'));
    notes.value = 'Despesa de teste';
    notes.dispatchEvent(new Event('input'));
    await component.submitManualMovement();
    fixture.detectChanges();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('gf-dialog')!;
    expect(dialog.querySelector('[role="alert"]')?.textContent).toBeTruthy();
    expect(amount.value).toBe('12.50');
    expect(notes.value).toBe('Despesa de teste');
    component.closeManualModal();
    fixture.detectChanges();
    component.openManualModal();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('gf-dialog [role="alert"]')).toBeNull();
  });

  const closedYesterday = (date: string, opened = false) => ({
    date,
    opened,
    openedAmount: opened ? 45 : null,
    suggestedAmount: 50,
    difference: opened ? -5 : null,
    lastCloseDate: '2026-10-16',
    movementsSinceLastClose: false,
  });

  async function openingPage(status: ReturnType<typeof closedYesterday>) {
    api.cashOpening.mockReturnValue(of(status));
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    return fixture;
  }

  const todayIn = (fixture: { componentInstance: unknown }) =>
    (fixture.componentInstance as { selectedDate(): string }).selectedDate();

  it('asks to open the day with the last counted cash already suggested', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const date = todayIn(probe);
    const fixture = await openingPage(closedYesterday(date));
    const page = fixture.componentInstance as unknown as {
      startOpening(status: unknown): void;
      openingDifference(status: unknown): number;
      openingAmount: { (): number; set(value: number): void };
    };
    expect(fixture.nativeElement.textContent).toContain('ainda não foi aberta');
    const primaries = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('.primary'),
    );
    expect(primaries.map((b) => b.textContent?.trim())).toEqual(['Abrir caixa']);
    const headerRegister = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>(
        'gf-page-header button',
      ),
    ).find((b) => b.textContent?.includes('Registar movimento'));
    expect(headerRegister?.classList.contains('secondary')).toBe(true);

    const status = closedYesterday(date);
    page.startOpening(status);
    expect(page.openingAmount()).toBe(50);
    page.openingAmount.set(45.5);
    expect(page.openingDifference(status)).toBe(-4.5);
  });

  it('does not ask again once the day is open, and shows the difference', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const fixture = await openingPage(closedYesterday(todayIn(probe), true));
    expect(fixture.nativeElement.textContent).not.toContain('ainda não foi aberta');
    expect(fixture.nativeElement.textContent).toContain('difere');
  });

  it('shows local cash without waiting for XD and preserves it when reconciliation fails', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashReconciliation).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Saldo esperado na gaveta');
    api.cashReconciliation.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 503 })),
    );
    const tab = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('button'),
    ).find((b) => b.textContent?.includes('Comparação com o XD'))!;
    tab.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashReconciliation).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.textContent).toContain('Saldo esperado na gaveta');
    expect(fixture.nativeElement.textContent).toContain('Tentar novamente');
  });

  it('shows a skeleton with a status while loading, then an empty state without movements', async () => {
    const pending = new Subject<CashRegisterSummary>();
    api.cashRegisterSummary.mockReturnValue(pending);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('[role="status"].sr-only')?.textContent).toContain(
      'A carregar movimentos de caixa',
    );
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    pending.next(summary('2026-10-17'));
    pending.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('gf-skeleton')).toBeNull();
    expect(page.querySelector('gf-empty-state')?.textContent).toContain(
      'Nenhum movimento de caixa neste dia',
    );
  });

  it('shows a load failure as a danger alert with a retry that reloads', async () => {
    api.cashRegisterSummary.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 503 })),
    );
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    const retry = Array.from(page.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashRegisterSummary).toHaveBeenCalledTimes(2);
    expect(page.querySelector('gf-alert [role="alert"]')).toBeNull();
    expect(page.textContent).toContain('Saldo esperado na gaveta');
  });

  it('keeps the same day visible after saving, warns on failure and refreshes on retry', async () => {
    const pending = new Subject<CashRegisterSummary>();
    api.cashRegisterSummary.mockReturnValueOnce(of(summary('2026-10-17')));
    api.cashRegisterSummary.mockReturnValueOnce(pending);
    api.cashRegisterSummary.mockReturnValueOnce(
      of({ ...summary('2026-10-17'), expectedCashDrawer: 75 }),
    );
    api.addCashMovement.mockReturnValue(of({}));
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();

    const component = fixture.componentInstance;
    component.openManualModal();
    component['manualForm'].setValue({
      type: 'Expense',
      amount: 12,
      paymentMethod: 'Cash',
      notes: 'Material',
    });
    const saving = component.submitManualMovement();
    await Promise.resolve();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('A atualizar movimentos de caixa');
    expect(page.textContent).toContain('50,00');
    expect(page.querySelector('gf-skeleton')).toBeNull();
    expect(api.cashReconciliation).not.toHaveBeenCalled();

    pending.error(new HttpErrorResponse({ status: 503 }));
    await saving;
    fixture.detectChanges();
    expect(page.textContent).toContain('Os valores apresentados estão desatualizados');
    expect(page.textContent).toContain('50,00');
    const print = Array.from(page.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Imprimir resumo do dia'),
    )!;
    expect(print.disabled).toBe(true);

    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('Os valores apresentados estão desatualizados');
    expect(page.textContent).toContain('75,00');
    expect(print.disabled).toBe(false);
  });

  it('refreshes XD only on its tab and keeps its last comparison through a failed refresh', async () => {
    const pending = new Subject<CashReconciliationReport>();
    const day = summary('2026-10-17');
    api.cashReconciliation
      .mockReturnValueOnce(
        of({
          date: day.date,
          gabineteSummary: day,
          xdConnected: true,
          xdTotal: 66,
          xdTotalsByMethod: [],
          difference: 36,
          discrepancies: [],
        }),
      )
      .mockReturnValueOnce(pending);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    const component = fixture.componentInstance;

    component['selectTab']('reconciliation');
    await fixture.whenStable();
    component['selectTab']('movements');
    await component.loadData();
    expect(api.cashReconciliation).toHaveBeenCalledOnce();

    component['selectTab']('reconciliation');
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(api.cashReconciliation).toHaveBeenCalledTimes(2);
    expect(page.textContent).toContain('A atualizar a comparação com o XD');
    expect(page.textContent).toContain('66,00');
    expect(page.querySelector('gf-skeleton')).toBeNull();

    pending.error(new HttpErrorResponse({ status: 503 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('A comparação com o XD está desatualizada');
    expect(page.textContent).toContain('66,00');
    expect(api.cashRegisterSummary).toHaveBeenCalledTimes(2);
  });

  it('clears the previous clinic while loading and ignores a late refresh from it', async () => {
    const session = TestBed.inject(Session);
    session.establishmentId.set('clinic-a');
    const previous = new Subject<CashRegisterSummary>();
    const next = new Subject<CashRegisterSummary>();
    api.cashRegisterSummary
      .mockReturnValueOnce(of(summary('2026-10-17')))
      .mockReturnValueOnce(previous)
      .mockReturnValueOnce(next);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('50,00');
    const refresh = fixture.componentInstance.loadData();

    session.establishmentId.set('clinic-b');
    fixture.detectChanges();
    expect(page.textContent).not.toContain('50,00');
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    previous.next({ ...summary('2026-10-17'), expectedCashDrawer: 999 });
    await refresh;
    next.next({ ...summary('2026-10-17'), expectedCashDrawer: 75 });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('75,00');
    expect(page.textContent).not.toContain('999');
  });

  it('keeps one primary action in the header and the day picker labelled outside it', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const primaries = page.querySelectorAll('gf-page-header .primary');
    expect(primaries.length).toBe(1);
    expect(primaries[0].textContent).toContain('Registar movimento');
    const day = page.querySelector<HTMLInputElement>('input[type="date"]')!;
    expect(day.closest('gf-page-header')).toBeNull();
    expect(day.closest('label')?.textContent).toContain('Dia da caixa');
  });

  it('does not let an older response replace cash for the selected date', async () => {
    const older = new Subject<CashRegisterSummary>();
    const newer = new Subject<CashRegisterSummary>();
    api.cashRegisterSummary.mockReturnValueOnce(older).mockReturnValueOnce(newer);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    fixture.componentInstance['selectedDate'].set('2026-10-18');
    fixture.detectChanges();
    newer.next(summary('2026-10-18'));
    newer.complete();
    older.next({ ...summary('2026-10-17'), expectedCashDrawer: 999 });
    older.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('999');
    expect(fixture.nativeElement.textContent).toContain('Saldo esperado na gaveta');
  });

  it('persiste e reutiliza a mesma Idempotency-Key em resultado incerto (0/408), restaura após recarga e bloqueia descarte em voo', async () => {
    sessionStorage.clear();
    TestBed.inject(Session).user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    api.addCashMovement.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 408 })),
    );

    const first = TestBed.createComponent(CashRegister);
    first.detectChanges();
    await first.whenStable();
    first.componentInstance.openManualModal();
    first.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 18.5,
      paymentMethod: 'Cash',
      notes: 'Material de consumo',
    });
    await first.componentInstance.submitManualMovement();
    first.detectChanges();

    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
    const [firstBody, firstKey] = api.addCashMovement.mock.calls[0];
    expect(typeof firstKey).toBe('string');
    expect(firstKey.length).toBeGreaterThan(10);
    expect(first.componentInstance['pendingMovement']()).toEqual({
      key: firstKey,
      body: firstBody,
    });
    first.destroy();

    // Remount simulates page reload: pending movement is restored without auto-submitting.
    const inFlight = new Subject<unknown>();
    api.addCashMovement.mockReturnValueOnce(inFlight);
    const second = TestBed.createComponent(CashRegister);
    second.detectChanges();
    await second.whenStable();
    second.detectChanges();

    expect(api.addCashMovement).toHaveBeenCalledTimes(1);
    expect(second.componentInstance['pendingMovement']()).toEqual({
      key: firstKey,
      body: firstBody,
    });
    expect((second.nativeElement as HTMLElement).textContent).toContain('Repetir movimento');

    const retry = second.componentInstance['retryPendingMovement']();
    expect(api.addCashMovement).toHaveBeenCalledTimes(2);
    expect(api.addCashMovement.mock.calls[1]).toEqual([firstBody, firstKey]);

    // Discarding while in flight must be ignored.
    second.componentInstance['discardPendingMovement']();
    expect(second.componentInstance['pendingMovement']()).not.toBeNull();

    inFlight.next({
      id: 'mov-1',
      type: 'Expense',
      amount: 18.5,
      method: 'Cash',
      description: 'Material de consumo',
      createdAt: '2026-10-17T10:00:00Z',
      createdBy: 'op-1',
    });
    inFlight.complete();
    await retry;
    expect(second.componentInstance['pendingMovement']()).toBeNull();
  });

  it('mostra o aviso de caixa de amanhã devolvido pela API para movimentos manuais após o fecho', async () => {
    const nextDayNotice =
      'Caixa de hoje já fechada: movimento registado na caixa de amanhã, 21/11.';
    api.addCashMovement.mockReturnValueOnce(
      of({
        id: 'mov-next',
        type: 'Expense',
        amount: 12,
        method: 'Cash',
        description: 'Material após fecho',
        createdAt: '2026-11-20T19:30:00Z',
        createdBy: 'op-1',
        cashDate: '2026-11-21',
        notice: nextDayNotice,
      }),
    );

    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.componentInstance.openManualModal();
    fixture.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 12,
      paymentMethod: 'Cash',
      notes: 'Material após fecho',
    });
    await fixture.componentInstance.submitManualMovement();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain(nextDayNotice);
  });
});
