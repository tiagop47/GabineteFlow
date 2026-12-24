import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Dialog } from './dialog';

@Component({
  imports: [Dialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (open()) {
      <gf-dialog
        title="Detalhes"
        [variant]="variant()"
        [dismissible]="dismissible()"
        [backdropDismiss]="backdropDismiss()"
        [busy]="busy()"
        (closed)="onClose()"
      >
        <p class="dialog-body">Conteúdo do diálogo</p>
      </gf-dialog>
    }
    @if (nestedOpen()) {
      <gf-dialog title="Confirmar" (closed)="nestedOpen.set(false)">
        <p>Diálogo interno</p>
      </gf-dialog>
    }
  `,
})
class DialogHost {
  readonly open = signal(true);
  readonly variant = signal<'modal' | 'drawer'>('modal');
  readonly nestedOpen = signal(false);
  readonly dismissible = signal(true);
  readonly backdropDismiss = signal(true);
  readonly busy = signal(false);
  readonly closedSpy = vi.fn();

  onClose(): void {
    this.closedSpy();
    this.open.set(false);
  }
}

describe('gf-dialog', () => {
  let originalShowModal: typeof HTMLDialogElement.prototype.showModal | undefined;
  let originalClose: typeof HTMLDialogElement.prototype.close | undefined;

  function pointer(target: Element, type: string, x: number): void {
    target.dispatchEvent(new MouseEvent(type, { bubbles: true, clientX: x, clientY: 20 }));
  }

  function clickBackdrop(dialog: HTMLDialogElement): void {
    pointer(dialog, 'pointerdown', 0);
    pointer(dialog, 'pointerup', 0);
    pointer(dialog, 'click', 0);
  }

  beforeEach(() => {
    document.body.classList.remove('overflow-hidden');
    // jsdom does not implement HTMLDialogElement.showModal/close natively.
    originalShowModal = HTMLDialogElement.prototype.showModal;
    originalClose = HTMLDialogElement.prototype.close;
    HTMLDialogElement.prototype.showModal = function (this: HTMLDialogElement) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close = function (this: HTMLDialogElement) {
      this.removeAttribute('open');
    };
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    HTMLDialogElement.prototype.showModal = originalShowModal as never;
    HTMLDialogElement.prototype.close = originalClose as never;
    vi.restoreAllMocks();
    document.body.classList.remove('overflow-hidden');
  });

  it('fecha ao clicar no backdrop quando dismissible e não ocupado, e ignora cliques internos', () => {
    const fixture = TestBed.createComponent(DialogHost);
    fixture.detectChanges();
    const host = fixture.componentInstance;
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
    const body = (fixture.nativeElement as HTMLElement).querySelector('.dialog-body')!;
    vi.spyOn(dialog, 'getBoundingClientRect').mockReturnValue(new DOMRect(10, 10, 100, 100));

    // Clicking inside the dialog must never close it.
    body.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    // Dragging pointer from inside and releasing on backdrop must not close it.
    pointer(body, 'pointerdown', 20);
    pointer(dialog, 'pointerup', 0);
    pointer(dialog, 'click', 0);
    expect(host.closedSpy).not.toHaveBeenCalled();

    // A captured gesture can report the dialog as target even when it ends inside its bounds.
    pointer(dialog, 'pointerdown', 0);
    pointer(dialog, 'pointerup', 20);
    pointer(dialog, 'click', 0);
    expect(host.closedSpy).not.toHaveBeenCalled();

    // Clicking directly on the backdrop closes the dialog.
    clickBackdrop(dialog);
    fixture.detectChanges();
    expect(host.closedSpy).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.querySelector('dialog')).toBeNull();
  });

  it('limpa o gesto de fundo quando o navegador cancela o ponteiro', () => {
    const fixture = TestBed.createComponent(DialogHost);
    fixture.detectChanges();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
    for (const event of ['pointerdown', 'pointercancel', 'pointerup', 'click']) {
      pointer(dialog, event, 0);
    }
    expect(fixture.componentInstance.closedSpy).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('não fecha ao clicar no backdrop quando ocupado, não dismissible ou backdropDismiss=false', () => {
    const fixture = TestBed.createComponent(DialogHost);
    const host = fixture.componentInstance;
    fixture.detectChanges();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;

    host.busy.set(true);
    fixture.detectChanges();
    clickBackdrop(dialog);
    expect(host.closedSpy).not.toHaveBeenCalled();

    host.busy.set(false);
    host.dismissible.set(false);
    fixture.detectChanges();
    clickBackdrop(dialog);
    expect(host.closedSpy).not.toHaveBeenCalled();

    host.dismissible.set(true);
    host.backdropDismiss.set(false);
    fixture.detectChanges();
    clickBackdrop(dialog);
    expect(host.closedSpy).not.toHaveBeenCalled();

    fixture.destroy();
  });

  it('sobe o diálogo quando o teclado reduz o visual viewport', () => {
    const listeners = new Map<string, () => void>();
    const viewport = {
      height: 400,
      offsetTop: 20,
      addEventListener: vi.fn((type: string, listener: () => void) =>
        listeners.set(type, listener),
      ),
      removeEventListener: vi.fn((type: string) => listeners.delete(type)),
    };
    const descriptor = Object.getOwnPropertyDescriptor(window, 'visualViewport');
    Object.defineProperty(window, 'visualViewport', { configurable: true, value: viewport });
    try {
      const fixture = TestBed.createComponent(DialogHost);
      fixture.detectChanges();
      const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
      const shift = 20 - (window.innerHeight - 400) / 2;
      expect(dialog.style.getPropertyValue('--gf-vv-height')).toBe('400px');
      expect(dialog.style.getPropertyValue('--gf-vv-shift')).toBe(`${shift}px`);

      // A taller visual viewport (URL bar collapsed) is followed too.
      viewport.height = 500;
      listeners.get('resize')?.();
      expect(dialog.style.getPropertyValue('--gf-vv-height')).toBe('500px');

      fixture.destroy();
      expect(viewport.removeEventListener).toHaveBeenCalledWith('resize', expect.any(Function));
      expect(viewport.removeEventListener).toHaveBeenCalledWith('scroll', expect.any(Function));
    } finally {
      if (descriptor) Object.defineProperty(window, 'visualViewport', descriptor);
      else Reflect.deleteProperty(window, 'visualViewport');
    }
  });

  it('keeps the dialog shift at zero when the keyboard resizes the layout viewport', () => {
    const descriptor = Object.getOwnPropertyDescriptor(window, 'visualViewport');
    Object.defineProperty(window, 'visualViewport', {
      configurable: true,
      value: {
        height: window.innerHeight,
        offsetTop: 20,
        addEventListener: vi.fn(),
        removeEventListener: vi.fn(),
      },
    });
    try {
      const fixture = TestBed.createComponent(DialogHost);
      fixture.detectChanges();
      const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
      expect(dialog.style.getPropertyValue('--gf-vv-shift')).toBe('0px');
      fixture.destroy();
    } finally {
      if (descriptor) Object.defineProperty(window, 'visualViewport', descriptor);
      else Reflect.deleteProperty(window, 'visualViewport');
    }
  });

  it('bloqueia o scroll do body enquanto há diálogos abertos e coordena diálogos aninhados', () => {
    const fixture = TestBed.createComponent(DialogHost);
    const host = fixture.componentInstance;
    fixture.detectChanges();
    expect(document.body.classList.contains('overflow-hidden')).toBe(true);

    host.nestedOpen.set(true);
    fixture.detectChanges();
    expect(document.body.classList.contains('overflow-hidden')).toBe(true);

    // Closing the inner dialog keeps body scroll locked for the outer dialog.
    host.nestedOpen.set(false);
    fixture.detectChanges();
    expect(document.body.classList.contains('overflow-hidden')).toBe(true);

    // Closing the last open dialog restores scrolling.
    host.open.set(false);
    fixture.detectChanges();
    expect(document.body.classList.contains('overflow-hidden')).toBe(false);
  });

  it('aplica a variante drawer quando pedida', () => {
    const fixture = TestBed.createComponent(DialogHost);
    const host = fixture.componentInstance;
    host.variant.set('drawer');
    fixture.detectChanges();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
    expect(dialog.classList.contains('drawer')).toBe(true);
    fixture.destroy();
  });
});
