import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { ClinicalRecord, User } from '../../core/models';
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
    expect(text).not.toContain('Prontuário');
    expect(text).toContain('Consultas do Paciente');
    fixture.destroy();
  });

  it('abre o prontuário ao profissional com a timeline clínica', async () => {
    const { fixture, clinicalTimeline } = setup(['Practitioner']);
    await settle(fixture);

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(clinicalTimeline).toHaveBeenCalledWith('patient');
    expect(text).toContain('Prontuário');
    expect(text).toContain('Evolução e Anamnese');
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
    expect(text).not.toContain('Prontuário');
    expect(text).toContain('Consultas do Paciente');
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
