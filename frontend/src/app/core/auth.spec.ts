import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { apiInterceptor, Auth, Session } from './auth';
describe('Segurança HTTP', () => {
  let http: HttpClient;
  let requests: HttpTestingController;
  const router = { navigate: vi.fn(), url: '/agenda' };
  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
        { provide: Router, useValue: router },
      ],
    });
    http = TestBed.inject(HttpClient);
    requests = TestBed.inject(HttpTestingController);
    router.navigate.mockClear();
  });
  afterEach(() => requests.verify());
  it('obtém token antiforgery antes da mutação e preserva a chave idempotente', () => {
    http.post('/api/appointments', {}, { headers: { 'Idempotency-Key': 'same-key' } }).subscribe();
    requests.expectNone('/api/appointments');
    requests.expectOne('/api/auth/csrf').flush({ token: 'identity-bound' });
    const request = requests.expectOne('/api/appointments');
    expect(request.request.headers.get('X-CSRF-TOKEN')).toBe('identity-bound');
    expect(request.request.headers.get('Idempotency-Key')).toBe('same-key');
    expect(request.request.withCredentials).toBe(true);
    request.flush({});
  });
  it('não repete uma escrita automaticamente em caso de falha', () => {
    const failed = vi.fn();
    http.post('/api/patients', {}).subscribe({ error: failed });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/patients').flush({}, { status: 503, statusText: 'Unavailable' });
    requests.expectNone('/api/patients');
    expect(failed).toHaveBeenCalledOnce();
  });
  it('limpa a identidade quando a sessão expira', () => {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    http.get('/api/patients').subscribe({ error: () => undefined });
    requests.expectOne('/api/patients').flush({}, { status: 401, statusText: 'Unauthorized' });
    expect(session.user()).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/entrar'], {
      queryParams: { returnUrl: '/agenda' },
    });
  });
  it('não envia tokens nem credenciais a URLs externas', () => {
    TestBed.inject(Session).selectEstablishment('private-establishment');
    http.post('https://example.invalid/', {}).subscribe();
    const request = requests.expectOne('https://example.invalid/');
    expect(request.request.withCredentials).toBe(false);
    expect(request.request.headers.has('X-CSRF-TOKEN')).toBe(false);
    expect(request.request.headers.has('X-Establishment-Id')).toBe(false);
    request.flush({});
  });
  it('envia a seleção por pedido e não a inclui na descoberta de estabelecimentos', () => {
    const session = TestBed.inject(Session);
    session.selectEstablishment('establishment-a');
    http.get('/api/patients').subscribe();
    const first = requests.expectOne('/api/patients');
    expect(first.request.headers.get('X-Establishment-Id')).toBe('establishment-a');
    first.flush([]);
    session.selectEstablishment('establishment-b');
    http.get('/api/patients').subscribe();
    const second = requests.expectOne('/api/patients');
    expect(second.request.headers.get('X-Establishment-Id')).toBe('establishment-b');
    second.flush([]);
    http.get('/api/auth/establishments').subscribe();
    const directory = requests.expectOne('/api/auth/establishments');
    expect(directory.request.headers.has('X-Establishment-Id')).toBe(false);
    directory.flush([]);
  });
  it('abandona o contexto operacional quando a subscrição é suspensa sem repetir o pedido', () => {
    const session = TestBed.inject(Session);
    http.get('/api/patients').subscribe({ error: () => undefined });
    requests
      .expectOne('/api/patients')
      .flush({ code: 'SubscriptionRestricted' }, { status: 403, statusText: 'Forbidden' });
    expect(session.user()).toBeNull();
    expect(session.selectionRequired()).toBe(true);
    expect(router.navigate).toHaveBeenCalledWith(['/estabelecimentos']);
    requests.expectNone('/api/patients');
  });
  it('só aceita o contexto depois de o servidor confirmar a seleção', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const pending = auth.selectEstablishment('establishment-b');
    expect(session.user()).toBeNull();
    const request = requests.expectOne('/api/auth/me');
    expect(request.request.headers.get('X-Establishment-Id')).toBe('establishment-b');
    request.flush({
      id: 'u',
      roles: ['Reception'],
      clinicId: 'establishment-b',
      clinicName: 'Unidade B',
      timeZone: 'Europe/Lisbon',
    });
    await pending;
    expect(session.user()?.clinicId).toBe('establishment-b');
    expect(session.isAdmin()).toBe(false);
  });
  it('remove a seleção recusada e não reaproveita permissões anteriores', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const pending = auth.selectEstablishment('revoked').catch(() => undefined);
    requests
      .expectOne('/api/auth/me')
      .flush({ code: 'EstablishmentAccessDenied' }, { status: 403, statusText: 'Forbidden' });
    await pending;
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(sessionStorage.getItem('gabineteflow.establishment')).toBeNull();
  });
});
