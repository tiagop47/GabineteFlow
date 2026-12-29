import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Auth, Session } from '../core/auth';
import { errorMessage } from '../core/errors';
import { SessionSync } from '../core/session-sync';
import { Dialog } from '../shared/dialog';
import { PasswordField } from '../shared/ui/password-field';
import { UiAlert, UiButton, UiField } from '../shared/ui/primitives';

@Component({
  selector: 'gf-reauthentication',
  imports: [Dialog, ReactiveFormsModule, PasswordField, UiAlert, UiButton, UiField],
  template: `
    <gf-dialog title="A sessão terminou" [dismissible]="false" [obscureBackground]="true">
      <p class="mb-4">Volte a entrar com {{ session.user()?.name }} para retomar o seu trabalho.</p>
      <form class="grid gap-4" novalidate (submit)="submit($event)">
        <div class="grid gap-1.5">
          <label for="reauth-password" class="text-sm font-medium text-ink">Palavra-passe</label>
          <gf-password-field [disabled]="busy()">
            <input
              id="reauth-password"
              #passwordInput
              gfField
              type="password"
              [formControl]="password"
              autocomplete="current-password"
              required
              maxlength="512"
              [attr.aria-invalid]="passwordError() ? 'true' : null"
              [attr.aria-describedby]="passwordError() ? 'reauth-password-error' : null"
              (input)="clearPasswordError()"
            />
          </gf-password-field>
          @if (passwordError()) {
            <span id="reauth-password-error" class="mt-1 block text-sm text-danger" role="alert">
              {{ passwordError() }}
            </span>
          }
        </div>
        @if (error()) {
          <gf-alert tone="danger">{{ error() }}</gf-alert>
        }
        <button gfButton variant="primary" type="submit" [disabled]="busy()">
          {{ busyAction() === 'reauth' ? 'A entrar…' : 'Retomar sessão' }}
        </button>
        <button gfButton variant="secondary" type="button" [disabled]="busy()" (click)="signOut()">
          {{
            busyAction() === 'signout' ? 'A terminar…' : 'Terminar sessão e descartar alterações'
          }}
        </button>
      </form>
    </gf-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reauthentication {
  protected readonly session = inject(Session);
  private readonly auth = inject(Auth);
  private readonly sessionSync = inject(SessionSync);
  private readonly router = inject(Router);
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');
  protected readonly password = new FormControl('', {
    nonNullable: true,
    validators: Validators.required,
  });
  protected readonly busyAction = signal<'reauth' | 'signout' | null>(null);
  protected readonly busy = computed(() => this.busyAction() !== null);
  protected readonly error = signal('');
  protected readonly passwordError = signal('');

  protected clearPasswordError(): void {
    if (this.passwordError()) this.passwordError.set('');
  }

  async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    if (this.password.invalid) {
      this.passwordError.set('Introduza a palavra-passe.');
      this.passwordInput()?.nativeElement.focus();
      return;
    }
    this.busyAction.set('reauth');
    this.error.set('');
    this.passwordError.set('');
    const password = this.password.value;
    try {
      await this.auth.reauthenticate(password);
      this.password.reset();
    } catch (error) {
      this.error.set(errorMessage(error));
      this.passwordInput()?.nativeElement.focus();
    } finally {
      this.busyAction.set(null);
    }
  }

  async signOut(): Promise<void> {
    if (this.busy()) return;
    this.busyAction.set('signout');
    try {
      await this.auth.endServerSession().catch(() => undefined);
    } finally {
      this.password.reset();
      Auth.terminateLocalSession(this.auth, this.sessionSync);
      this.busyAction.set(null);
    }
    await this.router.navigate(['/entrar']);
  }
}
