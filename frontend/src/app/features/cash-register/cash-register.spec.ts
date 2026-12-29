import { registerLocaleData } from '@angular/common';
import localePt from '@angular/common/locales/pt';
import { LOCALE_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { CashState } from '../../core/cash-state';
import { CashReconciliationReport, CashRegisterSummary } from '../../core/models';
import { CashMovementRecoveryStore } from './cash-movement-recovery';
import { CashRegister } from './cash-register';
import { ReloadProtection } from '../../core/app-update';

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

  it('CX-108 applies the description limit and associates the specific error with the field', () => {
    const fixture = TestBed.createComponent(CashRegister);
    const page = fixture.componentInstance;
    page.openManualModal();
    const notes = page['manualForm'].controls.notes;
    notes.setValue('a'.repeat(201));
    notes.markAsTouched();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const input = root.querySelector<HTMLInputElement>('[formcontrolname="notes"]')!;
    expect(input.maxLength).toBe(200);
    expect(input.getAttribute('aria-invalid')).toBe('true');
    const ids = input.getAttribute('aria-describedby')!.split(' ');
    expect(
      ids.some((id) => root.querySelector('#' + id)?.textContent?.includes('200 caracteres')),
    ).toBe(true);
    expect(api.addCashMovement).not.toHaveBeenCalled();
  });

  it('CX-112 shows a separate opening read error and retries without blocking cash movements', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Não foi possível verificar a abertura');
    expect(root.textContent).toContain('Registar movimento');
    api.cashOpening.mockReturnValue(
      of({ opened: false, date: fixture.componentInstance['selectedDate']() }),
    );
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Verificar abertura novamente')!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashOpening).toHaveBeenCalledTimes(2);
    expect(api.cashRegisterSummary).toHaveBeenCalledOnce();
    expect(root.textContent).toContain('Abrir caixa');
  });

  it('protects a cash draft and a pending movement from an app reload', () => {
    const fixture = TestBed.createComponent(CashRegister);
    const page = fixture.componentInstance;
    const protection = TestBed.inject(ReloadProtection);
    expect(protection.blocked()).toBe(false);
    page['showManualModal'].set(true);
    page['manualForm'].markAsDirty();
    expect(protection.blocked()).toBe(true);
    page['showManualModal'].set(false);
    expect(protection.blocked()).toBe(false);
    page['movementRecoveryUnreadable'].set(true);
    expect(protection.blocked()).toBe(true);
    fixture.destroy();
    expect(protection.blocked()).toBe(false);
  });

  it.each([
    { modules: [], mentionsXd: false },
    { modules: ['XdSync'], mentionsXd: true },
  ])(
    'só diz que as faturas são emitidas no XD quando o módulo XD está ativo ($modules)',
    ({ modules, mentionsXd }) => {
      TestBed.inject(Session).user.set({
        id: 'op-1',
        name: 'Ana',
        roles: ['Reception'],
        clinicId: 'clinic-1',
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        activeModules: modules,
      });
      const fixture = TestBed.createComponent(CashRegister);
      fixture.detectChanges();
      const header = (fixture.nativeElement as HTMLElement).querySelector('gf-page-header')!;
      expect(header.textContent).toContain('Movimentos de caixa do dia.');
      expect(header.textContent?.includes('As faturas são emitidas no XD.')).toBe(mentionsXd);
    },
  );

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

  function button(container: ParentNode, text: string): HTMLButtonElement {
    return Array.from(container.querySelectorAll<HTMLButtonElement>('button')).find(
      (control) => control.textContent?.trim() === text,
    )!;
  }

  it('rejects blank, out-of-range and fractional-cent openings and accepts explicit zero', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const status = closedYesterday(todayIn(probe));
    probe.destroy();
    const fixture = await openingPage(status);
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Abrir caixa').click();
    fixture.detectChanges();
    const dialog = page.querySelector('gf-dialog')!;
    const input = dialog.querySelector<HTMLInputElement>('input[type=number]')!;
    expect(input.inputMode).toBe('decimal');
    const confirm = button(dialog, 'Confirmar abertura');
    expect(input.value).toBe('50');
    for (const value of ['', '-1', '1000000', '0.001']) {
      input.value = value;
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      confirm.click();
      fixture.detectChanges();
      expect(api.openCashRegister).not.toHaveBeenCalled();
      expect(
        dialog.querySelector('#' + input.getAttribute('aria-describedby'))?.textContent,
      ).toContain('duas casas decimais');
    }

    api.openCashRegister.mockReturnValue(of({ ...status, opened: true, openedAmount: 0 }));
    input.value = '0';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    confirm.click();
    await fixture.whenStable();
    expect(api.openCashRegister).toHaveBeenCalledExactlyOnceWith(0, status.date);
  });

  it('starts blank when the previous closing amount is zero', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const status = { ...closedYesterday(todayIn(probe)), suggestedAmount: 0 };
    probe.destroy();
    const fixture = await openingPage(status);
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Abrir caixa').click();
    fixture.detectChanges();
    expect(page.querySelector<HTMLInputElement>('gf-dialog input')?.value).toBe('');
  });

  it.each([0, 409])(
    'shows the confirmed opening amount and refreshes the summary after POST returns %s',
    async (httpStatus) => {
      const probe = TestBed.createComponent(CashRegister);
      const status = closedYesterday(todayIn(probe));
      probe.destroy();
      const fixture = await openingPage(status);
      const page = fixture.nativeElement as HTMLElement;
      api.openCashRegister.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: httpStatus })),
      );
      api.cashOpening.mockReturnValue(of({ ...status, opened: true, openedAmount: 27.25 }));
      const reads = api.cashRegisterSummary.mock.calls.length;
      button(page, 'Abrir caixa').click();
      fixture.detectChanges();
      button(page.querySelector('gf-dialog')!, 'Confirmar abertura').click();
      await fixture.whenStable();
      fixture.detectChanges();

      const dialog = page.querySelector('gf-dialog')!;
      expect(dialog.textContent).toContain('A caixa já está aberta');
      expect(dialog.textContent).toContain('27,25');
      expect(dialog.querySelector('form')).toBeNull();
      expect(api.cashRegisterSummary).toHaveBeenCalledTimes(reads + 1);
    },
  );

  it('excludes XD from the ticket until reconciliation for the new read succeeds', async () => {
    const day = summary('2026-10-17');
    const report: CashReconciliationReport = {
      date: day.date,
      gabineteSummary: day,
      xdConnected: true,
      xdTotal: day.totalIncome,
      xdTotalsByMethod: [],
      difference: 0,
      discrepancies: [],
    };
    const pending = new Subject<CashReconciliationReport>();
    api.cashReconciliation
      .mockReturnValueOnce(of(report))
      .mockReturnValueOnce(pending)
      .mockReturnValueOnce(of({ ...report, gabineteSummary: { ...day, totalIncome: 20 } }))
      .mockReturnValueOnce(of(report));
    const fixture = TestBed.createComponent(CashRegister);
    const page = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const print = () => {
      button(page, 'Imprimir resumo do dia').click();
      fixture.detectChanges();
      return page.querySelector('gf-thermal-ticket')!;
    };
    fixture.detectChanges();
    await settle();
    button(page, 'Comparação com o XD').click();
    await settle();
    expect(print().textContent).toContain('CAIXA E XD RECONCILIADOS');

    await fixture.componentInstance.loadData();
    fixture.detectChanges();
    expect(page.querySelector('gf-thermal-ticket')).toBeNull();
    const ticket = print();
    expect(ticket.textContent).not.toContain('CAIXA E XD RECONCILIADOS');
    pending.error(new HttpErrorResponse({ status: 503 }));
    await settle();
    expect(ticket.textContent).not.toContain('CAIXA E XD RECONCILIADOS');

    button(page, 'Tentar novamente').click();
    await settle();
    expect(ticket.textContent).not.toContain('CAIXA E XD RECONCILIADOS');

    await fixture.componentInstance.loadData();
    await settle();
    expect(print().textContent).toContain('CAIXA E XD RECONCILIADOS');
  });

  async function recoveredPage() {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, page: fixture.nativeElement as HTMLElement };
  }

  function movementRecovery() {
    TestBed.inject(Session).user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    return TestBed.inject(CashMovementRecoveryStore);
  }

  it.each([503, 403])(
    'shows an exterior error when repeating a movement returns %s',
    async (status) => {
      const recovery = movementRecovery();
      const body = {
        type: 'Expense',
        amount: 12,
        description: 'Material',
        method: 'Cash',
      } as const;
      recovery.save('op-1', 'clinic-1', { key: 'journal-key', body });
      api.addCashMovement.mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
      const { fixture, page } = await recoveredPage();
      button(page, 'Repetir movimento').click();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(api.addCashMovement).toHaveBeenCalledExactlyOnceWith(body, 'journal-key');
      expect(page.querySelector('gf-dialog')).toBeNull();
      expect(page.querySelector('gf-alert [role="alert"]')?.textContent?.trim()).toBeTruthy();
      expect(recovery.read('op-1', 'clinic-1')).toEqual({ key: 'journal-key', body });
      expect(page.textContent).toContain('Repetir movimento');
    },
  );

  it('recusa repetir um movimento pendente de outro gabinete sem chamar a API', async () => {
    const recovery = movementRecovery();
    const body = {
      type: 'Expense',
      amount: 12,
      description: 'Material',
      method: 'Cash',
    } as const;
    recovery.save('op-1', 'clinic-1', { key: 'journal-key', body });
    const { fixture, page } = await recoveredPage();

    TestBed.inject(Session).selectEstablishment('clinic-2');
    await fixture.componentInstance['retryPendingMovement']();
    fixture.detectChanges();

    expect(api.addCashMovement).not.toHaveBeenCalled();
    expect(fixture.componentInstance['recoveryError']()).toBe(
      'Volte ao gabinete do movimento anterior para recuperar o registo.',
    );
    expect(page.textContent).toContain('Volte ao gabinete do movimento anterior');
    expect(fixture.componentInstance['pendingMovement']()).toEqual({
      key: 'journal-key',
      body,
    });
    expect(recovery.read('op-1', 'clinic-1')).toEqual({ key: 'journal-key', body });
  });

  it('blocks both entry buttons for unreadable recovery until discard is confirmed', async () => {
    const recovery = movementRecovery();
    sessionStorage.setItem('gabineteflow.cash-movement-recovery.v1:op-1:clinic-1', '{');
    const { fixture, page } = await recoveredPage();
    const normal = button(page, 'Registar movimento');
    const empty = button(page, 'Registar o primeiro movimento');
    expect(normal.disabled).toBe(true);
    expect(empty.disabled).toBe(true);
    button(page, 'Descartar').click();
    fixture.detectChanges();
    button(page.querySelector('gf-dialog')!, 'Descartar movimento').click();
    fixture.detectChanges();
    expect(recovery.read('op-1', 'clinic-1')).toBeNull();
    expect(normal.disabled).toBe(false);
    expect(empty.disabled).toBe(false);
  });

  it('wraps a maximum-length description and confirms discard within the movement dialog', async () => {
    const recovery = movementRecovery();
    const description = 'X'.repeat(200);
    recovery.save('op-1', 'clinic-1', {
      key: 'journal-key',
      body: { type: 'Expense', amount: 12, description, method: 'Cash' },
    });
    const { fixture, page } = await recoveredPage();
    button(page, 'Registar movimento').click();
    fixture.detectChanges();
    const manual = page.querySelector('gf-dialog')!;
    expect(manual.querySelector<HTMLInputElement>('[formcontrolname="amount"]')?.inputMode).toBe(
      'decimal',
    );
    button(manual, 'Descartar').click();
    fixture.detectChanges();
    const confirmation = page.querySelectorAll('gf-dialog')[1];
    expect(confirmation.querySelector('.wrap-anywhere')?.textContent).toContain(description);
    expect(confirmation.textContent).toContain('dia seguinte');
    expect(recovery.read('op-1', 'clinic-1')?.key).toBe('journal-key');
    button(confirmation, 'Descartar movimento').click();
    fixture.detectChanges();
    expect(recovery.read('op-1', 'clinic-1')).toBeNull();
    expect(page.querySelector('gf-dialog')).toBe(manual);
  });

  it('links each tab to its panel and switches panels from the keyboard', async () => {
    api.cashReconciliation.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 503 })),
    );
    const { fixture, page } = await recoveredPage();
    const tabs = Array.from(page.querySelectorAll<HTMLButtonElement>('[role="tab"]'));
    const panels = tabs.map((tab) =>
      page.querySelector<HTMLElement>('#' + tab.getAttribute('aria-controls'))!,
    );
    expect(panels.map((panel) => panel.getAttribute('aria-labelledby'))).toEqual(
      tabs.map((tab) => tab.id),
    );
    expect(panels.map((panel) => panel.hidden)).toEqual([false, true]);
    tabs[0].dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    fixture.detectChanges();
    expect(tabs.map((tab) => tab.tabIndex)).toEqual([-1, 0]);
    expect(panels.map((panel) => panel.hidden)).toEqual([true, false]);
  });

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
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>(
        '[gfButton].bg-brand-700',
      ),
    );
    expect(primaries.map((b) => b.textContent?.trim())).toEqual(['Abrir caixa']);
    const headerRegister = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>(
        'gf-page-header button',
      ),
    ).find((b) => b.textContent?.includes('Registar movimento'));
    expect(headerRegister?.classList.contains('bg-surface')).toBe(true);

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
    expect(page.querySelector('.cash-kpis gf-skeleton')).not.toBeNull();
    expect(page.querySelector('.cash-kpis')?.children).toHaveLength(4);
    pending.next(summary('2026-10-17'));
    pending.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('gf-skeleton')).toBeNull();
    expect(page.querySelector('.cash-kpis')?.children).toHaveLength(4);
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

  it('does not write the opening into CashState when the clinic changes mid-flight', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const date = todayIn(probe);
    const status = closedYesterday(date);
    probe.destroy();
    const fixture = await openingPage(status);
    const page = fixture.componentInstance;
    const cashState = TestBed.inject(CashState);
    const setOpening = vi.spyOn(cashState, 'setOpening');
    const post = new Subject<unknown>();
    api.openCashRegister.mockReturnValueOnce(post);
    page['startOpening'](status);
    const confirmation = page['confirmOpening']();
    await Promise.resolve();

    TestBed.inject(Session).selectEstablishment('clinic-b');
    post.next({ ...status, opened: true, openedAmount: 30 });
    post.complete();
    await confirmation;
    fixture.detectChanges();

    expect(api.openCashRegister).toHaveBeenCalledExactlyOnceWith(50, date);
    expect(setOpening).not.toHaveBeenCalled();
    expect(page['notice']()).toBe('');
    expect(page['showOpening']()).toBe(true);
  });

  it('clears the old clinic recovery slot when the clinic changes mid-flight', async () => {
    sessionStorage.clear();
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const recovery = TestBed.inject(CashMovementRecoveryStore);
    const inFlight = new Subject<unknown>();
    api.addCashMovement.mockReturnValueOnce(inFlight);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    const page = fixture.componentInstance;
    page.openManualModal();
    page['manualForm'].setValue({
      type: 'Expense',
      amount: 12,
      paymentMethod: 'Cash',
      notes: 'Material',
    });
    const saving = page.submitManualMovement();
    await Promise.resolve();
    const attemptKey = page['pendingMovement']()!.key;
    // Same key in the new clinic's slot: a live-context clear would delete it.
    recovery.save('op-1', 'clinic-2', {
      key: attemptKey,
      body: { type: 'Income', amount: 5, method: 'Cash', description: 'Novo' },
    });

    session.selectEstablishment('clinic-2');
    fixture.detectChanges();

    // A troca de contexto fecha o modal do rascunho e limpa o contexto guardado.
    expect(page['showManualModal']()).toBe(false);
    expect(page['manualDraftContext']).toBeNull();

    // Reenviar durante o voo não produz nova chamada à API.
    await page.submitManualMovement();
    expect(api.addCashMovement).toHaveBeenCalledOnce();

    inFlight.next({
      id: 'mov-1',
      type: 'Expense',
      amount: 12,
      method: 'Cash',
      description: 'Material',
      createdAt: '2026-10-17T10:00:00Z',
      createdBy: 'op-1',
    });
    inFlight.complete();
    await saving;
    fixture.detectChanges();

    expect(recovery.read('op-1', 'clinic-1')).toBeNull();
    expect(recovery.read('op-1', 'clinic-2')?.key).toBe(attemptKey);
    expect(page['pendingMovement']()).toBeNull();
    expect(page['notice']()).toBe('');
    expect(page['showManualModal']()).toBe(false);
    expect(page['movementKey']).not.toBe(attemptKey);

    // O movimento concluído noutro contexto não pode ser reenviado.
    await page['retryPendingMovement']();
    expect(api.addCashMovement).toHaveBeenCalledOnce();
  });

  it('keeps one primary action in the header and the day picker labelled outside it', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const primaries = page.querySelectorAll('gf-page-header [gfButton].bg-brand-700');
    expect(primaries.length).toBe(1);
    expect(primaries[0].textContent).toContain('Registar movimento');
    const day = page.querySelector<HTMLInputElement>('input[type="date"]')!;
    expect(day.closest('gf-page-header')).toBeNull();
    expect(day.closest('label')?.textContent).toContain('Dia da caixa');
  });

  it('folds secondary header actions into an accessible Mais ações disclosure', async () => {
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const toggle = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Mais ações'),
    )!;
    const panel = page.querySelector<HTMLElement>('#cash-more-actions')!;
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(panel.hidden).toBe(true);
    // Secondary actions stay reachable while folded.
    expect(panel.textContent).toContain('Nova venda');
    expect(panel.textContent).toContain('Imprimir resumo do dia');

    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(panel.hidden).toBe(false);

    toggle.focus();
    toggle.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    expect(panel.hidden).toBe(true);
    expect(document.activeElement).toBe(toggle);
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

  it('reconcilia o movimento gravado após timeout, recusa de acesso e recarga com a mesma chave', async () => {
    sessionStorage.clear();
    TestBed.inject(Session).user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const recorded = new Map<string, object>();
    api.addCashMovement
      .mockImplementationOnce((body, key) => {
        recorded.set(key, { ...body, id: 'mov-1', createdAt: '2026-10-17T10:00:00Z' });
        return throwError(() => new HttpErrorResponse({ status: 408 }));
      })
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 403 })))
      .mockImplementationOnce((_body, key) => of(recorded.get(key)));
    const first = TestBed.createComponent(CashRegister);
    first.detectChanges();
    await first.whenStable();
    const page = first.componentInstance;
    page.openManualModal();
    page['manualForm'].setValue({
      type: 'Expense',
      amount: 18.5,
      paymentMethod: 'Cash',
      notes: 'Material de consumo',
    });
    await page.submitManualMovement();
    await page['retryPendingMovement']();
    first.destroy();

    const second = TestBed.createComponent(CashRegister);
    second.detectChanges();
    await second.whenStable();
    await second.componentInstance['retryPendingMovement']();
    expect(api.addCashMovement.mock.calls).toEqual(
      Array(3).fill(api.addCashMovement.mock.calls[0]),
    );
    expect(recorded.size).toBe(1);
    expect(second.componentInstance['pendingMovement']()).toBeNull();
  });

  it('confirma e recupera a abertura para a data apresentada se a resposta se perder à meia-noite', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const date = todayIn(probe);
    const yesterday = closedYesterday(date);
    const tomorrow = closedYesterday('2099-01-01');
    const fixture = await openingPage(yesterday);
    const page = fixture.componentInstance;
    const post = new Subject<typeof yesterday>();
    api.openCashRegister.mockReturnValueOnce(post);
    api.cashOpening
      .mockReturnValueOnce(
        of({ ...yesterday, currentDate: tomorrow.date, opened: true, openedAmount: 50 }),
      )
      .mockReturnValueOnce(of(tomorrow));
    page['startOpening'](yesterday);
    const confirmation = page['confirmOpening']();
    post.error(new HttpErrorResponse({ status: 408 }));
    await confirmation;
    fixture.detectChanges();

    expect(api.openCashRegister).toHaveBeenCalledExactlyOnceWith(50, date);
    expect(api.cashOpening.mock.calls.slice(-2)).toEqual([[date], []]);
    expect(page['showOpening']()).toBe(false);
    expect(page['selectedDate']()).toBe(tomorrow.date);
    expect(page['openingAmount']()).toBeNull();
    await page['confirmOpening']();
    expect(api.openCashRegister).toHaveBeenCalledTimes(1);
  });

  it('keeps the opening dialog open with inline error and typed amount on failure, and submits via form (CX-01, CX-03)', async () => {
    const probe = TestBed.createComponent(CashRegister);
    const date = todayIn(probe);
    const fixture = await openingPage(closedYesterday(date));
    const page = fixture.nativeElement as HTMLElement;

    const openBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Abrir caixa'),
    )!;
    openBtn.click();
    fixture.detectChanges();

    const dialog = page.querySelector('gf-dialog')!;
    const form = dialog.querySelector('form')!;
    expect(form).not.toBeNull();
    const submitBtn = Array.from(form.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Confirmar abertura'),
    )!;
    expect(submitBtn.type).toBe('submit');

    const input = form.querySelector<HTMLInputElement>('input[type="number"]')!;
    input.value = '47.25';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    api.openCashRegister.mockReturnValueOnce(
      throwError(() => new HttpErrorResponse({ status: 500 })),
    );
    api.cashOpening.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));

    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.openCashRegister).toHaveBeenCalledWith(47.25, date);
    const stillOpenDialog = page.querySelector('gf-dialog');
    expect(stillOpenDialog).not.toBeNull();
    expect(stillOpenDialog?.querySelector('[role="alert"]')?.textContent).toBeTruthy();
    expect(fixture.componentInstance['openingAmount']()).toBe(47.25);
    expect(stillOpenDialog?.querySelector<HTMLInputElement>('input[type="number"]')?.value).toBe(
      '47.25',
    );
  });

  it('requires danger confirmation before discarding a pending movement and styles discard as quiet (CX-02)', async () => {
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

    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.componentInstance.openManualModal();
    fixture.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 15,
      paymentMethod: 'Cash',
      notes: 'Compra urgente',
    });
    await fixture.componentInstance.submitManualMovement();
    fixture.componentInstance.closeManualModal();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const discardBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find(
      (b) => b.textContent?.trim() === 'Descartar',
    )!;
    expect(discardBtn.className).toContain('bg-transparent');

    discardBtn.click();
    fixture.detectChanges();

    // Pending movement is not discarded until confirmed.
    expect(fixture.componentInstance['pendingMovement']()).not.toBeNull();
    const confirmDialog = page.querySelector('gf-dialog')!;
    expect(confirmDialog.textContent).toContain('Descartar movimento pendente');
    const confirmDanger = Array.from(
      confirmDialog.querySelectorAll<HTMLButtonElement>('button'),
    ).find((b) => b.textContent?.includes('Descartar movimento'))!;
    expect(confirmDanger.className).toContain('border-danger');

    // Cancel keeps pending movement intact.
    const cancelBtn = Array.from(confirmDialog.querySelectorAll<HTMLButtonElement>('button')).find(
      (b) => b.textContent?.trim() === 'Cancelar',
    )!;
    cancelBtn.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['pendingMovement']()).not.toBeNull();
    expect(page.querySelector('gf-dialog')).toBeNull();

    // Reopen and confirm discard clears pending movement.
    discardBtn.click();
    fixture.detectChanges();
    const confirmAgain = Array.from(
      page.querySelector('gf-dialog')!.querySelectorAll<HTMLButtonElement>('button'),
    ).find((b) => b.textContent?.includes('Descartar movimento'))!;
    confirmAgain.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['pendingMovement']()).toBeNull();
    expect(page.querySelector('gf-dialog')).toBeNull();
  });

  it('explains disabled print button when summary is stale and shows busy state on retry/recovery buttons (CX-04, CX-05, CX-07)', async () => {
    const summaryRetry = new Subject<CashRegisterSummary>();
    const reconRetry = new Subject<CashReconciliationReport>();
    api.cashRegisterSummary
      .mockReturnValueOnce(of(summary('2026-10-17')))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(summaryRetry);
    api.cashReconciliation
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(reconRetry);

    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    await fixture.componentInstance.loadData();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const printBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Imprimir resumo do dia'),
    )!;
    expect(printBtn.disabled).toBe(true);
    expect(printBtn.getAttribute('title')).toContain('desatualizados');

    // Main retry shows busy label and disables while loading.
    const mainRetryBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    mainRetryBtn.click();
    fixture.detectChanges();
    expect(mainRetryBtn.disabled).toBe(true);
    expect(mainRetryBtn.getAttribute('aria-busy')).toBe('true');
    expect(mainRetryBtn.textContent).toContain('A atualizar…');

    summaryRetry.next(summary('2026-10-17'));
    summaryRetry.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(printBtn.disabled).toBe(false);
    expect(printBtn.getAttribute('title')).toBeNull();

    // Tabs expose ARIA tablist/tab semantics (CX-06).
    const tablist = page.querySelector('[role="tablist"]');
    expect(tablist).not.toBeNull();
    const reconTab = Array.from(page.querySelectorAll<HTMLButtonElement>('[role="tab"]')).find(
      (b) => b.textContent?.includes('Comparação com o XD'),
    )!;
    expect(reconTab.getAttribute('aria-selected')).toBe('false');
    reconTab.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(reconTab.getAttribute('aria-selected')).toBe('true');

    // Reconciliation retry disables and swaps label while reconLoading() is true.
    const reconRetryBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    reconRetryBtn.click();
    fixture.detectChanges();
    expect(reconRetryBtn.disabled).toBe(true);
    expect(reconRetryBtn.getAttribute('aria-busy')).toBe('true');
    expect(reconRetryBtn.textContent).toContain('A atualizar…');
    reconRetry.complete();
  });

  it('shows busy label on pending movement retry button while in flight (CX-07)', async () => {
    sessionStorage.clear();
    TestBed.inject(Session).user.set({
      id: 'op-1',
      name: 'Ana',
      roles: ['Reception'],
      clinicId: 'clinic-1',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const inFlight = new Subject<unknown>();
    api.addCashMovement
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 408 })))
      .mockReturnValueOnce(inFlight);

    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.componentInstance.openManualModal();
    fixture.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 9,
      paymentMethod: 'Cash',
      notes: 'Pilhas',
    });
    await fixture.componentInstance.submitManualMovement();
    fixture.componentInstance.closeManualModal();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const retryBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Repetir movimento'),
    )!;
    retryBtn.click();
    fixture.detectChanges();

    expect(retryBtn.disabled).toBe(true);
    expect(retryBtn.getAttribute('aria-busy')).toBe('true');
    expect(retryBtn.textContent).toContain('A repetir…');
    inFlight.complete();
  });

  it('clears the success notice when changing the selected date or establishment', async () => {
    const session = TestBed.inject(Session);
    session.establishmentId.set('clinic-a');
    api.addCashMovement.mockReturnValue(
      of({
        id: 'mov-1',
        type: 'Expense',
        amount: 10,
        method: 'Cash',
        description: 'Café',
        createdAt: '2026-10-17T10:00:00Z',
        createdBy: 'op-1',
      }),
    );
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    fixture.componentInstance.openManualModal();
    fixture.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 10,
      paymentMethod: 'Cash',
      notes: 'Café',
    });
    await fixture.componentInstance.submitManualMovement();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Movimento de caixa registado com sucesso.');

    // Changing date clears the notice.
    const dateInput = page.querySelector<HTMLInputElement>('input[type="date"]')!;
    dateInput.value = '2026-10-18';
    dateInput.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('Movimento de caixa registado com sucesso.');

    // Recording again and switching clinic also clears the notice.
    fixture.componentInstance.openManualModal();
    fixture.componentInstance['manualForm'].setValue({
      type: 'Expense',
      amount: 5,
      paymentMethod: 'Cash',
      notes: 'Água',
    });
    await fixture.componentInstance.submitManualMovement();
    fixture.detectChanges();
    expect(page.textContent).toContain('Movimento de caixa registado com sucesso.');

    session.establishmentId.set('clinic-b');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('Movimento de caixa registado com sucesso.');
  });

  it('shows a visible touch-accessible explanation linked via aria-describedby when print is disabled due to stale data', async () => {
    api.cashRegisterSummary
      .mockReturnValueOnce(of(summary('2026-10-17')))
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of(summary('2026-10-17')));
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    await fixture.componentInstance.loadData();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const printBtn = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes('Imprimir resumo do dia'),
    )!;
    expect(printBtn.disabled).toBe(true);
    const describedBy = printBtn.getAttribute('aria-describedby');
    expect(describedBy).toBeTruthy();
    const note = page.querySelector(`#${describedBy}`);
    expect(note).not.toBeNull();
    expect(note?.textContent).toContain('imprimir');

    button(page, 'Tentar novamente').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(printBtn.disabled).toBe(false);
    expect(printBtn.getAttribute('aria-describedby')).toBeNull();
    expect(page.querySelector(`#${describedBy}`)).toBeNull();
  });

  it('keeps the top KPI grid fixed at 4 cards and renders XD conference summary inside the reconciliation panel', async () => {
    const day = summary('2026-10-17');
    api.cashReconciliation.mockReturnValue(
      of({
        date: day.date,
        gabineteSummary: day,
        xdConnected: true,
        xdTotal: 30,
        xdTotalsByMethod: [],
        difference: 0,
        discrepancies: [],
      }),
    );
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(page.querySelector('.cash-kpis')?.children).toHaveLength(4);
    button(page, 'Comparação com o XD').click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('.cash-kpis')?.children).toHaveLength(4);
    expect(page.querySelector('.cash-kpis')?.textContent).not.toContain('Conferência com o XD');
    expect(page.querySelector('#reconciliation-panel')?.textContent).toContain(
      'Conferência com o XD',
    );

    // Returning to movements tab keeps the KPI grid unchanged at 4 cards.
    const movementsTab = page.querySelector<HTMLButtonElement>('#movements-tab')!;
    movementsTab.click();
    fixture.detectChanges();
    expect(page.querySelector('.cash-kpis')?.children).toHaveLength(4);
  });
});
