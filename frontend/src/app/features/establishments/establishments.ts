import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth, EstablishmentChoice, internalReturn, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { UiAlert, UiButton, UiEmptyState, UiSkeleton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-establishments',
  imports: [UiAlert, UiButton, UiEmptyState, UiSkeleton],
  templateUrl: './establishments.html',
  styleUrl: './establishments.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Establishments {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly choices = signal<EstablishmentChoice[]>([]);
  protected readonly busy = signal(true);
  protected readonly error = signal('');
  protected readonly supportEmail = signal('suporte@gabineteflow.pt');
  protected readonly allSuspended = computed(() => {
    const list = this.choices();
    return list.length > 0 && list.every((item) => item.operational === false);
  });

  constructor() {
    // This page is outside the operational shell: switching destroys the previous views.
    this.auth.clearContext();
    void this.load();
  }
  protected async load(): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      const items = await this.auth.establishments();
      this.choices.set(items);
      if (items.length === 1 && items[0].operational !== false) {
        this.busy.set(false);
        await this.select(items[0].id);
        return;
      }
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
      this.session.setDefaultEstablishment(id);
      // Keep the screen that triggered the selection instead of always landing on the dashboard.
      await this.router.navigateByUrl(
        internalReturn(this.route.snapshot.queryParamMap.get('returnUrl'), '/hoje'),
      );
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
