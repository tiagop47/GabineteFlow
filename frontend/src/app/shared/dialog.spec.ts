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
    HTMLDialogElement.prototype.showModal = originalShowModal as never;
    HTMLDialogElement.prototype.close = originalClose as never;
    vi.restoreAllMocks();
    document.body.classList.remove('overflow-hidden');
    TestBed.resetTestingModule();
  });

  it('fecha ao clicar no backdrop quando dismissible e não ocupado, e ignora cliques internos', () => {
    const fixture = TestBed.createComponent(DialogHost);
    fixture.detectChanges();
    const host = fixture.componentInstance;
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;
    const body = (fixture.nativeElement as HTMLElement).querySelector('.dialog-body')!;

    // Clicking inside the dialog must never close it.
    body.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    // Dragging pointer from inside and releasing on backdrop must not close it.
    body.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    dialog.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    // Clicking directly on the backdrop closes the dialog.
    dialog.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    dialog.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    fixture.detectChanges();
    expect(host.closedSpy).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.querySelector('dialog')).toBeNull();
  });

  it('não fecha ao clicar no backdrop quando ocupado, não dismissible ou backdropDismiss=false', () => {
    const fixture = TestBed.createComponent(DialogHost);
    const host = fixture.componentInstance;
    fixture.detectChanges();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;

    host.busy.set(true);
    fixture.detectChanges();
    dialog.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    host.busy.set(false);
    host.dismissible.set(false);
    fixture.detectChanges();
    dialog.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    host.dismissible.set(true);
    host.backdropDismiss.set(false);
    fixture.detectChanges();
    dialog.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    expect(host.closedSpy).not.toHaveBeenCalled();

    fixture.destroy();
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
});
