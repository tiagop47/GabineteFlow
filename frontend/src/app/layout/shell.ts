import {
  ChangeDetectionStrategy,
  Component,
  computed,
  HostListener,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Auth, EstablishmentChoice, Session } from '../core/auth';
import { errorMessage } from '../core/errors';
import { Icon } from '../shared/icon';

@Component({
  selector: 'gf-shell',
  imports: [RouterLink, RouterLinkActive, RouterOutlet, Icon],
  templateUrl: './shell.html',
  styleUrl: './shell.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell implements OnInit {
  protected readonly session = inject(Session);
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
  protected readonly isSwitcherOpen = signal(false);
  protected readonly switching = signal(false);
  protected readonly loadingEstablishments = signal(false);
  protected readonly establishments = signal<EstablishmentChoice[]>([]);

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
        await this.router.navigateByUrl('/', { skipLocationChange: true });
        await this.router.navigateByUrl(targetUrl);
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
}
