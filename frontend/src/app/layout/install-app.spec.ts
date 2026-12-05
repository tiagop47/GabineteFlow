import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { INSTALL_PROMPT, InstallPrompt } from '../core/pwa';
import { InstallApp } from './install-app';

describe('Install app entry', () => {
  const visible = signal(true);
  const canPrompt = signal(true);
  const prompt = {
    visible: computed(() => visible()),
    canPrompt: computed(() => canPrompt()),
    install: vi.fn().mockResolvedValue(true),
    dismiss: vi.fn(() => visible.set(false)),
  };

  function start() {
    TestBed.configureTestingModule({
      imports: [InstallApp],
      providers: [{ provide: INSTALL_PROMPT, useValue: prompt as unknown as InstallPrompt }],
    });
    const fixture = TestBed.createComponent(InstallApp);
    fixture.detectChanges();
    return fixture;
  }

  const button = (fixture: ReturnType<typeof start>, label: string) =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find(
      (b) => b.textContent?.includes(label) || b.getAttribute('aria-label') === label,
    )!;

  beforeEach(() => {
    vi.clearAllMocks();
    prompt.install.mockResolvedValue(true);
    visible.set(true);
    canPrompt.set(true);
  });

  afterEach(() => TestBed.resetTestingModule());

  it('opens the browser install dialog', async () => {
    const fixture = start();
    button(fixture, 'Instalar aplicação').click();
    await fixture.whenStable();
    expect(prompt.install).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.textContent).not.toContain('Partilhar');
  });

  it('explains the Share menu where the browser has no dialog', async () => {
    canPrompt.set(false);
    const fixture = start();
    const install = button(fixture, 'Instalar aplicação');
    install.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(prompt.install).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Adicionar ao ecrã principal');
    expect(install.getAttribute('aria-expanded')).toBe('true');
  });

  it.each(['/g/gabinete', '/marcar/gabinete'])('renders nothing on the public page %s', (path) => {
    history.replaceState(null, '', path);
    try {
      const fixture = start();
      expect(fixture.nativeElement.querySelector('button')).toBeNull();
      expect(fixture.nativeElement.textContent).not.toContain('Instalar aplicação');
    } finally {
      history.replaceState(null, '', '/');
    }
  });

  it('uses an accurate permanent dismiss label and renders nothing after dismissing', () => {
    const fixture = start();
    const dismiss = button(fixture, 'Não mostrar novamente');
    expect(dismiss).toBeDefined();
    expect(dismiss.textContent?.trim()).toBe('Não mostrar novamente');
    dismiss.click();
    fixture.detectChanges();
    expect(prompt.dismiss).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });

  it('mantém a ação visível enquanto o InstallPrompt real espera pelo navegador', async () => {
    const target = new EventTarget();
    const service = new InstallPrompt({ target, standalone: false, ios: false, storage: null });
    let resolvePrompt!: () => void;
    const browserPrompt = vi.fn(() => new Promise<void>((resolve) => (resolvePrompt = resolve)));
    target.dispatchEvent(
      Object.assign(new Event('beforeinstallprompt', { cancelable: true }), {
        prompt: browserPrompt,
        userChoice: Promise.resolve({ outcome: 'accepted' }),
      }),
    );
    TestBed.configureTestingModule({
      imports: [InstallApp],
      providers: [{ provide: INSTALL_PROMPT, useValue: service }],
    });
    const fixture = TestBed.createComponent(InstallApp);
    fixture.detectChanges();
    const install = vi.spyOn(fixture.componentInstance, 'install');
    button(fixture, 'Instalar aplicação').click();
    fixture.detectChanges();
    expect(service.visible()).toBe(false);
    expect(browserPrompt).toHaveBeenCalledOnce();
    expect(button(fixture, 'A instalar…').getAttribute('aria-busy')).toBe('true');
    expect(button(fixture, 'Não mostrar novamente').disabled).toBe(true);
    resolvePrompt();
    await install.mock.results[0].value;
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });

  it('garante alvos de toque de 44 px para instalar e fechar', () => {
    const fixture = start();
    const styles = Array.from(document.head.querySelectorAll('style'))
      .map((el) => el.textContent ?? '')
      .join('\n');
    expect(styles).toMatch(/\.install-button[^{]*\{[^}]*min-height:\s*44px/);
    expect(styles).toMatch(/\.install-dismiss[^{]*\{[^}]*min-width:\s*44px/);
    expect(styles).toMatch(/\.install-dismiss[^{]*\{[^}]*min-height:\s*44px/);
    fixture.destroy();
  });

  it('mostra aviso PT-PT sem exceção não apanhada quando o navegador recusa a instalação', async () => {
    prompt.install.mockImplementationOnce(async () => {
      // Mirrors InstallPrompt.install() clearing the single-use event before prompt() rejects.
      visible.set(false);
      throw new Error('NotAllowedError');
    });
    const fixture = start();
    button(fixture, 'Instalar aplicação').click();
    await fixture.whenStable();
    fixture.detectChanges();

    const alert = (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]');
    expect(alert?.textContent).toContain('Não foi possível iniciar a instalação.');

    button(fixture, 'Fechar aviso').click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role="alert"]')).toBeNull();
  });
});
