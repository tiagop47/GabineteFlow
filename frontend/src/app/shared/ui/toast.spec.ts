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
    service.show('Cliente arquivado.', { duration: 5000 });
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

  it('mantém o aviso com o rato sobre ele quando o foco sai primeiro', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Aviso com ação.', { duration: 8000 });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    vi.advanceTimersByTime(3000);
    item.dispatchEvent(new Event('focusin'));
    item.dispatchEvent(new Event('mouseenter'));
    item.dispatchEvent(new Event('focusout'));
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

  it('mantém o aviso com foco quando o rato sai primeiro', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Aviso com ação.', { duration: 8000 });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    vi.advanceTimersByTime(3000);
    item.dispatchEvent(new Event('mouseenter'));
    item.dispatchEvent(new Event('focusin'));
    item.dispatchEvent(new Event('mouseleave'));
    vi.advanceTimersByTime(30000);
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

  it('ignora libertações duplicadas e não agenda um segundo temporizador', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Aviso com ação.', { duration: 8000 });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    item.dispatchEvent(new Event('focusin'));
    item.dispatchEvent(new Event('focusout'));
    item.dispatchEvent(new Event('focusout'));

    item.dispatchEvent(new Event('focusin'));
    vi.advanceTimersByTime(8000);
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);
  });

  it('fecha ao libertar o foco quando o prazo expirou durante a espera', () => {
    vi.useFakeTimers();
    const service = TestBed.inject(ToastService);
    const fixture = TestBed.createComponent(ToastOutlet);
    service.show('Guardado.', { duration: 5000, actionLabel: 'Anular', action: vi.fn() });
    fixture.detectChanges();
    const item = fixture.nativeElement.querySelector('gf-toast-item') as HTMLElement;

    vi.advanceTimersByTime(4999);
    vi.setSystemTime(Date.now() + 10000);
    item.dispatchEvent(new Event('focusin'));
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    const closeButton = item.querySelector('button[aria-label="Fechar aviso"]') as HTMLElement;
    item.dispatchEvent(new FocusEvent('focusout', { relatedTarget: closeButton }));
    fixture.detectChanges();
    expect(service.toasts()).toHaveLength(1);

    item.dispatchEvent(new FocusEvent('focusout'));
    fixture.detectChanges();
    expect(service.toasts()).toEqual([]);
  });

  it('mostra ícones distintos do botão de fechar para cada tom e garante alvo de 44px no fecho', () => {
    const tones = ['success', 'info', 'warning', 'danger'] as const;
    const paths = new Set<string>();

    for (const tone of tones) {
      const fixture = TestBed.createComponent(ToastItem);
      fixture.componentRef.setInput('toast', {
        id: 1,
        message: `Aviso ${tone}`,
        tone,
        duration: 0,
      });
      fixture.detectChanges();

      const host = fixture.nativeElement as HTMLElement;
      const closeButton = host.querySelector<HTMLButtonElement>(
        'button[aria-label="Fechar aviso"]',
      )!;
      expect(closeButton.classList.contains('h-11')).toBe(true);
      expect(closeButton.classList.contains('w-11')).toBe(true);

      const closePath = closeButton.querySelector('svg path')?.getAttribute('d');
      const statusPath = host.querySelector('[data-toast-icon] path')?.getAttribute('d');
      expect(statusPath).toBeTruthy();
      expect(statusPath).not.toBe(closePath);
      paths.add(statusPath!);
    }

    expect(paths.size).toBe(tones.length);
  });
});
