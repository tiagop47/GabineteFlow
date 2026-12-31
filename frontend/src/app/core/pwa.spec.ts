import { describe, expect, it, vi } from 'vitest';
import { isPublicPageRoute } from './public-route';
import {
  BeforeInstallPromptEvent,
  InstallEnvironment,
  InstallPrompt,
  registerServiceWorker,
} from './pwa';

function setup() {
  const register = vi.fn().mockResolvedValue({});
  let onLoad: (() => void) | undefined;
  const target = {
    addEventListener: vi.fn((_: string, listener: () => void) => (onLoad = listener)),
  };
  return {
    register,
    target,
    load: () => onLoad?.(),
    host: { serviceWorker: { register } as never },
  };
}

describe('registerServiceWorker', () => {
  it('registers the root worker after the page loads', () => {
    const { register, target, load, host } = setup();
    registerServiceWorker(host, target as never, false);
    expect(register).not.toHaveBeenCalled();
    load();
    expect(register).toHaveBeenCalledWith('/sw.js', { scope: '/' });
  });

  it('does nothing in development', () => {
    const { register, target, load, host } = setup();
    registerServiceWorker(host, target as never, true);
    load();
    expect(target.addEventListener).not.toHaveBeenCalled();
    expect(register).not.toHaveBeenCalled();
  });

  it('does nothing when the browser has no service workers', () => {
    const { target } = setup();
    registerServiceWorker({}, target as never, false);
    expect(target.addEventListener).not.toHaveBeenCalled();
  });

  it('keeps the app running when registration fails', async () => {
    const { register, target, load, host } = setup();
    register.mockRejectedValue(new Error('blocked'));
    registerServiceWorker(host, target as never, false);
    expect(() => load()).not.toThrow();
    await Promise.resolve();
  });

  it.each(['/g/gabinete', '/marcar/gabinete', '/confirmar/exemplo', '/vaga/exemplo'])(
    'does not register the worker on the public page %s',
    (path) => {
      const { register, target, load, host } = setup();
      registerServiceWorker(host, target as never, false, path);
      load();
      expect(target.addEventListener).not.toHaveBeenCalled();
      expect(register).not.toHaveBeenCalled();
    },
  );
});

describe('InstallPrompt', () => {
  function environment(overrides: Partial<InstallEnvironment> = {}) {
    const listeners = new Map<string, (event: Event) => void>();
    const stored = new Map<string, string>();
    const env: InstallEnvironment = {
      target: {
        addEventListener: (type: string, listener: never) => listeners.set(type, listener),
      },
      standalone: false,
      ios: false,
      storage: {
        getItem: (key) => stored.get(key) ?? null,
        setItem: (key, value) => stored.set(key, value),
      },
      ...overrides,
    };
    const fire = (type: string, event: Event = new Event(type)) => listeners.get(type)?.(event);
    return { env, fire, stored, listeners };
  }

  function installEvent(outcome: 'accepted' | 'dismissed') {
    const event = Object.assign(new Event('beforeinstallprompt', { cancelable: true }), {
      prompt: vi.fn().mockResolvedValue(undefined),
      userChoice: Promise.resolve({ outcome }),
    });
    return event as typeof event & BeforeInstallPromptEvent;
  }

  it('stays hidden until the browser says the app can be installed', () => {
    const { env, fire } = environment();
    const prompt = new InstallPrompt(env);
    expect(prompt.visible()).toBe(false);
    const event = installEvent('accepted');
    fire('beforeinstallprompt', event);
    expect(event.defaultPrevented).toBe(true);
    expect(prompt.visible()).toBe(true);
    expect(prompt.canPrompt()).toBe(true);
  });

  it('opens the browser dialog once and hides after installing', async () => {
    const { env, fire } = environment();
    const prompt = new InstallPrompt(env);
    const event = installEvent('accepted');
    fire('beforeinstallprompt', event);
    expect(await prompt.install()).toBe(true);
    expect(event.prompt).toHaveBeenCalledOnce();
    expect(prompt.visible()).toBe(false);
    expect(await prompt.install()).toBe(false);
  });

  it('hides when the person declines in the browser dialog, until the browser offers again', async () => {
    const { env, fire } = environment();
    const prompt = new InstallPrompt(env);
    fire('beforeinstallprompt', installEvent('dismissed'));
    expect(await prompt.install()).toBe(false);
    expect(prompt.visible()).toBe(false);
    fire('beforeinstallprompt', installEvent('accepted'));
    expect(prompt.visible()).toBe(true);
  });

  it('never shows inside the installed app', () => {
    const { env, fire } = environment({ standalone: true, ios: true });
    const prompt = new InstallPrompt(env);
    fire('beforeinstallprompt', installEvent('accepted'));
    expect(prompt.visible()).toBe(false);
  });

  it('hides after the browser reports an installation', () => {
    const { env, fire } = environment();
    const prompt = new InstallPrompt(env);
    fire('beforeinstallprompt', installEvent('accepted'));
    fire('appinstalled');
    expect(prompt.visible()).toBe(false);
  });

  it('shows on iOS without an install event, but cannot open a dialog there', () => {
    const { env } = environment({ ios: true });
    const prompt = new InstallPrompt(env);
    expect(prompt.visible()).toBe(true);
    expect(prompt.canPrompt()).toBe(false);
  });

  it('remembers "not now" in this browser', () => {
    const { env, stored } = environment({ ios: true });
    new InstallPrompt(env).dismiss();
    expect(stored.get('gf.installApp.dismissed')).toBe('1');
    expect(new InstallPrompt(env).visible()).toBe(false);
  });

  it('never listens for install events or shows the offer on public pages', () => {
    for (const path of ['/g/gabinete', '/marcar/gabinete', '/confirmar/exemplo', '/vaga/exemplo']) {
      const { env, fire, listeners } = environment({
        publicPage: isPublicPageRoute(path),
        ios: true,
      });
      const prompt = new InstallPrompt(env);
      expect(listeners.size).toBe(0);
      expect(prompt.visible()).toBe(false);
      expect(prompt.canPrompt()).toBe(false);
      fire('beforeinstallprompt', installEvent('accepted'));
      fire('appinstalled');
      expect(prompt.visible()).toBe(false);
    }
  });

  it('still works when storage is blocked', () => {
    const blocked = {
      getItem: () => {
        throw new Error('blocked');
      },
      setItem: () => {
        throw new Error('blocked');
      },
    };
    const { env } = environment({ ios: true, storage: blocked });
    const prompt = new InstallPrompt(env);
    expect(prompt.visible()).toBe(true);
    prompt.dismiss();
    expect(prompt.visible()).toBe(false);
  });
});
