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
});
