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
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, firstValueFrom } from 'rxjs';
import { Auth, EstablishmentChoice, Session } from '../core/auth';
import type { PosDraft } from '../core/pos-draft.guard';
import { ReloadProtection } from '../core/app-update';
import type { UnsavedChangesLeave } from '../features/online-booking/online-booking-leave.guard';
import { errorMessage } from '../core/errors';
import { Branding } from '../core/branding';
import { supportContactLinks } from '../core/contact-links';
import { InternalCrashState } from '../core/public-error-handler';
import { acquireBodyScrollLock } from '../core/scroll-lock';
import { Dialog } from '../shared/dialog';
import { Icon, type IconName } from '../shared/icon';
import { CommunicationAlerts } from './communication-alerts';
import { InstallApp } from './install-app';
import { ScreenLock } from '../core/screen-lock';
import { compactScreen } from '../shared/paged';
import { UiAlert, UiButton } from '../shared/ui/primitives';
import { ToastOutlet, ToastService } from '../shared/ui/toast';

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

/** Pages may protect drafts through either the POS hook or the canDeactivate contract. */
type SwitchablePage = Partial<PosDraft & UnsavedChangesLeave>;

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
    UiAlert,
    UiButton,
    Dialog,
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
  private readonly outlet = viewChild(RouterOutlet);
  private readonly reloadProtection = inject(ReloadProtection);
  private readonly toast = inject(ToastService);
  private readonly internalCrash = inject(InternalCrashState);
  protected readonly accountActionError = signal('');
  protected readonly switcherError = signal('');
  protected readonly busyAction = signal<'lock' | 'logout' | null>(null);
  protected readonly confirmAccountAction = signal<'lock' | 'logout' | null>(null);
  protected readonly busy = computed(() => this.busyAction() !== null);
  protected readonly routeAnnouncement = signal('');
  protected readonly isSwitcherOpen = signal(false);
  protected readonly switching = signal(false);
  protected readonly switchingToId = signal<string | null>(null);
  protected readonly loadingEstablishments = signal(false);
  protected readonly establishments = signal<EstablishmentChoice[]>([]);
  protected readonly establishmentsError = signal(false);
  protected readonly switcherStatus = signal('');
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
  private readonly switcher = viewChild<ElementRef<HTMLElement>>('switcher');
  private readonly switcherButton = viewChild<ElementRef<HTMLButtonElement>>('switcherButton');
  private establishmentsRequest = 0;
  private navSwipe: { id: number; x: number; y: number; opening: boolean } | null = null;

  protected readonly compact = compactScreen();
  protected readonly modalNavOpen = computed(() => this.compact() && this.navOpen());
  /** One modal at a time: while the support dialog is open, the drawer stays visible but stops being one. */
  protected readonly drawerModal = computed(
    () => this.modalNavOpen() && !this.supportOpen() && !this.confirmAccountAction(),
  );

  protected readonly currentUrl = signal(this.router.url);

  constructor() {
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
        takeUntilDestroyed(inject(DestroyRef)),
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

  /** Route changes start at the page content; the skip link remains available for in-page jumps. */
  private focusMain(): void {
    setTimeout(() => document.getElementById('main')?.focus(), 0);
  }

  private announceRoute(): void {
    setTimeout(() => this.routeAnnouncement.set(document.title.replace(' · GabineteFlow', '')), 0);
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
    setTimeout(() => {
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
    this.switcherError.set('');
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
    if (!this.isSwitcherOpen() && !this.switcherError()) return;
    this.isSwitcherOpen.set(false);
    this.switcherError.set('');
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
    if (this.isSwitcherOpen() && next && !this.switcher()?.nativeElement.contains(next)) {
      this.closeSwitcher();
    }
  }

  @HostListener('document:click')
  onDocumentClick(): void {
    this.closeSwitcher();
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

  setDefaultEstablishment(id: string): void {
    this.session.setDefaultEstablishment(id);
    const name = this.establishments().find((est) => est.id === id)?.name ?? 'Gabinete';
    const message = `${name} é agora o gabinete predefinido.`;
    this.switcherStatus.set(message);
    this.toast.show(message, { tone: 'success' });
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
    this.switchingToId.set(id);
    this.switcherError.set('');
    try {
      const change = async () => {
        if (typeof this.auth.selectEstablishment !== 'function') return;
        await this.auth.selectEstablishment(id);
        this.closeSwitcher();
        const currentUrl = this.router.url;
        const currentPage =
          this.router.parseUrl(currentUrl).root.children['primary']?.segments[0]?.path;
        const targetUrl =
          !this.session.canReadAgenda() &&
          ['estabelecimentos', 'hoje', 'agenda'].includes(currentPage ?? '')
            ? '/meu-gabinete'
            : currentPage === 'estabelecimentos'
              ? '/hoje'
              : currentUrl;
        await this.router.navigateByUrl(targetUrl, { onSameUrlNavigation: 'reload' });
      };
      const outlet = this.outlet();
      const page = outlet?.isActivated ? (outlet.component as SwitchablePage) : null;
      if (page?.confirmEstablishmentSwitch) {
        if (!(await page.confirmEstablishmentSwitch(change))) this.keepEstablishment();
      } else {
        await this.leavePageForSwitch(page, change);
      }
    } catch (err) {
      this.switcherError.set(errorMessage(err));
      // Refresh revoked choices while keeping the error next to the switcher.
      if (this.isSwitcherOpen()) this.focusSwitcherOption();
      void this.fetchEstablishments();
    } finally {
      this.switching.set(false);
      this.switchingToId.set(null);
    }
  }

  /**
   * The outlet is keyed per establishment, so a switch destroys the page without running
   * canDeactivate: apply the same unsaved-work rule here before changing the session.
   */
  private async leavePageForSwitch(
    page: SwitchablePage | null,
    change: () => Promise<void>,
  ): Promise<void> {
    if (page?.hasUnsavedChanges?.() && page.requestLeaveConfirmation) {
      this.closeSwitcher();
      const leave = await firstValueFrom(page.requestLeaveConfirmation(), { defaultValue: false });
      if (leave) await change();
      else this.keepEstablishment();
      return;
    }
    if (this.reloadProtection.blocked() || document.querySelector('form.ng-dirty')) {
      this.switcherError.set('Guarde ou descarte as alterações antes de mudar de gabinete.');
      return;
    }
    await change();
  }

  private keepEstablishment(): void {
    this.closeSwitcher();
    setTimeout(() => this.switcherButton()?.nativeElement.focus());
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
