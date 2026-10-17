import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  input,
  output,
  viewChild,
} from '@angular/core';
import { Icon } from './icon';
@Component({
  selector: 'gf-dialog',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template:
    '<dialog #dialog aria-labelledby="dialog-title" (cancel)="cancel($event)"><header class="dialog-header"><div><span class="eyebrow">GABINETEFLOW</span><h2 id="dialog-title">{{ title() }}</h2></div><button type="button" class="icon-button" aria-label="Fechar" [disabled]="busy()" (click)="closed.emit()"><gf-icon name="close" /></button></header><ng-content /></dialog>',
  styles:
    'dialog{border:1px solid var(--line);border-radius:20px;padding:26px;width:min(580px,calc(100vw - 28px));max-height:90dvh;box-shadow:0 24px 80px #173c3930;background:var(--paper);color:var(--ink)}dialog::backdrop{background:#132d2b66;backdrop-filter:blur(3px)}.dialog-header{display:flex;justify-content:space-between;gap:20px;align-items:start;margin-bottom:24px}h2{margin:7px 0 0;font-size:1.5rem}',
})
export class Dialog implements AfterViewInit {
  readonly title = input.required<string>();
  readonly busy = input(false);
  readonly closed = output<void>();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  ngAfterViewInit(): void {
    this.dialog().nativeElement.showModal();
  }
  cancel(event: Event): void {
    event.preventDefault();
    if (!this.busy()) this.closed.emit();
  }
}
