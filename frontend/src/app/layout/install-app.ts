import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { isPublicPageRoute } from '../core/public-route';
import { INSTALL_PROMPT } from '../core/pwa';
import { Icon } from '../shared/icon';

/** Sidebar entry to install the app; hidden once installed, dismissed or not installable. */
@Component({
  selector: 'gf-install-app',
  imports: [Icon],
  template: `
    @if (!publicPage && prompt.visible()) {
      <div class="install-app">
        <div class="install-row">
          <button
            type="button"
            class="install-button"
            [attr.aria-expanded]="prompt.canPrompt() ? null : showHint()"
            (click)="install()"
          >
            <gf-icon name="smartphone" />Instalar aplicação
          </button>
          <button
            type="button"
            class="install-dismiss"
            aria-label="Agora não"
            title="Agora não"
            (click)="prompt.dismiss()"
          >
            <gf-icon name="close" />
          </button>
        </div>
        @if (showHint()) {
          <p class="install-hint">
            No Safari, toque em <strong>Partilhar</strong> e depois em
            <strong>Adicionar ao ecrã principal</strong>.
          </p>
        }
      </div>
    }
  `,
  styles: `
    .install-app {
      margin-bottom: 10px;
      padding: 6px;
      border: 1px solid var(--color-line);
      border-radius: var(--radius-md);
      background: var(--color-brand-50);
    }
    .install-row {
      display: flex;
      align-items: center;
      gap: 4px;
    }
    .install-button {
      flex: 1;
      display: flex;
      align-items: center;
      gap: 10px;
      min-height: 36px;
      padding: 6px 8px;
      border: 0;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--color-brand-800);
      font: inherit;
      font-weight: 600;
      text-align: left;
      cursor: pointer;
    }
    .install-button:hover,
    .install-dismiss:hover {
      background: var(--color-brand-100);
    }
    .install-dismiss {
      display: grid;
      place-items: center;
      width: 32px;
      height: 32px;
      border: 0;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--color-muted);
      cursor: pointer;
    }
    .install-hint {
      margin: 4px 8px 6px;
      color: var(--color-ink);
      font-size: 0.8125rem;
      line-height: 1.45;
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InstallApp {
  protected readonly prompt = inject(INSTALL_PROMPT);
  protected readonly showHint = signal(false);
  protected readonly publicPage = isPublicPageRoute(inject(DOCUMENT).location.pathname);

  async install(): Promise<void> {
    if (this.prompt.canPrompt()) await this.prompt.install();
    else this.showHint.update((shown) => !shown);
  }
}
