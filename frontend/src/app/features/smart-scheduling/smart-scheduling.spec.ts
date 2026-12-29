import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, HttpHeaders, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { SmartSchedulingApi, Suggestion, Vacancy, WaitlistEntry } from './smart-scheduling-api';
import { SmartScheduling } from './smart-scheduling';
import { Appointment } from '../../core/models';

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() =>
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  }),
);
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

describe('Agenda Inteligente com aprovação humana', () => {
  const api = {
    list: vi.fn(),
    vacancies: vi.fn(),
    suggestions: vi.fn(),
    approve: vi.fn(),
    add: vi.fn(),
    cancel: vi.fn(),
  };
  const clinicApi = {
    services: vi.fn(),
    practitioners: vi.fn(),
    bookingPatients: vi.fn(),
  };
  const vacancy: Vacancy = {
    id: 'vacancy',
    serviceName: 'Marcação',
    practitionerName: 'Ana',
    startsAt: '2030-01-07T10:00:00Z',
    endsAt: '2030-01-07T11:00:00Z',
  };
  const suggestion: Suggestion = {
    entryId: 'entry',
    version: 1,
    patientName: 'Maria',
    patientPhone: null,
    startsAt: vacancy.startsAt,
    endsAt: vacancy.endsAt,
    serviceId: 'service',
    practitionerId: 'practitioner',
    equipmentId: null,
  };
  beforeEach(() => {
    vi.resetAllMocks();
    api.list.mockReturnValue(of({ items: [], page: 1, totalPages: 1 }));
    api.vacancies.mockReturnValue(of([vacancy]));
    api.suggestions.mockReturnValue(of([suggestion]));
    clinicApi.services.mockReturnValue(of([]));
    clinicApi.practitioners.mockReturnValue(of([]));
    clinicApi.bookingPatients.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: SmartSchedulingApi, useValue: api },
        { provide: Session, useValue: { timeZone: () => 'Europe/Lisbon' } },
        { provide: ClinicApi, useValue: clinicApi },
      ],
    });
  });
  it('mostra erro no campo de pesquisa e seleciona automaticamente o único cliente da nova pesquisa', async () => {
    clinicApi.bookingPatients
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of([{ id: 'client', name: 'Ana Teste' }]));
    const fixture = TestBed.createComponent(SmartScheduling);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Adicionar à lista'))!
      .click();
    fixture.detectChanges();
    const input = root.querySelector<HTMLInputElement>('input[type="search"]')!;
    const select = root.querySelector<HTMLSelectElement>('#waitlist-patient')!;
    const search = (value: string) => {
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };

    search('Maria');
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(input.getAttribute('aria-describedby')).toContain('patient-search-error');
      expect(
        input
          .closest('div')
          ?.querySelector('#patient-search-error[role="alert"]')
          ?.textContent?.trim(),
      ).toBeTruthy();
    });

    search('Ana');
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(select.value).toBe('client');
    });
    expect(input.getAttribute('aria-describedby')).toBe('patient-search-help');
    expect(root.querySelector('#patient-search-error')).toBeNull();
  });

  it('aprova uma só vez e liga à data da marcação no fuso do gabinete', async () => {
    const fixture = TestBed.createComponent(SmartScheduling);
    await fixture.whenStable();
    await fixture.componentInstance['chooseVacancy'](vacancy);
    fixture.componentInstance['selectedSuggestion'].set(suggestion);
    expect(api.approve).not.toHaveBeenCalled();
    const response = new Subject<Appointment>();
    api.approve.mockReturnValue(response);
    const approved = fixture.componentInstance['approve']();
    await fixture.componentInstance['approve']();
    expect(api.approve).toHaveBeenCalledOnce();
    response.next({ id: 'appointment', startsAt: '2030-07-07T23:30:00Z' } as Appointment);
    await approved;
    expect(fixture.componentInstance['selectedSuggestion']()).toBeNull();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('a[href^="/agenda"]')?.getAttribute('href')).toBe(
      '/agenda?date=2030-07-08',
    );
  });
  it('não aceita uma resposta antiga quando o utilizador muda de vaga', async () => {
    const old = new Subject<Suggestion[]>();
    api.suggestions.mockReturnValueOnce(old).mockReturnValueOnce(of([]));
    const fixture = TestBed.createComponent(SmartScheduling);
    const previous = fixture.componentInstance['chooseVacancy'](vacancy);
    await fixture.componentInstance['chooseVacancy']({ ...vacancy, id: 'new' });
    old.next([suggestion]);
    await previous;
    expect(fixture.componentInstance['suggestions']()).toEqual([]);
  });
  it('conflito ao aprovar mantém a marcação por criar e obriga a nova seleção', async () => {
    const updated = { ...suggestion, endsAt: '2030-01-07T10:45:00Z' };
    api.suggestions.mockReturnValueOnce(of([suggestion])).mockReturnValueOnce(of([updated]));
    api.approve.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const fixture = TestBed.createComponent(SmartScheduling);
    await fixture.whenStable();
    await fixture.componentInstance['chooseVacancy'](vacancy);
    fixture.componentInstance['selectedSuggestion'].set(suggestion);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const heading = element.querySelector<HTMLElement>('#vacancies-heading')!;
    await fixture.componentInstance['approve'](heading);
    fixture.detectChanges();
    expect(api.approve).toHaveBeenCalledOnce();
    expect(fixture.componentInstance['selectedSuggestion']()).toBeNull();
    expect(fixture.nativeElement.querySelector('a[href^="/agenda"]')).toBeNull();
    expect(fixture.componentInstance['busy']()).toBe(false);
    expect(api.suggestions).toHaveBeenCalledTimes(2);
    expect(element.textContent).toContain('Reveja as sugestões atualizadas');
    expect(element.textContent).toContain('10:45');
    expect(element.textContent).not.toContain('Criar marcação');
    expect(document.activeElement).toBe(heading);
  });

  it('distingue carregamento, falha, repetição e vazio de forma independente por secção', async () => {
    const loadingVacancies = new Subject<Vacancy[]>();
    const entry: WaitlistEntry = {
      id: 'w-keep',
      patientId: 'p1',
      patientName: 'Inês Costa',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    api.list.mockReturnValueOnce(of({ items: [entry], page: 1, totalPages: 1 }));
    api.vacancies.mockReturnValueOnce(loadingVacancies).mockReturnValueOnce(of([]));
    const fixture = TestBed.createComponent(SmartScheduling);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('A carregar as vagas');
    expect(element.textContent).not.toContain('Sem vagas por preencher');

    loadingVacancies.error(new HttpErrorResponse({ status: 503 }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Não foi possível carregar as vagas.');
    });
    expect(element.textContent).not.toContain('Sem vagas por preencher');
    // Waitlist succeeded independently and stays visible even when vacancies failed.
    expect(element.textContent).toContain('Inês Costa');

    Array.from(element.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Sem vagas por preencher');
    });
    expect(element.textContent).not.toContain('Não foi possível carregar as vagas.');
  });

  it('distingue horas locais iguais nos dois lados da mudança da hora', () => {
    const fixture = TestBed.createComponent(SmartScheduling);
    const label = fixture.componentInstance['intervalLabel'](
      '2030-10-27T00:30:00Z',
      '2030-10-27T01:30:00Z',
    );
    expect(label).toContain('01:30 GMT+1');
    expect(label).toContain('01:30 GMT+0');
  });

  it('ignora respostas tardias de reload quando chega uma atualização mais recente', async () => {
    const oldList = new Subject<{ items: never[]; page: number; totalPages: number }>();
    const oldVacancies = new Subject<Vacancy[]>();
    const freshVacancy: Vacancy = { ...vacancy, id: 'fresh-vacancy' };
    api.list
      .mockReturnValueOnce(oldList)
      .mockReturnValueOnce(of({ items: [], page: 2, totalPages: 2 }));
    api.vacancies.mockReturnValueOnce(oldVacancies).mockReturnValueOnce(of([freshVacancy]));

    const fixture = TestBed.createComponent(SmartScheduling);
    const newer = await fixture.componentInstance['reload'](2);
    expect(newer).toBe(true);
    expect(fixture.componentInstance['vacancies']()).toEqual([freshVacancy]);
    expect(fixture.componentInstance['page']()).toBe(2);

    oldList.next({ items: [], page: 1, totalPages: 1 });
    oldList.complete();
    oldVacancies.next([vacancy]);
    oldVacancies.complete();
    await fixture.whenStable();

    expect(fixture.componentInstance['vacancies']()).toEqual([freshVacancy]);
    expect(fixture.componentInstance['page']()).toBe(2);
    expect(fixture.componentInstance['loading']()).toBe(false);
  });

  it('pede confirmação com botão de perigo ao retirar da lista e mostra aviso inline de sucesso ou erro', async () => {
    const entry: WaitlistEntry = {
      id: 'w1',
      patientId: 'p1',
      patientName: 'Carla Dias',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    api.list.mockReturnValue(of({ items: [entry], page: 1, totalPages: 1 }));
    api.cancel
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })))
      .mockReturnValueOnce(of(void 0));

    const fixture = TestBed.createComponent(SmartScheduling);
    const element = fixture.nativeElement as HTMLElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Carla Dias');
    });
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label))!;

    button('Retirar da lista').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.cancel).not.toHaveBeenCalled();
    expect(element.textContent).toContain('Retirar da lista de espera?');
    expect(document.activeElement).toBe(button('Manter na lista'));
    const confirmBtn = Array.from(
      element.querySelectorAll<HTMLButtonElement>('gf-dialog button'),
    ).find((b) => b.textContent?.includes('Retirar'))!;
    expect(confirmBtn.classList).toContain('border-danger');

    // Error keeps dialog open with inline alert.
    confirmBtn.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('gf-dialog [role="alert"]')).not.toBeNull();
    });
    expect(element.querySelector('gf-dialog')).not.toBeNull();

    // Retry succeeds, closes dialog, focuses heading after modal closes and shows inline success notice.
    confirmBtn.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('gf-dialog')).toBeNull();
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('Pedido de Carla Dias retirado da lista de espera.');
    expect(document.activeElement).toBe(element.querySelector('#waitlist-heading'));
  });

  it('em conflito 409/412 ao retirar remove o botão obsoleto, oferece atualizar lista e usa a versão atualizada', async () => {
    const entryV1: WaitlistEntry = {
      id: 'w1',
      patientId: 'p1',
      patientName: 'Carla Dias',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    const entryV2: WaitlistEntry = { ...entryV1, version: 2 };
    api.list
      .mockReturnValueOnce(of({ items: [entryV1], page: 1, totalPages: 1 }))
      .mockReturnValueOnce(of({ items: [entryV2], page: 1, totalPages: 1 }))
      .mockReturnValueOnce(of({ items: [], page: 1, totalPages: 1 }));
    api.cancel
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of(void 0));

    const fixture = TestBed.createComponent(SmartScheduling);
    const element = fixture.nativeElement as HTMLElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Carla Dias');
    });

    const dialogButton = (label: string) =>
      Array.from(element.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes(label),
      );

    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Retirar da lista'))!
      .click();
    fixture.detectChanges();

    dialogButton('Retirar')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(dialogButton('Atualizar lista')).toBeDefined();
    });
    // Obsolete Retirar action is removed on conflict.
    expect(dialogButton('Retirar')).toBeUndefined();

    // Refreshing loads version 2 (still Waiting) and allows confirming with the new version.
    dialogButton('Atualizar lista')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(dialogButton('Retirar')).toBeDefined();
    });
    dialogButton('Retirar')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('gf-dialog')).toBeNull();
    });
    expect(api.cancel).toHaveBeenNthCalledWith(2, expect.objectContaining({ version: 2 }));
  });

  it('em conflito 409/412 fecha o diálogo quando a lista atualizada mostra o pedido já tratado', async () => {
    const entryV1: WaitlistEntry = {
      id: 'w1',
      patientId: 'p1',
      patientName: 'Carla Dias',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    const bookedEntry: WaitlistEntry = { ...entryV1, status: 'Booked', version: 2 };
    api.list
      .mockReturnValueOnce(of({ items: [entryV1], page: 1, totalPages: 1 }))
      .mockReturnValueOnce(of({ items: [bookedEntry], page: 1, totalPages: 1 }));
    api.cancel.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409 })));

    const fixture = TestBed.createComponent(SmartScheduling);
    const element = fixture.nativeElement as HTMLElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Carla Dias');
    });

    const dialogButton = (label: string) =>
      Array.from(element.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes(label),
      );

    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Retirar da lista'))!
      .click();
    fixture.detectChanges();

    dialogButton('Retirar')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(dialogButton('Atualizar lista')).toBeDefined();
    });

    dialogButton('Atualizar lista')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('gf-dialog')).toBeNull();
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('já não está em espera');
    expect(document.activeElement).toBe(element.querySelector('#waitlist-heading'));
  });

  it('não afirma que o pedido saiu da espera quando ele apenas não aparece na página atual', async () => {
    const entry: WaitlistEntry = {
      id: 'w1',
      patientId: 'p1',
      patientName: 'Carla Dias',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    api.list
      .mockReturnValueOnce(of({ items: [entry], page: 1, totalPages: 1 }))
      .mockReturnValueOnce(of({ items: [], page: 1, totalPages: 2 }));
    api.cancel.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })));

    const fixture = TestBed.createComponent(SmartScheduling);
    const element = fixture.nativeElement as HTMLElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Carla Dias');
    });

    const dialogButton = (label: string) =>
      Array.from(element.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes(label),
      );

    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Retirar da lista'))!
      .click();
    fixture.detectChanges();
    dialogButton('Retirar')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(dialogButton('Atualizar lista')).toBeDefined();
    });

    dialogButton('Atualizar lista')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('gf-dialog')).toBeNull();
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain('não aparece na página atual');
    expect(element.textContent).not.toContain('já não está em espera');
  });

  it('mostra validação junto aos campos ao clicar em Guardar pedido e bloqueia edição durante a gravação', async () => {
    const pendingAdd = new Subject<{ id: string }>();
    api.add.mockReturnValue(pendingAdd);
    const fixture = TestBed.createComponent(SmartScheduling);
    fixture.detectChanges();
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    // Open form via the real trigger button.
    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Adicionar à lista de espera'))!
      .click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const submitBtn = element.querySelector<HTMLButtonElement>('form button[type="submit"]')!;
    submitBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.add).not.toHaveBeenCalled();
    const form = element.querySelector('form')!;
    expect(form.textContent).toContain('Complete os dados da lista de espera.');
    const patientSelect = element.querySelector<HTMLSelectElement>('#waitlist-patient')!;
    expect(patientSelect.getAttribute('aria-invalid')).toBe('true');
    expect(element.querySelector('#waitlist-patient-error')?.textContent).toContain('cliente');
    expect(document.activeElement).toBe(patientSelect);

    // Fill fields and click submit while API request stays pending.
    const component = fixture.componentInstance;
    component['patientId'] = 'p1';
    component['serviceId'] = 's1';
    component['practitionerId'] = 'pr1';
    component['earliest'] = '2030-01-07T09:00';
    component['latest'] = '2030-01-07T12:00';
    fixture.detectChanges();

    submitBtn.click();
    fixture.detectChanges();

    expect(api.add).toHaveBeenCalledOnce();
    const fieldset = element.querySelector<HTMLFieldSetElement>('form fieldset')!;
    expect(fieldset.disabled).toBe(true);
    expect(submitBtn.disabled).toBe(true);
    expect(submitBtn.textContent).toContain('A guardar…');

    pendingAdd.next({ id: 'w-new' });
    pendingAdd.complete();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(component['showForm']()).toBe(false);
    });
    expect(component['serviceId']).toBe('');
    expect(component['practitionerId']).toBe('');
    expect(component['earliest']).toBe('');
    expect(component['latest']).toBe('');
  });

  it('mantém paginação montada com aria-busy durante leitura e repete a página pedida em erro', async () => {
    const entry: WaitlistEntry = {
      id: 'w1',
      patientId: 'p1',
      patientName: 'Carla Dias',
      patientPhone: null,
      serviceId: 's1',
      serviceName: 'Marcação',
      preferredPractitionerId: null,
      earliestStart: '2030-01-07T09:00:00Z',
      latestEnd: '2030-01-07T18:00:00Z',
      requestedAt: '2030-01-06T10:00:00Z',
      status: 'Waiting',
      version: 1,
      appointmentId: null,
    };
    api.list.mockReturnValueOnce(of({ items: [entry], page: 1, totalPages: 3 }));
    const fixture = TestBed.createComponent(SmartScheduling);
    const element = fixture.nativeElement as HTMLElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Página 1 de 3');
    });

    // While loading page 2, pagination stays mounted with aria-busy="true" and disabled buttons.
    const nextList = new Subject<{ items: WaitlistEntry[]; page: number; totalPages: number }>();
    api.list.mockReturnValueOnce(nextList);
    const nav = () =>
      element.querySelector<HTMLElement>('nav[aria-label="Páginas da lista de espera"]');
    const nextBtn = () =>
      Array.from(nav()!.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Seguinte'),
      ) as HTMLButtonElement;
    nextBtn().click();
    fixture.detectChanges();

    expect(nav()).not.toBeNull();
    expect(nav()!.getAttribute('aria-busy')).toBe('true');
    expect(nextBtn().disabled).toBe(true);
    const heading = element.querySelector<HTMLElement>('#waitlist-heading')!;
    fixture.componentInstance['changePage'](3, heading);
    expect(api.list).toHaveBeenCalledTimes(2);
    expect(api.list).toHaveBeenNthCalledWith(2, 2);

    // Local retry in waitlist section retries the failed page (2), not page 1.
    nextList.error(new HttpErrorResponse({ status: 503 }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(
        element.querySelector('section[aria-labelledby="waitlist-heading"]')?.textContent,
      ).toContain('Não foi possível carregar a lista de espera.');
    });
    api.list.mockReturnValueOnce(of({ items: [entry], page: 2, totalPages: 3 }));
    const localRetry = Array.from(
      element.querySelectorAll<HTMLButtonElement>(
        'section[aria-labelledby="waitlist-heading"] button',
      ),
    ).find((b) => b.textContent?.includes('Tentar novamente'))!;
    localRetry.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Página 2 de 3');
    });
    expect(api.list).toHaveBeenNthCalledWith(3, 2);
  });

  it('CX-113: mostra junto ao seletor se os serviços estão a carregar, indisponíveis ou por configurar, com repetição', async () => {
    const firstLoad = new Subject<
      {
        id: string;
        name: string;
        durationMinutes: number;
        price: number;
        active: boolean;
        version: number;
      }[]
    >();
    const activeService = {
      id: 'svc-1',
      name: 'Fisioterapia',
      durationMinutes: 45,
      price: 50,
      active: true,
      version: 1,
    };
    clinicApi.services.mockReturnValueOnce(firstLoad).mockReturnValueOnce(of([activeService]));

    const fixture = TestBed.createComponent(SmartScheduling);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    // Open the waitlist form while services are still loading.
    Array.from(element.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Adicionar à lista de espera'))!
      .click();
    fixture.detectChanges();

    const formSection = element.querySelector<HTMLElement>(
      'section[aria-labelledby="waitlist-form-title"]',
    )!;
    expect(formSection.textContent).toContain('A carregar serviços…');

    // Initial read fails -> shown right next to selector with retry + copy reference (not only at top of page).
    firstLoad.error(
      new HttpErrorResponse({
        status: 503,
        headers: new HttpHeaders({ 'X-Correlation-Id': '0HM0000000001:00000013' }),
      }),
    );
    fixture.detectChanges();
    expect(formSection.textContent).toContain('Não foi possível carregar os serviços');
    expect(formSection.querySelector('gf-error-reference button')?.textContent?.trim()).toBe(
      'Copiar referência',
    );
    expect(formSection.textContent).not.toContain('Ainda não existem serviços ativos');

    // Retry loads active services and populates the selector.
    Array.from(formSection.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Tentar novamente'))!
      .click();
    fixture.detectChanges();
    expect(clinicApi.services).toHaveBeenCalledTimes(2);
    expect(formSection.querySelector('#waitlist-service')?.textContent).toContain('Fisioterapia');
    expect(formSection.textContent).not.toContain('Não foi possível carregar os serviços');

    // Separate instance with empty active catalog explicitly reports services are not configured.
    clinicApi.services.mockReturnValueOnce(of([]));
    const emptyFixture = TestBed.createComponent(SmartScheduling);
    emptyFixture.detectChanges();
    const emptyEl = emptyFixture.nativeElement as HTMLElement;
    Array.from(emptyEl.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Adicionar à lista de espera'))!
      .click();
    emptyFixture.detectChanges();
    const emptyForm = emptyEl.querySelector<HTMLElement>(
      'section[aria-labelledby="waitlist-form-title"]',
    )!;
    expect(emptyForm.textContent).toContain('Ainda não existem serviços ativos');
  });

  it('passa a «Prazo terminado» quando o latestEnd de um pedido em espera é atingido', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    vi.setSystemTime(new Date('2030-01-07T10:00:00Z'));
    try {
      const entry: WaitlistEntry = {
        id: 'w-expiring',
        patientId: 'p1',
        patientName: 'Inês Costa',
        patientPhone: null,
        serviceId: 's1',
        serviceName: 'Marcação',
        preferredPractitionerId: null,
        earliestStart: '2030-01-07T09:00:00Z',
        latestEnd: '2030-01-07T10:00:05Z',
        requestedAt: '2030-01-06T10:00:00Z',
        status: 'Waiting',
        version: 1,
        appointmentId: null,
      };
      api.list.mockReturnValue(of({ items: [entry], page: 1, totalPages: 1 }));
      const fixture = TestBed.createComponent(SmartScheduling);
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();

      const component = fixture.componentInstance;
      expect(component['state'](entry)).toBe('Em espera');
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('Em espera');

      vi.advanceTimersByTime(6_000);
      fixture.detectChanges();

      expect(component['state'](entry)).toBe('Prazo terminado');
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('Prazo terminado');
      expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Em espera');
    } finally {
      vi.useRealTimers();
    }
  });
});

it('envia os instantes apresentados e os recursos com a versão da sugestão', () => {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting()],
  });
  const api = TestBed.inject(SmartSchedulingApi);
  const http = TestBed.inject(HttpTestingController);
  api
    .approve(
      {
        entryId: 'entry',
        version: 2,
        patientName: 'Cliente de teste',
        patientPhone: null,
        startsAt: '2030-01-07T10:00:00Z',
        endsAt: '2030-01-07T10:30:00Z',
        serviceId: 'service',
        practitionerId: 'person',
        equipmentId: null,
      },
      'vacancy',
    )
    .subscribe();
  const request = http.expectOne('/api/smart-scheduling/waitlist/entry/approve');
  expect(request.request.method).toBe('POST');
  expect(request.request.body).toEqual({
    vacancyId: 'vacancy',
    version: 2,
    startsAt: '2030-01-07T10:00:00Z',
    endsAt: '2030-01-07T10:30:00Z',
    serviceId: 'service',
    practitionerId: 'person',
    equipmentId: null,
  });
  request.flush({ id: 'appointment' });
  http.verify();
});
