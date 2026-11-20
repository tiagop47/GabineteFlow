import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  input,
  OnDestroy,
  output,
  viewChild,
} from '@angular/core';
import { Icon } from './icon';
@Component({
  selector: 'gf-dialog',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template:
    '<dialog #dialog [attr.aria-labelledby]="titleId" [class.obscure]="obscureBackground()" (cancel)="cancel($event)"><header class="dialog-header"><div><span class="eyebrow">GABINETEFLOW</span><h2 [id]="titleId">{{ title() }}</h2></div>@if (dismissible()) {<button type="button" class="icon-button" aria-label="Fechar" [disabled]="busy()" (click)="closed.emit()"><gf-icon name="close" /></button>}</header><ng-content /></dialog>',
  styles:
    'dialog{--dialog-padding:26px;margin:auto;border:1px solid var(--color-line);border-radius:20px;padding:var(--dialog-padding);width:min(580px,calc(100vw - 16px));max-height:90dvh;box-shadow:0 24px 80px color-mix(in srgb,var(--color-brand-900) 19%,transparent);background:var(--color-surface);color:var(--color-ink)}dialog::backdrop{background:color-mix(in srgb,var(--color-brand-900) 40%,transparent);backdrop-filter:blur(3px)}dialog.obscure::backdrop{background:var(--color-canvas)}.dialog-header{display:flex;justify-content:space-between;gap:20px;align-items:start;margin-bottom:24px}h2{margin:7px 0 0;font-size:1.5rem}@media (max-width:640px){dialog{--dialog-padding:16px;border-radius:14px}.dialog-header{margin-bottom:16px}}',
})
export class Dialog implements AfterViewInit, OnDestroy {
  private static nextId = 0;
  protected readonly titleId = `gf-dialog-title-${++Dialog.nextId}`;
  readonly title = input.required<string>();
  readonly busy = input(false);
  readonly dismissible = input(true);
  readonly obscureBackground = input(false);
  readonly closed = output<void>();
  private readonly dialog = viewChild<ElementRef<HTMLDialogElement>>('dialog');
  private previouslyFocused: HTMLElement | null = null;
  ngAfterViewInit(): void {
    this.previouslyFocused =
      document.activeElement instanceof HTMLElement ? document.activeElement : null;
    this.dialog()?.nativeElement.showModal();
  }
  ngOnDestroy(): void {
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
