import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';

const strong = (control: AbstractControl) => {
  const value = String(control.value ?? '');
  return /[a-z]/.test(value) &&
    /[A-Z]/.test(value) &&
    /\d/.test(value) &&
    /[^A-Za-z0-9]/.test(value)
    ? null
    : { weak: true };
};
const confirmed = (group: AbstractControl) =>
  group.get('newPassword')?.value === group.get('confirmation')?.value ? null : { mismatch: true };

/** The user's own password. Also the only reachable screen after someone else reset it. */
@Component({
  selector: 'gf-account',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './account.html',
  styleUrl: '../login/login.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Account {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);
  protected readonly forced = computed(() => this.session.user()?.mustChangePassword === true);
  protected readonly form = inject(FormBuilder).nonNullable.group(
    {
      currentPassword: ['', [Validators.required, Validators.maxLength(512)]],
      newPassword: [
        '',
        [Validators.required, Validators.minLength(12), Validators.maxLength(512), strong],
      ],
      confirmation: ['', Validators.required],
    },
    { validators: confirmed },
  );
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  async submit(): Promise<void> {
    if (this.form.invalid || this.busy()) {
      this.form.markAllAsTouched();
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      const { currentPassword, newPassword } = this.form.getRawValue();
      await this.auth.changePassword(currentPassword, newPassword);
      this.form.reset();
      await this.router.navigateByUrl('/agenda');
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
