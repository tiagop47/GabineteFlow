import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { By } from '@angular/platform-browser';
import { of } from 'rxjs';
import { routes } from '../app.routes';
import { Auth, Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { Appointment, TodayView, User } from '../core/models';
import { AppointmentDetail } from '../features/agenda/appointment-detail';
import { Dialog } from '../shared/dialog';
import { today } from '../core/clinic-time';
import { Shell } from './shell';
import { AvailabilityApi } from '../features/availability/availability-api';
import { SmartSchedulingApi } from '../features/smart-scheduling/smart-scheduling-api';

const employee: User = {
  id: 'employee',
  name: 'Ana',
  roles: ['Practitioner'],
  clinicId: 'clinic-a',
  clinicName: 'Gabinete A',
  timeZone: 'Europe/Lisbon',
  organizationId: 'org-a',
  organizationRole: 'Member',
  practitionerId: 'own',
  capabilities: ['Agenda.ReadOwn', 'Availability.ReadOwn', 'Slots.Search'],
};

const emptyDay: TodayView = {
  date: '2026-11-07',
  timeZone: 'Europe/Lisbon',
  now: '2026-11-07T10:00:00Z',
  agenda: {
    total: 0,
    pendingConfirmation: 0,
    confirmed: 0,
    completed: 0,
    remaining: 0,
    appointments: [],
  },
  attention: [],
};

describe('Área restrita do funcionário', () => {
  const api = {
    appointments: vi.fn(() => of<Appointment[]>([])),
    today: vi.fn(() => of(emptyDay)),
    practitioners: vi.fn(() => of([])),
    services: vi.fn(() => of([])),
    appointment: vi.fn(),
    transition: vi.fn(),
    reschedule: vi.fn(),
    addCashMovement: vi.fn(),
  };
  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});
    api.appointments.mockReturnValue(of([]));
    api.today.mockReturnValue(of(emptyDay));
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Auth, useValue: { restore: async () => true } },
        { provide: ClinicApi, useValue: api },
        {
          provide: AvailabilityApi,
          useValue: {
            get: () =>
              of({
                practitionerId: 'own',
                timeZone: 'Europe/Lisbon',
                windows: [],
                closedDates: [],
                enforced: false,
                version: 0,
              }),
          },
        },
      ],
    });
    TestBed.inject(Session).user.set(employee);
  });
  afterEach(() => vi.restoreAllMocks());

  it.each([
    [true, true, '/agenda-inteligente'],
    [true, false, '/modulos?module=SmartScheduling'],
    [false, true, '/meu-gabinete'],
    [false, false, '/meu-gabinete'],
  ])(
    'Agenda Inteligente com capacidade %s e licença %s abre %s',
    async (permitted, licensed, destination) => {
      const session = TestBed.inject(Session);
      session.user.set({
        ...employee,
        roles: permitted ? ['Reception'] : employee.roles,
        capabilities: [...employee.capabilities!, ...(permitted ? ['Patients.Manage'] : [])],
        activeModules: licensed ? ['Core', 'SmartScheduling'] : ['Core'],
      });
      const smart = TestBed.inject(SmartSchedulingApi);
      const list = vi
        .spyOn(smart, 'list')
        .mockReturnValue(of({ items: [], page: 1, pageSize: 30, totalPages: 1, totalCount: 0 }));
      vi.spyOn(smart, 'vacancies').mockReturnValue(of([]));
      const harness = await RouterTestingHarness.create('/agenda-inteligente');
      const html = harness.routeNativeElement!;
      expect(TestBed.inject(Router).url).toBe(destination);
      expect(Boolean(html.querySelector('nav a[href="/agenda-inteligente"]'))).toBe(
        permitted && licensed,
      );
      if (permitted && licensed) {
        expect(html.querySelector('h1')?.textContent?.trim()).toBe('Agenda Inteligente');
        expect(document.title).toBe('Agenda Inteligente · GabineteFlow');
        expect(list).toHaveBeenCalledOnce();
      } else {
        expect(list).not.toHaveBeenCalled();
      }
      const http = TestBed.inject(HttpTestingController);
      if (permitted && !licensed) http.expectOne('/api/modules').flush([]);
      http.verify();
    },
  );

  it('mostra navegação pessoal e não apresenta gestão, finanças ou campanhas', async () => {
    const harness = await RouterTestingHarness.create('/agenda');
    const html = harness.routeNativeElement!;
    expect(html.querySelector('.topbar .user-role')?.textContent).toBe('Funcionário');
    const links = Array.from(html.querySelectorAll('nav a')).map((a) => a.getAttribute('href'));
    expect(links).toContain('/hoje');
    expect(links).toContain('/agenda');
    expect(links).toContain('/meu-gabinete');
    expect(links).not.toContain('/minhas-comunicacoes');
    for (const path of [
      '/equipa',
      '/funcionarios',
      '/gabinetes',
      '/horarios',
      '/pacientes',
      '/caixa',
      '/relatorios',
      '/configuracao',
      '/comunicacoes',
    ])
      expect(links).not.toContain(path);
    expect(html.querySelector('.slot-button')).toBeNull();
    expect(html.querySelector('select')).toBeNull();
    expect(html.textContent).not.toContain('Nova marcação');
    expect(api.practitioners).not.toHaveBeenCalled();
  });

  it.each(['/hoje', '/', '/pagina-inexistente'])(
    'abre o dia de hoje ao aceder a %s',
    async (path) => {
      const harness = await RouterTestingHarness.create(path);
      expect(TestBed.inject(Router).url).toBe('/hoje');
      const html = harness.routeNativeElement!;
      expect(html.querySelector('h1')?.textContent?.trim()).toBe('Hoje');
      expect(html.querySelectorAll('.sidebar nav a[href="/hoje"]')).toHaveLength(1);
    },
  );

  it('mantém autenticação obrigatória no acesso a /hoje', async () => {
    vi.spyOn(TestBed.inject(Auth), 'restore').mockResolvedValue(false);
    await RouterTestingHarness.create('/hoje');
    expect(TestBed.inject(Router).url).toContain('/entrar');
    expect(api.appointments).not.toHaveBeenCalled();
  });

  it('o botão Hoje regressa à data atual do gabinete após navegar para outro dia', async () => {
    const harness = await RouterTestingHarness.create('/agenda');
    const html = harness.routeNativeElement!;
    const dateInput = html.querySelector<HTMLInputElement>('input[type="date"]')!;
    dateInput.value = '2030-02-15';
    dateInput.dispatchEvent(new Event('change'));
    await harness.fixture.whenStable();
    harness.detectChanges();
    expect(dateInput.value).toBe('2030-02-15');
    Array.from(html.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Hoje')!
      .click();
    await harness.fixture.whenStable();
    harness.detectChanges();
    expect(dateInput.value).toBe(today(employee.timeZone));
  });

  it.each([true, false])(
    'troca de gabinete recarrega a página e revalida acesso à agenda: %s',
    async (allowed) => {
      const session = TestBed.inject(Session);
      Object.assign(TestBed.inject(Auth), {
        selectEstablishment: async () =>
          session.user.set({
            ...employee,
            clinicId: 'clinic-b',
            clinicName: 'Gabinete B',
            capabilities: allowed ? employee.capabilities : [],
          }),
      });
      const harness = await RouterTestingHarness.create('/agenda');
      const callsBeforeSwitch = api.appointments.mock.calls.length;
      const shell = harness.routeDebugElement!.componentInstance as Shell;
      await shell.switchEstablishment('clinic-b');
      await harness.fixture.whenStable();
      harness.detectChanges();
      expect(harness.routeNativeElement!.textContent).toContain('Gabinete B');
      expect(TestBed.inject(Router).url).toBe(allowed ? '/agenda' : '/meu-gabinete');
      if (allowed) expect(api.appointments.mock.calls.length).toBeGreaterThan(callsBeforeSwitch);
      else expect(harness.routeNativeElement!.querySelector('gf-agenda')).toBeNull();
    },
  );

  it.each([
    '/pacientes',
    '/pacientes/other',
    '/caixa',
    '/relatorios',
    '/equipa',
    '/funcionarios',
    '/gabinetes',
    '/horarios',
    '/configuracao',
    '/comunicacoes',
  ])('recusa acesso direto a %s', async (path) => {
    const harness = await RouterTestingHarness.create(path);
    expect(harness.routeNativeElement!.textContent).toContain('O meu gabinete');
    expect(harness.routeNativeElement!.querySelector('gf-personal')).not.toBeNull();
    expect(api.appointments).not.toHaveBeenCalled();
  });

  it('sem perfil associado explica a ação necessária e não consulta agendas', async () => {
    TestBed.inject(Session).user.set({
      ...employee,
      practitionerId: null,
      staffProfileRequired: true,
      capabilities: [],
    });
    const harness = await RouterTestingHarness.create('/agenda');
    expect(harness.routeNativeElement!.textContent).toContain('Peça ao líder');
    expect(api.appointments).not.toHaveBeenCalled();
    expect(api.practitioners).not.toHaveBeenCalled();
  });

  it('não concede privilégios ausentes de uma lista explícita do servidor', () => {
    const session = TestBed.inject(Session);
    session.user.set({ ...employee, roles: ['Admin'], capabilities: [] });
    expect(session.can('Finance.Read')).toBe(false);
    expect(session.can('Patients.Manage')).toBe(false);
  });

  it('apresenta apenas as próprias marcações e detalhes sem pagamentos ou ações de gestão', async () => {
    const own: Appointment = {
      id: 'own-appointment',
      patientId: 'patient',
      patientName: 'Cliente próprio',
      serviceId: 'service',
      serviceName: 'Marcação',
      practitionerId: 'own',
      practitionerName: 'Ana',
      startsAt: new Date().toISOString(),
      endsAt: new Date(Date.now() + 3600000).toISOString(),
      status: 'Scheduled',
      version: 1,
    };
    api.appointments.mockReturnValue(
      of([own, { ...own, id: 'other', patientName: 'Cliente alheio', practitionerId: 'other' }]),
    );
    api.appointment.mockReturnValue(
      of({ appointment: own, xd: { status: 'NotAvailable', customer: null } }),
    );
    const harness = await RouterTestingHarness.create('/agenda');
    expect(harness.routeNativeElement!.textContent).toContain('Cliente próprio');
    expect(harness.routeNativeElement!.textContent).not.toContain('Cliente alheio');
    (harness.routeNativeElement!.querySelector('.appointment') as HTMLButtonElement).click();
    harness.fixture.detectChanges();
    await harness.fixture.whenStable();
    harness.fixture.detectChanges();
    const detail = harness.fixture.debugElement.query(By.directive(AppointmentDetail));
    expect(detail).not.toBeNull();
    expect(detail.nativeElement.querySelector('.action-grid')).toBeNull();
    expect(detail.nativeElement.querySelector('a')).toBeNull();
    expect(detail.nativeElement.textContent).not.toContain('Valor previsto');
    const component = detail.componentInstance as AppointmentDetail;
    await component.action('cancel');
    await component.reschedule();
    component.startPayment();
    await component.submitPayment();
    expect(api.transition).not.toHaveBeenCalled();
    expect(api.reschedule).not.toHaveBeenCalled();
    expect(api.addCashMovement).not.toHaveBeenCalled();
  });

  it('mantém os caminhos de gestão disponíveis para o líder autorizado', async () => {
    TestBed.inject(Session).user.set({
      ...employee,
      roles: ['Admin'],
      organizationRole: 'Leader',
      capabilities: [
        'Agenda.ReadTeam',
        'Patients.Manage',
        'Finance.Read',
        'Communications.Manage',
        'Team.Manage',
        'Availability.Manage',
      ],
    });
    const harness = await RouterTestingHarness.create('/meu-gabinete');
    expect(harness.routeNativeElement!.querySelector('.topbar .user-role')?.textContent).toBe(
      'Líder da organização',
    );
    const links = Array.from(harness.routeNativeElement!.querySelectorAll('nav a')).map((a) =>
      a.getAttribute('href'),
    );
    for (const path of [
      '/funcionarios',
      '/gabinetes',
      '/horarios',
      '/pacientes',
      '/caixa',
      '/relatorios',
      '/configuracao',
      '/comunicacoes',
    ])
      expect(links).toContain(path);
  });

  it('avisos pessoais não carregam campanhas ou registos de outros clientes', async () => {
    const harness = await RouterTestingHarness.create('/minhas-comunicacoes');
    expect(harness.routeNativeElement!.textContent).toContain(
      'Avisos internos ainda indisponíveis',
    );
    expect(harness.routeNativeElement!.querySelector('gf-communications')).toBeNull();
    expect(api.appointments).not.toHaveBeenCalled();
  });
});
