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
    visible.set(true);
    canPrompt.set(true);
  });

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

  it('goes away on "not now" and renders nothing when not installable', () => {
    const fixture = start();
    button(fixture, 'Agora não').click();
    fixture.detectChanges();
    expect(prompt.dismiss).toHaveBeenCalledOnce();
    expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });
});
