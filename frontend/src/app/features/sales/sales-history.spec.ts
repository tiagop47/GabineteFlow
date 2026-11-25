import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Sale } from '../../core/models';
import { SalesHistory } from './sales-history';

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

const sale = (id: string, total: number, voided = false): Sale => ({
  id,
  reference: id.toUpperCase(),
  patientId: null,
  patientName: null,
  method: 'Cash',
  total,
  createdAt: '2026-11-02T10:00:00Z',
  voidedAt: voided ? '2026-11-02T11:00:00Z' : null,
  voidReason: voided ? 'Engano' : null,
  lines: [
    {
      articleId: 'a',
      code: null,
      name: 'Creme',
      quantity: 2,
      unitPrice: 5,
      taxRate: 23,
      lineTotal: 10,
    },
  ],
});

describe('Sales history', () => {
  const api = { sales: vi.fn(), voidSale: vi.fn(), workspace: vi.fn() };
  let admin = true;

  async function start() {
    TestBed.configureTestingModule({
      imports: [SalesHistory],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        {
          provide: Session,
          useValue: { timeZone: () => 'Europe/Lisbon', isAdmin: () => admin, user: () => null },
        },
      ],
    });
    const fixture = TestBed.createComponent(SalesHistory);
    fixture.detectChanges();
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    return {
      fixture,
      page: fixture.componentInstance as unknown as {
        startVoid(value: Sale): void;
        reason: { set(value: string): void };
        confirmVoid(value: Sale): Promise<void>;
        notice(): string;
        error(): string;
        changeDay(day: string): void;
      },
    };
  }

  beforeEach(() => {
    vi.resetAllMocks();
    admin = true;
    api.sales.mockReturnValue(of([sale('s1', 10), sale('s2', 5, true)]));
  });

  it('shows a day without sales as an empty state', async () => {
    api.sales.mockReturnValue(of([]));
    const { fixture } = await start();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('gf-empty-state')?.textContent,
    ).toContain('Não há vendas neste dia');
  });

  it('adds up only the sales that stand', async () => {
    const { fixture } = await start();
    const text = fixture.nativeElement.textContent;
    expect(text).toContain('Total do dia (1 vendas)');
    expect(text).toContain('Anulada: Engano');
    expect(text.replace(/\s/g, ' ')).toContain('10,00');
  });

  it('offers voiding only to an administrator and only on a sale that stands', async () => {
    const asAdmin = await start();
    const voids = () =>
      Array.from<HTMLButtonElement>(
        asAdmin.fixture.nativeElement.querySelectorAll('button'),
      ).filter((x) => x.textContent?.trim() === 'Anular');
    expect(voids()).toHaveLength(1);

    TestBed.resetTestingModule();
    admin = false;
    const reception = await start();
    const buttons = Array.from<HTMLButtonElement>(
      reception.fixture.nativeElement.querySelectorAll('button'),
    );
    expect(buttons.some((x) => x.textContent?.trim() === 'Anular')).toBe(false);
    expect(buttons.some((x) => x.textContent?.trim() === 'Reimprimir')).toBe(true);
  });

  it('asks for a reason and reloads after voiding', async () => {
    api.voidSale.mockReturnValue(of(sale('s1', 10, true)));
    const { page } = await start();
    const target = sale('s1', 10);

    page.startVoid(target);
    await page.confirmVoid(target);
    expect(api.voidSale).not.toHaveBeenCalled();

    page.reason.set('  Engano ');
    await page.confirmVoid(target);
    expect(api.voidSale).toHaveBeenCalledWith('s1', 'Engano');
    expect(api.sales).toHaveBeenCalledTimes(2);
    expect(page.notice()).toContain('anulada');
  });

  it('shows the refusal inline, preserves the typed reason and reloads the real state (CX-11)', async () => {
    api.voidSale.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { title: 'O fecho de caixa já foi feito.' },
          }),
      ),
    );
    const { fixture, page } = await start();
    const target = sale('s1', 10);
    page.startVoid(target);
    page.reason.set('Engano na cobrança');
    fixture.detectChanges();
    await page.confirmVoid(target);
    fixture.detectChanges();

    const dialog = fixture.nativeElement.querySelector('dialog') as HTMLDialogElement;
    expect(dialog).not.toBeNull();
    expect(dialog.querySelector('gf-alert')?.textContent?.trim()).toBeTruthy();
    expect(dialog.querySelector<HTMLInputElement>('input[name="reason"]')?.value).toBe(
      'Engano na cobrança',
    );
    expect(api.sales).toHaveBeenCalledTimes(2);
  });

  function button(container: ParentNode, label: string): HTMLButtonElement {
    return Array.from(container.querySelectorAll<HTMLButtonElement>('button')).find(
      (item) => item.textContent?.trim() === label,
    )!;
  }

  it('locks the submitted reason and resolves the modal when a lost response was already committed', async () => {
    const post = new Subject<Sale>();
    const refresh = new Subject<Sale[]>();
    api.voidSale.mockReturnValue(post);
    api.sales.mockReturnValueOnce(of([sale('s1', 10)])).mockReturnValueOnce(refresh);
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    button(root, 'Anular').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const dialog = root.querySelector('dialog')!;
    const input = dialog.querySelector<HTMLInputElement>('input[name="reason"]')!;
    input.value = 'Engano de cobrança';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(dialog, 'Anular venda').click();
    fixture.detectChanges();
    expect(input.readOnly).toBe(true);
    expect(button(dialog, 'A anular…').disabled).toBe(true);

    post.error(new HttpErrorResponse({ status: 0 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível contactar o gabinete.',
    );
    expect(input.readOnly).toBe(true);

    refresh.next([sale('s1', 10, true)]);
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.textContent).toContain('A venda S1 já está anulada.');
    expect(dialog.querySelector('button[type="submit"]')).toBeNull();
    expect(input.value).toBe('Engano de cobrança');
    expect(button(dialog, 'Fechar')).toBeDefined();
    expect(button(root, 'Anular')).toBeUndefined();
    expect(api.voidSale).toHaveBeenCalledExactlyOnceWith('s1', 'Engano de cobrança');
  });

  it('shows revocation in the dialogue and removes the void action after a forbidden response', async () => {
    api.voidSale.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const { fixture } = await start();
    const root = fixture.nativeElement as HTMLElement;
    button(root, 'Anular').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const dialog = root.querySelector('dialog')!;
    const input = dialog.querySelector<HTMLInputElement>('input[name="reason"]')!;
    input.value = 'Engano de registo';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(dialog, 'Anular venda').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(dialog.textContent).toContain('Já não tem permissão para anular vendas.');
    expect(dialog.querySelector('button[type="submit"]')).toBeNull();
    expect(button(root, 'Anular')).toBeUndefined();
    expect(input.value).toBe('Engano de registo');
  });

  it('offers retry when loading sales fails and recovers on click (CX-12)', async () => {
    const response = new Subject<Sale[]>();
    api.sales
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(response);
    const { fixture } = await start();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    expect(element.querySelector('gf-empty-state')).toBeNull();

    const retry = Array.from<HTMLButtonElement>(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeTruthy();
    retry.click();
    fixture.detectChanges();
    expect(element.contains(retry)).toBe(true);
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A tentar…');
    response.next([sale('s1', 10)]);
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    expect(api.sales).toHaveBeenCalledTimes(2);
    expect(element.querySelector('gf-alert [role="alert"]')).toBeNull();
    expect(element.textContent).toContain('Total do dia');
  });

  it('submits void dialog via form with danger button and focuses Cancelar on open (CX-13, CX-14)', async () => {
    api.voidSale.mockReturnValue(of(sale('s1', 10, true)));
    const { fixture, page } = await start();
    const target = sale('s1', 10);
    page.startVoid(target);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = fixture.nativeElement.querySelector('dialog') as HTMLDialogElement;
    const cancelBtn = Array.from<HTMLButtonElement>(dialog.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Cancelar',
    )!;
    const submitBtn = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(document.activeElement).toBe(cancelBtn);
    expect(submitBtn).not.toBeNull();
    expect(submitBtn.className).toContain('border-danger');

    page.reason.set('Erro de registo');
    fixture.detectChanges();
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    expect(api.voidSale).toHaveBeenCalledWith('s1', 'Erro de registo');
    expect(fixture.nativeElement.querySelector('dialog')).toBeNull();
  });
});
