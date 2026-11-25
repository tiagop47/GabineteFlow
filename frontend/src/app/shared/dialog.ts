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
      [class.obscure]="obscureBackground()"
      (cancel)="cancel($event)"
    >
      <header class="dialog-header">
        <div>
          <span class="eyebrow">GABINETEFLOW</span>
          <h2 [id]="titleId">{{ title() }}</h2>
        </div>
        @if (dismissible()) {
          <button
            type="button"
            class="icon-button"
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
      border-radius: 20px;
      padding: 0;
      width: min(580px, calc(100vw - 16px));
      max-height: 90dvh;
      overflow: hidden;
      box-shadow: 0 24px 80px color-mix(in srgb, var(--color-brand-900) 19%, transparent);
      background: var(--color-surface);
      color: var(--color-ink);
    }
    dialog::backdrop {
      background: color-mix(in srgb, var(--color-brand-900) 40%, transparent);
      backdrop-filter: blur(3px);
    }
    dialog.obscure::backdrop {
      background: var(--color-canvas);
    }
    dialog[open] {
      display: flex;
      flex-direction: column;
    }
    .dialog-header {
      flex: none;
      display: flex;
      justify-content: space-between;
      gap: 20px;
      align-items: start;
      padding: var(--dialog-padding) var(--dialog-padding) 0;
      margin-bottom: 24px;
    }
    .dialog-surface {
      flex: 1 1 auto;
      min-height: 0;
      padding: 0 var(--dialog-padding) var(--dialog-padding);
      overflow-y: auto;
      overscroll-behavior: contain;
    }
    h2 {
      margin: 7px 0 0;
      font-size: 1.5rem;
    }
    @media (max-width: 640px) {
      dialog {
        --dialog-padding: 16px;
        border-radius: 14px;
      }
      .dialog-header {
        margin-bottom: 16px;
      }
    }
    @media print {
      dialog,
      .dialog-surface {
        max-height: none;
        overflow: visible;
        padding: 0;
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
  readonly busy = input(false);
  readonly dismissible = input(true);
  readonly backdropDismiss = input(true);
  readonly obscureBackground = input(false);
  readonly closed = output<void>();
  private readonly dialog = viewChild<ElementRef<HTMLDialogElement>>('dialog');
  private previouslyFocused: HTMLElement | null = null;
  private releaseScrollLock: (() => void) | null = null;
  private listeners: AbortController | null = null;
  private pointerDownInside = false;

  ngAfterViewInit(): void {
    this.previouslyFocused =
      this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;
    this.releaseScrollLock = acquireBodyScrollLock(this.document);
    const dialog = this.dialog()?.nativeElement;
    if (!dialog) return;
    this.listeners = new AbortController();
    dialog.addEventListener(
      'pointerdown',
      (event) => {
        this.pointerDownInside = event.target !== dialog;
      },
      { signal: this.listeners.signal },
    );
    dialog.addEventListener(
      'click',
      (event) => {
        const startedInside = this.pointerDownInside;
        this.pointerDownInside = false;
        if (startedInside || event.target !== dialog) return;
        if (this.dismissible() && this.backdropDismiss() && !this.busy()) this.closed.emit();
      },
      { signal: this.listeners.signal },
    );
    dialog.showModal();
  }

  ngOnDestroy(): void {
    this.listeners?.abort();
    this.listeners = null;
    this.releaseScrollLock?.();
    this.releaseScrollLock = null;
    const dialog = this.dialog()?.nativeElement;
    if (dialog?.open) dialog.close();
    // Native dialog already restores focus in most browsers; keep it explicit for the ones that do not.
    this.previouslyFocused?.focus();
  }

  cancel(event: Event): void {
    event.preventDefault();
    if (this.dismissible() && !this.busy()) this.closed.emit();
  }
}
