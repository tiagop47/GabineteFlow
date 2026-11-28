import {
  ChangeDetectionStrategy,
  Component,
  inject,
  Injectable,
  input,
  OnDestroy,
  OnInit,
  output,
  signal,
} from '@angular/core';
import { Icon } from '../icon';
import { UiButton } from './primitives';

export type ToastTone = 'success' | 'info' | 'warning' | 'danger';

const toastIcons = {
  success: 'check',
  info: 'bell',
  warning: 'bell',
  danger: 'close',
} as const;

export interface Toast {
  id: number;
  message: string;
  tone: ToastTone;
  actionLabel?: string;
  action?: () => void;
  duration: number;
}

export interface ToastOptions {
  tone?: ToastTone;
  actionLabel?: string;
  action?: () => void;
  duration?: number;
}

/**
 * Short confirmations that do not block the screen. The action is the optional "Anular" button.
 *
 *   toast.show('Pedido recusado.', { tone: 'success', actionLabel: 'Anular', action: undo });
 */
@Injectable({ providedIn: 'root' })
export class ToastService {
  private nextId = 0;
  private readonly items = signal<Toast[]>([]);
  readonly toasts = this.items.asReadonly();

  show(message: string, options: ToastOptions = {}): number {
    const id = ++this.nextId;
    this.items.update((items) => [
      ...items,
      {
        id,
        message,
        tone: options.tone ?? 'info',
        actionLabel: options.actionLabel,
        action: options.action,
        duration: options.duration ?? 8000,
      },
    ]);
    return id;
  }

  dismiss(id: number): void {
    this.items.update((items) => items.filter((item) => item.id !== id));
  }

  run(id: number): void {
    const toast = this.items().find((item) => item.id === id);
    this.dismiss(id);
    toast?.action?.();
  }
}

@Component({
  selector: 'gf-toast-item',
  imports: [Icon, UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div
      class="flex items-start gap-3 rounded-md border p-4 shadow-overlay"
      [class]="toneClass(toast().tone)"
    >
      <gf-icon [name]="icon(toast().tone)" class="mt-0.5" />
      <p class="m-0 flex-1 text-sm">{{ toast().message }}</p>
      @if (toast().actionLabel) {
        <button gfButton variant="quiet" (click)="acted.emit()">{{ toast().actionLabel }}</button>
      }
      <button
        type="button"
        class="inline-flex h-10 w-10 shrink-0 items-center justify-center rounded-sm text-current hover:bg-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
        aria-label="Fechar aviso"
        (click)="closed.emit()"
      >
        <gf-icon name="close" />
      </button>
    </div>
  `,
  host: {
    class: 'pointer-events-auto block w-full max-w-md',
    '(focusin)': 'hold()',
    '(focusout)': 'release()',
    '(mouseenter)': 'hold()',
    '(mouseleave)': 'release()',
  },
})
export class ToastItem implements OnInit, OnDestroy {
  readonly toast = input.required<Toast>();
  readonly closed = output<void>();
  readonly acted = output<void>();
  private timer?: ReturnType<typeof setTimeout>;
  private remaining = 0;
  private startedAt = 0;
  private held = false;

  ngOnInit(): void {
    this.remaining = this.toast().duration;
    this.startTimer();
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  /** Focus or pointer over the notice must never race the auto-close. */
  protected hold(): void {
    if (this.held || this.remaining <= 0) return;
    this.held = true;
    if (this.timer) clearTimeout(this.timer);
    this.timer = undefined;
    this.remaining = Math.max(0, this.remaining - (Date.now() - this.startedAt));
  }

  protected release(): void {
    if (!this.held) return;
    this.held = false;
    this.startTimer();
  }

  private startTimer(): void {
    if (this.remaining <= 0 || this.held) return;
    this.startedAt = Date.now();
    this.timer = setTimeout(() => this.closed.emit(), this.remaining);
  }

  protected toneClass(tone: ToastTone): string {
    return {
      success: 'border-success bg-success-soft text-success',
      info: 'border-info bg-info-soft text-info',
      warning: 'border-warning bg-warning-soft text-warning',
      danger: 'border-danger bg-danger-soft text-danger',
    }[tone];
  }

  protected icon(tone: ToastTone): 'check' | 'bell' | 'close' {
    return toastIcons[tone];
  }
}

/** Mounted once in the shell; keeps the live region available for every screen. */
@Component({
  selector: 'gf-toast-outlet',
  imports: [ToastItem],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div
      class="pointer-events-none fixed inset-x-0 z-50 flex flex-col items-center gap-2 px-4"
      style="bottom: calc(1rem + env(safe-area-inset-bottom, 0px))"
      role="status"
      aria-live="polite"
      aria-atomic="false"
    >
      @for (toast of service.toasts(); track toast.id) {
        <gf-toast-item
          [toast]="toast"
          (closed)="service.dismiss(toast.id)"
          (acted)="service.run(toast.id)"
        />
      }
    </div>
  `,
})
export class ToastOutlet {
  protected readonly service = inject(ToastService);
}
