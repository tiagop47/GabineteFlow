import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ReloadProtection } from '../../core/app-update';
import { Session } from '../../core/auth';
import { GiftVoucher, GiftVouchersApi } from './gift-vouchers.api';
import { GiftVouchers } from './gift-vouchers';

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() =>
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  }),
);
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

const voucher = (over: Partial<GiftVoucher> = {}): GiftVoucher => ({
  id: 'v1',
  code: 'VG-0001',
  initialAmount: 50,
  remainingAmount: 30,
  paymentMethod: 'Cash',
  status: 'Active',
  recipientName: 'Ana Silva',
  buyerName: null,
  notes: null,
  patientId: null,
  issuedAtUtc: '2026-12-01T10:00:00Z',
  expiresAtUtc: '2027-06-01T10:00:00Z',
  voidedAtUtc: null,
  voidReason: null,
  version: 3,
  entries: [
    {
      id: 'e1',
      kind: 'Issue',
      delta: 50,
      balanceAfter: 50,
      reference: null,
      actorId: 'user',
      occurredAtUtc: '2026-12-01T10:00:00Z',
    },
  ],
  ...over,
});

describe('Gift vouchers', () => {
  const api = {
    list: vi.fn(),
    byCode: vi.fn(),
    issue: vi.fn(),
    redeem: vi.fn(),
    voidVoucher: vi.fn(),
  };
  let admin = true;

  interface Page {
    openIssue(): void;
    updateIssue(field: string, value: string): void;
    confirmIssue(): Promise<void>;
    issuing(): { amount: string } | null;
    issueError(): string;
    openRedeem(v: GiftVoucher): void;
    updateRedeem(field: 'amount' | 'reference', value: string): void;
    confirmRedeem(): Promise<void>;
    redeeming(): { voucher: GiftVoucher; amount: string; reference: string } | null;
    redeemError(): string;
    redeemErrorTone(): 'danger' | 'warning';
    openVoid(v: GiftVoucher): void;
    updateVoidReason(value: string): void;
    confirmVoid(): Promise<void>;
    voiding(): { voucher: GiftVoucher; reason: string } | null;
    voidError(): string;
    changeStatus(value: string): void;
    changeQuery(value: string): void;
    vouchers(): GiftVoucher[];
    busy(): boolean;
    warning(): string;
    printing(): GiftVoucher | null;
    printTicket(): void;
    hasUnsavedChanges(): boolean;
  }

  async function start(list: GiftVoucher[] = [voucher()]) {
    const contextEpoch = signal(0);
    api.list.mockReturnValue(of(list));
    TestBed.configureTestingModule({
      imports: [GiftVouchers],
      providers: [
        provideRouter([]),
        { provide: GiftVouchersApi, useValue: api },
        {
          provide: Session,
          useValue: {
            timeZone: () => 'Europe/Lisbon',
            isAdmin: () => admin,
            user: () => ({ clinicName: 'Clínica A', name: 'Ana' }),
            operatorName: (id: string) => id,
            contextEpoch,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(GiftVouchers);
    fixture.detectChanges();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    return {
      fixture,
      page: fixture.componentInstance as unknown as Page,
      element: fixture.nativeElement as HTMLElement,
      contextEpoch,
    };
  }

  beforeEach(() => {
    vi.resetAllMocks();
    admin = true;
  });

  function button(container: ParentNode, label: string): HTMLButtonElement {
    return Array.from(container.querySelectorAll<HTMLButtonElement>('button')).find(
      (item) => item.textContent?.trim() === label,
    )!;
  }

  it('loads the list and filters by status', async () => {
    const { fixture, page, element } = await start([
      voucher(),
      voucher({ id: 'v2', code: 'VG-0002', status: 'Redeemed' }),
    ]);
    expect(api.list).toHaveBeenCalledWith('', '');
    expect(element.textContent).toContain('VG-0001');
    expect(element.textContent).toContain('30,00');

    page.changeStatus('Active');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.list).toHaveBeenLastCalledWith('', 'Active');
  });

  it('issues a voucher reusing the same Idempotency-Key until the payload changes', async () => {
    api.issue
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValue(of(voucher({ id: 'v9', code: 'VG-0009' })));
    const { page } = await start([]);

    page.openIssue();
    page.updateIssue('amount', '50');
    await page.confirmIssue();
    expect(api.issue).toHaveBeenCalledTimes(1);
    const firstKey = api.issue.mock.calls[0][1] as string;
    expect(firstKey).toBeTruthy();
    expect(api.issue.mock.calls[0][0]).toMatchObject({ amount: 50, paymentMethod: 'Cash' });

    await page.confirmIssue();
    expect(api.issue).toHaveBeenCalledTimes(2);
    expect(api.issue.mock.calls[1][1]).toBe(firstKey);
    expect(page.printing()?.code).toBe('VG-0009');
    expect(page.issuing()).toBeNull();
  });

  it('redeems partially with the voucher version and a stable Idempotency-Key', async () => {
    api.redeem.mockReturnValue(of(voucher({ remainingAmount: 20, version: 4 })));
    const { page } = await start();
    const target = voucher();

    page.openRedeem(target);
    page.updateRedeem('amount', '10');
    page.updateRedeem('reference', 'Marcação');
    await page.confirmRedeem();

    expect(api.redeem).toHaveBeenCalledTimes(1);
    expect(api.redeem.mock.calls[0][0]).toBe('v1');
    expect(api.redeem.mock.calls[0][1]).toEqual({
      amount: 10,
      version: 3,
      reference: 'Marcação',
    });
    expect(api.redeem.mock.calls[0][2]).toBeTruthy();
    expect(page.redeeming()).toBeNull();
  });

  it('shows the void action only to admins on untouched active vouchers', async () => {
    const asAdmin = await start([
      voucher({ remainingAmount: 50 }),
      voucher({ id: 'v2', code: 'VG-0002', remainingAmount: 10 }),
    ]);
    const voids = () =>
      Array.from<HTMLButtonElement>(asAdmin.element.querySelectorAll('button')).filter(
        (b) => b.textContent?.trim() === 'Anular',
      );
    expect(voids()).toHaveLength(1);

    TestBed.resetTestingModule();
    admin = false;
    const reception = await start([voucher({ remainingAmount: 50 })]);
    expect(
      Array.from(reception.element.querySelectorAll('button')).some(
        (b) => b.textContent?.trim() === 'Anular',
      ),
    ).toBe(false);
  });

  it('voids a voucher with reason and version', async () => {
    api.voidVoucher.mockReturnValue(of(voucher({ status: 'Voided' })));
    const { page } = await start();
    page.openVoid(voucher());
    page.updateVoidReason('Engano');
    await page.confirmVoid();
    expect(api.voidVoucher).toHaveBeenCalledWith('v1', { reason: 'Engano', version: 3 });
  });

  it('opens the printable QR ticket for a voucher', async () => {
    const { fixture, element } = await start();
    button(element, 'Imprimir / QR').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = element.querySelector('dialog') as HTMLDialogElement;
    expect(dialog).not.toBeNull();
    expect(dialog.textContent).toContain('VG-0001');
    expect(dialog.textContent).toContain('Clínica A');
    expect(dialog.querySelector('svg[width="140"]')).not.toBeNull();
    expect(button(dialog, 'Imprimir')).toBeDefined();
  });

  it('renders the QR ticket without injecting markup from the voucher code', async () => {
    const { fixture, element } = await start([
      voucher({ code: 'VG-<img src=x onerror=alert(1)>' }),
    ]);
    button(element, 'Imprimir / QR').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = element.querySelector('dialog') as HTMLDialogElement;
    const svg = dialog.querySelector('svg[width="140"]');
    expect(svg).not.toBeNull();
    expect(svg?.getAttribute('aria-label')).toContain('VG-<img');
    expect(dialog.querySelector('img[onerror]')).toBeNull();
    expect(svg?.querySelectorAll('path')).toHaveLength(1);
  });

  it('resets busy() after consecutive mutations so subsequent operations are never deadlocked', async () => {
    const issued = voucher({ id: 'v9', code: 'VG-0009', initialAmount: 50, remainingAmount: 50 });
    api.issue.mockReturnValue(of(issued));
    api.redeem.mockReturnValue(of({ ...issued, remainingAmount: 30, version: 4 }));
    const { page } = await start([]);

    page.openIssue();
    page.updateIssue('amount', '50');
    await page.confirmIssue();
    expect(page.busy()).toBe(false);

    page.openRedeem(issued);
    page.updateRedeem('amount', '20');
    await page.confirmRedeem();
    expect(api.redeem).toHaveBeenCalledTimes(1);
    expect(page.busy()).toBe(false);
  });

  it('preserves Idempotency-Key across a bumped version when balance is unchanged on retry', async () => {
    const initial = voucher({ remainingAmount: 30, version: 3 });
    const bumped = voucher({ remainingAmount: 30, version: 4 });
    api.redeem
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })))
      .mockReturnValueOnce(of(voucher({ remainingAmount: 20, version: 5 })));
    const { page } = await start([initial]);
    api.list.mockReturnValue(of([bumped]));

    page.openRedeem(initial);
    page.updateRedeem('amount', '10');
    page.updateRedeem('reference', 'Marcação');
    await page.confirmRedeem();

    expect(page.busy()).toBe(false);
    expect(page.redeeming()?.voucher.version).toBe(4);
    const firstKey = api.redeem.mock.calls[0][2] as string;

    await page.confirmRedeem();
    expect(api.redeem).toHaveBeenCalledTimes(2);
    expect(api.redeem.mock.calls[1][1]).toEqual({
      amount: 10,
      reference: 'Marcação',
      version: 4,
    });
    expect(api.redeem.mock.calls[1][2]).toBe(firstKey);
    expect(page.busy()).toBe(false);
  });

  it('warns and clears the amount when redeem fails and reload shows the balance already changed', async () => {
    const initial = voucher({ remainingAmount: 30, version: 3 });
    const changed = voucher({ remainingAmount: 20, version: 4 });
    api.redeem.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { page } = await start([initial]);
    api.list.mockReturnValue(of([changed]));

    page.openRedeem(initial);
    page.updateRedeem('amount', '10');
    await page.confirmRedeem();

    expect(page.busy()).toBe(false);
    expect(page.redeemErrorTone()).toBe('warning');
    expect(page.redeemError()).toContain('já foi alterado');
    expect(page.redeeming()?.amount).toBe('');
    expect(page.redeeming()?.voucher.remainingAmount).toBe(20);
  });

  it('closes the redeem dialog with a warning if the voucher was fully redeemed during a dropped response', async () => {
    const initial = voucher({ remainingAmount: 30, version: 3 });
    const fullyRedeemed = voucher({ remainingAmount: 0, status: 'Redeemed', version: 4 });
    api.redeem.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { page } = await start([initial]);
    api.list.mockReturnValue(of([fullyRedeemed]));

    page.openRedeem(initial);
    page.updateRedeem('amount', '30');
    await page.confirmRedeem();

    expect(page.busy()).toBe(false);
    expect(page.redeeming()).toBeNull();
    expect(page.warning()).toContain('já foi alterado');
  });

  it('isolates voucher printing in a detached print root and cleans up on afterprint and destroy', async () => {
    let isolatedDuringPrint = false;
    let printedText = '';
    const printSpy = vi.spyOn(window, 'print').mockImplementation(() => {
      isolatedDuringPrint = document.documentElement.classList.contains('gf-print-isolated');
      printedText = document.querySelector('body > .gf-print-root')?.textContent ?? '';
    });

    const { fixture, element } = await start([
      voucher({ id: 'v1', code: 'VG-0001', recipientName: 'Ana Silva' }),
      voucher({ id: 'v2', code: 'VG-0002', recipientName: 'Outro Cliente' }),
    ]);
    button(element, 'Imprimir / QR').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = element.querySelector('dialog') as HTMLDialogElement;
    button(dialog, 'Imprimir').click();

    expect(printSpy).toHaveBeenCalledTimes(1);
    expect(isolatedDuringPrint).toBe(true);
    expect(printedText).toContain('VG-0001');
    expect(printedText).toContain('Ana Silva');
    expect(printedText).not.toContain('VG-0002');
    expect(printedText).not.toContain('Outro Cliente');
    expect(printedText).not.toContain('Fechar');

    window.dispatchEvent(new Event('afterprint'));
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(false);
    expect(document.querySelector('.gf-print-root')).toBeNull();

    // Cleanup on destroy even if the browser never dispatches afterprint.
    button(dialog, 'Imprimir').click();
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(true);
    fixture.destroy();
    expect(document.documentElement.classList.contains('gf-print-isolated')).toBe(false);
    expect(document.querySelector('.gf-print-root')).toBeNull();
    printSpy.mockRestore();
  });

  it('closes dialogs, clears idempotency attempts and reloads on clinic context switch', async () => {
    api.issue.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })));
    const { fixture, page, contextEpoch } = await start();
    const initialListCalls = api.list.mock.calls.length;

    page.openIssue();
    page.updateIssue('amount', '50');
    await page.confirmIssue();
    const keyBeforeSwitch = api.issue.mock.calls[0][1] as string;
    expect(page.issuing()).not.toBeNull();

    contextEpoch.update((value) => value + 1);
    fixture.detectChanges();
    await fixture.whenStable();

    expect(page.issuing()).toBeNull();
    expect(api.list.mock.calls.length).toBeGreaterThan(initialListCalls);

    api.issue.mockReturnValueOnce(of(voucher({ id: 'v10', code: 'VG-0010' })));
    page.openIssue();
    page.updateIssue('amount', '50');
    await page.confirmIssue();
    expect(api.issue.mock.calls[1][1]).not.toBe(keyBeforeSwitch);
  });

  it('registers ReloadProtection for unsaved drafts and active mutations', async () => {
    const pending = new Subject<GiftVoucher>();
    api.issue.mockReturnValue(pending.asObservable());
    const { page } = await start([]);
    const protection = TestBed.inject(ReloadProtection);

    expect(protection.blocked()).toBe(false);
    page.openIssue();
    page.updateIssue('amount', '25');
    expect(protection.blocked()).toBe(true);

    const inFlight = page.confirmIssue();
    expect(page.busy()).toBe(true);
    expect(page.hasUnsavedChanges()).toBe(true);
    expect(protection.blocked()).toBe(true);

    pending.next(voucher({ id: 'v11', code: 'VG-0011' }));
    pending.complete();
    await inFlight;

    expect(page.busy()).toBe(false);
    expect(protection.blocked()).toBe(false);
  });

  it('enforces max 2 decimal places, 3650 validity days and 300-char void reason limits', async () => {
    api.issue.mockReturnValue(of(voucher({ id: 'v12', code: 'VG-0012' })));
    api.redeem.mockReturnValue(of(voucher({ remainingAmount: 28.85, version: 4 })));
    const { fixture, page, element } = await start();

    page.openIssue();
    fixture.detectChanges();
    expect(element.querySelector('#gv-issue-validity')?.getAttribute('max')).toBe('3650');

    page.updateIssue('amount', '10.123');
    await page.confirmIssue();
    expect(api.issue).not.toHaveBeenCalled();
    expect(page.issueError()).toBeTruthy();

    page.updateIssue('amount', '1.15');
    page.updateIssue('validityDays', '3651');
    await page.confirmIssue();
    expect(api.issue).not.toHaveBeenCalled();

    page.updateIssue('validityDays', '3650');
    await page.confirmIssue();
    expect(api.issue).toHaveBeenCalledTimes(1);

    page.openRedeem(voucher());
    page.updateRedeem('amount', '5.555');
    await page.confirmRedeem();
    expect(api.redeem).not.toHaveBeenCalled();
    expect(page.redeemError()).toBeTruthy();

    page.updateRedeem('amount', '1.15');
    await page.confirmRedeem();
    expect(api.redeem).toHaveBeenCalledTimes(1);

    page.openVoid(voucher({ remainingAmount: 50 }));
    fixture.detectChanges();
    expect(element.querySelector('#gv-void-reason')?.getAttribute('maxlength')).toBe('300');
    page.updateVoidReason('a'.repeat(301));
    await page.confirmVoid();
    expect(api.voidVoucher).not.toHaveBeenCalled();
    expect(page.voidError()).toBeTruthy();
  });
});
