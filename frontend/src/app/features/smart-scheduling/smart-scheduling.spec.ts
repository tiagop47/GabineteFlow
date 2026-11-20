import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { SmartSchedulingApi, Suggestion, Vacancy } from './smart-scheduling-api';
import { SmartScheduling } from './smart-scheduling';
import { Appointment } from '../../core/models';

describe('Agenda Inteligente com aprovação humana', () => {
  const api = {
    list: vi.fn(),
    vacancies: vi.fn(),
    suggestions: vi.fn(),
    approve: vi.fn(),
    add: vi.fn(),
    cancel: vi.fn(),
  };
  const vacancy: Vacancy = {
    id: 'vacancy',
    serviceName: 'Consulta',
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
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: SmartSchedulingApi, useValue: api },
        { provide: Session, useValue: { timeZone: () => 'Europe/Lisbon' } },
        {
          provide: ClinicApi,
          useValue: {
            services: () => of([]),
            practitioners: () => of([]),
            bookingPatients: () => of([]),
          },
        },
      ],
    });
  });
  it('selecionar vaga e paciente não cria consulta; aprovação impede duplo clique', async () => {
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
    response.next({ id: 'appointment' } as Appointment);
    await approved;
    expect(fixture.componentInstance['selectedSuggestion']()).toBeNull();
    expect(fixture.componentInstance['bookedId']()).toBe('appointment');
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
  it('conflito ao aprovar mantém a consulta por criar e obriga a nova seleção', async () => {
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
    expect(fixture.componentInstance['bookedId']()).toBeNull();
    expect(fixture.componentInstance['busy']()).toBe(false);
    expect(api.suggestions).toHaveBeenCalledTimes(2);
    expect(element.textContent).toContain('Reveja as sugestões atualizadas');
    expect(element.textContent).toContain('10:45');
    expect(element.textContent).not.toContain('Criar marcação');
    expect(document.activeElement).toBe(heading);
  });

  it('distingue carregamento, falha, repetição e vazio', async () => {
    const loading = new Subject<Vacancy[]>();
    api.vacancies.mockReturnValueOnce(loading).mockReturnValueOnce(of([]));
    const fixture = TestBed.createComponent(SmartScheduling);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('A carregar as vagas e a lista de espera');
    expect(element.textContent).not.toContain('Sem vagas por preencher');

    loading.error(new HttpErrorResponse({ status: 503 }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Não foi possível carregar as vagas');
    });
    expect(element.textContent).not.toContain('Sem vagas por preencher');

    Array.from(element.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Sem vagas por preencher');
    });
    expect(element.textContent).toContain('Sem pedidos na lista de espera');
    expect(element.textContent).not.toContain('Não foi possível carregar as vagas');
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
        patientName: 'Paciente de teste',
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
