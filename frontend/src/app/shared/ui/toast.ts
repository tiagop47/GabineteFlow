import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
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

const toastIconPaths: Record<ToastTone, string> = {
  success: 'm5 12 4 4L19 6',
  info: 'M12 16v-4m0-4h.01M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0',
  warning:
    'M12 9v4m0 4h.01M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z',
  danger: 'M12 8v4m0 4h.01M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0',
};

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
      ...items.slice(-2),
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
      class="gf-toast-enter flex items-center gap-3 rounded-xl border px-4 py-3 shadow-overlay"
      [class]="toneClass(toast().tone)"
    >
      <svg
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.7"
        stroke-linecap="round"
        stroke-linejoin="round"
        aria-hidden="true"
        data-toast-icon
        [attr.data-tone]="toast().tone"
        class="size-5 shrink-0"
      >
        <path [attr.d]="iconPath(toast().tone)" />
      </svg>
      <p class="m-0 flex-1 text-sm font-medium">{{ toast().message }}</p>
      @if (toast().actionLabel) {
        <button
          gfButton
          variant="quiet"
          class="text-current! hover:bg-surface/60! active:bg-surface/80!"
          (click)="acted.emit()"
        >
          {{ toast().actionLabel }}
        </button>
      }
      <button
        type="button"
        class="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-full text-current transition-colors duration-150 hover:bg-surface/70 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700"
        aria-label="Fechar aviso"
        (click)="closed.emit()"
      >
        <gf-icon name="close" />
      </button>
    </div>
  `,
  host: {
    class: 'pointer-events-auto block w-full max-w-md',
    '(focusin)': 'focusHold()',
    '(focusout)': 'focusRelease($event)',
    '(mouseenter)': 'pointerHold()',
    '(mouseleave)': 'pointerRelease()',
  },
})
export class ToastItem implements OnInit, OnDestroy {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly toast = input.required<Toast>();
  readonly closed = output<void>();
  readonly acted = output<void>();
  private timer?: ReturnType<typeof setTimeout>;
  private remaining = 0;
  private startedAt = 0;
  private focusHeld = false;
  private pointerHeld = false;

  private get held(): boolean {
    return this.focusHeld || this.pointerHeld;
  }

  ngOnInit(): void {
    this.remaining = this.toast().duration;
    this.startTimer();
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  /** Focus and pointer each pause independently; dismissal resumes only when both clear. */
  protected focusHold(): void {
    this.focusHeld = true;
    this.pause();
  }

  protected focusRelease(event: FocusEvent): void {
    const next = event.relatedTarget;
    if (next instanceof Node && this.element.nativeElement.contains(next)) return;
    this.focusHeld = false;
    this.resume();
  }

  protected pointerHold(): void {
    this.pointerHeld = true;
    this.pause();
  }

  protected pointerRelease(): void {
    this.pointerHeld = false;
    this.resume();
  }

  private pause(): void {
    if (this.remaining <= 0 || !this.timer) return;
    clearTimeout(this.timer);
    this.timer = undefined;
    this.remaining = Math.max(0, this.remaining - (Date.now() - this.startedAt));
  }

  private resume(): void {
    if (this.held) return;
    this.startTimer();
  }

  private startTimer(): void {
    if (this.timer || this.held) return;
    if (this.remaining <= 0) {
      if (this.toast().duration > 0) this.closed.emit();
      return;
    }
    this.startedAt = Date.now();
    this.timer = setTimeout(() => {
      this.timer = undefined;
      this.remaining = 0;
      this.closed.emit();
    }, this.remaining);
  }

  protected toneClass(tone: ToastTone): string {
    return {
      success: 'border-success/35 bg-success-soft text-success',
      info: 'border-info/35 bg-info-soft text-info',
      warning: 'border-warning/35 bg-warning-soft text-warning',
      danger: 'border-danger/35 bg-danger-soft text-danger',
    }[tone];
  }

  protected iconPath(tone: ToastTone): string {
    return toastIconPaths[tone];
  }
}

/** Mounted once in the shell; keeps the live region available for every screen. */
@Component({
  selector: 'gf-toast-outlet',
  imports: [ToastItem],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    .toast-outlet {
      bottom: calc(1rem + env(safe-area-inset-bottom, 0px));
      padding-left: calc(1rem + env(safe-area-inset-left, 0px));
      padding-right: calc(1rem + env(safe-area-inset-right, 0px));
    }
  `,
  template: `
    <div
      class="toast-outlet pointer-events-none fixed inset-x-0 z-50 flex flex-col items-center gap-2"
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
