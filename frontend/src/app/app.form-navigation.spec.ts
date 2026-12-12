import { HttpBackend, HttpRequest, HttpResponse, provideHttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Route, Router, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of } from 'rxjs';
import { routes } from './app.routes';
import { Session } from './core/auth';
import { today, toInstant } from './core/clinic-time';
import { User } from './core/models';

@Component({ template: 'Destino', changeDetection: ChangeDetectionStrategy.OnPush })
class Destination {}

const staff: User = {
  id: 'staff',
  name: 'Pessoa de teste',
  roles: ['Admin'],
  clinicId: 'clinic',
  clinicName: 'Gabinete de teste',
  organizationId: 'org',
  organizationRole: 'Leader',
  timeZone: 'Europe/Lisbon',
  capabilities: [
    'Appointments.Manage',
    'Patients.Manage',
    'Communications.Manage',
    'Team.Manage',
    'Finance.Read',
    'Finance.Manage',
  ],
  activeModules: ['Core', 'Communications'],
};
const timeZone = 'Europe/Lisbon';
const date = today(timeZone);
const patient = { id: 'p1', name: 'Cliente de teste', active: true };
const page = { items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 1 };
const start = new Date(Date.now() + 2 * 86_400_000).toISOString();
const appointment = {
  id: 'a1',
  patientId: patient.id,
  patientName: patient.name,
  serviceId: 'svc',
  serviceName: 'Avaliação',
  practitionerId: 'staff',
  practitionerName: 'Pessoa de teste',
  startsAt: start,
  endsAt: new Date(Date.parse(start) + 1_800_000).toISOString(),
  status: 'Confirmed',
  attendance: 'Expected',
  version: 1,
};
const publicSlot = {
  ...appointment,
  startsAt: toInstant(date + 'T09:00', timeZone),
  endsAt: toInstant(date + 'T09:30', timeZone),
};
const svc = { id: 'svc', name: 'Avaliação', active: true, durationMinutes: 30 };
const member = {
  id: 'member',
  name: 'Funcionário de teste',
  active: true,
  assignments: [],
  version: 1,
  transferBufferMinutes: 0,
};
const publicBooking = {
  clinicName: staff.clinicName,
  timeZone,
  minNoticeHours: 0,
  maxDaysAhead: 30,
  services: [svc],
  practitioners: [{ id: 'staff', name: staff.name }],
};
const portal = '/api/patient-portal/session/gabinete';
const apiResponses: Record<string, object | null> = {
  '/api/today': {
    date,
    timeZone,
    now: new Date().toISOString(),
    attention: [],
    agenda: {
      total: 1,
      pendingConfirmation: 0,
      confirmed: 1,
      completed: 0,
      remaining: 1,
      appointments: [appointment],
    },
  },
  '/api/appointments/a1': { appointment, xd: { status: 'Disabled', customer: null } },
  '/api/appointments/a1/pre-intake': null,
  '/api/services': [svc],
  '/api/practitioners': [{ id: 'staff', name: staff.name, active: true }],
  '/api/patients/search': page,
  '/api/patients': patient,
  '/api/patients/p1': patient,
  '/api/patients/p2': { ...patient, id: 'p2', name: 'Outro cliente' },
  '/api/patients/p1/appointments': page,
  '/api/patients/p2/appointments': page,
  '/api/equipment/board': {
    date,
    timeZone,
    nowUtc: new Date().toISOString(),
    items: [
      {
        id: 'machine',
        name: 'Máquina de teste',
        active: true,
        status: 'Free',
        sessions: [],
        nextFreeStartsAtUtc: start,
        nextFreeServiceId: 'svc',
        nextFreeServiceName: svc.name,
        nextFreeDurationMinutes: 30,
        nextFreePractitionerId: 'staff',
      },
    ],
  },
  '/api/equipment/utilization': { fromDate: date, toDate: date, items: [] },
  '/api/cash-register/opening': { date, opened: false, suggestedAmount: 10 },
  '/api/cash-register/summary': { date, movements: [], totals: {} },
  '/api/workspace': { id: 'clinic', name: staff.clinicName, timeZone, ticketWidthMm: 80 },
  '/api/services/page': page,
  '/api/practitioners/page': page,
  '/api/organization/establishments': [
    { id: 'clinic', name: staff.clinicName, timeZone, active: true },
  ],
  '/api/team/members/self': member,
  '/api/team/members': { ...page, items: [member], totalCount: 1 },
  '/api/sales': [
    { id: 's1', reference: 'TESTE', method: 'Cash', total: 5, lines: [], createdAt: start },
  ],
  '/api/communications/health': { recentFailures: [] },
  '/api/communications/settings': { version: 1 },
  '/api/smart-scheduling/waitlist': page,
  '/api/signing/session': {
    status: 'Pending',
    csrfToken: 'test',
    title: 'Consentimento',
    renderedText: 'Texto de teste',
    renderedSha256: 'hash',
    options: [{ key: 'promotionalSms', label: 'SMS promocional' }],
    expiresAtUtc: start,
  },
  '/api/public/booking/gabinete': publicBooking,
  '/api/public/booking/gabinete/home': { clinicName: staff.clinicName },
  '/api/public/booking/gabinete/slots': [publicSlot],
  [portal]: { token: 'test' },
  '/api/public/patient-portal/gabinete/equipment': { items: [], generatedAt: start },
  [portal + '/requests']: {
    timeZone,
    hasMore: false,
    preIntakeEnabled: true,
    items: [{ ...appointment, status: 'Accepted', preIntakeStatus: 'None' }],
  },
  [portal + '/requests/a1/pre-intake']: null,
};
const mockedApi = {
  handle(request: HttpRequest<unknown>) {
    const path = request.url.split('?')[0];
    return of(new HttpResponse({ body: path in apiResponses ? apiResponses[path] : [] }));
  },
};

