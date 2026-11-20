import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import {
  ClinicalRecord,
  PagedResult,
  PatientAppointmentHistoryItem,
  Sale,
  User,
} from '../../core/models';
import { Pagination } from '../../shared/pagination';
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

function setup(roles: string[]) {
  const clinicalTimeline = vi.fn(() => of<ClinicalRecord[]>([]));
  const session = {
    user: signal<User | null>(userWith(roles)),
    can: () => true,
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
          patient: () =>
            of({
              id: 'patient',
              name: 'Ana',
              active: true,
              phone: null,
              email: null,
              taxNumber: null,
            }),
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

describe('Ficha do paciente', () => {
  it('não pede nem mostra dados clínicos à receção', async () => {
    const { fixture, clinicalTimeline } = setup(['Reception']);
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).not.toHaveBeenCalled();
    expect(text).not.toContain('Registo clínico e evolução');
    expect(text).toContain('Consultas do paciente');
    fixture.destroy();
  });

  it('abre o prontuário ao profissional com a timeline clínica', async () => {
    const { fixture, clinicalTimeline } = setup(['Practitioner']);
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).toHaveBeenCalledWith('patient');
    expect(text).toContain('Registo clínico e evolução');
    expect(text).toContain('Evolução e anamnese');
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
    expect(text).toContain('Consultas do paciente');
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
    buttons.find((button) => button.textContent?.includes('Consultas'))!.click();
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
        {
          provide: Session,
          useValue: {
            user: signal<User | null>(userWith(['Reception'])),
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

    expect(element.textContent).toContain('A carregar consultas.');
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
      'Ainda sem consultas registadas.',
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
        {
          provide: Session,
          useValue: {
            user: signal<User | null>(userWith(['Reception'])),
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
