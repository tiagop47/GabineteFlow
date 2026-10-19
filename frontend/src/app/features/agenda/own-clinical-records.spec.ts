import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { OwnClinicalRecords } from './own-clinical-records';

describe('Registos clínicos do profissional', () => {
  it('só permite editar os registos do próprio profissional', async () => {
    TestBed.configureTestingModule({
      imports: [OwnClinicalRecords],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(OwnClinicalRecords);
    fixture.componentRef.setInput('patientId', 'p1');
    fixture.componentRef.setInput('practitionerId', 'me');
    fixture.detectChanges();
    const base = {
      patientId: 'p1',
      appointmentId: null,
      type: 'Consultation',
      diagnosis: null,
      prescription: null,
      isConfidential: false,
      recordedAt: '2030-01-01T10:00:00Z',
      createdAt: '2030-01-01T10:00:00Z',
      updatedAt: null,
    };
    TestBed.inject(HttpTestingController)
      .expectOne('/api/patients/p1/clinical-records')
      .flush([
        {
          ...base,
          id: 'a',
          practitionerId: 'me',
          practitionerName: 'Eu',
          title: 'Meu',
          notes: 'x',
        },
        {
          ...base,
          id: 'b',
          practitionerId: 'other',
          practitionerName: 'Colega',
          title: 'Do colega',
          notes: 'y',
        },
      ]);
    await fixture.whenStable();
    fixture.detectChanges();
    const articles = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('article'));
    expect(articles.map((a) => a.textContent?.includes('Editar'))).toEqual([true, false]);
  });
});
