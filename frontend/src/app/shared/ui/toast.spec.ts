import { TestBed } from '@angular/core/testing';
import { ToastItem, ToastOutlet, ToastService } from './toast';

describe('Avisos temporários', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('acrescenta, fecha e executa a ação de anular', () => {
    const service = TestBed.inject(ToastService);
    const undo = vi.fn();

    const id = service.show('Pedido recusado.', {
      tone: 'success',
      actionLabel: 'Anular',
      action: undo,
    });

    expect(service.toasts()).toEqual([
      expect.objectContaining({ id, message: 'Pedido recusado.', tone: 'success' }),
    ]);

    service.run(id);

    expect(undo).toHaveBeenCalledTimes(1);
    expect(service.toasts()).toEqual([]);
  });

  it('anuncia na região viva e expõe o botão de anular e o fecho', () => {
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    const undo = vi.fn();
    service.show('Pedido recusado.', { tone: 'success', actionLabel: 'Anular', action: undo });
    fixture.detectChanges();

    const live = fixture.nativeElement.querySelector('[role="status"]') as HTMLElement;
    expect(live.getAttribute('aria-live')).toBe('polite');
    expect(live.textContent).toContain('Pedido recusado.');

    Array.from(live.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Anular'))!
      .click();

    expect(undo).toHaveBeenCalledTimes(1);
    expect(service.toasts()).toEqual([]);
  });

  it('fecha sozinho depois do tempo indicado', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Paciente arquivado.', { duration: 5000 });
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    vi.advanceTimersByTime(4999);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    vi.advanceTimersByTime(1);
    fixture.detectChanges();
    expect(service.toasts()).toEqual([]);
  });

  it('mantém o aviso quando a duração é zero', () => {
    vi.useFakeTimers();
    const fixture = TestBed.createComponent(ToastItem);
    fixture.componentRef.setInput('toast', {
      id: 1,
      message: 'Guardado.',
      tone: 'info' as const,
      duration: 0,
    });
    fixture.detectChanges();

    vi.advanceTimersByTime(60000);
    expect(fixture.nativeElement.textContent).toContain('Guardado.');
  });

  it('não fecha enquanto o aviso tem foco e retoma o tempo restante ao sair', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Aviso com ação.', { duration: 8000, actionLabel: 'Anular', action: vi.fn() });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    vi.advanceTimersByTime(3000);
    item.dispatchEvent(new Event('focusin'));
    vi.advanceTimersByTime(60000);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    item.dispatchEvent(new Event('focusout'));
    vi.advanceTimersByTime(4999);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    vi.advanceTimersByTime(1);
    fixture.detectChanges();
    expect(service.toasts()).toEqual([]);
  });

  it('não fecha enquanto o rato está sobre o aviso', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Guardado.', { duration: 5000 });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    item.dispatchEvent(new Event('mouseenter'));
    vi.advanceTimersByTime(30000);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    item.dispatchEvent(new Event('mouseleave'));
    vi.advanceTimersByTime(4999);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    vi.advanceTimersByTime(1);
    fixture.detectChanges();
    expect(service.toasts()).toEqual([]);
  });
});
