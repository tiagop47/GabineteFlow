import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ThermalTicket } from './thermal-ticket';
import { Dialog } from './dialog';
import { ClinicApi } from '../core/clinic-api';

describe('Talão com formato do gabinete', () => {
  const api = { workspace: vi.fn() };
  beforeEach(() => {
    api.workspace.mockReturnValue(of({ ticketWidthMm: 80 }));
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});
    vi.spyOn(window, 'print').mockImplementation(() => {});
    TestBed.configureTestingModule({ providers: [{ provide: ClinicApi, useValue: api }] });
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
      expect(pageStyle).toBeDefined();
      fixture.destroy();
      expect(pageStyle!.isConnected).toBe(false);
    },
  );

  it('fecha sem abrir a impressão', async () => {
    const fixture = await open();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    (
      fixture.nativeElement.querySelector('.ticket-actions .secondary') as HTMLButtonElement
    ).click();
    expect(closed).toHaveBeenCalledOnce();
    expect(window.print).not.toHaveBeenCalled();
  });

  it('permite fechar quando o formato não carrega e impede impressão com formato errado', async () => {
    api.workspace.mockReturnValue(throwError(() => new Error('offline')));
    const fixture = await open();
    expect(
      (fixture.nativeElement.querySelector('.ticket-actions .primary') as HTMLButtonElement)
        .disabled,
    ).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).not.toBeNull();
    await fixture.componentInstance.print();
    expect(window.print).not.toHaveBeenCalled();
    expect(
      (fixture.nativeElement.querySelector('.ticket-actions .secondary') as HTMLButtonElement)
        .disabled,
    ).toBe(false);
  });
});
