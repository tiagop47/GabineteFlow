import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Auth, EstablishmentChoice } from '../../core/auth';
import { errorMessage } from '../../core/errors';

@Component({
  selector: 'gf-establishments',
  templateUrl: './establishments.html',
  styleUrl: './establishments.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Establishments {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected readonly choices = signal<EstablishmentChoice[]>([]);
  protected readonly busy = signal(true);
  protected readonly error = signal('');

  constructor() {
    // This page is outside the operational shell: switching destroys the previous views.
    this.auth.clearContext();
    void this.load();
  }
  protected async load(): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      this.choices.set(await this.auth.establishments());
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
  protected async select(id: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.auth.selectEstablishment(id);
      await this.router.navigate(['/hoje']);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
  protected async logout(): Promise<void> {
    this.busy.set(true);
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
