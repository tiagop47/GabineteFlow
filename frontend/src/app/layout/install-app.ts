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
    @if (!publicPage && (prompt.visible() || installing() || error())) {
      <div class="install-app">
        @if (prompt.visible() || installing()) {
          <div class="install-row">
            <button
              type="button"
              class="install-button"
              [disabled]="installing()"
              [attr.aria-busy]="installing() ? 'true' : null"
              [attr.aria-expanded]="prompt.canPrompt() || installing() ? null : showHint()"
              (click)="install()"
            >
              <gf-icon name="smartphone" />{{ installing() ? 'A instalar…' : 'Instalar aplicação' }}
            </button>
            <button
              type="button"
              class="install-dismiss install-dismiss-preference"
              [disabled]="installing()"
              (click)="dismiss()"
            >
              Não mostrar novamente
            </button>
          </div>
          @if (showHint()) {
            <p class="install-hint">
              No Safari, toque em <strong>Partilhar</strong> e depois em
              <strong>Adicionar ao ecrã principal</strong>.
            </p>
          }
        }
        @if (error()) {
          <div class="install-error-row" role="alert">
            <p class="install-error">{{ error() }}</p>
            @if (!prompt.visible()) {
              <button
                type="button"
                class="install-dismiss"
                aria-label="Fechar aviso"
                title="Fechar aviso"
                (click)="clearError()"
              >
                <gf-icon name="close" />
              </button>
            }
          </div>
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
      display: grid;
    }
    .install-button {
      display: flex;
      align-items: center;
      gap: 10px;
      min-height: 44px;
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
    .install-button:focus-visible,
    .install-dismiss:focus-visible {
      outline: 2px solid var(--color-brand-700);
      outline-offset: 2px;
    }
    .install-button:disabled,
    .install-dismiss:disabled {
      opacity: 0.6;
      cursor: not-allowed;
    }
    .install-dismiss {
      display: grid;
      place-items: center;
      flex-shrink: 0;
      min-width: 44px;
      min-height: 44px;
      width: 44px;
      height: 44px;
      border: 0;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--color-muted);
      cursor: pointer;
    }
    .install-dismiss-preference {
      width: auto;
      height: auto;
      justify-self: start;
      padding: 6px 8px;
      font-size: 0.75rem;
      text-align: left;
    }
    .install-hint {
      margin: 4px 8px 6px;
      color: var(--color-ink);
      font-size: 0.8125rem;
      line-height: 1.45;
    }
    .install-error-row {
      display: flex;
      align-items: start;
      gap: 4px;
      margin-top: 4px;
    }
    .install-error {
      flex: 1;
      margin: 4px 8px;
      color: var(--color-danger);
      font-size: 0.8125rem;
      line-height: 1.4;
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InstallApp {
  protected readonly prompt = inject(INSTALL_PROMPT);
  protected readonly showHint = signal(false);
  protected readonly installing = signal(false);
  protected readonly error = signal('');
  protected readonly publicPage = isPublicPageRoute(inject(DOCUMENT).location.pathname);

  async install(): Promise<void> {
    if (this.installing()) return;
    if (!this.prompt.canPrompt()) {
      this.showHint.update((shown) => !shown);
      return;
    }
    this.installing.set(true);
    this.error.set('');
    try {
      await this.prompt.install();
    } catch {
      this.error.set(
        'Não foi possível iniciar a instalação. Tente novamente pelo menu do navegador.',
      );
    } finally {
      this.installing.set(false);
    }
  }

  protected dismiss(): void {
    this.error.set('');
    this.prompt.dismiss();
  }

  protected clearError(): void {
    this.error.set('');
  }
}
