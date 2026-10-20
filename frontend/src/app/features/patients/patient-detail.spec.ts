import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PatientDetail } from './patient-detail';
import { ClinicApi } from '../../core/clinic-api';
import { Pagination } from '../../shared/pagination';
import { By } from '@angular/platform-browser';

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
