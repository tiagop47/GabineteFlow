import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth, EstablishmentChoice, internalReturn, Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { readScreenLockReturn } from '../../core/screen-lock-storage';
import { Icon } from '../../shared/icon';
import { UiAlert, UiBadge, UiButton, UiEmptyState, UiSkeleton } from '../../shared/ui/primitives';

@Component({
  selector: 'gf-establishments',
  imports: [Icon, UiAlert, UiBadge, UiButton, UiEmptyState, UiSkeleton],
  templateUrl: './establishments.html',
  styleUrl: './establishments.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Establishments implements OnInit {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly choices = signal<EstablishmentChoice[]>([]);
  protected readonly busy = signal(true);
  /** Which operation is in flight, so the live region announces the right thing. */
  protected readonly pendingAction = signal<'load' | 'select' | 'logout' | null>(null);
  /** Id of the establishment being opened, so only its button shows progress. */
  protected readonly opening = signal<string | null>(null);
  protected readonly error = signal('');
  /** Re-runs exactly the operation that failed, never a different one. */
  private recovery: (() => Promise<void>) | null = null;
  private skipInitialLoad = false;
  protected readonly supportEmail = signal('suporte@gabineteflow.pt');
  protected readonly defaultEstablishmentId = computed(() => this.session.defaultEstablishmentId());
  protected readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('heading');
  protected readonly allSuspended = computed(() => {
    const list = this.choices();
    return list.length > 0 && list.every((item) => item.operational === false);
  });

  constructor() {
    if (this.redirectIfLocked()) {
      this.skipInitialLoad = true;
      return;
    }
    // This page is outside the operational shell: switching destroys the previous views.
    this.auth.clearContext();
  }

  ngOnInit(): void {
    if (!this.skipInitialLoad) void this.load();
  }

  private redirectIfLocked(): boolean {
    if (!readScreenLockReturn()) return false;
    void this.router.navigateByUrl('/bloqueado', { replaceUrl: true });
    return true;
  }
  protected async load(): Promise<void> {
    this.busy.set(true);
    this.pendingAction.set('load');
    this.error.set('');
    try {
      const items = await this.auth.establishments();
      if (this.redirectIfLocked()) return;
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
      this.recovery = () => this.load();
      this.focusRecovery();
    } finally {
      this.pendingAction.set(null);
      this.busy.set(false);
    }
  }
  protected async select(id: string): Promise<void> {
    if (this.busy() || this.redirectIfLocked()) return;
    this.busy.set(true);
    this.pendingAction.set('select');
    this.opening.set(id);
    this.error.set('');
    try {
      await this.auth.selectEstablishment(id);
      if (this.redirectIfLocked()) return;
      this.session.setDefaultEstablishment(id);
      // Keep the screen that triggered the selection instead of always landing on the dashboard.
      await this.router.navigateByUrl(
        internalReturn(
          this.route.snapshot.queryParamMap.get('returnUrl'),
          !this.session.user() || this.session.canReadAgenda() ? '/hoje' : '/meu-gabinete',
        ),
      );
    } catch (error) {
      this.error.set(errorMessage(error));
      this.recovery = () => this.select(id);
      this.focusRecovery();
    } finally {
      this.opening.set(null);
      this.pendingAction.set(null);
      this.busy.set(false);
    }
  }
  /** Retries the operation that produced the current error (load, select or logout). */
  protected retry(): void {
    if (this.redirectIfLocked()) return;
    const action = this.recovery;
    this.recovery = null;
    if (action) void action();
  }
  /** After a failure, move focus to the retry action so the recovery path is one keystroke away. */
  private focusRecovery(): void {
    setTimeout(() => this.host.nativeElement.querySelector<HTMLButtonElement>('.retry')?.focus());
  }
  protected async logout(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.pendingAction.set('logout');
    this.error.set('');
    try {
      await this.auth.logout();
      await this.router.navigate(['/entrar']);
    } catch (error) {
      this.error.set(errorMessage(error));
      this.recovery = () => this.logout();
      this.focusRecovery();
    } finally {
      this.pendingAction.set(null);
      this.busy.set(false);
    }
  }
}
