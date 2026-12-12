import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Auth, internalReturn, Session } from '../../core/auth';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { errorMessage } from '../../core/errors';
import { StaffPinSection } from '../../shared/staff-pin-section';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PasswordField } from '../../shared/ui/password-field';
import { UiAlert, UiButton, UiField } from '../../shared/ui/primitives';

const strong = (control: AbstractControl) => {
  const value = String(control.value ?? '');
  return /[A-Z]/.test(value) && (value.match(/\d/g)?.length ?? 0) >= 3 ? null : { weak: true };
};
const confirmed = (group: AbstractControl) => {
  const password = group.get('newPassword')?.value;
  const confirmation = group.get('confirmation')?.value;
  return password && confirmation && password !== confirmation ? { mismatch: true } : null;
};

/** The user's own password. Also the only reachable screen after someone else reset it. */
@Component({
  selector: 'gf-account',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    StaffPinSection,
    PasswordField,
    UiAlert,
    UiButton,
    UiField,
    UnsavedLeaveDialog,
  ],
  templateUrl: './account.html',
  styleUrl: '../login/login.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Account {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly session = inject(Session);
  protected readonly departure = new DraftDeparture();
  private readonly signingPin = viewChild(StaffPinSection);
  protected readonly forced = computed(() => this.session.user()?.mustChangePassword === true);
  // Only Admin/Reception staff and the organization leader can hold a signing PIN; the PIN endpoints
  // refuse everyone else, so the section stays hidden for practitioners.
  protected readonly signingPinMemberId = computed(() => {
    const user = this.session.user();
    if (!user?.staffMemberId) return null;
    const pinCapable =
      user.roles.includes('Admin') ||
      user.roles.includes('Reception') ||
      user.organizationRole === 'Leader';
    return pinCapable ? user.staffMemberId : null;
  });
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
  protected readonly loggingOut = signal(false);
  protected readonly error = signal('');

  hasUnsavedChanges(): boolean {
    return this.form.dirty || (this.signingPin()?.hasUnsavedChanges() ?? false);
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  protected fieldError(name: 'currentPassword' | 'newPassword' | 'confirmation'): string {
    if (this.form.controls[name].hasError('required')) {
      return name === 'currentPassword'
        ? 'Indique a palavra-passe.'
        : name === 'newPassword'
          ? 'Indique a nova palavra-passe.'
          : 'Confirme a nova palavra-passe.';
    }
    if (name === 'confirmation' && this.form.hasError('mismatch')) {
      return 'A confirmação não coincide.';
    }
    return name === 'newPassword'
      ? 'A nova palavra-passe tem de ter pelo menos 15 caracteres, uma maiúscula e 3 números.'
      : '';
  }

  async submit(): Promise<void> {
    if (this.busy() || this.loggingOut()) return;
    if (this.form.invalid) {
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
    if (this.busy() || this.loggingOut()) return;
    this.loggingOut.set(true);
    try {
      if (
        this.hasUnsavedChanges() &&
        !(await firstValueFrom(this.requestLeaveConfirmation(), { defaultValue: false }))
      ) {
        return;
      }
      this.error.set('');
      await this.auth.logout();
      await this.router.navigate(['/entrar']);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loggingOut.set(false);
    }
  }
}
