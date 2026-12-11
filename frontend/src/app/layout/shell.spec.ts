import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';
import { ReloadProtection } from '../core/app-update';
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

  it('no ecrã compacto, a gaveta deixa de ser modal enquanto o diálogo de suporte está aberto', () => {
    const original = window.matchMedia;
    window.matchMedia = vi.fn(
      () =>
        ({
          matches: true,
          addEventListener: () => undefined,
          removeEventListener: () => undefined,
        }) as unknown as MediaQueryList,
    );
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
        name: 'Ana',
        roles: ['Admin'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        organizationRole: 'Leader',
        supportContact: { displayName: 'Suporte', phone: '+351210000000' },
      });
      const fixture = TestBed.createComponent(Shell);
      const root = fixture.nativeElement as HTMLElement;
      fixture.detectChanges();
      root.querySelector<HTMLButtonElement>('button[aria-label="Abrir menu"]')!.click();
      fixture.detectChanges();
      const drawer = root.querySelector('#main-navigation')!;
      expect(drawer.getAttribute('aria-modal')).toBe('true');
      expect(drawer.getAttribute('role')).toBe('dialog');

      root.querySelector<HTMLButtonElement>('.support-entry')!.click();
      fixture.detectChanges();
      expect(root.querySelector('gf-dialog')).not.toBeNull();
      expect(root.querySelectorAll('[aria-modal="true"]')).toHaveLength(0);
      expect(drawer.hasAttribute('role')).toBe(false);
      expect(drawer.classList.contains('open')).toBe(true);

      root.querySelector<HTMLButtonElement>('gf-dialog button[aria-label="Fechar"]')!.click();
      fixture.detectChanges();
      expect(root.querySelector('gf-dialog')).toBeNull();
      expect(drawer.getAttribute('aria-modal')).toBe('true');
    } finally {
      window.matchMedia = original;
    }
  });

  it('mostra o contacto de suporte só a quem gere e abre apenas os canais configurados', () => {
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
    const fixture = TestBed.createComponent(Shell);
    const root = fixture.nativeElement as HTMLElement;
    const entry = () =>
      Array.from(root.querySelectorAll('button')).find(
        (button) => button.textContent?.trim() === 'Precisa de ajuda?',
      );
    const user = {
      id: 'user',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      organizationRole: 'Leader' as const,
    };
    const supportContact = {
      displayName: 'Suporte GabineteFlow',
      phone: '+351210000000',
      whatsapp: '+351910000000',
      email: 'suporte+app@example.test',
      schedule: 'Dias úteis, 9h–19h',
    };

    fixture.detectChanges();
    expect(entry()).toBeUndefined();
    session.user.set(user);
    fixture.detectChanges();
    expect(entry()).toBeUndefined();
    for (const roles of [['Reception'], ['Practitioner']]) {
      session.user.set({ ...user, roles, organizationRole: 'Member', supportContact });
      fixture.detectChanges();
      expect(entry()).toBeUndefined();
    }
    session.user.set({ ...user, supportContact: { displayName: 'Suporte', email: 'sem-arroba' } });
    fixture.detectChanges();
    expect(entry()).toBeUndefined();
    session.user.set({ ...user, organizationRole: 'Member', supportContact });
    fixture.detectChanges();
    expect(entry()).toBeDefined();

    session.user.set({ ...user, supportContact });
    fixture.detectChanges();
    expect(entry()).toBeDefined();
    entry()!.click();
    fixture.detectChanges();

    const dialog = root.querySelector('gf-dialog')!;
    expect(dialog.textContent).toContain(supportContact.displayName);
    expect(dialog.textContent).toContain(supportContact.schedule);
    const links = Array.from(dialog.querySelectorAll('a'));
    expect(links.map((link) => link.getAttribute('href'))).toEqual([
      'https://wa.me/351910000000?text=' +
        encodeURIComponent('Olá, preciso de ajuda com o GabineteFlow.'),
      'tel:+351210000000',
      'mailto:suporte%2Bapp@example.test',
    ]);

    session.user.set({
      ...user,
      supportContact: { displayName: 'Suporte', phone: '+351210000000' },
    });
    fixture.detectChanges();
    expect(Array.from(dialog.querySelectorAll('a'), (link) => link.textContent?.trim())).toEqual([
      'Ligar',
    ]);
    session.user.set(null);
    fixture.detectChanges();
    expect(entry()).toBeUndefined();
    expect(root.querySelector('gf-dialog')).toBeNull();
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

  it.each(['formulário', 'cesto do POS', 'contagem de caixa'])(
    'pede confirmação antes de bloquear com %s por guardar',
    async (draft) => {
      const lock = vi.fn().mockResolvedValue(undefined);
      TestBed.configureTestingModule({
        imports: [Shell],
        providers: [
          provideRouter([]),
          provideHttpClient(),
          provideHttpClientTesting(),
          { provide: Auth, useValue: {} },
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
      const fixture = TestBed.createComponent(Shell);
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;
      if (draft === 'formulário') {
        const form = document.createElement('form');
        form.className = 'ng-dirty';
        root.querySelector('main')!.append(form);
      } else {
        vi.spyOn(TestBed.inject(ReloadProtection), 'blocked').mockReturnValue(true);
      }
      const lockButton = root.querySelector<HTMLButtonElement>('[aria-label="Bloquear ecrã"]')!;
      const dialogButton = (label: string) =>
        Array.from(root.querySelectorAll<HTMLButtonElement>('dialog button')).find(
          (button) => button.textContent?.trim() === label,
        )!;
      lockButton.click();
      fixture.detectChanges();
      expect(root.querySelector('dialog')?.textContent).toContain('Tem trabalho por guardar');
      expect(lock).not.toHaveBeenCalled();
      dialogButton('Continuar a trabalhar').click();
      fixture.detectChanges();
      expect(root.querySelector('dialog')).toBeNull();
      expect(lock).not.toHaveBeenCalled();

      lockButton.click();
      fixture.detectChanges();
      dialogButton('Bloquear mesmo assim').click();
      await fixture.whenStable();
      expect(lock).toHaveBeenCalledOnce();
    },
  );

  it.each(['formulário', 'cesto do POS'])(
    'pede confirmação antes de terminar a sessão com %s por guardar',
    async (draft) => {
      const logout = vi.fn().mockResolvedValue(undefined);
      TestBed.configureTestingModule({
        imports: [Shell],
        providers: [
          provideRouter([]),
          provideHttpClient(),
          provideHttpClientTesting(),
          { provide: Auth, useValue: { logout } },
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
      const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
      const fixture = TestBed.createComponent(Shell);
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;
      if (draft === 'formulário') {
        const form = document.createElement('form');
        form.className = 'ng-dirty';
        root.querySelector('main')!.append(form);
      } else {
        vi.spyOn(TestBed.inject(ReloadProtection), 'blocked').mockReturnValue(true);
      }
      const logoutButton = root.querySelector<HTMLButtonElement>('[aria-label="Terminar sessão"]')!;
      const dialogButton = (label: string) =>
        Array.from(root.querySelectorAll<HTMLButtonElement>('dialog button')).find(
          (button) => button.textContent?.trim() === label,
        )!;
      logoutButton.click();
      fixture.detectChanges();
      expect(root.querySelector('dialog')?.textContent).toContain('Terminar sessão?');
      expect(root.querySelector('dialog')?.textContent).toContain('Tem trabalho por guardar');
      expect(logout).not.toHaveBeenCalled();

      dialogButton('Continuar a trabalhar').click();
      fixture.detectChanges();
      expect(root.querySelector('dialog')).toBeNull();
      expect(logout).not.toHaveBeenCalled();

      logoutButton.click();
      fixture.detectChanges();
      dialogButton('Terminar sessão mesmo assim').click();
      await fixture.whenStable();
      expect(logout).toHaveBeenCalledOnce();
      expect(navigate).toHaveBeenCalledWith(['/entrar']);
    },
  );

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
