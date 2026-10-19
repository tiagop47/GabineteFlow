import { TestBed } from '@angular/core/testing';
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
    api.approve.mockReturnValue(throwError(() => new Error('Vaga ocupada')));
    const fixture = TestBed.createComponent(SmartScheduling);
    await fixture.componentInstance['chooseVacancy'](vacancy);
    fixture.componentInstance['selectedSuggestion'].set(suggestion);
    await fixture.componentInstance['approve']();
    expect(api.approve).toHaveBeenCalledOnce();
    expect(fixture.componentInstance['selectedSuggestion']()).toBeNull();
    expect(fixture.componentInstance['bookedId']()).toBeNull();
    expect(fixture.componentInstance['busy']()).toBe(false);
  });
});