const shellRoutes = routes.find(({ children }) => children?.length)?.children ?? [];

function formRoute(path: string): Route {
  const route = [...routes, ...shellRoutes].find((candidate) => candidate.path === path);
  expect(route?.loadComponent).toBeDefined();
  return { ...route, canActivate: undefined };
}

function configureNavigation(formRoutes: Route[]) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      { provide: HttpBackend, useValue: mockedApi },
      provideRouter(
        [...formRoutes, { path: 'destino', component: Destination }],
        withComponentInputBinding(),
      ),
    ],
  });
}

function click(harness: RouterTestingHarness, text: string) {
  const buttons = Array.from(harness.routeNativeElement!.querySelectorAll('button')).filter(
    (candidate) => !candidate.closest('[hidden]'),
  );
  const button =
    buttons.find((candidate) => candidate.textContent?.trim() === text) ??
    buttons.find((candidate) => candidate.textContent?.trim().includes(text));
  expect(
    button,
    text + ' em ' + harness.routeNativeElement?.textContent?.trim().slice(0, 1000),
  ).toBeDefined();
  button!.click();
  harness.detectChanges();
}

interface DraftScenario {
  url: string;
  route?: string;
  open?: string[];
  field: string;
  value?: string;
  closeAfterEdit?: string;
  leaveLabel?: string;
  anonymous?: boolean;
  destination?: string;
}

const drafts: DraftScenario[] = [
  { url: '/conta', field: '[formcontrolname="currentPassword"]' },
  { url: '/funcionarios', open: [member.name], field: '[formcontrolname="name"]' },
  { url: '/gabinetes', open: ['Novo gabinete'], field: '[formcontrolname="name"]' },
  {
    url: '/equipa',
    open: ['Novo funcionário'],
    field: '#create-employee-body [formcontrolname="name"]',
  },
  {
    url: '/pacientes',
    open: ['Novo cliente'],
    field: 'gf-patient-editor [formcontrolname="name"]',
  },
  {
    url: '/pacientes/p1',
    route: 'pacientes/:id',
    open: ['Mais ações', 'Editar cliente'],
    field: 'gf-patient-editor [formcontrolname="name"]',
    destination: '/pacientes/p2',
  },
  { url: '/configuracao?tab=gabinete', field: '#settings-panel-gabinete [formcontrolname="name"]' },
  { url: '/comunicacoes', open: ['Modelos', 'Novo modelo'], field: '[formcontrolname="name"]' },
  { url: '/equipamentos', open: ['Nova máquina'], field: '[formcontrolname="name"]' },
  { url: '/artigos', open: ['Novo artigo'], field: 'dialog [formcontrolname="name"]' },
  { url: '/caixa', open: ['Abrir caixa'], field: 'dialog input[type="number"]', value: '12' },
  {
    url: '/agenda-inteligente',
    open: ['Adicionar à lista de espera'],
    field: '#waitlist-earliest',
    value: '2099-01-02T09:00',
  },
  {
    url: '/agenda-inteligente?form=recolhido',
    route: 'agenda-inteligente',
    open: ['Adicionar à lista de espera'],
    field: '#waitlist-earliest',
    value: '2099-01-02T09:00',
    closeAfterEdit: 'Fechar formulário',
  },
  { url: '/vendas/historico', open: ['Anular'], field: 'input[name="reason"]' },
  {
    url: '/hoje',
    open: [patient.name, 'Reagendar'],
    field: 'dialog [formcontrolname="durationMinutes"]',
    value: '45',
    leaveLabel: 'Descartar e fechar',
  },
  {
    url: '/maquinas-hoje',
    open: ['Máquina de teste', 'Marcar agora'],
    field: 'gf-booking-editor textarea',
    leaveLabel: 'Descartar marcação',
  },
  { url: '/assinar', field: 'input[autocomplete="name"]', anonymous: true },
  {
    url: '/marcar/gabinete',
    route: 'marcar/:slug',
    open: ['Avaliação', '09:00', 'Continuar'],
    field: '[formcontrolname="name"]',
    anonymous: true,
  },
  {
    url: '/marcar/gabinete/conta',
    route: 'marcar/:slug/conta',
    open: ['Preencher pré-ficha'],
    field: 'section[aria-labelledby="pre-intake-title"] textarea',
    anonymous: true,
  },
];

