import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  HostListener,
  inject,
  input,
  OnInit,
  signal,
  viewChild,
} from '@angular/core';
import { Router, RouterLink, type RouterOutlet } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Auth, EstablishmentChoice, Session } from '../core/auth';
import type { PosDraft } from '../core/pos-draft.guard';
import { ReloadProtection } from '../core/app-update';
import type { UnsavedChangesLeave } from '../core/unsaved-changes-leave';
import { errorMessage } from '../core/errors';
import { injectClinicOperation, type OperationTicket } from '../core/clinic-operation';
import { ToastService } from '../shared/ui/toast';
import { Icon } from '../shared/icon';
import { UiAlert } from '../shared/ui/primitives';

/** Pages may protect drafts through either the POS hook or the canDeactivate contract. */
export type SwitchablePage = Partial<PosDraft & UnsavedChangesLeave>;

@Component({
  selector: 'gf-establishment-switcher',
  imports: [RouterLink, Icon, UiAlert],
  templateUrl: './establishment-switcher.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    :host {
      display: contents;
    }
    .topbar-establishment-switcher {
      position: relative;
      min-width: 0;
    }
    .establishment-switcher-btn {
      display: inline-flex;
      align-items: center;
      gap: 10px;
      max-width: 100%;
      min-height: 44px;
      padding: 4px 12px 4px 6px;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-md);
      background: var(--color-surface);
      color: inherit;
      cursor: pointer;
      transition:
        border-color var(--duration-micro) var(--ease-motion),
        background var(--duration-micro) var(--ease-motion);
    }
    .establishment-switcher-btn:hover,
    .establishment-switcher-btn.open {
      border-color: var(--color-brand-500);
      background: var(--color-subtle);
    }
    .establishment-icon-badge {
      display: grid;
      place-items: center;
      flex-shrink: 0;
      width: 32px;
      height: 32px;
      border-radius: var(--radius-sm);
      background: var(--color-brand-50);
      color: var(--color-brand-700);
    }
    .establishment-meta {
      display: flex;
      flex-direction: column;
      min-width: 0;
      text-align: left;
    }
    .establishment-label {
      font-size: 0.75rem;
      line-height: 1.2;
      color: var(--color-muted);
    }
    .establishment-name {
      overflow: hidden;
      font-size: 0.875rem;
      font-weight: 600;
      line-height: 1.3;
      color: var(--color-ink);
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .establishment-chevron {
      display: grid;
      place-items: center;
      margin-left: 4px;
      color: var(--color-muted);
      transition: transform var(--duration-micro) var(--ease-motion);
    }
    .establishment-chevron.rotated {
      transform: rotate(180deg);
    }
    .establishment-dropdown {
      position: absolute;
      top: calc(100% + 8px);
      left: 0;
      z-index: 100;
      min-width: 288px;
      max-width: 360px;
      padding: 8px 0;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      background: var(--color-surface);
      box-shadow: var(--shadow-overlay);
      animation: dropdownFadeIn var(--duration-panel) var(--ease-motion);
    }
    @keyframes dropdownFadeIn {
      from {
        opacity: 0;
        transform: translateY(-4px);
      }
      to {
        opacity: 1;
        transform: translateY(0);
      }
    }
    .dropdown-header {
      padding: 8px 16px 10px;
      border-bottom: 1px solid var(--color-line);
    }
    .dropdown-title {
      margin: 0;
      font-size: 0.875rem;
      font-weight: 600;
      color: var(--color-ink);
    }
    .dropdown-subtitle {
      margin: 2px 0 0;
      font-size: 0.75rem;
      color: var(--color-muted);
    }
    .dropdown-list {
      max-height: 280px;
      overflow-y: auto;
      margin: 0;
      padding: 4px 0;
      list-style: none;
    }
    .dropdown-status {
      margin: 0;
      padding: 14px 16px;
      font-size: 0.875rem;
      text-align: center;
      color: var(--color-muted);
    }
    .dropdown-status p {
      margin: 0 0 8px;
    }
    .dropdown-retry {
      min-height: 44px;
      padding: 6px 14px;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-sm);
      background: var(--color-surface);
      color: var(--color-ink);
      font-size: 0.875rem;
      font-weight: 500;
      cursor: pointer;
    }
    .dropdown-item {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 0 12px 0 0;
      transition: background var(--duration-micro) var(--ease-motion);
    }
    .dropdown-item:hover,
    .dropdown-item:focus-within {
      background: var(--color-subtle);
    }
    .dropdown-item.selected {
      background: var(--color-brand-50);
    }
    .dropdown-item-main {
      display: flex;
      flex: 1;
      align-items: center;
      gap: 8px;
      min-width: 0;
      min-height: 48px;
      padding: 8px 16px;
      border: 0;
      background: transparent;
      color: inherit;
      font: inherit;
      text-align: left;
      cursor: pointer;
    }
    .dropdown-item-main:disabled {
      cursor: progress;
    }
    .dropdown-item-name {
      min-width: 0;
      font-size: 0.875rem;
      font-weight: 500;
      color: var(--color-ink);
      overflow-wrap: anywhere;
    }
    .dropdown-item.selected .dropdown-item-name {
      font-weight: 600;
    }
    .default-badge {
      flex-shrink: 0;
      padding: 1px 8px;
      border-radius: 999px;
      background: var(--color-brand-100);
      color: var(--color-brand-800);
      font-size: 0.75rem;
      font-weight: 600;
      white-space: nowrap;
    }
    .make-default-btn {
      flex-shrink: 0;
      min-height: 44px;
      padding: 4px 12px;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-sm);
      background: var(--color-surface);
      color: var(--color-ink);
      font-size: 0.75rem;
      font-weight: 500;
      cursor: pointer;
    }
    .make-default-btn:hover,
    .dropdown-retry:hover {
      background: var(--color-subtle);
    }
    .current-badge {
      display: grid;
      flex-shrink: 0;
      place-items: center;
      margin-left: auto;
      color: var(--color-brand-700);
    }
    .switching-badge {
      flex-shrink: 0;
      margin-left: auto;
      font-size: 0.75rem;
      font-weight: 600;
      color: var(--color-brand-700);
      white-space: nowrap;
    }
    .dropdown-footer {
      padding: 8px 16px 4px;
      border-top: 1px solid var(--color-line);
    }
    .dropdown-footer a {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      min-height: 44px;
      color: var(--color-brand-700);
      font-size: 0.875rem;
      font-weight: 500;
      text-decoration: none;
    }
    .dropdown-footer a:hover {
      text-decoration: underline;
    }
    @media (max-width: 1023px) {
      .establishment-switcher-btn {
        min-height: 48px;
      }
    }
    @media (max-width: 640px) {
      .topbar-establishment-switcher {
        position: static;
      }
      .establishment-dropdown {
        top: calc(100% + 4px);
        right: 16px;
        left: 16px;
        display: flex;
        flex-direction: column;
        width: auto;
        min-width: 0;
        max-width: none;
        max-height: calc(100dvh - 76px);
      }
      .dropdown-list {
        flex: 1 1 auto;
        min-height: 0;
        max-height: none;
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .establishment-switcher-btn,
      .establishment-chevron,
      .dropdown-item,
      .establishment-dropdown {
        transition: none;
        animation: none;
      }
    }
  `,
})
export class EstablishmentSwitcher implements OnInit {
  /** The shell's primary outlet; read lazily so guards always see the live page. */
  readonly outlet = input<RouterOutlet>();
  protected readonly session = inject(Session);
  readonly isOpen = signal(false);
  readonly error = signal('');
  protected readonly switching = signal(false);
  protected readonly switchingToId = signal<string | null>(null);
  protected readonly loadingEstablishments = signal(false);
  protected readonly establishments = signal<EstablishmentChoice[]>([]);
  protected readonly establishmentsError = signal(false);
  protected readonly switcherStatus = signal('');
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  private readonly reloadProtection = inject(ReloadProtection);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly establishmentsOp = injectClinicOperation();
  private readonly switchOp = injectClinicOperation();
  private readonly switcher = viewChild<ElementRef<HTMLElement>>('switcher');
  private readonly switcherButton = viewChild<ElementRef<HTMLButtonElement>>('switcherButton');
  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  private readonly pendingTimers = new Set<ReturnType<typeof setTimeout>>();

  constructor() {
    this.destroyRef.onDestroy(() => {
      for (const timer of this.pendingTimers) clearTimeout(timer);
      this.pendingTimers.clear();
    });
  }

  ngOnInit(): void {
    void this.fetchEstablishments();
  }

  private schedule(callback: () => void): void {
    if (this.destroyRef.destroyed) return;
    const timer = setTimeout(() => {
      this.pendingTimers.delete(timer);
      callback();
    }, 0);
    this.pendingTimers.add(timer);
  }

  async fetchEstablishments(): Promise<void> {
    if (typeof this.auth.establishments !== 'function') return;
    // Only the latest request in the current clinic context may update the list.
    const op = this.establishmentsOp.begin();
    this.loadingEstablishments.set(true);
    try {
      const list = await this.auth.establishments();
      if (!op.current()) return;
      this.establishments.set(list || []);
      this.establishmentsError.set(false);
    } catch {
      // A failed read is not "only one office": keep it distinguishable and retryable.
      if (op.current()) this.establishmentsError.set(true);
    } finally {
      if (op.current()) this.loadingEstablishments.set(false);
    }
  }

  async retryEstablishments(): Promise<void> {
    await this.fetchEstablishments();
    this.focusSwitcherOption();
  }

  toggleSwitcher(event?: MouseEvent): void {
    event?.stopPropagation();
    if (this.isOpen()) {
      this.close();
      return;
    }
    this.openSwitcher();
  }

  openSwitcherFromKeyboard(event: Event): void {
    event.preventDefault();
    if (!this.isOpen()) this.openSwitcher();
    else this.focusSwitcherOption();
  }

  private openSwitcher(): void {
    this.switcherStatus.set('');
    this.error.set('');
    this.isOpen.set(true);
    this.focusSwitcherOption();
    void this.fetchEstablishments().then(() => {
      if (this.isOpen() && !this.switcher()?.nativeElement.contains(document.activeElement))
        this.focusSwitcherOption();
    });
  }

  /** Focus lands on the current office (or the first control) so keyboard users start in the list. */
  private focusSwitcherOption(): void {
    this.schedule(() => {
      const panel = this.panel()?.nativeElement;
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
    const panel = this.panel()?.nativeElement;
    return panel
      ? Array.from(panel.querySelectorAll<HTMLButtonElement>('[data-switcher-option]'))
      : [];
  }

  close(restoreFocus = false): void {
    if (!this.isOpen() && !this.error()) return;
    this.isOpen.set(false);
    this.error.set('');
    // Deferred: the trigger may still be disabled until the view reflects the end of a switch.
    if (restoreFocus) this.schedule(() => this.switcherButton()?.nativeElement.focus());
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
    if (this.isOpen() && next && !this.switcher()?.nativeElement.contains(next)) {
      this.close();
    }
  }

  @HostListener('document:click')
  onDocumentClick(): void {
    this.close();
  }

  setDefaultEstablishment(id: string): void {
    this.session.setDefaultEstablishment(id);
    const name = this.establishments().find((est) => est.id === id)?.name ?? 'Gabinete';
    const message = `${name} é agora o gabinete predefinido.`;
    this.switcherStatus.set(message);
    this.toast.show(message, { tone: 'success' });
    // The pressed button disappears; keep focus on the same row instead of dropping it on the body.
    this.schedule(() =>
      this.switcherOptions()
        .find((option) => option.dataset['establishmentId'] === id)
        ?.focus(),
    );
  }

  async switchEstablishment(id: string): Promise<void> {
    if (this.switching()) return;
    if (id === this.session.user()?.clinicId) {
      this.close(true);
      return;
    }
    const op = this.switchOp.begin();
    this.switching.set(true);
    this.switchingToId.set(id);
    this.error.set('');
    try {
      const change = async () => {
        if (typeof this.auth.selectEstablishment !== 'function') return;
        await this.auth.selectEstablishment(id);
        // A stale completion (destroyed panel or superseded switch) must not navigate or touch signals.
        if (!op.ownsBusy()) return;
        this.close();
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
        const confirmed = await page.confirmEstablishmentSwitch(change);
        if (!op.ownsBusy()) return;
        if (!confirmed) this.keepEstablishment();
      } else {
        await this.leavePageForSwitch(page, change, op);
      }
    } catch (err) {
      if (!op.ownsBusy()) return;
      this.error.set(errorMessage(err));
      // Refresh revoked choices while keeping the error next to the switcher.
      if (this.isOpen()) this.focusSwitcherOption();
      void this.fetchEstablishments();
    } finally {
      if (op.ownsBusy()) {
        this.switching.set(false);
        this.switchingToId.set(null);
      }
    }
  }

  /**
   * The outlet is keyed per establishment, so a switch destroys the page without running
   * canDeactivate: apply the same unsaved-work rule here before changing the session.
   */
  private async leavePageForSwitch(
    page: SwitchablePage | null,
    change: () => Promise<void>,
    op: OperationTicket,
  ): Promise<void> {
    if (page?.hasUnsavedChanges?.() && page.requestLeaveConfirmation) {
      this.close();
      const leave = await firstValueFrom(page.requestLeaveConfirmation(), { defaultValue: false });
      if (!op.ownsBusy()) return;
      if (leave) await change();
      else this.keepEstablishment();
      return;
    }
    if (this.reloadProtection.blocked() || document.querySelector('form.ng-dirty')) {
      this.error.set('Guarde ou descarte as alterações antes de mudar de gabinete.');
      return;
    }
    await change();
  }

  private keepEstablishment(): void {
    this.close();
    this.schedule(() => this.switcherButton()?.nativeElement.focus());
  }
}
