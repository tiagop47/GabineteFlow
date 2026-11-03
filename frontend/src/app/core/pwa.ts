import { computed, InjectionToken, isDevMode, signal } from '@angular/core';

type WorkerHost = Pick<Navigator, 'serviceWorker'> | Partial<Navigator>;

/** Registers the static-only service worker (public/sw.js) so the app can be installed.
 * Skipped in development so `ng serve` never serves a cached build. */
export function registerServiceWorker(
  host: WorkerHost = navigator,
  target: Pick<Window, 'addEventListener'> = window,
  development = isDevMode(),
): void {
  const container = host.serviceWorker;
  if (development || !container) return;
  // A failed registration only loses installability; the app keeps working online.
  target.addEventListener(
    'load',
    () => void container.register('/sw.js', { scope: '/' }).catch(() => undefined),
  );
}

/** Chromium's install event; not in the DOM typings. */
export interface BeforeInstallPromptEvent extends Event {
  prompt(): Promise<void>;
  readonly userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

export interface InstallEnvironment {
  target: Pick<Window, 'addEventListener'>;
  /** Already running as the installed app (display-mode standalone or iOS home screen). */
  standalone: boolean;
  /** iOS/iPadOS: no install event, the user adds it through the Share menu. */
  ios: boolean;
  storage: Pick<Storage, 'getItem' | 'setItem'> | null;
}

const DISMISSED_KEY = 'gf.installApp.dismissed';

function browserEnvironment(): InstallEnvironment {
  const nav = navigator as Navigator & { standalone?: boolean };
  let storage: InstallEnvironment['storage'] = null;
  try {
    storage = window.localStorage;
  } catch {
    // Private mode or blocked storage: the dismissal just isn't remembered.
  }
  return {
    target: window,
    standalone:
      window.matchMedia?.('(display-mode: standalone)')?.matches === true ||
      nav.standalone === true,
    ios:
      /iPad|iPhone|iPod/.test(nav.userAgent) ||
      (nav.platform === 'MacIntel' && nav.maxTouchPoints > 1),
    storage,
  };
}

/** Offers installation in the sidebar while the app runs in a browser tab. */
export class InstallPrompt {
  private readonly event = signal<BeforeInstallPromptEvent | null>(null);
  private readonly installed = signal(false);
  private readonly dismissed = signal(false);
  readonly ios: boolean;
  readonly canPrompt = computed(() => this.event() !== null);
  readonly visible = computed(
    () => !this.installed() && !this.dismissed() && (this.event() !== null || this.ios),
  );

  constructor(private readonly environment: InstallEnvironment = browserEnvironment()) {
    this.ios = environment.ios;
    this.installed.set(environment.standalone);
    try {
      this.dismissed.set(environment.storage?.getItem(DISMISSED_KEY) === '1');
    } catch {
      // Unreadable storage: show the offer.
    }
    environment.target.addEventListener('beforeinstallprompt', (event) => {
      // Keep the browser's own mini-infobar away; the sidebar entry opens the prompt instead.
      event.preventDefault();
      this.event.set(event as BeforeInstallPromptEvent);
    });
    environment.target.addEventListener('appinstalled', () => {
      this.installed.set(true);
      this.event.set(null);
    });
  }

  /** Opens the browser's install dialog; the event can only be used once. */
  async install(): Promise<boolean> {
    const event = this.event();
    if (!event) return false;
    this.event.set(null);
    await event.prompt();
    const accepted = (await event.userChoice).outcome === 'accepted';
    if (accepted) this.installed.set(true);
    return accepted;
  }

  dismiss(): void {
    this.dismissed.set(true);
    try {
      this.environment.storage?.setItem(DISMISSED_KEY, '1');
    } catch {
      // Remembered for this page only.
    }
  }
}

let shared: InstallPrompt | undefined;

/** Single instance, started from main.ts before Angular so an early install event isn't lost. */
export function startInstallPrompt(): InstallPrompt {
  return (shared ??= new InstallPrompt());
}

export const INSTALL_PROMPT = new InjectionToken<InstallPrompt>('InstallPrompt', {
  providedIn: 'root',
  factory: startInstallPrompt,
});
