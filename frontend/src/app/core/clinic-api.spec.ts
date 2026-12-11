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

  it('omite archived por omissão em patientsPage e envia archived=true quando pedido', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api.patientsPage('Ana', 1, 10).subscribe();
    const normalReq = http.expectOne(
      (req) =>
        req.method === 'GET' &&
        req.url === '/api/patients/page' &&
        req.params.get('query') === 'Ana' &&
        req.params.get('page') === '1' &&
        req.params.get('pageSize') === '10' &&
        !req.params.has('archived'),
    );
    normalReq.flush({ items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 });

    api.patientsPage('', 2, 10, true).subscribe();
    const archivedReq = http.expectOne(
      (req) =>
        req.method === 'GET' &&
        req.url === '/api/patients/page' &&
        req.params.get('page') === '2' &&
        req.params.get('archived') === 'true',
    );
    archivedReq.flush({ items: [], page: 2, pageSize: 10, totalCount: 0, totalPages: 1 });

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
