import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';

@Component({
  selector: 'gf-password-recovery',
  imports: [ReactiveFormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <main>
      <section class="panel">
        <a class="eyebrow" routerLink="/entrar">GABINETEFLOW</a>
        <h1>{{ reset ? 'Repor palavra-passe' : 'Recuperar acesso' }}</h1>
        @if (error()) {
          <p class="alert" role="alert">{{ error() }}</p>
        }
        @if (done()) {
          <p role="status">Palavra-passe alterada. Entre novamente com a nova palavra-passe.</p>
        } @else if (reset) {
          @if (!hasToken) {
            <p role="alert">A ligação de recuperação está incompleta. Solicite uma nova ligação.</p>
          } @else {
            <form [formGroup]="passwordForm" (ngSubmit)="submitReset()">
              <label
                >Nova palavra-passe<input
                  type="password"
                  formControlName="newPassword"
                  autocomplete="new-password"
                  minlength="12"
                  maxlength="512"
                  required
              /></label>
              <label
                >Confirmar palavra-passe<input
                  type="password"
                  formControlName="confirmation"
                  autocomplete="new-password"
                  minlength="12"
                  maxlength="512"
                  required
              /></label>
              <p class="subtle">
                Mínimo 12 caracteres, com maiúscula, minúscula, número e símbolo.
              </p>
              <button [disabled]="busy()">
                {{ busy() ? 'A guardar…' : 'Guardar palavra-passe' }}
              </button>
            </form>
          }
        } @else {
          <p>
            A recuperação por email ainda não está disponível. Contacte o responsável pelo seu
            acesso.
          </p>
          <form [formGroup]="emailForm" (ngSubmit)="requestRecovery()">
            <label
              >Email da conta<input
                type="email"
                formControlName="email"
                autocomplete="email"
                maxlength="254"
                required
            /></label>
            <button [disabled]="busy()">
              {{ busy() ? 'A verificar…' : 'Verificar recuperação' }}
            </button>
          </form>
        }
        <p><a routerLink="/entrar">Voltar a entrar</a></p>
      </section>
    </main>
  `,
  styles: `
    :host {
      display: block;
    }
    main {
      min-height: 100dvh;
      display: grid;
      place-items: center;
      padding: 1.5rem;
    }
    .panel {
      width: 100%;
      max-width: 480px;
      padding: 2rem;
    }
    form,
    label {
      display: grid;
      gap: 0.75rem;
    }
    form {
      margin: 1.5rem 0;
    }
    h1 {
      margin: 1rem 0;
    }
    .subtle {
      font-size: 0.85rem;
    }
  `,
})
export class PasswordRecovery {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  protected readonly reset = this.route.snapshot.data['reset'] === true;
  private readonly parameters = new URLSearchParams(this.route.snapshot.fragment ?? '');
  private readonly userId = this.parameters.get('userId') ?? '';
  private token = this.parameters.get('token') ?? '';
  protected readonly hasToken =
    !!this.userId && this.userId.length <= 450 && !!this.token && this.token.length <= 8192;
  protected readonly busy = signal(false);
  protected readonly done = signal(false);
  protected readonly error = signal('');
  protected readonly emailForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(254)]],
  });
  protected readonly passwordForm = this.fb.nonNullable.group({
    newPassword: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(512)]],
    confirmation: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(512)]],
  });
  constructor() {
    this.parameters.delete('token');
    this.parameters.delete('userId');
    if (this.reset && this.route.snapshot.fragment)
      void this.router.navigate([], {
        fragment: undefined,
        replaceUrl: true,
        relativeTo: this.route,
      });
  }
  protected async requestRecovery(): Promise<void> {
    this.emailForm.markAllAsTouched();
    if (this.busy() || this.emailForm.invalid) {
      this.error.set('Indique um endereço de email válido.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post('/api/auth/forgot-password', {
          email: this.emailForm.controls.email.value.trim(),
        }),
      );
      // This version cannot send email. Never interpret a 2xx response as delivery.
      this.error.set(
        'Não foi possível confirmar a disponibilidade da recuperação. Contacte o responsável pelo acesso.',
      );
    } catch (e) {
      this.error.set(this.failure(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected async submitReset(): Promise<void> {
    this.passwordForm.markAllAsTouched();
    if (this.busy() || !this.hasToken || this.passwordForm.invalid) {
      this.error.set('Preencha uma palavra-passe válida e a confirmação.');
      return;
    }
    const { newPassword, confirmation } = this.passwordForm.getRawValue();
    if (newPassword !== confirmation) {
      this.error.set('As palavras-passe não coincidem.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post('/api/auth/reset-password', {
          userId: this.userId,
          token: this.token,
          newPassword,
        }),
      );
      this.passwordForm.reset();
      this.token = '';
      this.done.set(true);
      this.session.user.set(null);
      this.session.selectEstablishment(null);
      this.session.selectionRequired.set(false);
    } catch (e) {
      this.error.set(this.failure(e));
    } finally {
      this.busy.set(false);
    }
  }
  private failure(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 429)
        return 'Demasiadas tentativas. Aguarde 15 minutos antes de tentar novamente.';
      if (['password_recovery_unavailable', 'invalid_password_reset'].includes(error.error?.code))
        return error.error.message;
    }
    return errorMessage(error);
  }
}
