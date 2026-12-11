import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ClinicApi } from './clinic-api';

describe('ClinicApi', () => {
  it('envia os campos públicos e o tempo de limpeza na criação de uma máquina', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api
      .saveEquipment(
        {
          name: 'Laser',
          active: true,
          published: true,
          publicDescription: 'Terapia laser',
          cleanupMinutes: 5,
        },
        null,
      )
      .subscribe();

    const request = http.expectOne({ url: '/api/equipment', method: 'POST' });
    expect(request.request.body).toEqual({
      name: 'Laser',
      published: true,
      publicDescription: 'Terapia laser',
      cleanupMinutes: 5,
    });
    request.flush({ id: 'laser', version: 1, active: true, ...request.request.body });
    http.verify();
  });

  it('envia POST /api/patients/search sem termo no URL em patientsPage e omite archived por omissão', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api.patientsPage('Ana', 1, 10).subscribe();
    const normalReq = http.expectOne(
      (req) =>
        req.method === 'POST' &&
        req.url === '/api/patients/search' &&
        req.params.keys().length === 0,
    );
    expect(normalReq.request.body).toEqual({ query: 'Ana', page: 1, pageSize: 10 });
    normalReq.flush({ items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 });

    api.patientsPage('', 2, 10, true).subscribe();
    const archivedReq = http.expectOne(
      (req) =>
        req.method === 'POST' &&
        req.url === '/api/patients/search' &&
        req.params.keys().length === 0,
    );
    expect(archivedReq.request.body).toEqual({ query: '', page: 2, pageSize: 10, archived: true });
    archivedReq.flush({ items: [], page: 2, pageSize: 10, totalCount: 0, totalPages: 1 });

    http.verify();
  });

  it('envia POST sem termo no URL em patients e bookingPatients', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    let matched: unknown[] = [];
    api.patients('912345678', 1).subscribe((items) => {
      matched = items;
    });
    const searchReq = http.expectOne(
      (req) =>
        req.method === 'POST' &&
        req.url === '/api/patients/search' &&
        req.params.keys().length === 0,
    );
    expect(searchReq.request.body).toEqual({ query: '912345678', page: 1, pageSize: 30 });
    searchReq.flush({
      items: [{ id: 'p-1', name: 'Ana Teste' }],
      page: 1,
      pageSize: 30,
      totalCount: 1,
      totalPages: 1,
    });
    expect(matched).toEqual([{ id: 'p-1', name: 'Ana Teste' }]);

    api.bookingPatients('Ana').subscribe();
    const optionsReq = http.expectOne(
      (req) =>
        req.method === 'POST' &&
        req.url === '/api/appointments/patient-options/search' &&
        req.params.keys().length === 0,
    );
    expect(optionsReq.request.body).toEqual({ query: 'Ana' });
    optionsReq.flush([]);

    http.verify();
  });

  it('envia PUT /api/patients/{id}/active com active e version em setPatientActive', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api.setPatientActive({ id: 'pat-1', version: 4 }, false).subscribe();
    const req = http.expectOne({ url: '/api/patients/pat-1/active', method: 'PUT' });
    expect(req.request.body).toEqual({ active: false, version: 4 });
    req.flush({
      id: 'pat-1',
      name: 'Teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: false,
      isArchived: true,
      version: 5,
    });

    http.verify();
  });

  it('omite practitionerId em reschedule quando não muda e envia-o quando indicado', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const appt = {
      id: 'appt-1',
      patientId: 'p1',
      patientName: 'Cliente',
      serviceId: 's1',
      serviceName: 'Serviço',
      practitionerId: 'pr-1',
      practitionerName: 'Ana',
      startsAt: '2030-01-07T10:00:00Z',
      endsAt: '2030-01-07T10:45:00Z',
      status: 'Scheduled' as const,
      version: 2,
    };

    api.reschedule(appt, '2030-01-08T10:00:00Z', 45).subscribe();
    const first = http.expectOne({ url: '/api/appointments/appt-1/reschedule', method: 'POST' });
    expect(first.request.headers.get('If-Match')).toBe('"2"');
    expect(first.request.body).toEqual({ startsAt: '2030-01-08T10:00:00Z', durationMinutes: 45 });
    first.flush(appt);

    api.reschedule(appt, '2030-01-08T11:00:00Z', 60, 'pr-2').subscribe();
    const second = http.expectOne({ url: '/api/appointments/appt-1/reschedule', method: 'POST' });
    expect(second.request.body).toEqual({
      startsAt: '2030-01-08T11:00:00Z',
      durationMinutes: 60,
      practitionerId: 'pr-2',
    });
    second.flush({ ...appt, practitionerId: 'pr-2', version: 3 });

    http.verify();
  });
});
