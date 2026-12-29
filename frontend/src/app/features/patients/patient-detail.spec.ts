import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import {
  ClinicalRecord,
  PagedResult,
  Patient,
  PatientAppointmentHistoryItem,
  Sale,
  User,
} from '../../core/models';
import { Pagination } from '../../shared/pagination';
import { ToastService } from '../../shared/ui/toast';
import { PatientDetail } from './patient-detail';

function userWith(roles: string[]): User {
  return {
    id: 'user-1',
    name: 'Utilizador de teste',
    roles,
    clinicId: 'clinic-1',
    clinicName: 'Gabinete Central',
    timeZone: 'Europe/Lisbon',
  };
}

function setup(
  roles: string[],
  patientRead?: () => Observable<Patient>,
  access?: { capabilities?: string[]; modules?: string[] },
) {
  const clinicalTimeline = vi.fn(() => of<ClinicalRecord[]>([]));
  const session = {
    user: signal<User | null>(userWith(roles)),
    contextEpoch: signal(0),
    onContextCleared: () => () => undefined,
    can: (capability: string) =>
      access?.capabilities ? access.capabilities.includes(capability) : true,
    hasModule: (moduleCode: string) =>
      access?.modules ? access.modules.includes(moduleCode) : true,
    isAdmin: () => roles.includes('Admin'),
    timeZone: () => 'Europe/Lisbon',
  };
  TestBed.configureTestingModule({
    imports: [PatientDetail],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Session, useValue: session },
      {
        provide: ClinicApi,
        useValue: {
          patient:
            patientRead ??
            (() =>
              of({
                id: 'patient',
                name: 'Ana',
                active: true,
                phone: null,
                email: null,
                taxNumber: null,
              })),

          patientAppointmentHistory: (_id: string, page: number) =>
            of({ items: [], page, pageSize: 20, totalCount: 0, totalPages: 1 }),
          clinicalTimeline,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(PatientDetail);
  fixture.componentRef.setInput('id', 'patient');
  fixture.detectChanges();
  return { fixture, clinicalTimeline, session };
}

async function settle(fixture: ReturnType<typeof setup>['fixture']): Promise<void> {
  await fixture.whenStable();
  fixture.detectChanges();
}

function openMoreActions(element: HTMLElement, detectChanges: () => void): void {
  const trigger = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find((button) =>
    button.textContent?.includes('Mais ações'),
  );
  expect(trigger).toBeDefined();
  trigger!.click();
  detectChanges();
}

describe('Ficha do paciente', () => {
  it('fecha Mais ações com Escape e devolve o foco ao botão que abriu a lista', async () => {
    const { fixture } = setup(['Admin']);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;

    openMoreActions(root, () => fixture.detectChanges());
    const trigger = root.querySelector<HTMLButtonElement>('[data-more-actions] button')!;
    const actions = root.querySelector('#' + trigger.getAttribute('aria-controls'))!;
    const edit = Array.from(actions.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Editar cliente'),
    )!;
    expect(trigger.getAttribute('aria-expanded')).toBe('true');
    expect(trigger.hasAttribute('aria-haspopup')).toBe(false);
    expect(actions.querySelector('[role="menuitem"]')).toBeNull();
    expect(document.activeElement).toBe(actions.querySelector('button:enabled'));

    edit.focus();
    expect(document.activeElement).toBe(edit);
    edit.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();

    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(trigger);
  });

  it('fecha Mais ações ao sair da lista sem tirar o foco ao destino', async () => {
    const { fixture } = setup(['Admin']);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;

    openMoreActions(root, () => fixture.detectChanges());
    const trigger = root.querySelector<HTMLButtonElement>('[data-more-actions] button')!;
    const tab = root.querySelector<HTMLButtonElement>('[role="tab"]')!;
    tab.focus();
    fixture.detectChanges();

    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(tab);
  });

  it('foca Comunicações quando é a única ação disponível na lista', async () => {
    const { fixture } = setup(
      ['Admin'],
      () =>
        of({
          id: 'patient',
          name: 'Cliente anonimizado',
          email: null,
          phone: null,
          taxNumber: null,
          active: false,
          isAnonymized: true,
        }),
      { capabilities: ['Communications.Manage'], modules: ['Communications'] },
    );
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;

    openMoreActions(root, () => fixture.detectChanges());
    const link = root.querySelector('#patient-more-actions a[href^="/comunicacoes"]');
    expect(link).not.toBeNull();
    expect(document.activeElement).toBe(link);
  });

  it('CX-119 offers the customer list when the record is unavailable with 404', async () => {
    const read = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    const { fixture } = setup(['Reception'], read);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('a[href="/pacientes"]')?.textContent).toContain(
      'Voltar aos clientes',
    );
    expect(root.textContent).not.toContain('Tentar novamente');
    expect(read).toHaveBeenCalledOnce();
  });

  it('repete a leitura da ficha, anuncia a carga e retira o alerta após recuperar', async () => {
    const recovered = new Subject<Patient>();
    const read = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(recovered);
    const { fixture } = setup(['Reception'], read);
    await settle(fixture);
    const html = fixture.nativeElement as HTMLElement;
    const retry = Array.from(html.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    fixture.detectChanges();
    expect(retry.disabled).toBe(true);
    expect(html.querySelector('[role="status"]')?.textContent).toContain('A carregar a ficha');

    recovered.next({ id: 'patient', name: 'Ficha recuperada', active: true } as Patient);
    await settle(fixture);
    expect(read).toHaveBeenCalledTimes(2);
    expect(html.querySelector('h1')?.textContent).toContain('Ficha recuperada');
    expect(html.textContent).not.toContain('Tentar novamente');
  });

  it('não pede nem mostra dados clínicos à receção', async () => {
    const { fixture, clinicalTimeline } = setup(['Reception']);
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).not.toHaveBeenCalled();
    expect(text).not.toContain('Registo clínico e evolução');
    expect(text).toContain('Marcações do cliente');
    fixture.destroy();
  });

  it('abre o prontuário ao profissional com a timeline clínica', async () => {
    const { fixture, clinicalTimeline } = setup(['Practitioner']);
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).toHaveBeenCalledWith('patient');
    expect(text).toContain('Registo clínico e evolução');
    expect(text).toContain('Evolução e anamnese');
    expect(text).toContain('Registe a primeira consulta');
    fixture.destroy();
  });

  it('marca as secções como tabs com painéis associados, mudança de seleção e navegação', async () => {
    const { fixture } = setup(['Practitioner']);
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;

    const tablist = element.querySelector('[role="tablist"]')!;
    expect(tablist).not.toBeNull();
    const tabs = Array.from(element.querySelectorAll<HTMLButtonElement>('[role="tab"]'));
    expect(tabs.length).toBeGreaterThanOrEqual(2);
    const clinicalTab = tabs.find((tab) => tab.id === 'tab-clinical')!;
    const appointmentsTab = tabs.find((tab) => tab.id === 'tab-appointments')!;
    expect(clinicalTab.getAttribute('aria-selected')).toBe('true');
    expect(clinicalTab.getAttribute('aria-controls')).toBe('panel-clinical');
    expect(clinicalTab.getAttribute('tabindex')).toBe('0');
    expect(appointmentsTab.getAttribute('tabindex')).toBe('-1');
    const panel = element.querySelector('[role="tabpanel"]')!;
    expect(panel.id).toBe('panel-clinical');
    expect(panel.getAttribute('aria-labelledby')).toBe('tab-clinical');

    // Clicking the appointments tab updates selection and tabpanel linkage.
    appointmentsTab.click();
    fixture.detectChanges();
    expect(appointmentsTab.getAttribute('aria-selected')).toBe('true');
    expect(clinicalTab.getAttribute('aria-selected')).toBe('false');
    expect(element.querySelector('[role="tabpanel"]')?.id).toBe('panel-appointments');

    // Keyboard ArrowLeft moves back to clinical tab.
    appointmentsTab.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }),
    );
    fixture.detectChanges();
    expect(clinicalTab.getAttribute('aria-selected')).toBe('true');
    fixture.destroy();
  });

  it('mostra o link «Comunicações» apenas com capacidade Communications.Manage e módulo Communications', async () => {
    const withAccess = setup(['Admin'], undefined, {
      capabilities: ['Communications.Manage'],
      modules: ['Communications'],
    });
    await settle(withAccess.fixture);
    openMoreActions(withAccess.fixture.nativeElement, () => withAccess.fixture.detectChanges());
    const link = (withAccess.fixture.nativeElement as HTMLElement).querySelector<HTMLAnchorElement>(
      'a[href^="/comunicacoes"]',
    );
    expect(link?.textContent).toContain('Comunicações');
    expect(link?.getAttribute('href')).toBe('/comunicacoes?tab=logs');
    withAccess.fixture.destroy();

    TestBed.resetTestingModule();
    const withoutCap = setup(['Reception'], undefined, {
      capabilities: ['Patients.Manage'],
      modules: ['Communications'],
    });
    await settle(withoutCap.fixture);
    expect(
      (withoutCap.fixture.nativeElement as HTMLElement).querySelector('a[href^="/comunicacoes"]'),
    ).toBeNull();
    withoutCap.fixture.destroy();

    TestBed.resetTestingModule();
    const withoutModule = setup(['Admin'], undefined, {
      capabilities: ['Communications.Manage'],
      modules: ['Core'],
    });
    await settle(withoutModule.fixture);
    openMoreActions(withoutModule.fixture.nativeElement, () =>
      withoutModule.fixture.detectChanges(),
    );
    expect(
      (withoutModule.fixture.nativeElement as HTMLElement).querySelector(
        'a[href^="/comunicacoes"]',
      ),
    ).toBeNull();
    withoutModule.fixture.destroy();
  });

  it('coloca a ação principal «Marcar» antes das secundárias', async () => {
    const { fixture } = setup(['Reception']);
    await settle(fixture);
    const header = (fixture.nativeElement as HTMLElement).querySelector('gf-page-header')!;
    const first = header.querySelector('button, a')!;
    expect(first.textContent).toContain('Marcar');
    expect(first.className).toContain('brand-700');
    fixture.destroy();
  });

  it('mostra «Ligar» e «WhatsApp» no cabeçalho quando a ficha tem telemóvel', async () => {
    const { fixture } = setup(['Reception'], () =>
      of({
        id: 'patient',
        name: 'Ana',
        active: true,
        phone: '+351910000222',
        email: null,
        taxNumber: null,
      }),
    );
    await settle(fixture);
    const header = (fixture.nativeElement as HTMLElement).querySelector('gf-page-header')!;
    const call = header.querySelector<HTMLAnchorElement>('a[href="tel:+351910000222"]');
    expect(call?.textContent).toContain('Ligar');
    const whatsapp = header.querySelector<HTMLAnchorElement>('a[href^="https://wa.me/"]');
    expect(whatsapp?.textContent).toContain('WhatsApp');
    expect(whatsapp?.getAttribute('rel')).toContain('noopener');
    fixture.destroy();
  });

  it('oculta «Ligar» e «WhatsApp» quando a ficha não tem telemóvel', async () => {
    const { fixture } = setup(['Reception']);
    await settle(fixture);
    const header = (fixture.nativeElement as HTMLElement).querySelector('gf-page-header')!;
    expect(header.querySelector('a[href^="tel:"]')).toBeNull();
    expect(header.querySelector('a[href^="https://wa.me/"]')).toBeNull();
    fixture.destroy();
  });

  it('gives tel and mailto contact links at least 44x44 px touch targets and constrains email width', async () => {
    const { fixture } = setup(['Reception'], () =>
      of({
        id: 'patient',
        name: 'Ana',
        active: true,
        phone: '112',
        email: 'ana@exemplo.pt',
        taxNumber: null,
      }),
    );
    await settle(fixture);
    const list = (fixture.nativeElement as HTMLElement).querySelector('dl.contact-list')!;
    const phoneLink = list.querySelector<HTMLAnchorElement>('a[href="tel:112"]');
    const emailLink = list.querySelector<HTMLAnchorElement>('a[href="mailto:ana@exemplo.pt"]');

    for (const link of [phoneLink, emailLink]) {
      expect(link).not.toBeNull();
      expect(link!.classList.contains('min-h-11')).toBe(true);
      expect(link!.classList.contains('min-w-11')).toBe(true);
      expect(link!.classList.contains('inline-flex')).toBe(true);
      expect(link!.classList.contains('items-center')).toBe(true);
    }
    expect(emailLink!.classList.contains('max-w-full')).toBe(true);
    expect(emailLink!.classList.contains('wrap-anywhere')).toBe(true);
    fixture.destroy();
  });

  it('retira o prontuário quando a sessão perde o papel clínico', async () => {
    const { fixture, clinicalTimeline, session } = setup(['Practitioner']);
    await settle(fixture);
    expect(clinicalTimeline).toHaveBeenCalledTimes(1);

    session.user.set(userWith(['Reception']));
    fixture.detectChanges();
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).toHaveBeenCalledTimes(1);
    expect(text).not.toContain('Registo clínico e evolução');
    expect(text).toContain('Marcações do cliente');
    fixture.destroy();
  });
});

