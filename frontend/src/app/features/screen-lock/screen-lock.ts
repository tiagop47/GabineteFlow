import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { ScreenLock } from '../../core/screen-lock';
import { errorMessage } from '../../core/errors';

@Component({
  selector: 'gf-screen-lock',
  imports: [ReactiveFormsModule],
  templateUrl: './screen-lock.html',
  styleUrl: '../login/login.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ScreenLockPage {
  private readonly lock = inject(ScreenLock);
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  protected readonly account = this.lock.read();
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    password: ['', [Validators.required, Validators.maxLength(512)]],
  });

  async unlock(): Promise<void> {
    if (!this.account || this.busy() || this.form.invalid) return;
    this.busy.set(true);
    this.error.set('');
    const password = this.form.controls.password.value;
    this.form.reset();
    try {
      await this.auth.login(this.account.username, password);
      if (this.session.selectionRequired()) {
        await this.router.navigateByUrl('/estabelecimentos');
        return;
      }
      if (this.session.user()?.clinicId !== this.account.establishmentId)
        await this.auth.selectEstablishment(this.account.establishmentId);
      this.lock.clear();
      const target = this.account.returnUrl;
      await this.router.navigateByUrl(
        target.startsWith('/') && !target.startsWith('//') && !target.startsWith('/bloqueado')
          ? target
          : '/agenda',
        { replaceUrl: true },
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  async switchAccount(): Promise<void> {
    this.lock.clear();
    await this.router.navigateByUrl('/entrar', { replaceUrl: true });
  }
}
