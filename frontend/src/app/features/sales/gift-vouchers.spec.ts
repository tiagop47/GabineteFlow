import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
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
    openRedeem(v: GiftVoucher): void;
    updateRedeem(field: 'amount' | 'reference', value: string): void;
    confirmRedeem(): Promise<void>;
    redeeming(): { voucher: GiftVoucher; amount: string; reference: string } | null;
    openVoid(v: GiftVoucher): void;
    updateVoidReason(value: string): void;
    confirmVoid(): Promise<void>;
    changeStatus(value: string): void;
    changeQuery(value: string): void;
    vouchers(): GiftVoucher[];
    printing(): GiftVoucher | null;
    hasUnsavedChanges(): boolean;
  }

  async function start(list: GiftVoucher[] = [voucher()]) {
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
            contextEpoch: () => 0,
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
      voucher(),
      voucher({ id: 'v2', code: 'VG-0002', remainingAmount: 10 }),
    ]);
    const voids = () =>
      Array.from<HTMLButtonElement>(asAdmin.element.querySelectorAll('button')).filter(
        (b) => b.textContent?.trim() === 'Anular',
      );
    expect(voids()).toHaveLength(1);

    TestBed.resetTestingModule();
    admin = false;
    const reception = await start([voucher()]);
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
});
