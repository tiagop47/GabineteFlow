import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { CashRegisterSummary } from '../../core/models';
import { CashRegister } from './cash-register';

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
  };
  beforeEach(() => {
    vi.resetAllMocks();
    api.cashRegisterSummary.mockReturnValue(of(summary('2026-10-17')));
    api.cashOpening.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    TestBed.configureTestingModule({
      imports: [CashRegister],
      providers: [provideRouter([]), Session, { provide: ClinicApi, useValue: api }],
    });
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
    expect(fixture.nativeElement.textContent).toContain('Saldo Gaveta Esperado');
    api.cashReconciliation.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 503 })),
    );
    const tab = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('button'),
    ).find((b) => b.textContent?.includes('Comparativo XD'))!;
    tab.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.cashReconciliation).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.textContent).toContain('Saldo Gaveta Esperado');
    expect(fixture.nativeElement.textContent).toContain('Tentar novamente');
  });

  it('does not let an older response replace cash for the selected date', async () => {
    const older = new Subject<CashRegisterSummary>();
    const newer = new Subject<CashRegisterSummary>();
    api.cashRegisterSummary.mockReturnValueOnce(older).mockReturnValueOnce(newer);
    const fixture = TestBed.createComponent(CashRegister);
    fixture.detectChanges();
    const latest = fixture.componentInstance.loadData('2026-10-18');
    newer.next(summary('2026-10-18'));
    newer.complete();
    await latest;
    older.next({ ...summary('2026-10-17'), expectedCashDrawer: 999 });
    older.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('999');
    expect(fixture.nativeElement.textContent).toContain('Saldo Gaveta Esperado');
  });
});
