import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth, EstablishmentChoice, internalReturn, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { Icon } from '../../shared/icon';
import { UiAlert, UiBadge, UiButton, UiEmptyState, UiSkeleton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-establishments',
  imports: [Icon, UiAlert, UiBadge, UiButton, UiEmptyState, UiSkeleton],
  templateUrl: './establishments.html',
  styleUrl: './establishments.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Establishments {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly choices = signal<EstablishmentChoice[]>([]);
  protected readonly busy = signal(true);
  protected readonly error = signal('');
  protected readonly supportEmail = signal('suporte@gabineteflow.pt');
  protected readonly defaultEstablishmentId = computed(() => this.session.defaultEstablishmentId());
  protected readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('heading');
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
      // Several choices: land keyboard/screen-reader users on the page heading.
      if (items.length > 1) setTimeout(() => this.heading()?.nativeElement.focus());
    } catch (error) {
      this.error.set(errorMessage(error));
      this.focusRecovery();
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
      this.focusRecovery();
    } finally {
      this.busy.set(false);
    }
  }
  /** After a failure, move focus to the retry action so the recovery path is one keystroke away. */
  private focusRecovery(): void {
    setTimeout(() => this.host.nativeElement.querySelector<HTMLButtonElement>('.retry')?.focus());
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
