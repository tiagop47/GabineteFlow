import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  HostListener,
  inject,
  linkedSignal,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { Auth, Session } from '../core/auth';
import { ReloadProtection } from '../core/app-update';
import { errorMessage } from '../core/errors';
import { Branding } from '../core/branding';
import { supportContactLinks } from '../core/contact-links';
import { InternalCrashState } from '../core/public-error-handler';
import { acquireBodyScrollLock } from '../core/scroll-lock';
import { Dialog } from '../shared/dialog';
import { Icon, type IconName } from '../shared/icon';
import { CommunicationAlerts } from './communication-alerts';
import { EstablishmentSwitcher, type SwitchablePage } from './establishment-switcher';
import { InstallApp } from './install-app';
import { ScreenLock } from '../core/screen-lock';
import { compactScreen } from '../shared/paged';
import { UiAlert, UiButton } from '../shared/ui/primitives';
import { ToastOutlet } from '../shared/ui/toast';

interface NavItem {
  path: string;
  label: string;
  icon: IconName;
  moduleBadge?: string;
  visible: () => boolean;
}

interface NavGroup {
  id: string;
  label: string;
  items: NavItem[];
}

@Component({
  selector: 'gf-shell',
  imports: [
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    Icon,
    CommunicationAlerts,
    EstablishmentSwitcher,
    InstallApp,
    ToastOutlet,
    UiAlert,
    UiButton,
    Dialog,
  ],
  templateUrl: './shell.html',
  styleUrl: './shell.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell {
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
  /** Platform support for whoever manages: the backend sends it only to them, the UI checks again. */
  protected readonly supportContact = computed(() => {
    const user = this.session.user();
    const contact = user?.supportContact;
    if (!contact || !(user.organizationRole === 'Leader' || user.roles.includes('Admin')))
      return null;
    const links = supportContactLinks(contact);
    return links.whatsapp || links.phone || links.email ? { ...contact, links } : null;
  });
  /** Closes by itself when the contact disappears (logout, other gabinete, removed in the Admin). */
  protected readonly supportOpen = linkedSignal<boolean, boolean>({
    source: () => this.supportContact() !== null,
    computation: (available, previous) => available && (previous?.value ?? false),
  });
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected readonly outlet = viewChild(RouterOutlet);
  private readonly establishmentSwitcher = viewChild(EstablishmentSwitcher);
  private readonly reloadProtection = inject(ReloadProtection);
  private readonly internalCrash = inject(InternalCrashState);
  protected readonly accountActionError = signal('');
  protected readonly switcherError = computed(() => this.establishmentSwitcher()?.error() ?? '');
  protected readonly busyAction = signal<'lock' | 'logout' | null>(null);
  protected readonly confirmAccountAction = signal<'lock' | 'logout' | null>(null);
  protected readonly busy = computed(() => this.busyAction() !== null);
  protected readonly routeAnnouncement = signal('');
  protected readonly isSwitcherOpen = computed(
    () => this.establishmentSwitcher()?.isOpen() ?? false,
  );
  /** Mobile/tablet drawer (<1024px); on desktop the sidebar is always visible and this has no effect. */
  protected readonly navOpen = signal(false);
  protected readonly expandedGroups = signal<Record<string, boolean>>({});
  protected readonly activeEstablishmentSlots = computed(() => [
    { id: this.session.user()?.clinicId ?? 'default' },
  ]);
  protected readonly topNavItems = computed<NavItem[]>(() => {
    const items: NavItem[] = [
      {
        path: '/hoje',
        label: 'Hoje',
        icon: 'sun',
        visible: () => this.session.canReadAgenda(),
      },
      {
        path: '/agenda',
        label: this.session.ownAgendaOnly() ? 'A minha agenda' : 'Agenda',
        icon: 'calendar',
        visible: () => this.session.canReadAgenda(),
      },
      {
        path: '/maquinas-hoje',
        label: 'Máquinas',
        icon: 'clock',
        visible: () => this.session.can('Agenda.ReadTeam') || this.session.can('Agenda.ReadBoard'),
      },
      {
        path: '/pacientes',
        label: 'Clientes',
        icon: 'people',
        visible: () => this.session.can('Patients.Manage'),
      },
      {
        path: '/caixa',
        label: 'Caixa',
        icon: 'wallet',
        visible: () => this.session.can('Finance.Read'),
      },
    ];
    return items.filter((item) => item.visible());
  });
  protected readonly navGroups = computed<NavGroup[]>(() => [
    {
      id: 'negocio',
      label: 'Negócio',
      items: [
        {
          path: '/relatorios',
          label: 'Relatórios',
          icon: 'chart',
          moduleBadge: this.session.hasModule('Reports') ? undefined : 'PRO',
          visible: () => this.session.can('Finance.Read'),
        },
        {
          path: '/comunicacoes',
          label: 'Comunicações',
          icon: 'message',
          moduleBadge: this.session.hasModule('Communications') ? undefined : 'PRO',
          visible: () => this.session.can('Communications.Manage'),
        },
        {
          path: '/agenda-inteligente',
          label: 'Agenda Inteligente',
          icon: 'sparkles',
          visible: () =>
            this.session.can('Patients.Manage') && this.session.hasModule('SmartScheduling'),
        },
        {
          path: '/marcacao-online',
          label: 'Marcação online',
          icon: 'link',
          visible: () => this.session.isAdmin() && this.session.hasModule('OnlineBooking'),
        },
      ],
    },
    {
      id: 'recursos',
      label: 'Catálogo e equipa',
      items: [
        {
          path: '/artigos',
          label: 'Artigos',
          icon: 'tag',
          visible: () => this.session.can('Finance.Read') && this.session.isAdmin(),
        },
        {
          path: '/equipamentos',
          label: 'Máquinas',
          icon: 'tag',
          visible: () => this.session.isAdmin(),
        },
        {
          path: '/funcionarios',
          label: 'Funcionários',
          icon: 'people',
          visible: () => this.session.canManageTeam(),
        },
        {
          path: '/horarios',
          label: 'Horários',
          icon: 'clock',
          visible: () => this.session.can('Availability.Manage'),
        },
      ],
    },
    {
      id: 'definicoes',
      label: 'Definições',
      items: [
        {
          path: '/gabinetes',
          label: 'Gabinetes',
          icon: 'building',
          visible: () => this.session.canManageTeam(),
        },
        {
          path: '/configuracao',
          label: 'Configuração',
          icon: 'settings',
          visible: () => this.session.isAdmin(),
        },
        {
          path: '/modulos',
          label: 'Módulos',
          icon: 'star',
          visible: () => true,
        },
        {
          path: '/meu-gabinete',
          label: 'O meu gabinete',
          icon: 'settings',
          visible: () => true,
        },
      ],
    },
  ]);
  private readonly sidebar = viewChild<ElementRef<HTMLElement>>('sidebar');
  private readonly navigation = viewChild<ElementRef<HTMLElement>>('navigation');
  private readonly menuButton = viewChild<ElementRef<HTMLButtonElement>>('menuButton');
  private readonly navCloseButton = viewChild<ElementRef<HTMLButtonElement>>('navCloseButton');
  private navSwipe: { id: number; x: number; y: number; opening: boolean } | null = null;
  private readonly pendingTimers = new Set<ReturnType<typeof setTimeout>>();
  private readonly destroyRef = inject(DestroyRef);

  protected readonly compact = compactScreen();
  protected readonly modalNavOpen = computed(() => this.compact() && this.navOpen());
  /** One modal at a time: while the support dialog is open, the drawer stays visible but stops being one. */
  protected readonly drawerModal = computed(
    () => this.modalNavOpen() && !this.supportOpen() && !this.confirmAccountAction(),
  );

  protected readonly currentUrl = signal(this.router.url);

  constructor() {
    this.destroyRef.onDestroy(() => {
      for (const timer of this.pendingTimers) clearTimeout(timer);
      this.pendingTimers.clear();
    });
    afterRenderEffect(() => {
      if (!this.drawerModal()) return;
      const sidebar = this.sidebar()?.nativeElement;
      if (!sidebar || sidebar.contains(sidebar.ownerDocument.activeElement)) return;
      const links = this.navigation()?.nativeElement.querySelectorAll<HTMLAnchorElement>('a[href]');
      const firstLink = links && Array.from(links).find((link) => !link.closest('[hidden]'));
      (firstLink ?? this.navCloseButton()?.nativeElement)?.focus();
    });
    effect((onCleanup) => {
      if (!this.modalNavOpen()) return;
      const release = acquireBodyScrollLock();
      onCleanup(release);
    });
    this.router.events
      .pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((event) => {
        const previousUrl = this.currentUrl();
        const currentUrl = (event as NavigationEnd).urlAfterRedirects;
        this.currentUrl.set(currentUrl);
        this.syncActiveGroup();
        this.cancelNavSwipe();
        this.navOpen.set(false);
        const queryChanged =
          previousUrl !== currentUrl &&
          previousUrl.replace(/\?[^#]*/, '') === currentUrl.replace(/\?[^#]*/, '');
        if (!queryChanged) {
          this.focusMain();
          this.announceRoute();
        }
      });
    this.syncActiveGroup();
  }

  protected visibleItems(group: NavGroup): NavItem[] {
    return group.items.filter((item) => item.visible());
  }

  protected isGroupExpanded(group: NavGroup): boolean {
    return this.visibleItems(group).length > 0 && this.expandedGroups()[group.id] === true;
  }

  private activeGroupId(): string | undefined {
    return this.navGroups().find(
      (group) =>
        this.visibleItems(group).length > 0 &&
        this.visibleItems(group).some((item) => this.isItemActive(item.path)),
    )?.id;
  }

  protected toggleGroup(group: NavGroup): void {
    if (this.visibleItems(group).length === 0) return;
    if (this.expandedGroups()[group.id]) this.setExpandedGroups({ [group.id]: false });
    else this.setExpandedGroup(group.id);
  }

  protected isItemActive(path: string): boolean {
    const url = this.currentUrl().split(/[?#]/)[0];
    return url === path || url.startsWith(`${path}/`);
  }

  private syncActiveGroup(): void {
    const activeId = this.activeGroupId();
    if (!activeId) return;
    const stored = this.expandedGroups();
    if (stored[activeId] && Object.keys(stored).every((id) => stored[id] === (id === activeId)))
      return;
    this.setExpandedGroup(activeId);
  }

  private setExpandedGroup(id: string | null): void {
    this.setExpandedGroups(id ? { [id]: true } : {});
  }

  private setExpandedGroups(next: Record<string, boolean>): void {
    this.expandedGroups.set(next);
  }

  private schedule(callback: () => void): void {
    if (this.destroyRef.destroyed) return;
    const timer = setTimeout(() => {
      this.pendingTimers.delete(timer);
      callback();
    }, 0);
    this.pendingTimers.add(timer);
  }

  /** Route changes start at the page content; the skip link remains available for in-page jumps. */
  private focusMain(): void {
    this.schedule(() => document.getElementById('main')?.focus());
  }

  private announceRoute(): void {
    this.schedule(() => this.routeAnnouncement.set(document.title.replace(' · GabineteFlow', '')));
  }

  openNav(): void {
    if (!this.compact() || this.navOpen()) return;
    this.cancelNavSwipe();
    this.navOpen.set(true);
  }

  closeNav(): void {
    if (!this.navOpen()) return;
    this.cancelNavSwipe();
    this.navOpen.set(false);
    this.schedule(() => {
      if (this.compact() && !this.navOpen()) this.menuButton()?.nativeElement.focus();
    });
  }

  protected startNavSwipe(event: PointerEvent, opening: boolean): void {
    this.cancelNavSwipe();
    if (event.pointerType !== 'touch' || !event.isPrimary || !this.canSwipeNav(opening)) return;
    this.navSwipe = { id: event.pointerId, x: event.clientX, y: event.clientY, opening };
  }

  protected finishNavSwipe(event: PointerEvent): void {
    const start = this.navSwipe;
    this.cancelNavSwipe();
    if (start?.id !== event.pointerId || !this.canSwipeNav(start.opening)) return;
    const distance = (event.clientX - start.x) * (start.opening ? 1 : -1);
    if (distance < 48 || distance < 1.5 * Math.abs(event.clientY - start.y)) return;

    if (start.opening) this.openNav();
    else this.closeNav();
  }

  protected cancelNavSwipe(): void {
    this.navSwipe = null;
  }

  private canSwipeNav(opening: boolean): boolean {
    return (
      this.compact() &&
      this.navOpen() !== opening &&
      !this.isSwitcherOpen() &&
      !this.session.reauthenticationRequired() &&
      !this.internalCrash.crashed() &&
      !document.querySelector('dialog[open]')
    );
  }

  /** Keeps Tab / Shift+Tab inside the mobile drawer so keyboard focus never leaves the modal. */
  @HostListener('document:keydown', ['$event'])
  onDocumentKeydown(event: KeyboardEvent): void {
    if (!this.shouldTrapDrawerTab(event)) return;
    const sidebar = this.sidebar()?.nativeElement;
    if (!sidebar) return;
    const focusable = visibleFocusableElements(sidebar);
    if (focusable.length === 0) return;
    const edge = event.shiftKey ? focusable[0] : focusable[focusable.length - 1];
    const target = event.shiftKey ? focusable[focusable.length - 1] : focusable[0];
    const active = document.activeElement as HTMLElement | null;
    if (!active || active === edge || !sidebar.contains(active)) {
      event.preventDefault();
      target.focus();
    }
  }

  private shouldTrapDrawerTab(event: KeyboardEvent): boolean {
    return (
      this.modalNavOpen() &&
      event.key === 'Tab' &&
      !document.querySelector('dialog[open]') &&
      !this.session.reauthenticationRequired() &&
      !this.internalCrash.crashed()
    );
  }

  closeSwitcher(restoreFocus = false): void {
    this.establishmentSwitcher()?.close(restoreFocus);
  }

  /** Entry point kept for callers holding the shell; the switch itself lives in the component. */
  async switchEstablishment(id: string): Promise<void> {
    await this.establishmentSwitcher()?.switchEstablishment(id);
  }

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.session.reauthenticationRequired() || this.internalCrash.crashed()) return;
    // An open dialog handles its own Escape; closing the drawer too would lose the focus return.
    if (document.querySelector('dialog[open]')) return;
    if (this.isSwitcherOpen() || this.switcherError()) {
      this.closeSwitcher(true);
    } else {
      this.closeNav();
    }
  }

  private hasUnsavedWork(): boolean {
    const outlet = this.outlet();
    const page = outlet?.isActivated ? (outlet.component as SwitchablePage) : null;
    return Boolean(
      this.reloadProtection.blocked() ||
      document.querySelector('form.ng-dirty') ||
      page?.hasUnsavedChanges?.(),
    );
  }

  async logout(): Promise<void> {
    if (this.busy() || this.confirmAccountAction()) return;
    if (this.hasUnsavedWork()) {
      this.confirmAccountAction.set('logout');
      return;
    }
    await this.performLogout();
  }

  protected async performLogout(): Promise<void> {
    if (this.busy()) return;
    this.confirmAccountAction.set(null);
    this.busyAction.set('logout');
    this.accountActionError.set('');
    try {
      await this.auth.logout();
      await this.router.navigate(['/entrar']);
    } catch (error) {
      this.accountActionError.set(errorMessage(error));
    } finally {
      this.busyAction.set(null);
    }
  }

  async lockScreen(): Promise<void> {
    if (this.busy() || this.confirmAccountAction()) return;
    if (this.hasUnsavedWork()) {
      this.confirmAccountAction.set('lock');
      return;
    }
    await this.lockWorkspace();
  }

  protected async lockWorkspace(): Promise<void> {
    if (this.busy()) return;
    this.confirmAccountAction.set(null);
    this.busyAction.set('lock');
    this.accountActionError.set('');
    try {
      await this.screenLock.lock();
    } catch (error) {
      this.accountActionError.set(errorMessage(error));
    } finally {
      this.busyAction.set(null);
    }
  }
}

const FOCUSABLE_SELECTOR =
  'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])';

function visibleFocusableElements(container: HTMLElement): HTMLElement[] {
  return Array.from(container.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR)).filter(
    (el) => !el.closest('[hidden]'),
  );
}
