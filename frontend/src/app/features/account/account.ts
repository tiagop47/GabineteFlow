import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Auth, internalReturn, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';

const strong = (control: AbstractControl) => {
  const value = String(control.value ?? '');
  return /[A-Z]/.test(value) && (value.match(/\d/g)?.length ?? 0) >= 3 ? null : { weak: true };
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
  private readonly route = inject(ActivatedRoute);
  protected readonly session = inject(Session);
  protected readonly forced = computed(() => this.session.user()?.mustChangePassword === true);
  protected readonly form = inject(FormBuilder).nonNullable.group(
    {
      currentPassword: ['', [Validators.required, Validators.maxLength(512)]],
      newPassword: [
        '',
        [Validators.required, Validators.minLength(15), Validators.maxLength(512), strong],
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
      // After a forced change the user returns to the screen that was blocked, not to a fixed home.
      const destination = internalReturn(
        this.route.snapshot.queryParamMap.get('returnUrl'),
        '/hoje',
      );
      await this.router.navigateByUrl(destination);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  /** A forced change must never trap the user: leaving the session is always possible. */
  protected async logout(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.auth.logout();
      await this.router.navigate(['/entrar']);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
