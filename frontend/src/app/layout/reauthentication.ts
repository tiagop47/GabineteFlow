import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Auth, Session } from '../core/auth';
import { errorMessage } from '../core/errors';
import { Dialog } from '../shared/dialog';
import { UiAlert, UiButton, UiField } from '../shared/ui/primitives';

@Component({
  selector: 'gf-reauthentication',
  imports: [Dialog, ReactiveFormsModule, UiAlert, UiButton, UiField],
  template: `
    <gf-dialog title="A sessão terminou" [dismissible]="false" [obscureBackground]="true">
      <p class="mb-4">Volte a entrar com {{ session.user()?.name }} para retomar o seu trabalho.</p>
      <form class="grid gap-4" (submit)="submit($event)">
        <label>
          Palavra-passe
          <input
            gfField
            type="password"
            [formControl]="password"
            autocomplete="current-password"
            required
            maxlength="512"
          />
        </label>
        @if (error()) {
          <gf-alert tone="danger">{{ error() }}</gf-alert>
        }
        <button gfButton variant="primary" type="submit" [disabled]="busy()">
          {{ busy() ? 'A entrar…' : 'Retomar sessão' }}
        </button>
        <button gfButton variant="secondary" type="button" [disabled]="busy()" (click)="signOut()">
          Terminar sessão e descartar alterações
        </button>
      </form>
    </gf-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Reauthentication {
  protected readonly session = inject(Session);
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected readonly password = new FormControl('', {
    nonNullable: true,
    validators: Validators.required,
  });
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.password.invalid || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const password = this.password.value;
    this.password.reset();
    try {
      await this.auth.reauthenticate(password);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  async signOut(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.auth.endServerSession().catch(() => undefined);
    } finally {
      this.auth.clearContext();
      this.busy.set(false);
    }
    await this.router.navigate(['/entrar']);
  }
}