describe('Navegação nas páginas com formulários', () => {
  beforeEach(() => {
    sessionStorage.clear();
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
    const modal = {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.open = true;
      },
    };
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', modal);
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      ...modal,
      value(this: HTMLDialogElement) {
        this.open = false;
      },
    });
  });
  const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
  const close = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');
  afterEach(() => {
    vi.restoreAllMocks();
    if (showModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', showModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    if (close) Object.defineProperty(HTMLDialogElement.prototype, 'close', close);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  });

  it.each(drafts)('protege o formulário de $url na saída da rota', async (draft) => {
    const path = draft.route ?? draft.url.slice(1).split('?')[0];
    configureNavigation([formRoute(path)]);
    if (!draft.anonymous) TestBed.inject(Session).user.set(staff);
    const router = TestBed.inject(Router);
    const harness = await RouterTestingHarness.create(draft.url);

    async function openForm() {
      for (const label of draft.open ?? []) {
        await harness.fixture.whenStable();
        harness.detectChanges();
        click(harness, label);
      }
      await harness.fixture.whenStable();
      harness.detectChanges();
      const input = harness.routeNativeElement!.querySelector<
        HTMLInputElement | HTMLTextAreaElement
      >(draft.field);
      expect(
        input,
        draft.field + ' em ' + harness.routeNativeElement?.textContent?.trim().slice(0, 1000),
      ).not.toBeNull();
      return input!;
    }

    await openForm();
    expect(await router.navigateByUrl('/destino')).toBe(true);
    sessionStorage.clear();
    await harness.navigateByUrl(draft.url);
    const input = await openForm();
    input.value = draft.value ?? 'Alteração de teste';
    input.dispatchEvent(new Event('input'));
    harness.detectChanges();
    // A collapsed form keeps its values, so the draft still needs confirmation.
    if (draft.closeAfterEdit) click(harness, draft.closeAfterEdit);

    const destination = draft.destination ?? '/destino';
    const denied = router.navigateByUrl(destination);
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(harness.routeNativeElement?.textContent).toContain('Continuar a editar');
    });
    click(harness, 'Continuar a editar');
    expect(await denied).toBe(false);
    expect(router.url).toBe(draft.url);
    expect(input.value).toBe(draft.value ?? 'Alteração de teste');

    const allowed = router.navigateByUrl(destination);
    const leaveLabel = draft.leaveLabel ?? 'Sair sem guardar';
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(harness.routeNativeElement?.textContent).toContain(leaveLabel);
    });
    click(harness, leaveLabel);
    expect(await allowed).toBe(true);
    expect(router.url).toBe(destination);
    if (draft.destination) {
      harness.detectChanges();
      await harness.fixture.whenStable();
      expect(harness.routeNativeElement?.querySelector(draft.field)).toBeNull();
    }
  });

  it('abre a ficha depois de guardar um novo cliente sem pedir confirma??o', async () => {
    configureNavigation([formRoute('pacientes'), formRoute('pacientes/:id')]);
    TestBed.inject(Session).user.set(staff);
    const router = TestBed.inject(Router);
    const harness = await RouterTestingHarness.create('/pacientes');
    click(harness, 'Novo cliente');
    const form = harness.routeNativeElement!.querySelector('gf-patient-editor form')!;
    const name = form.querySelector<HTMLInputElement>('[formcontrolname="name"]')!;
    name.value = patient.name;
    name.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    await vi.waitFor(() => {
      harness.detectChanges();
      expect(router.url).toBe('/pacientes/p1');
      expect(harness.routeNativeElement?.querySelector('h1')?.textContent).toContain(patient.name);
    });
    expect(harness.routeNativeElement?.textContent).not.toContain('Sair sem guardar');
  });
});
