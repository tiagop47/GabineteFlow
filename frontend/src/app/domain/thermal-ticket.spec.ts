import { CSP_NONCE } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ThermalTicket } from './thermal-ticket';
import { Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';

describe('Talão com formato do gabinete', () => {
  const api = { workspace: vi.fn() };
  beforeEach(() => {
    api.workspace.mockReturnValue(of({ ticketWidthMm: 80 }));
    vi.spyOn(window, 'print').mockImplementation(() => {});
    TestBed.configureTestingModule({
      providers: [
        { provide: ClinicApi, useValue: api },
        { provide: CSP_NONCE, useValue: 'test-style-nonce' },
      ],
    });
  });
  afterEach(() => vi.restoreAllMocks());

  async function open() {
    const fixture = TestBed.createComponent(ThermalTicket);
    for (const [name, value] of Object.entries({
      type: 'payment',
      clinicName: 'Gabinete',
      date: '18/10/2026',
      operator: 'Operador',
    }))
      fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture;
  }

  it.each([58, 80, 76])(
    'imprime a largura de %s mm e calcula a altura pelo conteúdo',
    async (width) => {
      api.workspace.mockReturnValue(of({ ticketWidthMm: width }));
      const fixture = await open();
      const ticket = fixture.nativeElement.querySelector('#printable-ticket') as HTMLElement;
      vi.spyOn(ticket, 'getBoundingClientRect').mockReturnValue({ height: 192 } as DOMRect);
      await fixture.componentInstance.print();
      expect(window.print).toHaveBeenCalledTimes(1);
      const pageStyle = Array.from(document.head.querySelectorAll('style')).find((style) =>
        style.textContent?.includes(`size: ${width}mm 53mm`),
      );
      expect(pageStyle?.nonce).toBe('test-style-nonce');
      fixture.destroy();
      expect(pageStyle!.isConnected).toBe(false);
    },
  );

  it('fecha sem abrir a impressão', async () => {
    const fixture = await open();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    (
      fixture.nativeElement.querySelector(
        '.ticket-actions [variant=secondary]',
      ) as HTMLButtonElement
    ).click();
    expect(closed).toHaveBeenCalledOnce();
    expect(window.print).not.toHaveBeenCalled();
  });

  it.each(['cash-summary', 'cash-close'])(
    'distingue o tipo %s no título e no documento impresso',
    async (type) => {
      const fixture = await open();
      fixture.componentRef.setInput('type', type);
      fixture.componentRef.setInput('summary', {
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
        date: '2026-10-18',
      });
      fixture.detectChanges();
      const content = fixture.nativeElement.textContent as string;
      expect(content).toContain(type === 'cash-summary' ? 'Resumo de caixa' : 'Fecho de caixa');
      const receipt = fixture.nativeElement.querySelector('#printable-ticket')
        .textContent as string;
      if (type === 'cash-summary') {
        expect(receipt).toContain('RESUMO DE CAIXA');
        expect(receipt).toContain('não regista nem substitui o fecho de caixa');
        expect(receipt).not.toContain('FECHO DE CAIXA DIÁRIO');
      } else {
        expect(receipt).toContain('FECHO DE CAIXA DIÁRIO');
        expect(receipt).not.toContain('não regista nem substitui');
      }
      expect(window.print).not.toHaveBeenCalled();
    },
  );

  it('imprime o QR de marcação online no rodapé quando a URL é válida', async () => {
    const fixture = await open();
    fixture.componentRef.setInput('bookingUrl', 'https://exemplo.pt/marcar/gabinete');
    fixture.detectChanges();
    const ticket = fixture.nativeElement.querySelector('#printable-ticket') as HTMLElement;
    const svg = ticket.querySelector('svg');
    expect(svg).not.toBeNull();
    expect(svg?.getAttribute('shape-rendering')).toBe('crispEdges');
    expect(svg?.getAttribute('aria-label')).toBe('QR Code para marcação online');
    expect(svg?.getAttribute('viewBox')).toMatch(/^0 0 \d+ \d+$/);
    expect(svg?.querySelector('rect')).not.toBeNull();
    expect(svg?.querySelector('path')?.getAttribute('d')).toBeTruthy();
    expect(ticket.textContent).toContain('Faça a sua próxima marcação');
    expect(ticket.textContent).toContain('https://exemplo.pt/marcar/gabinete');
    expect(ticket.innerHTML).not.toContain('<script');
    fixture.destroy();
  });

  it.each([null, '', '   ', 'javascript:alert(1)', 'ftp://exemplo.pt/x', 'não é url'])(
    'omite o bloco QR quando bookingUrl é %s',
    async (bookingUrl) => {
      const fixture = await open();
      fixture.componentRef.setInput('bookingUrl', bookingUrl);
      fixture.detectChanges();
      const ticket = fixture.nativeElement.querySelector('#printable-ticket') as HTMLElement;
      expect(ticket.querySelector('svg')).toBeNull();
      expect(ticket.textContent).not.toContain('Faça a sua próxima marcação');
      fixture.destroy();
    },
  );

  it('omite o QR sem lançar exceção quando o URL excede a capacidade do código', async () => {
    const fixture = await open();
    fixture.componentRef.setInput('bookingUrl', `https://exemplo.pt/marcar/${'a'.repeat(400)}`);
    expect(() => fixture.detectChanges()).not.toThrow();
    const ticket = fixture.nativeElement.querySelector('#printable-ticket') as HTMLElement;
    expect(ticket.querySelector('svg')).toBeNull();
    expect(ticket.textContent).not.toContain('Faça a sua próxima marcação');
    fixture.destroy();
  });

  function useClinic(clinicId = 'clinic-a') {
    const session = TestBed.inject(Session);
    session.establishmentId.set(null);
    session.user.set({
      id: 'operator',
      name: 'Operador',
      roles: ['Reception'],
      clinicId,
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
  }

  function qrOf(fixture: ComponentFixture<ThermalTicket>) {
    return fixture.nativeElement.querySelector('#printable-ticket') as HTMLElement;
  }

  it('deriva o QR de marcação da configuração do gabinete em vendas', async () => {
    api.workspace.mockReturnValue(
      of({ id: 'clinic-a', ticketWidthMm: 80, publicBookingSlug: 'gabinete-sul' }),
    );
    useClinic('clinic-a');
    const fixture = await open();
    fixture.componentRef.setInput('type', 'sale');
    fixture.detectChanges();

    const ticket = qrOf(fixture);
    expect(ticket.querySelector('svg')).not.toBeNull();
    expect(ticket.textContent).toContain('Faça a sua próxima marcação');
    expect(ticket.textContent).toContain('/marcar/gabinete-sul');
    fixture.destroy();
  });

  it.each(['payment', 'cash-summary', 'cash-close'])(
    'não deriva QR automático no tipo %s',
    async (type) => {
      api.workspace.mockReturnValue(
        of({ id: 'clinic-a', ticketWidthMm: 80, publicBookingSlug: 'gabinete-sul' }),
      );
      useClinic('clinic-a');
      const fixture = await open();
      fixture.componentRef.setInput('type', type);
      fixture.detectChanges();

      const ticket = qrOf(fixture);
      expect(ticket.querySelector('svg')).toBeNull();
      expect(ticket.textContent).not.toContain('Faça a sua próxima marcação');
      fixture.destroy();
    },
  );

  it('omite o QR automático quando publicBookingSlug é null', async () => {
    api.workspace.mockReturnValue(
      of({ id: 'clinic-a', ticketWidthMm: 80, publicBookingSlug: null }),
    );
    useClinic('clinic-a');
    const fixture = await open();
    fixture.componentRef.setInput('type', 'sale');
    fixture.detectChanges();

    const ticket = qrOf(fixture);
    expect(ticket.querySelector('svg')).toBeNull();
    expect(ticket.textContent).not.toContain('Faça a sua próxima marcação');
    fixture.destroy();
  });

  it('omite o QR automático quando o workspace é de outro gabinete', async () => {
    api.workspace.mockReturnValue(
      of({ id: 'clinic-b', ticketWidthMm: 80, publicBookingSlug: 'gabinete-sul' }),
    );
    useClinic('clinic-a');
    const fixture = await open();
    fixture.componentRef.setInput('type', 'sale');
    fixture.detectChanges();

    const ticket = qrOf(fixture);
    expect(ticket.querySelector('svg')).toBeNull();
    expect(ticket.textContent).not.toContain('Faça a sua próxima marcação');
    fixture.destroy();
  });

  it('a URL explícita tem prioridade sobre a derivada do workspace', async () => {
    api.workspace.mockReturnValue(
      of({ id: 'clinic-a', ticketWidthMm: 80, publicBookingSlug: 'gabinete-sul' }),
    );
    useClinic('clinic-a');
    const fixture = await open();
    fixture.componentRef.setInput('type', 'sale');
    fixture.componentRef.setInput('bookingUrl', 'https://exemplo.pt/marcar/manual');
    fixture.detectChanges();

    const ticket = qrOf(fixture);
    expect(ticket.textContent).toContain('https://exemplo.pt/marcar/manual');
    expect(ticket.textContent).not.toContain('/marcar/gabinete-sul');
    fixture.destroy();
  });

  it('permite fechar quando o formato não carrega e impede impressão com formato errado', async () => {
    api.workspace.mockReturnValue(throwError(() => new Error('offline')));
    const fixture = await open();
    expect(
      (
        fixture.nativeElement.querySelector(
          '.ticket-actions [variant=primary]',
        ) as HTMLButtonElement
      ).disabled,
    ).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).not.toBeNull();
    await fixture.componentInstance.print();
    expect(window.print).not.toHaveBeenCalled();
    expect(
      (
        fixture.nativeElement.querySelector(
          '.ticket-actions [variant=secondary]',
        ) as HTMLButtonElement
      ).disabled,
    ).toBe(false);
  });
});
