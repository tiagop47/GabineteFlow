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
  const primary = ['/hoje', '/agenda', '/maquinas-hoje', '/pacientes', '/caixa'];
  const management = [
    '/agenda-inteligente',
    '/equipamentos',
    '/artigos',
    '/relatorios',
    '/comunicacoes',
    '/funcionarios',
    '/horarios',
    '/gabinetes',
    '/marcacao-online',
    '/modulos',
    '/configuracao',
    '/meu-gabinete',
  ];

  it.each([
    { role: 'leader', user: leader, top: primary, children: management },
    {
      role: 'reception',
      user: reception,
      top: primary,
      children: ['/relatorios', '/modulos', '/meu-gabinete'],
    },
    {
      role: 'own agenda',
      user: baseUser,
      top: ['/hoje', '/agenda'],
      children: ['/modulos', '/meu-gabinete'],
    },
    {
      role: 'practitioner with patients',
      user: { ...baseUser, capabilities: ['Agenda.ReadOwn', 'Patients.Manage'] },
      top: ['/hoje', '/agenda', '/pacientes'],
      children: ['/modulos', '/meu-gabinete'],
    },
  ])('keeps the exact permitted destinations for $role', async ({ user, top, children }) => {
    TestBed.inject(Session).user.set(user);
    const harness = await RouterTestingHarness.create('/hoje');
    const html = harness.routeNativeElement as HTMLElement;
    const paths = (selector: string) =>
      Array.from(html.querySelectorAll(selector)).map((a) => a.getAttribute('href'));
    expect(paths('nav > a')).toEqual(top);
    expect(paths('.nav-group-items a')).toEqual(children);
    expect(new Set(paths('nav a')).size).toBe(top.length + children.length);
    expect(html.querySelectorAll('.nav-group-toggle')).toHaveLength(1);
    expect(html.querySelector('.nav-group-toggle')?.getAttribute('aria-expanded')).toBe('false');
    expect(html.querySelector('.nav-group-items')).toMatchObject({ hidden: true });
    if (user === baseUser) {
      expect(html.querySelector('a[href="/agenda"]')?.textContent).toContain('A minha agenda');
      expect(top.length + 1).toBeLessThanOrEqual(5);
    }
  });

  it.each(management)('opens management on the deep link %s', async (path) => {
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create(path + '?tab=test#details');
    const html = harness.routeNativeElement as HTMLElement;
    expect(html.querySelector('.nav-group-toggle')?.getAttribute('aria-expanded')).toBe('true');
    expect(html.querySelector('.nav-group-items')).toMatchObject({ hidden: false });
  });

  it('reopens management after navigating to another management page', async () => {
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create('/artigos');
    const html = harness.routeNativeElement as HTMLElement;
    const toggle = html.querySelector<HTMLButtonElement>('.nav-group-toggle')!;
    toggle.focus();
    expect(document.activeElement).toBe(toggle);
    toggle.click();
    harness.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    await harness.navigateByUrl('/modulos');
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
  });

  it.each(['/vendas', '/vendas?search=test', '/vendas/example', '/caixa#details'])(
    'marks Caixa active for %s',
    async (path) => {
      TestBed.inject(Session).user.set(reception);
      const harness = await RouterTestingHarness.create(path);
      const html = harness.routeNativeElement as HTMLElement;
      expect(html.querySelector('nav a[href="/caixa"]')?.classList.contains('active')).toBe(true);
      expect(html.querySelector('nav a[href="/caixa"]')?.getAttribute('aria-current')).toBe('page');
      expect(html.querySelector('nav a[href="/vendas"]')).toBeNull();
      expect(html.querySelector('.nav-group-toggle')?.getAttribute('aria-expanded')).toBe('false');
    },
  );

  it('starts collapsed even with the old persisted groups open', async () => {
    localStorage.setItem(
      STORAGE_KEY,
      JSON.stringify({ atendimento: true, configuracao: true, gestao: true }),
    );
    TestBed.inject(Session).user.set(leader);
    const harness = await RouterTestingHarness.create('/hoje');
    expect(
      harness.routeNativeElement?.querySelector('.nav-group-toggle')?.getAttribute('aria-expanded'),
    ).toBe('false');
  });

  it('preserves the previous menu path set with sales reachable through Caixa', async () => {
    // Frozen before the regrouping; /vendas moves to the existing cash header link.
    const previousPaths = [
      '/hoje',
      '/agenda',
      '/maquinas-hoje',
      '/pacientes',
      '/vendas',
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
    const paths = Array.from(harness.routeNativeElement!.querySelectorAll('nav a')).map((a) =>
      a.getAttribute('href'),
    );
    expect([...paths, '/vendas'].sort()).toEqual(previousPaths.sort());
  });
});
