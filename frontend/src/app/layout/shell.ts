import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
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
import { InternalCrashState } from '../core/public-error-handler';
import { acquireBodyScrollLock } from '../core/scroll-lock';
import { Icon, type IconName } from '../shared/icon';
import { CommunicationAlerts } from './communication-alerts';
import { InstallApp } from './install-app';
import { ScreenLock } from '../core/screen-lock';
import { compactScreen } from '../shared/paged';
import { UiAlert } from '../shared/ui/primitives';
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

const NAV_EXPANDED_STORAGE_KEY = 'gf.nav.expanded';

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
  private readonly toast = inject(ToastService);
  private readonly internalCrash = inject(InternalCrashState);
  protected readonly accountActionError = signal('');
  protected readonly switcherError = signal('');
  protected readonly busyAction = signal<'lock' | 'logout' | null>(null);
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
  protected readonly expandedGroups = signal<Record<string, boolean>>(this.readExpandedGroups());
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
        label: 'Pacientes',
        icon: 'people',
        visible: () => this.session.can('Patients.Manage'),
      },
      // Daily operations stay at the top level: never inside a collapsible group.
      {
        path: '/vendas',
        label: 'POS',
        icon: 'bag',
        visible: () => this.session.can('Finance.Read'),
      },
      {
        path: '/caixa',
        label: 'Caixa',
        icon: 'wallet',
        visible: () => this.session.can('Finance.Read'),
      },
      {
        path: '/equipamentos',
        label: 'Equipamentos',
        icon: 'tag',
        visible: () => this.session.isAdmin(),
      },
    ];
    return items.filter((item) => item.visible());
  });
  protected readonly navGroups = computed<NavGroup[]>(() => [
    {
      id: 'atendimento',
      label: 'Atendimento',
      items: [
        {
          path: '/agenda-inteligente',
          label: 'Agenda Inteligente',
          icon: 'sparkles',
          visible: () =>
            this.session.can('Patients.Manage') && this.session.hasModule('SmartScheduling'),
        },
        {
          path: '/meu-gabinete',
          label: 'O meu gabinete',
          icon: 'settings',
          visible: () => true,
        },
        // «Os meus avisos» stays reachable by URL but is not advertised: the destination
        // is a permanent empty state until internal notices ship.
      ],
    },
    {
      id: 'vendas-caixa',
      label: 'Vendas e caixa',
      items: [
        {
          path: '/artigos',
          label: 'Artigos',
          icon: 'tag',
          visible: () => this.session.can('Finance.Read') && this.session.isAdmin(),
        },
        {
          path: '/relatorios',
          label: 'Relatórios',
          icon: 'chart',
          moduleBadge: this.session.hasModule('Reports') ? undefined : 'PRO',
          visible: () => this.session.can('Finance.Read'),
        },
      ],
    },
    {
      id: 'comunicacoes',
      label: 'Comunicações',
      items: [
        {
          path: '/comunicacoes',
          label: 'Comunicações',
          icon: 'message',
          moduleBadge: this.session.hasModule('Communications') ? undefined : 'PRO',
          visible: () => this.session.can('Communications.Manage'),
        },
      ],
    },
    {
      id: 'equipa',
      label: 'Equipa',
      items: [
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
        {
          path: '/gabinetes',
          label: 'Gabinetes',
          icon: 'building',
          visible: () => this.session.canManageTeam(),
        },
      ],
    },
    {
      id: 'configuracao',
      label: 'Configuração',
      items: [
        {
          path: '/configuracao',
          label: 'Configuração',
          icon: 'settings',
          visible: () => this.session.isAdmin(),
        },
        {
          path: '/marcacao-online',
          label: 'Marcação online',
          icon: 'link',
          visible: () => this.session.isAdmin() && this.session.hasModule('OnlineBooking'),
        },
        {
          path: '/modulos',
          label: 'Módulos',
          icon: 'star',
          visible: () => true,
        },
      ],
    },
  ]);
  private readonly sidebar = viewChild<ElementRef<HTMLElement>>('sidebar');
  private readonly navigation = viewChild<ElementRef<HTMLElement>>('navigation');
  private readonly menuButton = viewChild<ElementRef<HTMLButtonElement>>('menuButton');
  private readonly switcher = viewChild<ElementRef<HTMLElement>>('switcher');
  private readonly switcherButton = viewChild<ElementRef<HTMLButtonElement>>('switcherButton');
  private establishmentsRequest = 0;

  private readonly compact = compactScreen();
  protected readonly modalNavOpen = computed(() => this.compact() && this.navOpen());

  protected readonly currentUrl = signal(this.router.url);

  constructor() {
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
        this.navOpen.set(false);
        const bookingTabChanged =
          previousUrl !== currentUrl &&
          previousUrl.split('?')[0] === '/marcacao-online' &&
          currentUrl.split('?')[0] === '/marcacao-online';
        if (!bookingTabChanged) {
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
    return this.visibleItems(group).length > 1 && this.expandedGroups()[group.id] === true;
  }

  private activeGroupId(): string | undefined {
    return this.navGroups().find(
      (group) =>
        this.visibleItems(group).length > 1 &&
        this.visibleItems(group).some((item) => this.isItemActive(item.path)),
    )?.id;
  }

  protected toggleGroup(group: NavGroup): void {
    if (this.visibleItems(group).length <= 1) return;
    // One group at a time: the sidebar must never grow past the viewport at 1366x768.
    if (this.expandedGroups()[group.id]) this.setExpandedGroups({ [group.id]: false });
    else this.setExpandedGroup(group.id);
  }

  protected isItemActive(path: string): boolean {
    const url = this.currentUrl();
    return url === path || url.startsWith(`${path}/`) || url.startsWith(`${path}?`);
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
    this.writeExpandedGroups(next);
  }

  private readExpandedGroups(): Record<string, boolean> {
    try {
      const stored = localStorage.getItem(NAV_EXPANDED_STORAGE_KEY);
      if (!stored) return {};
      const parsed = JSON.parse(stored) as unknown;
      if (!parsed || typeof parsed !== 'object') return {};
      const result: Record<string, boolean> = {};
      for (const [key, value] of Object.entries(parsed as Record<string, unknown>)) {
        if (typeof value === 'boolean') result[key] = value;
      }
      // Older sessions may have several open groups; keep only one so the sidebar still fits.
      const open = Object.keys(result).filter((key) => result[key]);
      for (const key of open.slice(1)) result[key] = false;
      return result;
    } catch {
      return {};
    }
  }

  private writeExpandedGroups(value: Record<string, boolean>): void {
    try {
      localStorage.setItem(NAV_EXPANDED_STORAGE_KEY, JSON.stringify(value));
    } catch {
      // Sem armazenamento disponível: o estado vive apenas nesta sessão.
    }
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
    setTimeout(() => this.menuButton()?.nativeElement.focus());
  }

  /** Keeps Tab / Shift+Tab inside the mobile drawer so keyboard focus never leaves the modal. */
  @HostListener('document:keydown', ['$event'])
  onDocumentKeydown(event: KeyboardEvent): void {
    if (
      !this.modalNavOpen() ||
      event.key !== 'Tab' ||
      this.session.reauthenticationRequired() ||
      this.internalCrash.crashed()
    )
      return;
    const sidebar = this.sidebar()?.nativeElement;
    if (!sidebar) return;
    const focusable = Array.from(
      sidebar.querySelectorAll<HTMLElement>(
        'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])',
      ),
    ).filter((el) => !el.closest('[hidden]'));
    if (focusable.length === 0) return;
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    const active = document.activeElement as HTMLElement | null;
    if (event.shiftKey) {
      if (!active || active === first || !sidebar.contains(active)) {
        event.preventDefault();
        last.focus();
      }
    } else if (!active || active === last || !sidebar.contains(active)) {
      event.preventDefault();
      first.focus();
    }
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
      if (typeof this.auth.selectEstablishment === 'function') {
        await this.auth.selectEstablishment(id);
        this.closeSwitcher();
        const targetUrl = this.router.url === '/estabelecimentos' ? '/hoje' : this.router.url;
        await this.router.navigateByUrl(targetUrl, { onSameUrlNavigation: 'reload' });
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

  async logout(): Promise<void> {
    if (this.busy()) return;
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
    if (this.busy()) return;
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
