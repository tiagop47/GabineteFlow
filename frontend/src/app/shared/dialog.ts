import { DOCUMENT } from '@angular/common';
import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  input,
  OnDestroy,
  output,
  viewChild,
} from '@angular/core';
import { acquireBodyScrollLock } from '../core/scroll-lock';
import { Icon } from './icon';

@Component({
  selector: 'gf-dialog',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog
      #dialog
      [attr.aria-labelledby]="titleId"
      [class.drawer]="variant() === 'drawer'"
      [class.obscure]="obscureBackground()"
      (cancel)="cancel($event)"
      (pointerdown)="onPointerDown($event)"
      (pointerup)="onPointerUp($event)"
      (pointercancel)="resetBackdropGesture()"
    >
      <header class="dialog-header" data-dialog-header>
        <h2 [id]="titleId">{{ title() }}</h2>
        @if (dismissible()) {
          <button
            type="button"
            class="inline-grid size-11 shrink-0 place-items-center rounded-full border border-line bg-transparent text-ink transition-colors duration-150 hover:bg-subtle focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
            aria-label="Fechar"
            [disabled]="busy()"
            (click)="closed.emit()"
          >
            <gf-icon name="close" />
          </button>
        }
      </header>
      <div class="dialog-surface">
        <ng-content />
      </div>
    </dialog>
  `,
  styles: `
    dialog {
      --dialog-padding: 26px;
      margin: auto;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-2xl);
      padding: 0;
      width: min(
        580px,
        calc(100vw - 16px - env(safe-area-inset-left, 0px) - env(safe-area-inset-right, 0px))
      );
      max-height: min(
        90dvh,
        calc(100dvh - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px) - 16px)
      );
      overflow: hidden;
      box-shadow: var(--shadow-overlay);
      background: var(--color-surface);
      color: var(--color-ink);
    }
    dialog::backdrop {
      background: color-mix(in srgb, var(--color-ink) 22%, transparent);
      backdrop-filter: blur(4px);
      animation: gf-backdrop-in var(--duration-panel) var(--ease-motion);
    }
    @keyframes gf-backdrop-in {
      from {
        opacity: 0;
      }
      to {
        opacity: 1;
      }
    }
    dialog.obscure::backdrop {
      background: var(--color-canvas);
    }
    dialog[open] {
      display: flex;
      flex-direction: column;
      animation: gf-dialog-in var(--duration-panel) var(--ease-motion);
    }
    dialog.drawer {
      inset: 0 0 0 auto;
      margin: 0;
      width: min(100%, 34rem);
      height: 100dvh;
      max-height: none;
      border-top: 0;
      border-right: 0;
      border-bottom: 0;
      border-radius: var(--radius-xl) 0 0 var(--radius-xl);
      padding-inline: env(safe-area-inset-left, 0px) env(safe-area-inset-right, 0px);
    }
    dialog.drawer[open] {
      animation: gf-drawer-in var(--duration-panel) var(--ease-motion);
    }
    dialog.drawer .dialog-header {
      padding-top: max(var(--dialog-padding), env(safe-area-inset-top, 0px));
      padding-bottom: 16px;
      margin-bottom: 0;
      border-bottom: 1px solid var(--color-line);
    }
    dialog.drawer .dialog-surface {
      padding-top: 20px;
      padding-bottom: max(var(--dialog-padding), env(safe-area-inset-bottom, 0px));
    }
    @keyframes gf-dialog-in {
      from {
        opacity: 0;
        transform: translateY(calc(var(--gf-vv-shift, 0px) + 8px)) scale(0.98);
      }
      to {
        opacity: 1;
        transform: translateY(var(--gf-vv-shift, 0px));
      }
    }
    @keyframes gf-drawer-in {
      from {
        opacity: 0;
        transform: translateX(24px);
      }
      to {
        opacity: 1;
        transform: translateX(0);
      }
    }
    @keyframes gf-sheet-in {
      from {
        opacity: 0;
        transform: translateY(24px);
      }
      to {
        opacity: 1;
        transform: translateY(0);
      }
    }
    .dialog-header {
      flex: none;
      display: flex;
      justify-content: space-between;
      gap: 16px;
      align-items: center;
      padding: 22px var(--dialog-padding) 18px;
      border-bottom: 1px solid var(--color-line);
    }
    .dialog-surface {
      flex: 1 1 auto;
      min-height: 0;
      padding: 20px var(--dialog-padding)
        max(var(--dialog-padding), env(safe-area-inset-bottom, 0px));
      overflow-y: auto;
      overscroll-behavior: contain;
    }
    h2 {
      min-width: 0;
      margin: 0;
      font-size: 1.25rem;
      line-height: 1.3;
      font-weight: 600;
      letter-spacing: -0.01em;
      overflow-wrap: anywhere;
    }
    @media (max-width: 640px) {
      dialog {
        --dialog-padding: 16px;
        width: min(
          580px,
          calc(100vw - 24px - env(safe-area-inset-left, 0px) - env(safe-area-inset-right, 0px))
        );
        border-radius: var(--radius-2xl);
        /* visualViewport shrinks when the keyboard opens (iOS); keep the sheet above it and
           inside the notch/home-indicator area. */
        max-height: min(
          90dvh,
          calc(100dvh - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px) - 16px),
          calc(var(--gf-vv-height, 100dvh) - 16px)
        );
        transform: translateY(var(--gf-vv-shift, 0px));
      }
      dialog.drawer {
        inset: auto 0 0 0;
        width: 100%;
        max-width: none;
        height: auto;
        max-height: min(92dvh, calc(var(--gf-vv-height, 100dvh) - 16px));
        margin: 0;
        border-left: 0;
        border-right: 0;
        border-bottom: 0;
        border-radius: var(--radius-2xl) var(--radius-2xl) 0 0;
        transform: none;
      }
      dialog.drawer[open] {
        animation: gf-sheet-in var(--duration-panel) var(--ease-motion);
      }
      .dialog-header {
        padding-top: 18px;
        padding-bottom: 14px;
      }
      .dialog-surface {
        padding-top: 16px;
        scroll-padding-block: 16px 96px;
      }
    }
    @media (prefers-reduced-motion: reduce) {
      dialog[open],
      dialog.drawer[open],
      dialog::backdrop {
        animation: none;
      }
    }
    @media print {
      dialog,
      .dialog-surface {
        max-height: none;
        overflow: visible;
        padding: 0;
      }
      dialog.drawer {
        width: 100%;
        height: 100dvh;
        max-height: none;
        border-left: 0;
        border-radius: 0;
        transform: none;
      }
      .dialog-header {
        margin-bottom: 0;
        padding: 0;
      }
    }
  `,
})
export class Dialog implements AfterViewInit, OnDestroy {
  private static nextId = 0;
  private readonly document = inject(DOCUMENT);
  protected readonly titleId = `gf-dialog-title-${++Dialog.nextId}`;
  readonly title = input.required<string>();
  readonly variant = input<'modal' | 'drawer'>('modal');
  readonly busy = input(false);
  readonly dismissible = input(true);
  readonly backdropDismiss = input(true);
  readonly obscureBackground = input(false);
  readonly closed = output<void>();
  private readonly dialog = viewChild<ElementRef<HTMLDialogElement>>('dialog');
  private previouslyFocused: HTMLElement | null = null;
  private releaseScrollLock: (() => void) | null = null;
  private releaseViewportTracking: (() => void) | null = null;
  private backdropPointer: number | null = null;
  private releasedOnBackdrop = false;

  ngAfterViewInit(): void {
    this.previouslyFocused =
      this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;
    this.releaseScrollLock = acquireBodyScrollLock(this.document);
    const dialog = this.dialog()?.nativeElement;
    dialog?.addEventListener('click', this.onBackdropClick);
    dialog?.addEventListener('focusin', this.onFocusIn);
    dialog?.showModal();
    this.trackVisualViewport();
  }

  protected onPointerDown(event: PointerEvent): void {
    this.resetBackdropGesture();
    if (event.button === 0 && this.isBackdrop(event)) this.backdropPointer = event.pointerId;
  }

  protected onPointerUp(event: PointerEvent): void {
    this.releasedOnBackdrop = this.backdropPointer === event.pointerId && this.isBackdrop(event);
    this.backdropPointer = null;
  }

  protected resetBackdropGesture(): void {
    this.backdropPointer = null;
    this.releasedOnBackdrop = false;
  }

  private readonly onBackdropClick = (event: MouseEvent): void => {
    const onBackdrop = this.releasedOnBackdrop && this.isBackdrop(event);
    this.resetBackdropGesture();
    if (onBackdrop && this.dismissible() && this.backdropDismiss() && !this.busy()) {
      this.closed.emit();
    }
  };

  /** Keep the focused field visible when the on-screen keyboard shrinks the visual viewport. */
  private readonly onFocusIn = (event: FocusEvent): void => {
    const target = event.target;
    if (!(target instanceof HTMLElement)) return;
    requestAnimationFrame(() => {
      if (typeof target.scrollIntoView === 'function') {
        target.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      }
    });
  };

  private trackVisualViewport(): void {
    const view = this.document.defaultView;
    const dialog = this.dialog()?.nativeElement;
    const viewport = view?.visualViewport;
    if (!view || !dialog || !viewport) return;
    const update = (): void => {
      const height = viewport.height;
      const top = viewport.offsetTop;
      dialog.style.setProperty('--gf-vv-height', `${height}px`);
      // Counter the half of the layout viewport hidden by the keyboard; zero when it resizes the page.
      const hiddenHeight = Math.max(0, view.innerHeight - height);
      const shift = hiddenHeight > 1 ? top - hiddenHeight / 2 : 0;
      dialog.style.setProperty('--gf-vv-shift', `${shift}px`);
    };
    update();
    viewport.addEventListener('resize', update);
    viewport.addEventListener('scroll', update);
    this.releaseViewportTracking = () => {
      viewport.removeEventListener('resize', update);
      viewport.removeEventListener('scroll', update);
    };
  }

  private isBackdrop(event: MouseEvent): boolean {
    const dialog = this.dialog()!.nativeElement;
    if (event.target !== dialog) return false;
    const { left, right, top, bottom } = dialog.getBoundingClientRect();
    return (
      event.clientX < left ||
      event.clientX >= right ||
      event.clientY < top ||
      event.clientY >= bottom
    );
  }

  ngOnDestroy(): void {
    this.releaseScrollLock?.();
    this.releaseScrollLock = null;
    this.releaseViewportTracking?.();
    this.releaseViewportTracking = null;
    const dialog = this.dialog()?.nativeElement;
    dialog?.removeEventListener('click', this.onBackdropClick);
    dialog?.removeEventListener('focusin', this.onFocusIn);
    if (dialog?.open) dialog.close();
    // Native dialog already restores focus in most browsers; keep it explicit for the ones that do not.
    if (
      this.previouslyFocused?.isConnected &&
      !(this.previouslyFocused as HTMLButtonElement).disabled
    ) {
      this.previouslyFocused.focus();
    } else {
      const main = this.document.getElementById('main');
      if (main instanceof HTMLElement) main.focus();
    }
  }

  cancel(event: Event): void {
    event.preventDefault();
    if (this.dismissible() && !this.busy()) this.closed.emit();
  }
}
