import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';
import { Auth, Session } from '../core/auth';
import { Branding } from '../core/branding';
import { ClinicApi } from '../core/clinic-api';
import { InternalCrashState } from '../core/public-error-handler';
import { ScreenLock } from '../core/screen-lock';
import { PAGE_RELOAD, Shell } from './shell';

describe('Gaveta da navegação', () => {
  afterEach(() => {
    document.body.classList.remove('overflow-hidden');
    TestBed.resetTestingModule();
  });

  it('isola o fundo abaixo de lg, expõe semântica modal, contém Tab/Shift+Tab e restaura o foco', async () => {
    const original = window.matchMedia;
    const screen = Object.assign(new EventTarget(), {
      matches: true,
      media: '(max-width: 1023px)',
    });
    window.matchMedia = vi.fn(() => screen as unknown as MediaQueryList);
    try {
      TestBed.configureTestingModule({
        imports: [Shell],
        providers: [
          provideRouter([]),
          provideHttpClient(),
          provideHttpClientTesting(),
          { provide: Auth, useValue: {} },
          { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
          { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
        ],
      });
      TestBed.inject(Session).user.set({
        id: 'user',
        name: 'Ana Catarina Fictícia Muito Longa',
        roles: ['Admin'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
      });
      const fixture = TestBed.createComponent(Shell);
      document.body.appendChild(fixture.nativeElement);
      try {
        fixture.detectChanges();
        const html = fixture.nativeElement as HTMLElement;
        const menu = html.querySelector<HTMLButtonElement>('.topbar .menu-button')!;
        const workspace = html.querySelector('.workspace')!;
        const aside = html.querySelector<HTMLElement>('aside')!;
        for (const path of ['/agenda', '/pacientes', '/vendas', '/caixa', '/equipamentos'])
          expect(html.querySelector('nav > a[href="' + path + '"]')).not.toBeNull();

        // SH-02: truncated user name carries full title.
        expect(html.querySelector('.user-identity strong')?.getAttribute('title')).toBe(
          'Ana Catarina Fictícia Muito Longa',
        );

        expect(aside.getAttribute('role')).toBeNull();
        expect(aside.getAttribute('aria-modal')).toBeNull();

        menu.click();
        fixture.detectChanges();
        expect(aside.getAttribute('role')).toBe('dialog');
        expect(aside.getAttribute('aria-modal')).toBe('true');
        expect(aside.getAttribute('aria-label')).toBe('Navegação principal');
        expect(workspace.hasAttribute('inert')).toBe(true);
        expect(html.querySelector('.skip-link')?.hasAttribute('inert')).toBe(true);
        expect(aside.hasAttribute('inert')).toBe(false);
        expect(document.body.classList.contains('overflow-hidden')).toBe(true);
        await new Promise((resolve) => setTimeout(resolve));
        expect(document.activeElement?.closest('nav')).toBe(html.querySelector('nav'));

        // NAV-02: Tab wraps from last to first focusable inside the modal drawer; Shift+Tab wraps backwards.
        const focusable = Array.from(
          aside.querySelectorAll<HTMLElement>('a[href], button:not(:disabled)'),
        ).filter((el) => !el.closest('[hidden]'));
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        last.focus();
        const tabForward = new KeyboardEvent('keydown', {
          key: 'Tab',
          bubbles: true,
          cancelable: true,
        });
        aside.dispatchEvent(tabForward);
        expect(tabForward.defaultPrevented).toBe(true);
        expect(document.activeElement).toBe(first);

        const tabBackward = new KeyboardEvent('keydown', {
          key: 'Tab',
          shiftKey: true,
          bubbles: true,
          cancelable: true,
        });
        aside.dispatchEvent(tabBackward);
        expect(tabBackward.defaultPrevented).toBe(true);
        expect(document.activeElement).toBe(last);

        screen.dispatchEvent(Object.assign(new Event('change'), { matches: false }));
        fixture.detectChanges();
        expect(aside.getAttribute('role')).toBeNull();
        expect(aside.getAttribute('aria-modal')).toBeNull();
        expect(workspace.hasAttribute('inert')).toBe(false);
        expect(document.body.classList.contains('overflow-hidden')).toBe(false);
        screen.dispatchEvent(Object.assign(new Event('change'), { matches: true }));
        fixture.detectChanges();

        document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
        fixture.detectChanges();
        await new Promise((resolve) => setTimeout(resolve));
        expect(workspace.hasAttribute('inert')).toBe(false);
        expect(document.body.classList.contains('overflow-hidden')).toBe(false);
        expect(document.activeElement).toBe(menu);

        // Backdrop click also closes and restores focus.
        menu.click();
        fixture.detectChanges();
        html.querySelector<HTMLButtonElement>('.nav-backdrop')!.click();
        fixture.detectChanges();
        await new Promise((resolve) => setTimeout(resolve));
        expect(document.body.classList.contains('overflow-hidden')).toBe(false);
        expect(document.activeElement).toBe(menu);

        menu.click();
        fixture.detectChanges();
        expect(document.body.classList.contains('overflow-hidden')).toBe(true);
        fixture.destroy();
        expect(document.body.classList.contains('overflow-hidden')).toBe(false);
      } finally {
        (fixture.nativeElement as HTMLElement).remove();
      }
    } finally {
      window.matchMedia = original;
    }
  });
});

describe('Shell — falha interna e estados ocupados', () => {
  afterEach(() => {
    TestBed.inject(InternalCrashState).reset();
    TestBed.resetTestingModule();
  });

  it('mostra alerta de recuperação com Recarregar página e Voltar ao início em falha interna', async () => {
    const reload = vi.fn();
    TestBed.configureTestingModule({
      imports: [Shell],
      providers: [
        provideRouter([{ path: 'hoje', component: Shell }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Auth, useValue: {} },
        { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
        { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
        { provide: PAGE_RELOAD, useValue: reload },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const fixture = TestBed.createComponent(Shell);
    const router = TestBed.inject(Router);
    const navigateSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const crash = TestBed.inject(InternalCrashState);
    fixture.detectChanges();

    crash.markCrashed('0HM0000000001:00000005');
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const alert = html.querySelector('main gf-alert [role="alert"]')!;
    expect(alert).not.toBeNull();
    expect(alert.textContent).toContain('Ocorreu um erro inesperado neste ecrã.');
    expect(alert.textContent).toContain('0HM0000000001:00000005');

    const buttons = Array.from(alert.querySelectorAll<HTMLButtonElement>('button'));
    const reloadBtn = buttons.find((b) => b.textContent?.includes('Recarregar página'))!;
    const homeBtn = buttons.find((b) => b.textContent?.includes('Voltar ao início'))!;
    expect(reloadBtn).toBeDefined();
    expect(homeBtn).toBeDefined();

    reloadBtn.click();
    expect(reload).toHaveBeenCalledOnce();

    homeBtn.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(crash.crashed()).toBe(false);
    expect(navigateSpy).toHaveBeenCalledWith('/hoje', { onSameUrlNavigation: 'reload' });
  });

  it('mostra rótulos A bloquear… e A terminar… enquanto as ações do rodapé decorrem', async () => {
    let resolveLock!: () => void;
    let resolveLogout!: () => void;
    const lock = vi.fn(() => new Promise<void>((r) => (resolveLock = r)));
    const logout = vi.fn(() => new Promise<void>((r) => (resolveLogout = r)));

    TestBed.configureTestingModule({
      imports: [Shell],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Auth, useValue: { logout } },
        { provide: ScreenLock, useValue: { lock } },
        { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
        { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const router = TestBed.inject(Router);
    vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const lockBtn = html.querySelector<HTMLButtonElement>('button[aria-label="Bloquear ecrã"]')!;
    const logoutBtn = html.querySelector<HTMLButtonElement>(
      'button[aria-label="Terminar sessão"]',
    )!;

    lockBtn.click();
    fixture.detectChanges();
    expect(lockBtn.disabled).toBe(true);
    expect(logoutBtn.disabled).toBe(true);
    expect(lockBtn.textContent).toContain('A bloquear…');
    expect(lockBtn.getAttribute('aria-label')).toBe('A bloquear…');

    resolveLock();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(lockBtn.disabled).toBe(false);
    expect(lockBtn.getAttribute('aria-label')).toBe('Bloquear ecrã');

    logoutBtn.click();
    fixture.detectChanges();
    expect(logoutBtn.disabled).toBe(true);
    expect(lockBtn.disabled).toBe(true);
    expect(logoutBtn.textContent).toContain('A terminar…');
    expect(logoutBtn.getAttribute('aria-label')).toBe('A terminar…');

    resolveLogout();
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(logoutBtn.disabled).toBe(false);
    expect(logoutBtn.getAttribute('aria-label')).toBe('Terminar sessão');
  });
});
