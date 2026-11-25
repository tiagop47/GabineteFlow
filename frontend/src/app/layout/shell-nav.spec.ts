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

  it('mostra grupos e ligações conforme permissões e módulos', async () => {
    TestBed.inject(Session).user.set({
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
    });

    const harness = await RouterTestingHarness.create('/hoje');
    const html = harness.routeNativeElement as HTMLElement;
    const hrefs = Array.from(html.querySelectorAll('nav a')).map((a) => a.getAttribute('href'));

    expect(hrefs).toContain('/hoje');
    expect(hrefs).toContain('/agenda');
    expect(hrefs).toContain('/pacientes');
    expect(hrefs).toContain('/agenda-inteligente');
    expect(hrefs).toContain('/vendas');
    expect(hrefs).toContain('/caixa');
    expect(hrefs).toContain('/equipamentos');
    expect(hrefs).toContain('/artigos');
    expect(hrefs).toContain('/relatorios');
    expect(hrefs).toContain('/comunicacoes');
    expect(hrefs).toContain('/funcionarios');
    expect(hrefs).toContain('/horarios');
    expect(hrefs).toContain('/gabinetes');
    expect(hrefs).toContain('/configuracao');
    expect(hrefs).toContain('/marcacao-online');
    expect(hrefs).toContain('/modulos');
    expect(hrefs).not.toContain('/minhas-comunicacoes');

    const toggles = Array.from(html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle')).map(
      (button) => button.textContent?.replace(/\s+/g, ' ').trim(),
    );
    expect(toggles).toEqual(
      expect.arrayContaining(['Atendimento', 'Vendas e caixa', 'Equipa', 'Configuração']),
    );
    expect(toggles).not.toContain('Comunicações');
  });

  it('esconde grupos sem filhos visíveis e mostra ligação simples quando só resta um filho', async () => {
    TestBed.inject(Session).user.set({
      ...baseUser,
      capabilities: [...baseUser.capabilities!, 'Patients.Manage'],
      activeModules: ['Core', 'SmartScheduling'],
    });

    const harness = await RouterTestingHarness.create('/hoje');
    const html = harness.routeNativeElement as HTMLElement;

    expect(html.querySelector('a[href="/modulos"]')).not.toBeNull();
    expect(html.querySelector('.nav-group-toggle')?.textContent).toContain('Atendimento');
    const toggles = Array.from(html.querySelectorAll('.nav-group-toggle')).map((button) =>
      button.textContent?.replace(/\s+/g, ' ').trim(),
    );
    expect(toggles).not.toContain('Vendas e caixa');
    expect(toggles).not.toContain('Equipa');
    expect(toggles).not.toContain('Configuração');

    expect(html.querySelector('a[href="/vendas"]')).toBeNull();
    expect(html.querySelector('a[href="/caixa"]')).toBeNull();
    expect(html.querySelector('a[href="/equipamentos"]')).toBeNull();
    expect(html.querySelector('a[href="/funcionarios"]')).toBeNull();
  });

  it('expande automaticamente o grupo da rota ativa e guarda o estado', async () => {
    localStorage.setItem(STORAGE_KEY, JSON.stringify({ atendimento: false }));
    TestBed.inject(Session).user.set({
      ...baseUser,
      capabilities: [...baseUser.capabilities!, 'Patients.Manage'],
      activeModules: ['Core', 'SmartScheduling'],
    });

    const harness = await RouterTestingHarness.create('/agenda-inteligente');
    const html = harness.routeNativeElement as HTMLElement;
    const atendimento = Array.from(html.querySelectorAll<HTMLElement>('.nav-group')).find((group) =>
      group.querySelector('.nav-group-toggle')?.textContent?.includes('Atendimento'),
    );
    const toggle = atendimento?.querySelector<HTMLButtonElement>('.nav-group-toggle');
    const panel = atendimento?.querySelector<HTMLElement>('.nav-group-items');

    expect(toggle?.getAttribute('aria-expanded')).toBe('true');
    expect(panel?.hidden).toBe(false);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}').atendimento).toBe(true);
  });

  it('abre outro grupo enquanto a rota atual pertence a um grupo diferente', async () => {
    TestBed.inject(Session).user.set({
      ...baseUser,
      roles: ['Admin', 'Reception'],
      organizationRole: 'Leader',
      capabilities: ['Agenda.ReadTeam', 'Finance.Read', 'Team.Manage'],
    });

    // /artigos stays inside the collapsible "Vendas e caixa" group; POS and Caixa are top-level.
    const harness = await RouterTestingHarness.create('/artigos');
    const html = harness.routeNativeElement as HTMLElement;
    const findToggle = (label: string) =>
      Array.from(html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle')).find((button) =>
        button.textContent?.includes(label),
      )!;
    const sales = findToggle('Vendas e caixa');
    const team = findToggle('Equipa');

    expect(sales.getAttribute('aria-expanded')).toBe('true');
    team.focus();
    expect(document.activeElement).toBe(team);
    team.click();
    harness.detectChanges();

    expect(sales.getAttribute('aria-expanded')).toBe('false');
    expect(team.getAttribute('aria-expanded')).toBe('true');
    expect(
      html.querySelector('a[href="/funcionarios"]')?.closest('.nav-group-items'),
    ).toMatchObject({
      hidden: false,
    });
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}')).toEqual({ equipa: true });

    await harness.navigateByUrl('/modulos');

    expect(findToggle('Configuração').getAttribute('aria-expanded')).toBe('true');
    expect(team.getAttribute('aria-expanded')).toBe('false');
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}')).toEqual({ configuracao: true });
  });

  it('alterna o grupo por interação e por teclado e persiste o estado', async () => {
    TestBed.inject(Session).user.set({
      ...baseUser,
      capabilities: [...baseUser.capabilities!, 'Patients.Manage'],
      activeModules: ['Core', 'SmartScheduling'],
    });

    const harness = await RouterTestingHarness.create('/hoje');
    const html = harness.routeNativeElement as HTMLElement;
    const group = Array.from(html.querySelectorAll<HTMLElement>('.nav-group')).find((item) =>
      item.querySelector('.nav-group-toggle')?.textContent?.includes('Atendimento'),
    );
    const toggle = group!.querySelector<HTMLButtonElement>('.nav-group-toggle')!;
    const panel = group!.querySelector<HTMLElement>('.nav-group-items')!;

    expect(toggle.type).toBe('button');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(panel.hidden).toBe(true);

    toggle.focus();
    expect(document.activeElement).toBe(toggle);

    toggle.click();
    harness.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(panel.hidden).toBe(false);
    expect(toggle.getAttribute('aria-controls')).toBe(panel.id);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}').atendimento).toBe(true);

    toggle.click();
    harness.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(panel.hidden).toBe(true);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}').atendimento).toBe(false);
  });

  it('mantém um só grupo aberto para a navegação não ultrapassar a janela', async () => {
    TestBed.inject(Session).user.set({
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
    });

    const harness = await RouterTestingHarness.create('/hoje');
    const html = harness.routeNativeElement as HTMLElement;
    const toggles = Array.from(html.querySelectorAll<HTMLButtonElement>('.nav-group-toggle'));
    expect(toggles.length).toBeGreaterThan(1);

    toggles[0].click();
    toggles[1].click();
    harness.detectChanges();

    expect(toggles.filter((button) => button.getAttribute('aria-expanded') === 'true').length).toBe(
      1,
    );
    expect(toggles[0].getAttribute('aria-expanded')).toBe('false');
    expect(toggles[1].getAttribute('aria-expanded')).toBe('true');
    const stored = JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}') as Record<string, boolean>;
    expect(Object.values(stored).filter(Boolean).length).toBe(1);
  });
});
