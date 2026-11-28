import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';
import { Auth, Session } from '../core/auth';
import { Branding } from '../core/branding';
import { ClinicApi } from '../core/clinic-api';
import { ScreenLock } from '../core/screen-lock';
import { Shell } from './shell';

@Component({
  template: '<button type="button">Funcionários</button>',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class FocusTestPage {}

it('preserva o foco quando mudam só os parâmetros e foca o conteúdo ao mudar de rota', async () => {
  TestBed.configureTestingModule({
    imports: [Shell],
    providers: [
      provideRouter([
        { path: 'configuracao', component: FocusTestPage },
        { path: 'relatorios', component: FocusTestPage },
      ]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Auth, useValue: {} },
      { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
      { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
    ],
  });
  const fixture = TestBed.createComponent(Shell);
  const router = TestBed.inject(Router);
  fixture.detectChanges();
  const root = fixture.nativeElement as HTMLElement;
  const main = root.querySelector<HTMLElement>('#main')!;
  await router.navigateByUrl('/configuracao?tab=servicos');
  fixture.detectChanges();
  await vi.waitFor(() => expect(document.activeElement).toBe(main));

  const tab = main.querySelector('button')!;
  tab.focus();
  expect(document.activeElement).toBe(tab);
  await router.navigateByUrl('/configuracao?tab=equipa');
  fixture.detectChanges();
  await new Promise((resolve) => setTimeout(resolve));
  expect(document.activeElement).toBe(tab);

  await router.navigateByUrl('/relatorios');
  fixture.detectChanges();
  await vi.waitFor(() => expect(document.activeElement).toBe(main));
});

describe('Gaveta da navegação', () => {
  afterEach(() => {
    document.body.classList.remove('overflow-hidden');
    TestBed.resetTestingModule();
  });

  it('mostra os destinos da gaveta segundo as capacidades atuais da sessão', () => {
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
    const session = TestBed.inject(Session);
    const user = {
      id: 'user',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    };
    const fixture = TestBed.createComponent(Shell);
    const root = fixture.nativeElement as HTMLElement;
    const primaryDestinations = () =>
      ['/hoje', '/agenda', '/vendas', '/pacientes'].filter((path) =>
        root.querySelector(`.main-nav > a[href="${path}"]`),
      );
    for (const [capabilities, paths] of [
      [[], []],
      [['Agenda.ReadOwn'], ['/hoje', '/agenda']],
      [
        ['Agenda.ReadTeam', 'Finance.Read', 'Patients.Manage'],
        ['/hoje', '/agenda', '/vendas', '/pacientes'],
      ],
      [['Finance.Read'], ['/vendas']],
      [['Patients.Manage'], ['/pacientes']],
      [[], []],
    ] as [string[], string[]][]) {
      session.user.set({ ...user, capabilities });
      fixture.detectChanges();
      expect(primaryDestinations()).toEqual(paths);
    }
    session.user.set({ ...user, capabilities: [], staffProfileRequired: true });
    fixture.detectChanges();
    expect(primaryDestinations()).toEqual(['/hoje', '/agenda']);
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
        for (const path of ['/agenda', '/pacientes', '/caixa'])
          expect(html.querySelector('nav > a[href="' + path + '"]')).not.toBeNull();

        // SH-02: truncated user name carries full title.
        expect(html.querySelector('.user-identity strong')?.getAttribute('title')).toBe(
          'Ana Catarina Fictícia Muito Longa',
        );

        expect(aside.getAttribute('role')).toBeNull();
        expect(aside.getAttribute('aria-modal')).toBeNull();
        expect(aside.hasAttribute('inert')).toBe(true);

        menu.focus();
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

        TestBed.inject(Session).reauthenticationRequired.set(true);
        fixture.detectChanges();
        const reauthTab = new KeyboardEvent('keydown', {
          key: 'Tab',
          bubbles: true,
          cancelable: true,
        });
        document.body.dispatchEvent(reauthTab);
        document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
        expect(reauthTab.defaultPrevented).toBe(false);
        fixture.detectChanges();
        expect(aside.getAttribute('aria-modal')).toBe('true');
        TestBed.inject(Session).reauthenticationRequired.set(false);
        fixture.detectChanges();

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

        const session = TestBed.inject(Session);
        session.user.update((user) => (user ? { ...user, capabilities: [] } : user));
        fixture.detectChanges();
        menu.click();
        fixture.detectChanges();
        expect(document.body.classList.contains('overflow-hidden')).toBe(true);
        await vi.waitFor(() =>
          expect(document.activeElement).toBe(aside.querySelector('[aria-label="Fechar menu"]')),
        );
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

describe('Shell — ações da conta', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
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
