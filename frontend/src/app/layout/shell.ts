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
  /** Mobile/tablet drawer (<1024px); on desktop the sidebar is always visible and this has no effect. */
  protected readonly navOpen = signal(false);
  protected readonly activeEstablishmentSlots = computed(() => [
    { id: this.session.user()?.clinicId ?? 'default' },
  ]);
  private readonly navigation = viewChild<ElementRef<HTMLElement>>('navigation');
  private readonly menuButton = viewChild<ElementRef<HTMLButtonElement>>('menuButton');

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
    this.loadingEstablishments.set(true);
    try {
      const list = await this.auth.establishments();
      this.establishments.set(list || []);
    } catch {
      // Quiet fallback
    } finally {
      this.loadingEstablishments.set(false);
    }
  }

  toggleSwitcher(event?: MouseEvent): void {
    event?.stopPropagation();
    const next = !this.isSwitcherOpen();
    this.isSwitcherOpen.set(next);
    if (next) {
      void this.fetchEstablishments();
    }
  }

  closeSwitcher(): void {
    this.isSwitcherOpen.set(false);
  }

  @HostListener('document:click')
  onDocumentClick(): void {
    if (this.isSwitcherOpen()) {
      this.closeSwitcher();
    }
  }

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.isSwitcherOpen()) {
      this.closeSwitcher();
    } else {
      this.closeNav();
    }
  }

  setDefaultEstablishment(id: string, event?: MouseEvent): void {
    event?.stopPropagation();
    this.session.setDefaultEstablishment(id);
  }

  async switchEstablishment(id: string): Promise<void> {
    if (this.switching() || id === this.session.user()?.clinicId) {
      this.closeSwitcher();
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
