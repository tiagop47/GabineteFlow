import {
  AfterContentInit,
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  contentChild,
  DestroyRef,
  ElementRef,
  inject,
  input,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NgControl } from '@angular/forms';

/**
 * Wraps a native `input[gfField][type="password"]` with a 44x44 show/hide toggle button.
 *
 *   <label for="login-password">Palavra-passe</label>
 *   <gf-password-field>
 *     <input id="login-password" gfField type="password" formControlName="password" />
 *   </gf-password-field>
 */
@Component({
  selector: 'gf-password-field',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'relative block w-full' },
  template: `
    <ng-content />
    <button
      type="button"
      class="absolute inset-y-0 right-0 inline-flex min-h-11 min-w-11 items-center justify-center rounded-md text-muted transition-colors duration-150 hover:text-ink focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700 disabled:cursor-not-allowed disabled:opacity-50"
      [disabled]="isDisabled()"
      [attr.aria-label]="visible() ? 'Ocultar palavra-passe' : 'Mostrar palavra-passe'"
      [attr.aria-pressed]="visible()"
      (click)="toggle()"
    >
      <svg
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.7"
        stroke-linecap="round"
        stroke-linejoin="round"
        aria-hidden="true"
        class="size-5 shrink-0"
      >
        @if (visible()) {
          <path
            d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24M1 1l22 22"
          />
        } @else {
          <path
            d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z"
          />
        }
      </svg>
    </button>
  `,
})
export class PasswordField implements AfterContentInit {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly control = contentChild(NgControl);

  readonly disabled = input(false);
  protected readonly visible = signal(false);

  ngAfterContentInit(): void {
    const inputEl = this.inputElement();
    inputEl?.classList.add('pr-12');

    const ngControl = this.control();
    ngControl?.valueChanges?.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((value) => {
      // Programmatic form resets return the field to hidden state so the next entry starts masked.
      if (!value && ngControl.pristine && this.visible()) {
        this.setVisible(false);
      }
    });
    ngControl?.statusChanges?.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.cdr.markForCheck();
    });

    const form = this.host.nativeElement.closest('form');
    if (form) {
      const onSubmit = () => {
        if (this.visible()) {
          this.setVisible(false);
          this.cdr.markForCheck();
        }
      };
      form.addEventListener('submit', onSubmit);
      this.destroyRef.onDestroy(() => form.removeEventListener('submit', onSubmit));
    }
  }

  protected isDisabled(): boolean {
    return this.disabled() || Boolean(this.inputElement()?.disabled);
  }

  protected toggle(): void {
    if (this.isDisabled()) return;
    this.setVisible(!this.visible());
  }

  private setVisible(next: boolean): void {
    this.visible.set(next);
    const inputEl = this.inputElement();
    if (inputEl) inputEl.type = next ? 'text' : 'password';
  }

  private inputElement(): HTMLInputElement | null {
    return this.host.nativeElement.querySelector<HTMLInputElement>('input');
  }
}
