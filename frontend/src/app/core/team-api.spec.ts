import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TeamApi } from './team-api';

describe('TeamApi', () => {
  let api: TeamApi;
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    api = TestBed.inject(TeamApi);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('pede ao servidor apenas os funcionários ativos quando o filtro está ligado', () => {
    api.list('ana', 2, true).subscribe();
    const request = http.expectOne((r) => r.url === '/api/team/members');
    expect(request.request.params.get('active')).toBe('true');
    expect(request.request.params.get('query')).toBe('ana');
    expect(request.request.params.get('page')).toBe('2');
    expect(request.request.params.get('pageSize')).toBe('20');
    request.flush({ items: [], page: 2, pageSize: 20, totalCount: 0, totalPages: 1 });
  });

  it('não envia o filtro quando os inativos também são pedidos', () => {
    api.list('', 1, false).subscribe();
    const request = http.expectOne((r) => r.url === '/api/team/members');
    expect(request.request.params.has('active')).toBe(false);
    expect(request.request.params.get('page')).toBe('1');
    request.flush({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 1 });
  });

  it('define e remove o PIN do tablet de assinatura pelos endpoints da equipa', () => {
    api.setPin('staff-42', '1234').subscribe();
    const setReq = http.expectOne('/api/team/members/staff-42/pin');
    expect(setReq.request.method).toBe('PUT');
    expect(setReq.request.body).toEqual({ pin: '1234' });
    setReq.flush(null, { status: 204, statusText: 'No Content' });

    api.removePin('staff-42').subscribe();
    const delReq = http.expectOne('/api/team/members/staff-42/pin');
    expect(delReq.request.method).toBe('DELETE');
    delReq.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('envia o papel inicial opcional ao criar membro de equipa', () => {
    api
      .create({
        name: 'Rita',
        username: 'rita',
        password: 'InitialPassword123!',
        transferBufferMinutes: 0,
        establishmentId: 'est-1',
        role: 'Reception',
      })
      .subscribe();
    const req = http.expectOne({ url: '/api/team/members', method: 'POST' });
    expect(req.request.body.role).toBe('Reception');
    req.flush({
      id: 'm1',
      userId: 'u1',
      name: 'Rita',
      username: 'rita',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    });
  });

  const member = {
    id: 'm1',
    userId: 'u1',
    name: 'Ana',
    username: 'ana',
    active: true,
    transferBufferMinutes: 0,
    version: 9,
    assignments: [
      {
        establishmentId: 'est-1',
        establishmentName: 'Sede',
        role: 'Practitioner',
        active: true,
        practitionerId: 'pr-9',
        version: 3,
      },
      {
        establishmentId: 'est-2',
        establishmentName: 'Filial',
        role: 'Reception',
        active: false,
        practitionerId: null,
        version: 5,
      },
    ],
  };

  it('envia PUT /api/team/members/{id} com version no corpo em update', () => {
    api.update(member, { name: 'Ana Silva', active: false, transferBufferMinutes: 10 }).subscribe();
    const req = http.expectOne({ url: '/api/team/members/m1', method: 'PUT' });
    expect(req.request.body).toEqual({
      name: 'Ana Silva',
      active: false,
      transferBufferMinutes: 10,
      version: 9,
    });
    req.flush(member);
  });

  it('envia PUT /api/team/members/{id}/permissions com permissions e version', () => {
    api.setPermissions(member, ['Agenda.Team', 'Agenda.TeamBilled']).subscribe();
    const req = http.expectOne({ url: '/api/team/members/m1/permissions', method: 'PUT' });
    expect(req.request.body).toEqual({
      permissions: ['Agenda.Team', 'Agenda.TeamBilled'],
      version: 9,
    });
    req.flush(member);
  });

  it('envia a atribuição ativa com a version existente e reutiliza o practitionerId', () => {
    api.assign(member, 'est-1', 'Practitioner').subscribe();
    const req = http.expectOne({
      url: '/api/team/members/m1/assignments/est-1',
      method: 'PUT',
    });
    expect(req.request.body).toEqual({
      role: 'Practitioner',
      version: 3,
      practitionerId: 'pr-9',
      createNewProfile: false,
    });
    req.flush(member);
  });

  it('envia a atribuição inativa com a version dela e version 0 num gabinete novo', () => {
    api.assign(member, 'est-2', 'Reception', null, false).subscribe();
    const inactive = http.expectOne({
      url: '/api/team/members/m1/assignments/est-2',
      method: 'PUT',
    });
    expect(inactive.request.body).toEqual({
      role: 'Reception',
      version: 5,
      practitionerId: null,
      createNewProfile: false,
    });
    inactive.flush(member);

    api.assign(member, 'est-3', 'Practitioner', 'pr-7').subscribe();
    const fresh = http.expectOne({
      url: '/api/team/members/m1/assignments/est-3',
      method: 'PUT',
    });
    expect(fresh.request.body).toEqual({
      role: 'Practitioner',
      version: 0,
      practitionerId: 'pr-7',
      createNewProfile: false,
    });
    fresh.flush(member);
  });

  it('limpa o practitionerId com createNewProfile ou ao mudar para um papel sem agenda', () => {
    api.assign(member, 'est-1', 'Practitioner', null, true).subscribe();
    const created = http.expectOne({
      url: '/api/team/members/m1/assignments/est-1',
      method: 'PUT',
    });
    expect(created.request.body).toEqual({
      role: 'Practitioner',
      version: 3,
      practitionerId: null,
      createNewProfile: true,
    });
    created.flush(member);

    api.assign(member, 'est-1', 'Reception', 'pr-2', false).subscribe();
    const cleared = http.expectOne({
      url: '/api/team/members/m1/assignments/est-1',
      method: 'PUT',
    });
    expect(cleared.request.body).toEqual({
      role: 'Reception',
      version: 3,
      practitionerId: null,
      createNewProfile: false,
    });
    cleared.flush(member);
  });

  it('envia DELETE com ?version= na remoção de uma atribuição', () => {
    let completed = false;
    api.revoke(member, member.assignments[0]).subscribe({
      complete: () => {
        completed = true;
      },
    });
    const req = http.expectOne(
      (r) =>
        r.method === 'DELETE' &&
        r.url === '/api/team/members/m1/assignments/est-1' &&
        r.params.get('version') === '3',
    );
    req.flush(null, { status: 204, statusText: 'No Content' });
    expect(completed).toBe(true);
  });

  it('envia PUT /api/organization/establishments/{id} com os valores anteriores', () => {
    const establishment = {
      id: 'e1',
      organizationId: 'o1',
      name: 'Sede antiga',
      timeZone: 'Europe/Lisbon',
      active: true,
      createdAt: '2026-01-01T00:00:00Z',
    };
    api
      .updateEstablishment(establishment, {
        name: 'Sede nova',
        timeZone: 'Europe/Paris',
        active: false,
      })
      .subscribe();
    const req = http.expectOne({ url: '/api/organization/establishments/e1', method: 'PUT' });
    expect(req.request.body).toEqual({
      name: 'Sede nova',
      timeZone: 'Europe/Paris',
      active: false,
      previousName: 'Sede antiga',
      previousTimeZone: 'Europe/Lisbon',
      previousActive: true,
    });
    req.flush({ ...establishment, name: 'Sede nova' });
  });
});
