import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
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
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { Branding } from '../../core/branding';
import { errorMessage } from '../../core/errors';
import { ScreenLock } from '../../core/screen-lock';
import { Icon } from '../../shared/icon';
import { PasswordField } from '../../shared/ui/password-field';
import { UiAlert, UiButton, UiField } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-screen-lock',
  imports: [ReactiveFormsModule, Icon, PasswordField, UiAlert, UiButton, UiField],
  templateUrl: './screen-lock.html',
  styleUrls: ['../login/login.css', './screen-lock.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ScreenLockPage {
  private readonly lock = inject(ScreenLock);
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly doc = inject(DOCUMENT);
  protected readonly branding = inject(Branding);
  protected readonly account = this.lock.read();
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly navigationFailed = signal(false);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    password: ['', [Validators.required, Validators.maxLength(512)]],
  });
  private readonly injector = inject(Injector);
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');

  constructor() {
    afterNextRender(() => this.passwordInput()?.nativeElement.focus(), {
      injector: this.injector,
    });
  }

  async unlock(): Promise<void> {
    if (!this.account || this.busy() || this.form.invalid) return;
    this.busy.set(true);
    this.error.set('');
    this.navigationFailed.set(false);
    const password = this.form.controls.password.value;
    try {
      await this.auth.login(this.account.username, password);
      // Authenticated: the lock is released before any navigation branch.
      this.lock.clear();
      this.form.reset();
      if (this.session.selectionRequired()) {
        await this.go('/estabelecimentos');
        return;
      }
      if (this.session.user()?.clinicId !== this.account.establishmentId) {
        try {
          await this.auth.selectEstablishment(this.account.establishmentId);
        } catch {
          // The remembered office may have been revoked: offer the available ones
          // instead of leaving an authenticated session on this dead screen.
          await this.go('/estabelecimentos');
          return;
        }
      }
      const target = this.account.returnUrl;
      await this.go(
        target.startsWith('/') && !target.startsWith('//') && !target.startsWith('/bloqueado')
          ? target
          : '/hoje',
        true,
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  /** A cancelled or rejected navigation must not strand the session: fall back to a stable screen. */
  private async go(url: string, replaceUrl = false): Promise<void> {
    if (await this.tryNavigate(url, replaceUrl)) return;
    if (await this.tryNavigate('/hoje', true)) return;
    this.navigationFailed.set(true);
    this.error.set('Não foi possível abrir o ecrã. Recarregue a página para continuar.');
  }

  private async tryNavigate(url: string, replaceUrl: boolean): Promise<boolean> {
    try {
      return replaceUrl
        ? await this.router.navigateByUrl(url, { replaceUrl: true })
        : await this.router.navigateByUrl(url);
    } catch {
      // A rejected navigation (e.g. a stale lazy chunk after a deploy) is as
      // dead-end as a cancelled one.
      return false;
    }
  }

  protected reloadPage(): void {
    this.doc.defaultView?.location.reload();
  }

  async switchAccount(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.navigationFailed.set(false);
    try {
      if (this.account?.notice && !(await this.retryLogout())) return;
      this.lock.clear();
      await this.router.navigateByUrl('/entrar', { replaceUrl: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async retryLogout(): Promise<boolean> {
    try {
      await this.auth.endServerSession();
      return true;
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 401) return true;
      this.error.set('Não foi possível terminar a sessão. Verifique a ligação e tente novamente.');
      return false;
    }
  }
}
