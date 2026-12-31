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

  it('envia POST /api/appointments com Idempotency-Key em book', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const booking = {
      patientId: 'p1',
      serviceId: 's1',
      practitionerId: 'pr1',
      startsAt: '2030-01-07T10:00:00Z',
      durationMinutes: 45,
      expectedPrice: 50,
      administrativeNotes: null,
    };

    api.book(booking, 'book-key-1').subscribe();
    const req = http.expectOne({ url: '/api/appointments', method: 'POST' });
    expect(req.request.headers.get('Idempotency-Key')).toBe('book-key-1');
    expect(req.request.body).toEqual(booking);
    req.flush({ id: 'a1' });
    http.verify();
  });

  it('envia POST /api/sales com Idempotency-Key em sell', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const sale = {
      method: 'Cash' as const,
      patientId: 'p1',
      items: [{ articleId: 'art-1', quantity: 2 }],
    };

    api.sell(sale, 'sale-key-1').subscribe();
    const req = http.expectOne({ url: '/api/sales', method: 'POST' });
    expect(req.request.headers.get('Idempotency-Key')).toBe('sale-key-1');
    expect(req.request.body).toEqual(sale);
    req.flush({ id: 'sale-1' });
    http.verify();
  });

  it('codifica a chave com encodeURIComponent em saleByKey', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    let sale: unknown;
    api.saleByKey('key/with space+plus').subscribe((result) => {
      sale = result;
    });
    const req = http.expectOne(
      (r) => r.method === 'GET' && r.url === '/api/sales/by-key/key%2Fwith%20space%2Bplus',
    );
    req.flush({ id: 'sale-1' });
    expect(sale).toEqual({ id: 'sale-1' });
    http.verify();
  });

  it('envia PUT /api/workspace com os valores originais e version condicional', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const value = { name: 'Novo nome', timeZone: 'Europe/Paris', ticketWidthMm: 58 };

    api
      .updateWorkspace(value, {
        id: 'c1',
        name: 'Nome antigo',
        timeZone: 'Europe/Lisbon',
        ticketWidthMm: 80,
        version: 7,
      })
      .subscribe();
    const withVersion = http.expectOne({ url: '/api/workspace', method: 'PUT' });
    expect(withVersion.request.body).toEqual({
      ...value,
      originalName: 'Nome antigo',
      originalTimeZone: 'Europe/Lisbon',
      originalTicketWidthMm: 80,
      version: 7,
    });
    withVersion.flush({ id: 'c1', ...value });

    api
      .updateWorkspace(value, {
        id: 'c2',
        name: 'Sem versão',
        timeZone: 'Europe/Lisbon',
      })
      .subscribe();
    const withoutVersion = http.expectOne({ url: '/api/workspace', method: 'PUT' });
    expect(withoutVersion.request.body).toEqual({
      ...value,
      originalName: 'Sem versão',
      originalTimeZone: 'Europe/Lisbon',
      originalTicketWidthMm: 80,
    });
    expect(withoutVersion.request.body).not.toHaveProperty('version');
    withoutVersion.flush({ id: 'c2', ...value });
    http.verify();
  });

  it('envia PUT /api/patients/{id} com version preservada em updatePatient', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const patient = {
      id: 'p1',
      name: 'Nome antigo',
      email: 'a@b.c',
      phone: null,
      taxNumber: null,
      active: true,
      version: 4,
    };
    const value = {
      name: 'Nome novo',
      email: null,
      phone: '+351912345678',
      taxNumber: '123',
      birthDate: '1990-01-01',
    };

    api.updatePatient(patient, value).subscribe();
    const req = http.expectOne({ url: '/api/patients/p1', method: 'PUT' });
    expect(req.request.body).toEqual({ ...value, version: 4 });
    req.flush({ ...patient, ...value, version: 5 });
    http.verify();
  });

  it('envia PUT /api/services/{id} distinguindo campos omitidos de null explícito', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const service = {
      id: 's1',
      name: 'Antigo',
      durationMinutes: 30,
      price: 10,
      active: true,
      version: 5,
    };

    api.updateService(service, { name: 'Novo', durationMinutes: 45, price: 20 }).subscribe();
    const omitted = http.expectOne({ url: '/api/services/s1', method: 'PUT' });
    expect(omitted.request.body).toEqual({
      name: 'Novo',
      durationMinutes: 45,
      price: 20,
      version: 5,
    });
    expect(omitted.request.body).not.toHaveProperty('description');
    expect(omitted.request.body).not.toHaveProperty('typeId');
    omitted.flush({ ...service, name: 'Novo' });

    api
      .updateService(service, {
        name: 'Novo',
        durationMinutes: 45,
        price: 20,
        typeId: null,
        equipmentId: null,
        description: null,
        occupiesPractitioner: false,
      })
      .subscribe();
    const cleared = http.expectOne({ url: '/api/services/s1', method: 'PUT' });
    expect(cleared.request.body).toEqual({
      name: 'Novo',
      durationMinutes: 45,
      price: 20,
      typeId: null,
      equipmentId: null,
      description: null,
      occupiesPractitioner: false,
      version: 5,
    });
    cleared.flush({ ...service, name: 'Novo' });
    http.verify();
  });

  it('envia PUT /api/practitioners/{id} com version preservada em updatePractitioner', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const practitioner = { id: 'pr1', name: 'Antigo', active: true, version: 2 };

    api.updatePractitioner(practitioner, { name: 'Novo', typeId: 't1' }).subscribe();
    const req = http.expectOne({ url: '/api/practitioners/pr1', method: 'PUT' });
    expect(req.request.body).toEqual({ name: 'Novo', typeId: 't1', version: 2 });
    req.flush({ ...practitioner, name: 'Novo', typeId: 't1' });
    http.verify();
  });

  it('envia PUT /api/patients/{id}/clinical-records/{recordId} com patientId, recordId e version', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);
    const record = {
      version: 3,
      type: 'Consultation' as const,
      title: 'Evolução',
      notes: 'Notas',
      diagnosis: null,
      prescription: null,
      isConfidential: false,
    };

    api.updateClinicalRecord('p1', 'r1', record).subscribe();
    const req = http.expectOne({
      url: '/api/patients/p1/clinical-records/r1',
      method: 'PUT',
    });
    expect(req.request.body).toEqual(record);
    req.flush({ id: 'r1', patientId: 'p1', practitionerId: 'pr1', ...record });
    http.verify();
  });
});