describe('Histórico do paciente', () => {
  it('permite chegar às consultas além das primeiras vinte', async () => {
    const history = vi.fn((_id: string, page: number) =>
      of({
        items: [],
        page,
        pageSize: 20,
        totalCount: 21,
        totalPages: 2,
      }),
    );
    TestBed.configureTestingModule({
      imports: [PatientDetail],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ClinicApi,
          useValue: {
            patient: () =>
              of({
                id: 'patient',
                name: 'Ana',
                active: true,
                phone: null,
                email: null,
                taxNumber: null,
              }),
            patientAppointmentHistory: history,
            clinicalTimeline: () => of([]),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(PatientDetail);
    fixture.componentRef.setInput('id', 'patient');
    fixture.detectChanges();
    await fixture.whenStable();
    const buttons = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
    buttons.find((button) => button.textContent?.includes('Marcações'))!.click();
    fixture.detectChanges();
    const pagination = fixture.debugElement.query(By.directive(Pagination))
      .componentInstance as Pagination;
    expect(pagination.totalCount()).toBe(21);
    pagination.pageChange.emit(2);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(history).toHaveBeenLastCalledWith('patient', 2, 20);
    fixture.destroy();
  });
});

describe('Estados do histórico de consultas', () => {
  function setupHistory(history: () => Observable<PagedResult<PatientAppointmentHistoryItem>>) {
    const load = vi.fn(history);
    TestBed.configureTestingModule({
      imports: [PatientDetail],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: Session,
          useValue: {
            user: signal<User | null>(userWith(['Reception'])),
            contextEpoch: signal(0),
            onContextCleared: () => () => undefined,
            can: () => false,
            isAdmin: () => false,
            timeZone: () => 'Europe/Lisbon',
          },
        },
        {
          provide: ClinicApi,
          useValue: {
            patient: () =>
              of({
                id: 'patient',
                name: 'Ana',
                active: true,
                phone: null,
                email: null,
                taxNumber: null,
              }),
            patientAppointmentHistory: load,
            clinicalTimeline: () => of([]),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(PatientDetail);
    fixture.componentRef.setInput('id', 'patient');
    fixture.detectChanges();
    return { fixture, load, element: fixture.nativeElement as HTMLElement };
  }

  it('mostra skeleton e estado anunciado enquanto carrega', () => {
    const { fixture, element } = setupHistory(() => NEVER);
    fixture.detectChanges();

    expect(element.textContent).toContain('A carregar marcações.');
    expect(
      element.querySelector('[data-testid="appointments-skeleton"]')?.getAttribute('aria-hidden'),
    ).toBe('true');
    fixture.destroy();
  });

  it('mostra o erro num alerta e volta a pedir ao tentar novamente', () => {
    const { fixture, element, load } = setupHistory(() =>
      throwError(() => new Error('Falha de rede')),
    );
    fixture.detectChanges();

    expect(element.querySelector('gf-alert [role="alert"]')).not.toBeNull();
    const calls = load.mock.calls.length;
    Array.from(element.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    fixture.detectChanges();
    expect(load.mock.calls.length).toBe(calls + 1);
    fixture.destroy();
  });

  it('mostra estado vazio quando não há consultas', () => {
    const { fixture, element } = setupHistory(() =>
      of({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 1 }),
    );
    fixture.detectChanges();

    expect(element.querySelector('gf-empty-state')?.textContent).toContain(
      'Ainda sem marcações registadas.',
    );
    fixture.destroy();
  });
});

describe('Compras do paciente: isolamento entre fichas (RGPD)', () => {
  it('cancela a leitura de compras do paciente A ao trocar para o paciente B e nunca mostra dados de A em B', async () => {
    const salesA = new Subject<Sale[]>();
    const salesB = new Subject<Sale[]>();
    let unsubscribedA = false;
    const patientSales = vi.fn((id: string) =>
      id === 'patient-a'
        ? new Observable<Sale[]>((subscriber) => {
            const sub = salesA.subscribe(subscriber);
            return () => {
              unsubscribedA = true;
              sub.unsubscribe();
            };
          })
        : salesB.asObservable(),
    );

    TestBed.configureTestingModule({
      imports: [PatientDetail],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: Session,
          useValue: {
            user: signal<User | null>(userWith(['Reception'])),
            contextEpoch: signal(0),
            onContextCleared: () => () => undefined,
            can: (cap: string) => cap === 'Finance.Read',
            isAdmin: () => false,
            timeZone: () => 'Europe/Lisbon',
          },
        },
        {
          provide: ClinicApi,
          useValue: {
            patient: (id: string) =>
              of({
                id,
                name: id === 'patient-a' ? 'Paciente A' : 'Paciente B',
                active: true,
                phone: null,
                email: null,
                taxNumber: null,
              }),
            patientAppointmentHistory: (_id: string, page: number) =>
              of({ items: [], page, pageSize: 20, totalCount: 0, totalPages: 1 }),
            clinicalTimeline: () => of([]),
            patientSales,
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(PatientDetail);
    fixture.componentRef.setInput('id', 'patient-a');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const purchasesTab = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('button'),
    ).find((b) => b.textContent?.includes('Compras'))!;
    purchasesTab.click();
    fixture.detectChanges();
    expect(patientSales).toHaveBeenCalledWith('patient-a');

    // Switch to Patient B while Patient A's sales request is still in flight.
    fixture.componentRef.setInput('id', 'patient-b');
    fixture.detectChanges();
    expect(unsubscribedA).toBe(true);
    expect(patientSales).toHaveBeenCalledWith('patient-b');

    // Late arrival for Patient A must not leak into Patient B.
    salesA.next([
      {
        id: 'sale-a',
        reference: 'REF-PACIENTE-A',
        patientId: 'patient-a',
        patientName: 'Paciente A',
        method: 'Cash',
        total: 99,
        createdAt: '2026-11-10T10:00:00Z',
        voidedAt: null,
        voidReason: null,
        lines: [],
      },
    ]);
    salesA.complete();
    salesB.next([]);
    salesB.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Paciente B');
    expect(text).not.toContain('REF-PACIENTE-A');
    expect(text).toContain('Sem compras.');
    fixture.destroy();
  });
});

describe('Arquivo e reativação de cliente na ficha', () => {
  const originalShowModal = Object.getOwnPropertyDescriptor(
    HTMLDialogElement.prototype,
    'showModal',
  );
  const originalClose = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');

  beforeEach(() => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: vi.fn(),
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value: vi.fn(),
    });
  });

  afterEach(() => {
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    if (originalClose) Object.defineProperty(HTMLDialogElement.prototype, 'close', originalClose);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  });

  function setupArchive(
    initialPatient: Patient,
    roles: string[] = ['Admin'],
    setPatientActiveImpl?: (
      patient: Pick<Patient, 'id' | 'version'>,
      active: boolean,
    ) => Observable<Patient>,
  ) {
    let currentPatient = initialPatient;
    const patientLoader = vi.fn(() => of(currentPatient));
    const setPatientActive = vi.fn(
      setPatientActiveImpl ??
        ((p, active) =>
          of({
            ...currentPatient,
            active,
            isArchived: !active,
            version: (p.version ?? 1) + 1,
          })),
    );
    TestBed.configureTestingModule({
      imports: [PatientDetail],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: Session,
          useValue: {
            user: signal<User | null>(userWith(roles)),
            contextEpoch: signal(0),
            onContextCleared: () => () => undefined,
            can: () => true,
            isAdmin: () => roles.includes('Admin'),
            timeZone: () => 'Europe/Lisbon',
          },
        },
        {
          provide: ClinicApi,
          useValue: {
            patient: patientLoader,
            patientAppointmentHistory: (_id: string, page: number) =>
              of({ items: [], page, pageSize: 20, totalCount: 0, totalPages: 1 }),
            clinicalTimeline: () => of([]),
            setPatientActive,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(PatientDetail);
    fixture.componentRef.setInput('id', initialPatient.id);
    fixture.detectChanges();
    return {
      fixture,
      element: fixture.nativeElement as HTMLElement,
      patientLoader,
      setPatientActive,
      setCurrentPatient(next: Patient) {
        currentPatient = next;
      },
    };
  }

  function findButton(root: ParentNode, text: string): HTMLButtonElement | undefined {
    return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      b.textContent?.includes(text),
    );
  }

  it('permite ao administrador arquivar e reativar com confirmação que explica a conservação do histórico', async () => {
    const activePatient: Patient = {
      id: 'pat-1',
      name: 'Marta Teste',
      email: 'marta@example.test',
      phone: '+351910000222',
      taxNumber: null,
      active: true,
      version: 3,
    };
    const { fixture, element, setPatientActive } = setupArchive(activePatient, ['Admin']);
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    const archiveBtn = findButton(element, 'Arquivar cliente');
    expect(archiveBtn).toBeDefined();
    expect(findButton(element, 'Reativar cliente')).toBeUndefined();

    archiveBtn!.click();
    fixture.detectChanges();

    const dialog = element.querySelector('gf-dialog')!;
    expect(dialog).not.toBeNull();
    expect(dialog.textContent).toContain('histórico');
    expect(dialog.textContent).toContain('marcações');
    expect(dialog.textContent).toContain('avisos automáticos');
    expect(dialog.textContent).toContain('registos clínicos');

    findButton(dialog, 'Arquivar cliente')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(setPatientActive).toHaveBeenCalledWith(activePatient, false);
    expect(element.querySelector('gf-dialog')).toBeNull();
    expect(element.textContent).toContain('Arquivado');
    expect(element.textContent).toContain('avisos automáticos');
    expect(findButton(element, 'Marcar')?.disabled).toBe(true);
    openMoreActions(element, () => fixture.detectChanges());
    const actions = element.querySelector('#patient-more-actions')!;
    expect(findButton(actions, 'Novo registo clínico')?.disabled).toBe(true);
    expect(findButton(actions, 'Arquivar cliente')).toBeUndefined();
    const reactivateBtn = findButton(actions, 'Reativar cliente');
    expect(reactivateBtn).toBeDefined();
    reactivateBtn!.click();
    fixture.detectChanges();

    const reactivateDialog = element.querySelector('gf-dialog')!;
    expect(reactivateDialog).not.toBeNull();
    findButton(reactivateDialog, 'Reativar cliente')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(setPatientActive).toHaveBeenLastCalledWith(
      expect.objectContaining({ id: 'pat-1', version: 4 }),
      true,
    );
    expect(findButton(element, 'Marcar')?.disabled).toBe(false);
    openMoreActions(element, () => fixture.detectChanges());
    expect(findButton(element, 'Arquivar cliente')).toBeDefined();
    fixture.destroy();
  });

  it('explica em texto visível e no título porque «Editar cliente» está desativado numa ficha anonimizada', async () => {
    const anonymized: Patient = {
      id: 'pat-anon-edit',
      name: 'Paciente Anonimizado',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
      isAnonymized: true,
      version: 5,
    };
    const { fixture, element } = setupArchive(anonymized, ['Admin']);
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    const edit = findButton(element, 'Editar cliente');
    expect(edit?.disabled).toBe(true);
    expect(edit?.getAttribute('title')).toContain('anonimizada');
    expect(edit?.getAttribute('aria-describedby')).toBe('anonymized-edit-note');
    const note = element.querySelector('#anonymized-edit-note');
    expect(note?.textContent).toContain('não é possível editar os dados pessoais');
    fixture.destroy();
  });

  it('não mostra «Arquivar cliente» nem «Reativar cliente» a perfis sem papel de administrador', async () => {
    const archivedPatient: Patient = {
      id: 'pat-2',
      name: 'Rui Teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
      isArchived: true,
      version: 2,
    };
    const { fixture, element } = setupArchive(archivedPatient, ['Reception']);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain('Arquivado');
    expect(findButton(element, 'Arquivar cliente')).toBeUndefined();
    expect(findButton(element, 'Reativar cliente')).toBeUndefined();
    expect(findButton(element, 'Marcar')?.disabled).toBe(true);
    fixture.destroy();
  });

  it('não oferece reativação para fichas inativas legadas (sem isArchived) ou anonimizadas', async () => {
    const legacyInactive: Patient = {
      id: 'pat-legacy',
      name: 'Duplicado Legado',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
      version: 1,
    };
    const { fixture, element } = setupArchive(legacyInactive, ['Admin']);
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    expect(findButton(element, 'Arquivar cliente')).toBeUndefined();
    expect(findButton(element, 'Reativar cliente')).toBeUndefined();
    expect(element.textContent).not.toContain('Arquivado');
    fixture.destroy();
  });

  it('retira as ações de arquivo e reativação assim que a anonimização é confirmada', async () => {
    const patient: Patient = {
      id: 'pat-anonymize',
      name: 'Paciente de teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 2,
    };
    const { fixture, element, patientLoader } = setupArchive(patient);
    const reloaded = new Subject<Patient>();
    patientLoader.mockReturnValueOnce(reloaded);
    const http = TestBed.inject(HttpTestingController);
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    expect(findButton(element, 'Arquivar cliente')).toBeDefined();
    const anonymize = findButton(element, 'Anonimizar cliente');
    expect(anonymize).toBeDefined();
    anonymize!.click();
    fixture.detectChanges();
    const confirm = element.querySelector<HTMLInputElement>(
      'gf-patient-privacy input[autocomplete="off"]',
    )!;
    confirm.value = patient.name;
    findButton(element, 'Confirmar anonimização')!.click();
    const request = http.expectOne({
      method: 'POST',
      url: '/api/patients/pat-anonymize/anonymize',
    });
    expect(request.request.body).toEqual({ confirmName: patient.name, version: 2 });

    request.flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(patientLoader).toHaveBeenCalledTimes(2);
    expect(findButton(element, 'Arquivar cliente')).toBeUndefined();
    expect(findButton(element, 'Reativar cliente')).toBeUndefined();
    expect(element.textContent).not.toContain(patient.name);
    // Notice and toast are already visible BEFORE the reload GET resolves.
    expect(element.textContent).toContain(
      'identificadores da ficha e as cópias nas mensagens foram removidos',
    );
    expect(
      TestBed.inject(ToastService)
        .toasts()
        .some((t) => t.message.includes('Cliente anonimizado')),
    ).toBe(true);

    reloaded.next({
      ...patient,
      name: 'Paciente anonimizado',
      active: false,
      isArchived: false,
      isAnonymized: true,
      version: 3,
    });
    fixture.detectChanges();
    expect(element.textContent).toContain('Anonimizado');
    expect(element.textContent).toContain(
      'identificadores da ficha e as cópias nas mensagens foram removidos',
    );
    expect(element.textContent).not.toContain('Arquivado');
    openMoreActions(element, () => fixture.detectChanges());
    expect(findButton(element, 'Arquivar cliente')).toBeUndefined();
    expect(findButton(element, 'Reativar cliente')).toBeUndefined();
    http
      .match({ method: 'GET', url: '/api/session-packs/patients/pat-anonymize' })
      .filter((r) => !r.cancelled)
      .forEach((r) => r.flush([]));
    http
      .match({ method: 'GET', url: '/api/documents/signing-requests?patientId=pat-anonymize' })
      .filter((r) => !r.cancelled)
      .forEach((r) => r.flush([]));
    http.verify();
    fixture.destroy();
  });

  it('mantém o aviso de anonimização e o toast visíveis mesmo se a recarga da ficha falhar', async () => {
    const patient: Patient = {
      id: 'pat-anon-reload-fail',
      name: 'Paciente Falha Recarga',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 2,
    };
    const { fixture, element, patientLoader } = setupArchive(patient);
    patientLoader.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    const http = TestBed.inject(HttpTestingController);
    await fixture.whenStable();
    fixture.detectChanges();

    findButton(element, 'Anonimizar cliente')!.click();
    fixture.detectChanges();
    const confirm = element.querySelector<HTMLInputElement>(
      'gf-patient-privacy input[autocomplete="off"]',
    )!;
    confirm.value = patient.name;
    findButton(element, 'Confirmar anonimização')!.click();
    http
      .expectOne({ method: 'POST', url: '/api/patients/pat-anon-reload-fail/anonymize' })
      .flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain(
      'identificadores da ficha e as cópias nas mensagens foram removidos',
    );
    expect(element.textContent).toContain('Tentar novamente');
    expect(
      TestBed.inject(ToastService)
        .toasts()
        .some((t) => t.message.includes('Cliente anonimizado')),
    ).toBe(true);
    http
      .match({ method: 'GET', url: '/api/session-packs/patients/pat-anon-reload-fail' })
      .filter((r) => !r.cancelled)
      .forEach((r) => r.flush([]));
    http
      .match({
        method: 'GET',
        url: '/api/documents/signing-requests?patientId=pat-anon-reload-fail',
      })
      .filter((r) => !r.cancelled)
      .forEach((r) => r.flush([]));
    http.verify();
    fixture.destroy();
  });

  it('mantém a ficha carregada ao guardar preferências de comunicação', async () => {
    const { fixture, element, patientLoader } = setupArchive({
      id: 'pat-preferences',
      name: 'Paciente de teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
    });
    const http = TestBed.inject(HttpTestingController);
    const url = '/api/patients/pat-preferences/communication-preferences';
    const preferences = {
      transactionalSmsAllowed: true,
      transactionalEmailAllowed: true,
      birthdaySmsAllowed: true,
      promotionalSmsConsent: false,
      promotionalEmailConsent: false,
      version: 1,
    };
    findButton(element, 'Consultar preferências')!.click();
    http.expectOne({ method: 'GET', url }).flush(preferences);
    await fixture.whenStable();
    fixture.detectChanges();

    findButton(element, 'Guardar preferências')!.click();
    http.expectOne({ method: 'PUT', url }).flush({ ...preferences, version: 2 });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(patientLoader).toHaveBeenCalledTimes(1);
    expect(element.textContent).toContain('Preferências guardadas.');
    openMoreActions(element, () => fixture.detectChanges());
    expect(findButton(element, 'Arquivar cliente')).toBeDefined();
    http
      .match({ method: 'GET', url: '/api/session-packs/patients/pat-preferences' })
      .forEach((r) => r.flush([]));
    http
      .match({ method: 'GET', url: '/api/documents/signing-requests?patientId=pat-preferences' })
      .forEach((r) => r.flush([]));
    http.verify();
    fixture.destroy();
  });

  it('reporta conflito de versão concorrente (412) no diálogo e permite atualizar a ficha', async () => {
    const initial: Patient = {
      id: 'pat-conflict',
      name: 'Sofia Teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 2,
    };
    const { fixture, element, patientLoader, setCurrentPatient } = setupArchive(
      initial,
      ['Admin'],
      () => throwError(() => new HttpErrorResponse({ status: 412, error: {} })),
    );
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    findButton(element, 'Arquivar cliente')!.click();
    fixture.detectChanges();

    const dialog = element.querySelector('gf-dialog')!;
    findButton(dialog, 'Arquivar cliente')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    const alert = dialog.querySelector('gf-alert [role="alert"]');
    expect(alert?.textContent).toContain('alterado por outra pessoa');

    const callsBefore = patientLoader.mock.calls.length;
    setCurrentPatient({ ...initial, active: false, isArchived: true, version: 3 });
    findButton(dialog, 'Atualizar ficha')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(patientLoader.mock.calls.length).toBe(callsBefore + 1);
    expect(element.querySelector('gf-dialog')).toBeNull();
    expect(element.textContent).toContain('Arquivado');
    fixture.destroy();
  });

  it('mostra erro em alerta quando o servidor devolve 409', async () => {
    const archived: Patient = {
      id: 'pat-409',
      name: 'Tiago Teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
      isArchived: true,
      version: 2,
    };
    const { fixture, element } = setupArchive(archived, ['Admin'], () =>
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { code: 'DomainRule', title: 'Esta ficha não pode ser reativada.' },
          }),
      ),
    );
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    findButton(element, 'Reativar cliente')!.click();
    fixture.detectChanges();

    const dialog = element.querySelector('gf-dialog')!;
    findButton(dialog, 'Reativar cliente')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(dialog.querySelector('gf-alert [role="alert"]')?.textContent).toContain(
      'Esta ficha não pode ser reativada.',
    );
    fixture.destroy();
  });

  it('não deixa o arquivo do paciente A contaminar a ficha do paciente B', async () => {
    const patientA: Patient = {
      id: 'patient-a',
      name: 'Paciente A',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 1,
    };
    const patientB: Patient = {
      id: 'patient-b',
      name: 'Paciente B',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 1,
    };
    const archiveA = new Subject<Patient>();
    const { fixture, element, patientLoader, setCurrentPatient } = setupArchive(
      patientA,
      ['Admin'],
      () => archiveA,
    );
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    findButton(element, 'Arquivar cliente')!.click();
    fixture.detectChanges();
    const dialog = element.querySelector('gf-dialog')!;
    findButton(dialog, 'Arquivar cliente')!.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['archiveBusy']()).toBe(true);

    // Navigate to patient B while A's archive request is still in flight.
    setCurrentPatient(patientB);
    fixture.componentRef.setInput('id', 'patient-b');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(patientLoader).toHaveBeenLastCalledWith('patient-b');
    expect(fixture.componentInstance['patient']()?.id).toBe('patient-b');

    archiveA.next({ ...patientA, active: false, isArchived: true, version: 2 });
    archiveA.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.componentInstance['patient']()?.id).toBe('patient-b');
    expect(fixture.componentInstance['archiveBusy']()).toBe(false);
    expect(element.textContent).toContain('Paciente B');
    expect(element.textContent).not.toContain('Cliente arquivado');
    fixture.destroy();
  });

  it('não deixa o arquivo da primeira visita a A contaminar a ficha ao regredir a A (ABA)', async () => {
    const patientA: Patient = {
      id: 'patient-a',
      name: 'Paciente A',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 1,
    };
    const patientB: Patient = {
      id: 'patient-b',
      name: 'Paciente B',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 1,
    };
    const archiveA = new Subject<Patient>();
    const { fixture, element, patientLoader, setCurrentPatient } = setupArchive(
      patientA,
      ['Admin'],
      () => archiveA,
    );
    await fixture.whenStable();
    fixture.detectChanges();

    openMoreActions(element, () => fixture.detectChanges());
    findButton(element, 'Arquivar cliente')!.click();
    fixture.detectChanges();
    const dialog = element.querySelector('gf-dialog')!;
    findButton(dialog, 'Arquivar cliente')!.click();
    fixture.detectChanges();
    expect(fixture.componentInstance['archiveBusy']()).toBe(true);

    // A -> B -> A: the same id returns, but with a newer patient generation.
    setCurrentPatient(patientB);
    fixture.componentRef.setInput('id', 'patient-b');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.componentInstance['patient']()?.id).toBe('patient-b');

    setCurrentPatient(patientA);
    fixture.componentRef.setInput('id', 'patient-a');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.componentInstance['patient']()?.id).toBe('patient-a');

    const readsBefore = patientLoader.mock.calls.length;
    archiveA.next({ ...patientA, active: false, isArchived: true, version: 2 });
    archiveA.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    const current = fixture.componentInstance['patient']();
    expect(current?.id).toBe('patient-a');
    expect(current?.active).toBe(true);
    expect(current?.version).toBe(1);
    expect(fixture.componentInstance['archiveBusy']()).toBe(false);
    expect(element.textContent).not.toContain('Cliente arquivado');
    // The server committed the archive while the ficha was away: returning to
    // the same patient in the same context triggers a fresh reconciliation read.
    expect(patientLoader).toHaveBeenLastCalledWith('patient-a');
    expect(patientLoader.mock.calls.length).toBe(readsBefore + 1);
    fixture.destroy();
  });
});
