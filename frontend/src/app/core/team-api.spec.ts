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
});
