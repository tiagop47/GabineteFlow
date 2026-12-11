import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of } from 'rxjs';
import { Auth, Session } from '../core/auth';
import { Branding } from '../core/branding';
import { ClinicApi } from '../core/clinic-api';
import { User } from '../core/models';
import { Shell } from './shell';

const STORAGE_KEY = 'gf.nav.expanded';

const baseUser: User = {
  id: 'user',
  name: 'Ana',
  roles: ['Practitioner'],
  clinicId: 'clinic-a',
  clinicName: 'Gabinete A',
  timeZone: 'Europe/Lisbon',
  organizationId: 'org-a',
  organizationRole: 'Member',
  practitionerId: 'own',
  capabilities: ['Agenda.ReadOwn'],
  activeModules: ['Core'],
};

function stubAuth() {
  return {
    restore: async () => true,
    establishments: async () => [
      {
        id: 'clinic-a',
        organizationId: 'org-a',
        organizationName: 'Org',
        name: 'Gabinete A',
        operational: true,
      },
    ],
  };
}

describe('Navegação da shell', () => {
  beforeEach(() => {
    localStorage.removeItem(STORAGE_KEY);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', component: Shell }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Auth, useValue: stubAuth() },
        { provide: ClinicApi, useValue: { communicationsHealth: () => of({ warnings: [] }) } },
        { provide: Branding, useValue: { custom: () => false, name: () => 'GabineteFlow' } },
      ],
    });
  });

  afterEach(() => localStorage.removeItem(STORAGE_KEY));

  const leader: User = {
    ...baseUser,
    roles: ['Admin', 'Reception'],
    organizationRole: 'Leader',
    capabilities: [
      'Agenda.ReadTeam',
      'Patients.Manage',
      'Finance.Read',
      'Communications.Manage',
      'Team.Manage',
      'Availability.Manage',
    ],
    activeModules: ['Core', 'SmartScheduling', 'Reports', 'Communications', 'OnlineBooking'],
  };
  const reception: User = {
    ...baseUser,
    roles: ['Reception'],
    capabilities: ['Agenda.ReadTeam', 'Patients.Manage', 'Finance.Read'],
  };
  const primaryWithFinance = [
    '/vendas',
    '/hoje',
    '/agenda',
    '/maquinas-hoje',
    '/pacientes',
    '/caixa',
  ];
  const negocioGroup = ['/relatorios', '/comunicacoes', '/agenda-inteligente', '/marcacao-online'];
  const recursosGroup = ['/artigos', '/equipamentos', '/funcionarios', '/horarios'];
  const definicoesGroup = ['/gabinetes', '/configuracao', '/modulos', '/meu-gabinete'];
  const allGroupItems = [...negocioGroup, ...recursosGroup, ...definicoesGroup];

  it.each([
    {
      role: 'leader',
      user: leader,
      top: primaryWithFinance,
      groups: 3,
      children: allGroupItems,
    },
    {
      role: 'reception',
      user: reception,
      top: primaryWithFinance,
      groups: 2,
      children: ['/relatorios', '/modulos', '/meu-gabinete'],
    },
    {
      role: 'own agenda',
      user: baseUser,
      top: ['/hoje', '/agenda'],
      groups: 1,
      children: ['/modulos', '/meu-gabinete'],
    },
    {
      role: 'practitioner with patients',
      user: { ...baseUser, capabilities: ['Agenda.ReadOwn', 'Patients.Manage'] },
      top: ['/hoje', '/agenda', '/pacientes'],
      groups: 1,
      children: ['/modulos', '/meu-gabinete'],
    },
  ])(
    'keeps the exact permitted destinations for $role',
    async ({ user, top, groups, children }) => {
      TestBed.inject(Session).user.set(user);
      const harness = await RouterTestingHarness.create('/hoje');
      const html = harness.routeNativeElement as HTMLElement;
      const paths = (selector: string) =>
        Array.from(html.querySelectorAll(selector)).map((a) => a.getAttribute('href'));
      expect(paths('.sidebar nav > a')).toEqual(top);
      expect(paths('.nav-group-items a')).toEqual(children);
      expect(new Set(paths('.sidebar nav a')).size).toBe(top.length + children.length);
      expect(html.querySelectorAll('.nav-group-toggle')).toHaveLength(groups);
      for (const toggle of Array.from(html.querySelectorAll('.nav-group-toggle'))) {
        expect(toggle.getAttribute('aria-expanded')).toBe('false');
      }
      for (const container of Array.from(html.querySelectorAll<HTMLElement>('.nav-group-items'))) {
        expect(container.hidden).toBe(true);
      }
      if (user === baseUser) {
        expect(html.querySelector('a[href="/agenda"]')?.textContent).toContain('A minha agenda');
        expect(top.length + 1).toBeLessThanOrEqual(5);
      }
    },
  );

  it.each([
    ...negocioGroup.map((path) => ({ path, group: 'Negócio' })),
    ...recursosGroup.map((path) => ({ path, group: 'Catálogo e equipa' })),
    ...definicoesGroup.map((path) => ({ path, group: 'Definições' })),
  ])('opens only $group on the deep link $path', async ({ path, group }) => {
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create(path + '?tab=test#details');
    const html = harness.routeNativeElement as HTMLElement;
    const toggles = Array.from(html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle'));
    const expanded = toggles
      .filter((t) => t.getAttribute('aria-expanded') === 'true')
      .map((t) => t.textContent?.trim());
    expect(expanded).toEqual([group]);
  });

  it('reopens the active group and collapses the previous one on navigation', async () => {
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create('/artigos');
    const html = harness.routeNativeElement as HTMLElement;
    const recursosToggle = Array.from(
      html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle'),
    ).find((t) => t.textContent?.includes('Catálogo e equipa'))!;
    const definicoesToggle = Array.from(
      html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle'),
    ).find((t) => t.textContent?.includes('Definições'))!;
    expect(recursosToggle.getAttribute('aria-expanded')).toBe('true');
    recursosToggle.focus();
    expect(document.activeElement).toBe(recursosToggle);
    recursosToggle.click();
    harness.detectChanges();
    expect(recursosToggle.getAttribute('aria-expanded')).toBe('false');
    await harness.navigateByUrl('/modulos');
    expect(definicoesToggle.getAttribute('aria-expanded')).toBe('true');
    expect(recursosToggle.getAttribute('aria-expanded')).toBe('false');
  });

  it.each(['/vendas', '/vendas?search=test', '/vendas/historico'])(
    'marks POS active for %s without highlighting Caixa',
    async (path) => {
      TestBed.inject(Session).user.set(reception);
      const harness = await RouterTestingHarness.create(path);
      const html = harness.routeNativeElement as HTMLElement;
      expect(html.querySelector('nav a[href="/vendas"]')?.classList.contains('active')).toBe(true);
      expect(html.querySelector('nav a[href="/vendas"]')?.getAttribute('aria-current')).toBe(
        'page',
      );
      expect(html.querySelector('nav a[href="/caixa"]')?.classList.contains('active')).toBe(false);
    },
  );

  it('marks Caixa active for /caixa#details without highlighting POS', async () => {
    TestBed.inject(Session).user.set(reception);
    const harness = await RouterTestingHarness.create('/caixa#details');
    const html = harness.routeNativeElement as HTMLElement;
    expect(html.querySelector('nav a[href="/caixa"]')?.classList.contains('active')).toBe(true);
    expect(html.querySelector('nav a[href="/caixa"]')?.getAttribute('aria-current')).toBe('page');
    expect(html.querySelector('nav a[href="/vendas"]')?.classList.contains('active')).toBe(false);
  });

  it('starts collapsed even with the old persisted groups open', async () => {
    localStorage.setItem(
      STORAGE_KEY,
      JSON.stringify({ atendimento: true, configuracao: true, gestao: true }),
    );
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create('/hoje');
    for (const toggle of Array.from(
      harness.routeNativeElement!.querySelectorAll('.nav-group-toggle'),
    )) {
      expect(toggle.getAttribute('aria-expanded')).toBe('false');
    }
  });

  it('preserves the full 18-destination path set with POS at 1 click', async () => {
    const expectedPaths = [
      '/vendas',
      '/hoje',
      '/agenda',
      '/maquinas-hoje',
      '/pacientes',
      '/caixa',
      '/equipamentos',
      '/agenda-inteligente',
      '/meu-gabinete',
      '/artigos',
      '/relatorios',
      '/comunicacoes',
      '/funcionarios',
      '/horarios',
      '/gabinetes',
      '/configuracao',
      '/marcacao-online',
      '/modulos',
    ];
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create('/hoje');
    const paths = Array.from(harness.routeNativeElement!.querySelectorAll('.sidebar nav a')).map(
      (a) => a.getAttribute('href'),
    );
    expect(paths.sort()).toEqual(expectedPaths.sort());
    expect(
      harness
        .routeNativeElement!.querySelector('.sidebar nav a[href="/equipamentos"]')
        ?.textContent?.trim(),
    ).toBe('Máquinas');
  });
});
