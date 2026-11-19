import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  HostListener,
  inject,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { Auth, EstablishmentChoice, Session } from '../core/auth';
import { errorMessage } from '../core/errors';
import { Branding } from '../core/branding';
import { Icon } from '../shared/icon';
import { CommunicationAlerts } from './communication-alerts';
import { InstallApp } from './install-app';
import { ScreenLock } from '../core/screen-lock';
import { ToastOutlet } from '../shared/ui/toast';

@Component({
  selector: 'gf-shell',
  imports: [
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    Icon,
    CommunicationAlerts,
    InstallApp,
    ToastOutlet,
  ],
  templateUrl: './shell.html',
  styleUrl: './shell.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell implements OnInit {
  private readonly screenLock = inject(ScreenLock);
  protected readonly session = inject(Session);
  protected readonly branding = inject(Branding);
  protected readonly roleLabel = computed(() => {
    const user = this.session.user();
    if (user?.organizationRole === 'Leader') return 'Líder da organização';
    if (user?.roles.includes('Admin')) return 'Responsável do gabinete';
    if (user?.roles.includes('Reception')) return 'Receção';
    if (user?.roles.includes('Practitioner')) return 'Funcionário';
    return 'Utilizador';
  });
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly routeAnnouncement = signal('');
  protected readonly isSwitcherOpen = signal(false);
  protected readonly switching = signal(false);
  protected readonly loadingEstablishments = signal(false);
  protected readonly establishments = signal<EstablishmentChoice[]>([]);
  protected readonly establishmentsError = signal(false);
  protected readonly switcherStatus = signal('');
  /** Mobile/tablet drawer (<1024px); on desktop the sidebar is always visible and this has no effect. */
  protected readonly navOpen = signal(false);
  protected readonly activeEstablishmentSlots = computed(() => [
    { id: this.session.user()?.clinicId ?? 'default' },
  ]);
  private readonly navigation = viewChild<ElementRef<HTMLElement>>('navigation');
  private readonly menuButton = viewChild<ElementRef<HTMLButtonElement>>('menuButton');
  private readonly switcher = viewChild<ElementRef<HTMLElement>>('switcher');
  private readonly switcherButton = viewChild<ElementRef<HTMLButtonElement>>('switcherButton');
  private establishmentsRequest = 0;

  constructor() {
    this.router.events
      .pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed(inject(DestroyRef)),
      )
      .subscribe(() => {
        this.navOpen.set(false);
        this.focusMain();
        this.announceRoute();
      });
  }

  /** Route changes start at the page content; the skip link remains available for in-page jumps. */
  private focusMain(): void {
    setTimeout(() => document.getElementById('main')?.focus(), 0);
  }

  private announceRoute(): void {
    setTimeout(() => this.routeAnnouncement.set(document.title.replace(' · GabineteFlow', '')), 0);
  }

  openNav(): void {
    this.navOpen.set(true);
    // Move focus into the drawer once it is visible, so keyboard users land on the first link.
    setTimeout(() => this.navigation()?.nativeElement.querySelector<HTMLElement>('a')?.focus());
  }

  closeNav(): void {
    if (!this.navOpen()) return;
    this.navOpen.set(false);
    this.menuButton()?.nativeElement.focus();
  }

  async ngOnInit(): Promise<void> {
    await this.fetchEstablishments();
  }

  async fetchEstablishments(): Promise<void> {
    if (typeof this.auth.establishments !== 'function') return;
    // Only the latest request may update the list; a slow earlier answer must not overwrite it.
    const request = ++this.establishmentsRequest;
    this.loadingEstablishments.set(true);
    try {
      const list = await this.auth.establishments();
      if (request !== this.establishmentsRequest) return;
      this.establishments.set(list || []);
      this.establishmentsError.set(false);
    } catch {
      // A failed read is not "only one office": keep it distinguishable and retryable.
      if (request === this.establishmentsRequest) this.establishmentsError.set(true);
    } finally {
      if (request === this.establishmentsRequest) this.loadingEstablishments.set(false);
    }
  }

  async retryEstablishments(): Promise<void> {
    await this.fetchEstablishments();
    this.focusSwitcherOption();
  }

  toggleSwitcher(event?: MouseEvent): void {
    event?.stopPropagation();
    if (this.isSwitcherOpen()) {
      this.closeSwitcher();
      return;
    }
    this.openSwitcher();
  }

  openSwitcherFromKeyboard(event: Event): void {
    event.preventDefault();
    if (!this.isSwitcherOpen()) this.openSwitcher();
    else this.focusSwitcherOption();
  }

  private openSwitcher(): void {
    this.switcherStatus.set('');
    this.isSwitcherOpen.set(true);
    this.focusSwitcherOption();
    void this.fetchEstablishments().then(() => {
      if (this.isSwitcherOpen() && !this.switcher()?.nativeElement.contains(document.activeElement))
        this.focusSwitcherOption();
    });
  }

  /** Focus lands on the current office (or the first control) so keyboard users start in the list. */
  private focusSwitcherOption(): void {
    setTimeout(() => {
      const panel = document.getElementById('establishment-panel');
      if (!panel) return;
      const current = this.session.user()?.clinicId;
      const options = this.switcherOptions();
      const target =
        options.find((option) => option.dataset['establishmentId'] === current) ??
        options[0] ??
        panel.querySelector<HTMLElement>('button, a');
      target?.focus();
    });
  }

  private switcherOptions(): HTMLButtonElement[] {
    const panel = document.getElementById('establishment-panel');
    return panel
      ? Array.from(panel.querySelectorAll<HTMLButtonElement>('[data-switcher-option]'))
      : [];
  }

  closeSwitcher(restoreFocus = false): void {
    if (!this.isSwitcherOpen()) return;
    this.isSwitcherOpen.set(false);
    // Deferred: the trigger may still be disabled until the view reflects the end of a switch.
    if (restoreFocus) setTimeout(() => this.switcherButton()?.nativeElement.focus());
  }

  onSwitcherKeydown(event: KeyboardEvent): void {
    const options = this.switcherOptions();
    if (options.length === 0) return;
    const index = options.indexOf(document.activeElement as HTMLButtonElement);
    let next: number;
    switch (event.key) {
      case 'ArrowDown':
        next = index < 0 ? 0 : (index + 1) % options.length;
        break;
      case 'ArrowUp':
        next = index < 0 ? options.length - 1 : (index - 1 + options.length) % options.length;
        break;
      case 'Home':
        next = 0;
        break;
      case 'End':
        next = options.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    options[next].focus();
  }

  /** Tabbing out of the panel closes it without stealing focus from where the user went. */
  onSwitcherFocusOut(event: FocusEvent): void {
    const next = event.relatedTarget as Node | null;
    if (next && !this.switcher()?.nativeElement.contains(next)) this.closeSwitcher();
  }

  @HostListener('document:click')
  onDocumentClick(): void {
    this.closeSwitcher();
  }

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.isSwitcherOpen()) {
      this.closeSwitcher(true);
    } else {
      this.closeNav();
    }
  }

  setDefaultEstablishment(id: string): void {
    this.session.setDefaultEstablishment(id);
    const name = this.establishments().find((est) => est.id === id)?.name ?? 'Gabinete';
    this.switcherStatus.set(`${name} é agora o gabinete predefinido.`);
    // The pressed button disappears; keep focus on the same row instead of dropping it on the body.
    setTimeout(() =>
      this.switcherOptions()
        .find((option) => option.dataset['establishmentId'] === id)
        ?.focus(),
    );
  }

  async switchEstablishment(id: string): Promise<void> {
    if (this.switching()) return;
    if (id === this.session.user()?.clinicId) {
      this.closeSwitcher(true);
      return;
    }
    this.switching.set(true);
    this.error.set('');
    try {
      if (typeof this.auth.selectEstablishment === 'function') {
        await this.auth.selectEstablishment(id);
        this.closeSwitcher();
        const targetUrl = this.router.url === '/estabelecimentos' ? '/hoje' : this.router.url;
        await this.router.navigateByUrl(targetUrl, { onSameUrlNavigation: 'reload' });
      }
    } catch (err) {
      this.error.set(errorMessage(err));
      // Access may have been revoked: refresh the choices and return focus to a visible control.
      this.closeSwitcher(true);
      void this.fetchEstablishments();
    } finally {
      this.switching.set(false);
    }
  }

  async logout(): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.auth.logout();
      await this.router.navigate(['/entrar']);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  async lockScreen(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.screenLock.lock();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
