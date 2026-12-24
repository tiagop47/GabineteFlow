import { Branding } from '../../core/branding';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { PasswordField } from '../../shared/ui/password-field';
import { UiAlert, UiButton, UiField } from '../../shared/ui/primitives';

const nonBlankText = (control: AbstractControl) =>
  String(control.value ?? '').trim().length > 0 ? null : { required: true };

@Component({
  selector: 'gf-login',
  imports: [ReactiveFormsModule, Icon, PasswordField, UiAlert, UiButton, UiField],
  templateUrl: './login.html',
  styleUrl: './login.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Login {
  protected readonly branding = inject(Branding);
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    username: ['', [Validators.required, nonBlankText, Validators.maxLength(256)]],
    password: ['', Validators.required],
  });
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  private readonly injector = inject(Injector);
  private readonly usernameInput = viewChild<ElementRef<HTMLInputElement>>('usernameInput');

  constructor() {
    afterNextRender(() => this.usernameInput()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }
  async submit(): Promise<void> {
    if (this.form.invalid || this.busy()) {
      this.form.markAllAsTouched();
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      const { username, password } = this.form.getRawValue();
      await this.auth.login(username.trim(), password);
      this.form.controls.password.reset();
      if (this.session.selectionRequired()) {
        await this.router.navigate(['/estabelecimentos']);
        return;
      }
      const next = this.route.snapshot.queryParamMap.get('returnUrl');
      await this.router.navigateByUrl(
        next?.startsWith('/') && !next.startsWith('//') && !next.startsWith('/entrar')
          ? next
          : // Staff without agenda access land where they can work, not on a refusal.
            !this.session.user() || this.session.canReadAgenda()
            ? '/hoje'
            : '/meu-gabinete',
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
