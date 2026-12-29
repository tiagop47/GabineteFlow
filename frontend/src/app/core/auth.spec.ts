import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, UrlTree } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { OnlineBookingApi } from '../features/online-booking/online-booking-api';
import { apiInterceptor, Auth, Session, staffSessionGate } from './auth';
import { readScreenLockReturn, saveScreenLockReturn } from './screen-lock-storage';
import { SessionSync } from './session-sync';

describe('Segurança HTTP', () => {
  let http: HttpClient;
  let requests: HttpTestingController;
  const router = { navigate: vi.fn(), createUrlTree: vi.fn(), url: '/agenda' };
  const staff = {
    id: 'u',
    name: 'nome',
    roles: ['Admin'],
    clinicId: 'c',
    clinicName: 'Gabinete',
    timeZone: 'Europe/Lisbon',
    capabilities: ['Clinical.Manage'],
  };
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
        { provide: Router, useValue: router },
      ],
    });
    http = TestBed.inject(HttpClient);
    requests = TestBed.inject(HttpTestingController);
    router.url = '/agenda';
    router.navigate.mockClear();
    router.createUrlTree.mockReset();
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
  it('redireciona para /assinar quando a API devolve 423 SigningModeActive', () => {
    const session = TestBed.inject(Session);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    session.user.set(staff);
    const failed = vi.fn();
    http.get('/api/patients').subscribe({ error: failed });
    session.reauthenticationRequired.set(true);
    requests
      .expectOne('/api/patients')
      .flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    expect(failed).toHaveBeenCalledOnce();
    expect(session.signingModeActive()).toBe(true);
    expect(session.reauthenticationRequired()).toBe(false);
    expect(session.user()).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/assinar'], { replaceUrl: true });

    http.get('/api/patients').subscribe({ error: failed });
    requests
      .expectOne('/api/patients')
      .flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    expect(broadcast).toHaveBeenCalledOnce();
    expect(broadcast).toHaveBeenCalledWith(true);
  });
  it('ignora um 423 atrasado de outro gabinete sem interromper a reautenticação', () => {
    const session = TestBed.inject(Session);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    session.user.set(staff);
    http.get('/api/patients').subscribe({ error: () => undefined });
    session.selectEstablishment('outro');
    session.reauthenticationRequired.set(true);
    requests
      .expectOne('/api/patients')
      .flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    expect(session.user()).toBe(staff);
    expect(session.reauthenticationRequired()).toBe(true);
    expect(session.signingModeActive()).toBe(false);
    expect(router.navigate).not.toHaveBeenCalled();
    expect(broadcast).not.toHaveBeenCalled();
  });
  it('ignora um 423 de um contexto já limpo mesmo sem utilizador ou gabinete', () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    http.get('/api/patients').subscribe({ error: () => undefined });
    auth.clearContext();
    requests
      .expectOne('/api/patients')
      .flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    expect(session.signingModeActive()).toBe(false);
    expect(router.navigate).not.toHaveBeenCalled();
  });
  it('bloqueia o ecrã sem navegar nem repetir a escrita quando a sessão expira', () => {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    const failed = vi.fn();
    http.post('/api/patients', { notes: 'Rascunho fictício' }).subscribe({ error: failed });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/patients').flush({}, { status: 401, statusText: 'Unauthorized' });
    expect(failed).toHaveBeenCalledOnce();
    expect(session.user()?.id).toBe('u');
    expect(session.reauthenticationRequired()).toBe(true);
    expect(router.navigate).not.toHaveBeenCalled();
    http.get('/api/patients').subscribe({ error: failed });
    requests.expectNone('/api/patients');
    expect(failed).toHaveBeenCalledTimes(2);
  });
  it.each([
    [{}, true],
    [{ id: 'other-user' }, false],
    [{ clinicId: 'other-clinic' }, false],
    [{ capabilities: [] }, false],
    [{ mustChangePassword: true }, false],
  ])(
    'só desbloqueia com a mesma identidade e com acesso ao rascunho (%j)',
    async (change, unlock) => {
      const auth = TestBed.inject(Auth);
      const session = TestBed.inject(Session);
      const user = {
        id: 'u',
        name: 'nome',
        roles: ['Admin'],
        clinicId: 'c',
        clinicName: 'Gabinete',
        timeZone: 'Europe/Lisbon',
        capabilities: ['Clinical.Manage'],
      };
      session.user.set(user);
      session.reauthenticationRequired.set(true);
      const pending = auth.reauthenticate('palavra-passe-fictícia');
      const result = pending.then(
        () => true,
        () => false,
      );
      requests.expectOne('/api/auth/csrf').flush({ token: 't' });
      const login = requests.expectOne('/api/auth/login');
      expect(login.request.body).toEqual({ username: 'nome', password: 'palavra-passe-fictícia' });
      login.flush(null, { status: 204, statusText: 'No Content' });
      await Promise.resolve();
      const me = requests.expectOne('/api/auth/me');
      expect(me.request.headers.get('X-Establishment-Id')).toBe('c');
      me.flush({ ...user, ...change });
      if (!unlock) {
        const logoutCsrf = await vi.waitFor(() => requests.expectOne('/api/auth/csrf'));
        logoutCsrf.flush({ token: 't2' });
        const logout = await vi.waitFor(() => requests.expectOne('/api/auth/logout'));
        logout.flush(null, { status: 204, statusText: 'No Content' });
      }
      expect(await result).toBe(unlock);
      expect(session.reauthenticationRequired()).toBe(!unlock);
      expect(session.user()?.id).toBe('u');
      expect(session.user()?.clinicId).toBe('c');
      expect(router.navigate).not.toHaveBeenCalled();
      requests.expectNone('/api/patients');
    },
  );
  it('termina sessão localmente mesmo quando /api/auth/logout responde 401', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    session.selectEstablishment('c');

    saveScreenLockReturn(staff.name, '/agenda', 'c');
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastLogout');
    const pending = auth.logout();
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/logout').flush({}, { status: 401, statusText: 'Unauthorized' });
    await pending;

    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(session.reauthenticationRequired()).toBe(false);
    expect(readScreenLockReturn()).toBeNull();
    expect(broadcast).toHaveBeenCalledOnce();
    expect(router.navigate).not.toHaveBeenCalled();
  });
  it('volta ao tablet sem bloquear o ecrã nem concluir a saída se o logout responder 423', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const sync = TestBed.inject(SessionSync);
    const mode = vi.spyOn(sync, 'broadcastSigningMode');
    const lock = vi.spyOn(sync, 'broadcastLock');
    const logout = vi.spyOn(sync, 'broadcastLogout');
    session.user.set(staff);
    session.reauthenticationRequired.set(true);

    const pending = expect(auth.logout()).rejects.toMatchObject({ status: 423 });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests
      .expectOne('/api/auth/logout')
      .flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    await pending;

    expect(session.user()).toBeNull();
    expect(session.reauthenticationRequired()).toBe(false);
    expect(session.signingModeActive()).toBe(true);
    expect(readScreenLockReturn()).toBeNull();
    expect(mode).toHaveBeenCalledOnce();
    expect(mode).toHaveBeenCalledWith(true);
    expect(lock).not.toHaveBeenCalled();
    expect(logout).not.toHaveBeenCalled();
    expect(router.navigate).toHaveBeenCalledOnce();
    expect(router.navigate).toHaveBeenCalledWith(['/assinar'], { replaceUrl: true });
  });
  it('bloqueia o ecrã e avisa quando a saída falha por o servidor estar indisponível', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const navigateByUrl = vi.fn().mockResolvedValue(true);
    Object.assign(router, { navigateByUrl });
    session.user.set({
      id: 'u',
      name: 'Receção Fictícia',
      roles: ['Reception'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    session.selectEstablishment('c');

    const pending = auth.logout();
    const outcome = pending.then(
      () => null,
      (error: unknown) => error,
    );
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/logout').flush({}, { status: 503, statusText: 'Unavailable' });
    // The background retry of the lock also fails; it must not restore anything.
    const retryCsrf = await vi.waitFor(() => requests.expectOne('/api/auth/csrf'));
    retryCsrf.flush({ token: 't2' });
    const retry = await vi.waitFor(() => requests.expectOne('/api/auth/logout'));
    retry.flush({}, { status: 503, statusText: 'Unavailable' });

    expect(await outcome).toMatchObject({ status: 503 });
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    const locked = JSON.parse(sessionStorage.getItem('gabineteflow.screen-lock') ?? 'null');
    expect(locked).toMatchObject({ username: 'Receção Fictícia', establishmentId: 'c' });
    expect(locked.notice).toContain('a sessão pode continuar aberta');

    const restore = vi.spyOn(auth, 'restore');
    const blocked = new UrlTree();
    router.createUrlTree.mockReturnValue(blocked);
    const gate = staffSessionGate(auth, TestBed.inject(Router), session, { url: '/agenda' });
    expect(await gate).toBe(blocked);
    expect(router.createUrlTree).toHaveBeenCalledWith(['/bloqueado']);
    expect(restore).not.toHaveBeenCalled();
    // The root landing can also request restoration directly.
    const direct = auth.restore();
    requests.expectNone('/api/auth/me');
    expect(await direct).toBe(false);
  });
  it('mantém o bloqueio se o início de sessão falhar e só o remove depois de autenticar', async () => {
    const auth = TestBed.inject(Auth);
    saveScreenLockReturn(staff.name, '/agenda', 'c');
    const failed = expect(auth.login(staff.name, 'teste')).rejects.toMatchObject({ status: 401 });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/login').flush({}, { status: 401, statusText: 'Unauthorized' });
    await failed;
    expect(readScreenLockReturn()).not.toBeNull();

    const login = auth.login(staff.name, 'teste');
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/login').flush(null);
    await Promise.resolve();
    requests.expectOne('/api/auth/me').flush(staff);
    await login;
    expect(TestBed.inject(Session).user()).toEqual(staff);
    expect(readScreenLockReturn()).toBeNull();
  });
  it('encerra o cookie criado no servidor se /api/auth/me falhar durante a reautenticação', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    session.reauthenticationRequired.set(true);

    const pending = auth.reauthenticate('palavra-passe-fictícia').then(
      () => true,
      () => false,
    );
    requests.expectOne('/api/auth/csrf').flush({ token: 't1' });
    requests.expectOne('/api/auth/login').flush(null, { status: 204, statusText: 'No Content' });
    const me = await vi.waitFor(() => requests.expectOne('/api/auth/me'));
    me.flush({ code: 'EstablishmentAccessDenied' }, { status: 403, statusText: 'Forbidden' });
    const logoutCsrf = await vi.waitFor(() => requests.expectOne('/api/auth/csrf'));
    logoutCsrf.flush({ token: 't2' });
    const logout = await vi.waitFor(() => requests.expectOne('/api/auth/logout'));
    logout.flush(null, { status: 204, statusText: 'No Content' });

    expect(await pending).toBe(false);
    expect(session.reauthenticationRequired()).toBe(true);
  });
  it('fecha a sessão no servidor sem apagar o contexto local nem desviar o bloqueio', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const user = {
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    };
    session.user.set(user);
    session.selectEstablishment('c');
    const pending = auth.endServerSession().catch(() => undefined);
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/logout').flush({}, { status: 401, statusText: 'Unauthorized' });
    await pending;
    expect(session.user()).toBe(user);
    expect(session.establishmentId()).toBe('c');
    expect(router.navigate).not.toHaveBeenCalled();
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
  it.each([
    'SubscriptionRestricted',
    'ModuleNotLicensed',
    'EstablishmentAccessDenied',
    'EstablishmentSelectionRequired',
  ])('mantém a sessão e apresenta o erro na página para %s', (code) => {
    const session = TestBed.inject(Session);
    const user = {
      id: 'u',
      name: 'nome',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    };
    session.user.set(user);
    session.selectEstablishment('c');
    const failed = vi.fn();
    http.get('/api/patients').subscribe({ error: failed });
    requests.expectOne('/api/patients').flush({ code }, { status: 403, statusText: 'Forbidden' });
    expect(session.user()).toBe(user);
    expect(session.establishmentId()).toBe('c');
    expect(sessionStorage.getItem('gabineteflow.establishment')).toBe('c');
    expect(session.selectionRequired()).toBe(false);
    expect(router.navigate).not.toHaveBeenCalled();
    expect(failed).toHaveBeenCalledOnce();
    expect(failed.mock.calls[0][0].error.code).toBe(code);
    requests.expectNone('/api/patients');
  });
  it.each(['EstablishmentSelectionRequired'])('pede uma nova seleção para %s', (code) => {
    const session = TestBed.inject(Session);
    http.get('/api/patients').subscribe({ error: () => undefined });
    requests.expectOne('/api/patients').flush({ code }, { status: 403, statusText: 'Forbidden' });
    expect(session.user()).toBeNull();
    expect(session.selectionRequired()).toBe(true);
    expect(router.navigate).toHaveBeenCalledWith(['/estabelecimentos'], {
      queryParams: { returnUrl: '/agenda' },
    });
    requests.expectNone('/api/patients');
  });
  it.each([401, 403])('ignora falhas atrasadas de um estabelecimento anterior (%s)', (status) => {
    const session = TestBed.inject(Session);
    session.selectEstablishment('old');
    http.get('/api/patients').subscribe({ error: () => undefined });
    const previous = requests.expectOne('/api/patients');
    session.selectEstablishment('new');
    previous.flush({ code: 'EstablishmentSelectionRequired' }, { status, statusText: 'Denied' });
    expect(session.establishmentId()).toBe('new');
    expect(session.selectionRequired()).toBe(false);
    expect(router.navigate).not.toHaveBeenCalled();
  });
  it('partilha a restauração enquanto aplica o gabinete predefinido no arranque', async () => {
    const session = TestBed.inject(Session);
    const auth = TestBed.inject(Auth);
    session.setDefaultEstablishment(staff.clinicId, false);
    const first = auth.restore();
    expect(session.establishmentId()).toBe(staff.clinicId);
    const second = auth.restore();
    const me = requests.expectOne('/api/auth/me');
    expect(me.request.headers.get('X-Establishment-Id')).toBe(staff.clinicId);
    me.flush(staff);
    expect(await Promise.all([first, second])).toEqual([true, true]);
  });
  it('guarda o estabelecimento escolhido automaticamente pelo servidor ao restaurar a sessão', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const pending = auth.restore();
    requests.expectOne('/api/auth/me').flush({
      id: 'u',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'auto',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    expect(await pending).toBe(true);
    expect(session.establishmentId()).toBe('auto');
    expect(sessionStorage.getItem('gabineteflow.establishment')).toBe('auto');
    http.get('/api/patients').subscribe();
    const next = requests.expectOne('/api/patients');
    expect(next.request.headers.get('X-Establishment-Id')).toBe('auto');
    next.flush([]);
  });
  it('mostra o nome do operador sem expor um GUID nem atribuir registos de outro utilizador', () => {
    const session = TestBed.inject(Session);
    const id = '180e7555-f7a9-4d9b-b908-5590dfb51029';
    session.user.set({
      id,
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });
    expect(session.operatorName(id)).toBe('Ana');
    expect(session.operatorName('280e7555-f7a9-4d9b-b908-5590dfb51029')).toBe(
      'Operador não identificado',
    );
    expect(session.operatorName('Receção')).toBe('Receção');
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
  it('preserva o gabinete anterior quando a troca é recusada pela subscrição', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const user = {
      id: 'u',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'active',
      clinicName: 'Ativo',
      timeZone: 'Europe/Lisbon',
    };
    session.user.set(user);
    session.selectEstablishment('active');
    const pending = auth.selectEstablishment('expired').catch(() => undefined);
    const validation = requests.expectOne('/api/auth/me');
    expect(validation.request.headers.get('X-Establishment-Id')).toBe('expired');
    expect(session.user()).toBe(user);
    expect(session.establishmentId()).toBe('active');
    expect(sessionStorage.getItem('gabineteflow.establishment')).toBe('active');
    const reading = firstValueFrom(TestBed.inject(HttpClient).get('/api/patients/page'));
    const scopedRead = requests.expectOne('/api/patients/page');
    expect(scopedRead.request.headers.get('X-Establishment-Id')).toBe('active');
    scopedRead.flush([]);
    await reading;
    validation.flush(
      { code: 'SubscriptionRestricted', reason: 'SubscriptionExpired' },
      { status: 403, statusText: 'Forbidden' },
    );
    await pending;
    expect(session.user()).toBe(user);
    expect(session.establishmentId()).toBe('active');
  });
  it('ignora uma validação que só termina depois de limpar a sessão', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const pending = expect(auth.selectEstablishment('target')).rejects.toMatchObject({
      error: { code: 'WorkspaceAccessChanged' },
    });
    const request = requests.expectOne('/api/auth/me');
    auth.clearContext();
    request.flush({ id: 'user', clinicId: 'target' });
    await pending;
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
  });
  it('recupera de um predefinido com subscrição restrita escolhendo apenas opção autorizada', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.setDefaultEstablishment('expired');
    const pending = auth.restore();
    requests
      .expectOne('/api/auth/me')
      .flush(
        { code: 'SubscriptionRestricted', reason: 'SubscriptionExpired' },
        { status: 403, statusText: 'Forbidden' },
      );
    const directory = await vi.waitFor(() => requests.expectOne('/api/auth/establishments'));
    directory.flush([
      { id: 'active', organizationId: 'org', organizationName: 'Empresa', name: 'Ativo' },
    ]);
    const selection = await vi.waitFor(() => requests.expectOne('/api/auth/me'));
    expect(selection.request.headers.get('X-Establishment-Id')).toBe('active');
    selection.flush({
      id: 'u',
      roles: ['Admin'],
      clinicId: 'active',
      clinicName: 'Ativo',
      timeZone: 'Europe/Lisbon',
    });
    expect(await pending).toBe(true);
    expect(session.defaultEstablishmentId()).toBe('active');
    expect(session.user()?.clinicId).toBe('active');
  });
  it('envia GETs públicos anónimos sem contexto de equipa nem efeitos na sessão e preserva POST com CSRF', () => {
    const session = TestBed.inject(Session);
    const api = TestBed.inject(OnlineBookingApi);
    const user = {
      id: 'u',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'est-staff',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    };
    session.user.set(user);
    session.selectEstablishment('est-staff');

    const failed = vi.fn();
    api.home('clinica-a').subscribe({ error: failed });
    const homeReq = requests.expectOne('/api/public/booking/clinica-a/home');
    expect(homeReq.request.headers.has('X-Establishment-Id')).toBe(false);
    expect(homeReq.request.withCredentials).toBe(false);
    homeReq.flush({}, { status: 401, statusText: 'Unauthorized' });
    expect(failed).toHaveBeenCalledOnce();
    expect(session.user()).toBe(user);
    expect(session.establishmentId()).toBe('est-staff');
    expect(router.navigate).not.toHaveBeenCalled();

    api.privacy('clinica-a').subscribe();
    const privacyReq = requests.expectOne('/api/public/booking/clinica-a/privacy');
    expect(privacyReq.request.headers.has('X-Establishment-Id')).toBe(false);
    expect(privacyReq.request.withCredentials).toBe(false);
    privacyReq.flush({ privacyNotice: null });

    api
      .request(
        'clinica-a',
        {
          serviceId: 's1',
          practitionerId: null,
          startsAt: '2026-11-20T10:00:00Z',
          name: 'Cliente Teste',
          phone: '+351912345678',
          email: null,
          consent: true,
          website: '',
        },
        'idem-1',
      )
      .subscribe();
    requests.expectOne('/api/auth/csrf').flush({ token: 'csrf-public' });
    const postReq = requests.expectOne('/api/public/booking/clinica-a/requests');
    expect(postReq.request.headers.get('X-CSRF-TOKEN')).toBe('csrf-public');
    expect(postReq.request.headers.get('Idempotency-Key')).toBe('idem-1');
    postReq.flush({
      reference: 'REF-1',
      startsAt: '2026-11-20T10:00:00Z',
      endsAt: '2026-11-20T10:30:00Z',
      serviceName: 'Marcação',
      practitionerName: 'Ana',
    });
  });

  it('partilha um único GET /api/auth/csrf em escritas paralelas e pede novo token depois', () => {
    const first = vi.fn();
    const second = vi.fn();
    http.post('/api/patients', { name: 'A' }).subscribe(first);
    http.post('/api/services', { name: 'B' }).subscribe(second);

    const csrf = requests.expectOne('/api/auth/csrf');
    csrf.flush({ token: 'shared-csrf' });

    const reqA = requests.expectOne('/api/patients');
    const reqB = requests.expectOne('/api/services');
    expect(reqA.request.headers.get('X-CSRF-TOKEN')).toBe('shared-csrf');
    expect(reqB.request.headers.get('X-CSRF-TOKEN')).toBe('shared-csrf');
    reqA.flush({});
    reqB.flush({});
    expect(first).toHaveBeenCalledOnce();
    expect(second).toHaveBeenCalledOnce();

    http.post('/api/patients', { name: 'C' }).subscribe();
    requests.expectOne('/api/auth/csrf').flush({ token: 'next-csrf' });
    const reqC = requests.expectOne('/api/patients');
    expect(reqC.request.headers.get('X-CSRF-TOKEN')).toBe('next-csrf');
    reqC.flush({});
  });

  it('aborta uma escrita antes de a enviar quando /api/auth/csrf devolve outro operador', () => {
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'operator-1',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'clinic-x',
      clinicName: 'Gabinete X',
      timeZone: 'Europe/Lisbon',
    });
    session.selectEstablishment('clinic-x');

    const failed = vi.fn();
    http.post('/api/cash-register/movements', { amount: 10 }).subscribe({ error: failed });
    requests.expectOne('/api/auth/csrf').flush({ token: 'op2-csrf', userId: 'operator-2' });
    requests.expectNone('/api/cash-register/movements');

    expect(failed).toHaveBeenCalledOnce();
    expect(failed.mock.calls[0][0].status).toBe(401);
    expect(failed.mock.calls[0][0].error.code).toBe('SessionIdentityChanged');
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/entrar'], {
      queryParams: { returnUrl: '/agenda' },
    });
  });

  it('sincroniza bloqueio, logout e troca de conta recebidos de outro separador', () => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const op1 = {
      id: 'operator-1',
      name: 'ana',
      roles: ['Admin'],
      clinicId: 'clinic-x',
      clinicName: 'Gabinete X',
      timeZone: 'Europe/Lisbon',
    };
    session.user.set(op1);
    session.selectEstablishment('clinic-x');

    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.session-event',
        newValue: JSON.stringify({ id: 'ev-lock', senderId: 'other-tab', type: 'lock' }),
      }),
    );
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(JSON.parse(sessionStorage.getItem('gabineteflow.screen-lock') ?? 'null')).toEqual({
      username: 'ana',
      returnUrl: '/agenda',
      establishmentId: 'clinic-x',
    });
    expect(router.navigate).toHaveBeenCalledWith(['/bloqueado'], { replaceUrl: true });

    router.navigate.mockClear();
    session.user.set(op1);
    session.selectEstablishment('clinic-x');
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.session-event',
        newValue: JSON.stringify({
          id: 'ev-same-login',
          senderId: 'other-tab',
          type: 'login',
          userId: 'operator-1',
        }),
      }),
    );
    expect(session.user()).toBe(op1);
    expect(router.navigate).not.toHaveBeenCalled();

    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.session-event',
        newValue: JSON.stringify({
          id: 'ev-other-login',
          senderId: 'other-tab',
          type: 'login',
          userId: 'operator-2',
        }),
      }),
    );
    expect(session.user()).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });

    router.navigate.mockClear();
    session.user.set(op1);
    session.selectEstablishment('clinic-x');
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.session-event',
        newValue: JSON.stringify({ id: 'ev-logout', senderId: 'other-tab', type: 'logout' }),
      }),
    );
    expect(session.user()).toBeNull();
    expect(sessionStorage.getItem('gabineteflow.screen-lock')).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
  });

  const emitSessionEvent = (payload: Record<string, unknown>): void => {
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.session-event',
        newValue: JSON.stringify(payload),
      }),
    );
  };

  it.each([
    { url: '/bloqueado', state: 'empty', redirect: true },
    { url: '/assinar', state: 'empty', redirect: true },
    { url: '/estabelecimentos', state: 'empty', redirect: true },
    { url: '/agenda', state: 'locked', redirect: true },
    { url: '/agenda', state: 'signing', redirect: true },
    { url: '/entrar', state: 'locked', redirect: false },
    { url: '/lojas', state: 'signing', redirect: false },
    { url: '/g/loja', state: 'locked', redirect: false },
  ])('sincroniza a saída em $url sem utilizador local ($state)', ({ url, state, redirect }) => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    router.url = url;
    if (state === 'locked') saveScreenLockReturn(staff.name, '/agenda', 'c');
    if (state === 'signing') session.signingModeActive.set(true);
    emitSessionEvent({ id: 'exit', senderId: 'other-tab', type: 'logout' });
    expect(readScreenLockReturn()).toBeNull();
    expect(session.signingModeActive()).toBe(false);
    if (redirect) {
      expect(router.navigate).toHaveBeenCalledWith(['/entrar'], { replaceUrl: true });
    } else {
      expect(router.navigate).not.toHaveBeenCalled();
    }
  });

  it('sai de /assinar quando outro separador desbloqueia o tablet', () => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    session.signingModeActive.set(true);
    router.url = '/assinar';
    emitSessionEvent({ id: 'exit', senderId: 'other-tab', type: 'signing-mode', active: false });
    expect(session.signingModeActive()).toBe(false);
    expect(router.navigate).toHaveBeenCalledWith(['/hoje'], { replaceUrl: true });
    expect(broadcast).not.toHaveBeenCalled();
  });

  it.each(['login', 'perfil alterado', 'perfil válido', 'falha do perfil'])(
    'não encerra a nova sessão de outro separador durante a reautenticação (%s)',
    async (stage) => {
      const auth = TestBed.inject(Auth);
      const session = TestBed.inject(Session);
      const end = vi.spyOn(auth, 'endServerSession').mockResolvedValue(undefined);
      const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastReauthenticated');
      session.user.set(staff);
      session.reauthenticationRequired.set(true);
      const pending = expect(auth.reauthenticate('teste')).rejects.toMatchObject({
        error: { code: 'SessionIdentityChanged' },
      });
      requests.expectOne('/api/auth/csrf').flush({ token: 't' });
      const login = requests.expectOne('/api/auth/login');
      const otherLogin = { id: 'new', senderId: 'other-tab', type: 'login', userId: staff.id };
      if (stage === 'login') {
        emitSessionEvent(otherLogin);
        login.flush(null);
      } else {
        login.flush(null);
        await Promise.resolve();
        const me = requests.expectOne('/api/auth/me');
        emitSessionEvent(otherLogin);
        if (stage === 'falha do perfil') {
          me.flush({}, { status: 403, statusText: 'Forbidden' });
        } else {
          me.flush(stage === 'perfil alterado' ? { ...staff, id: 'other' } : staff);
        }
      }
      await pending;
      requests.expectNone('/api/auth/me');
      expect(end).not.toHaveBeenCalled();
      expect(broadcast).not.toHaveBeenCalled();
      expect(session.reauthenticationRequired()).toBe(true);
    },
  );

  it.each(['lock', 'logout', 'login'])(
    'descarta a restauração pendente ao receber %s antes de conhecer o utilizador',
    async (type) => {
      const auth = TestBed.inject(Auth);
      const session = TestBed.inject(Session);
      const pending = auth.restore();
      const me = requests.expectOne('/api/auth/me');
      emitSessionEvent({ id: 'change', senderId: 'other-tab', type, userId: 'other' });
      me.flush(staff);
      expect(await pending).toBe(false);
      expect(session.user()).toBeNull();
      expect(session.establishmentId()).toBeNull();
      expect(session.defaultEstablishmentId()).toBeNull();
      expect(session.selectionRequired()).toBe(false);
    },
  );

  it('ignora um 423 atrasado logo que se inicia a saída', async () => {
    const auth = TestBed.inject(Auth);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    const pending = auth.restore();
    const me = requests.expectOne('/api/auth/me');
    const logout = auth.logout();
    me.flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    expect(await pending).toBe(false);
    expect(broadcast).not.toHaveBeenCalled();
    expect(TestBed.inject(Session).signingModeActive()).toBe(false);
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/logout').flush(null);
    await logout;
  });

  it('ignora o 423 de uma saída ultrapassada por um novo login da mesma conta', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastSigningMode');
    session.user.set(staff);
    const pending = expect(auth.logout()).rejects.toMatchObject({ status: 423 });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    const logout = requests.expectOne('/api/auth/logout');
    emitSessionEvent({ id: 'new', senderId: 'other-tab', type: 'login', userId: staff.id });
    logout.flush({ code: 'SigningModeActive' }, { status: 423, statusText: 'Locked' });
    await pending;
    expect(session.user()).toBe(staff);
    expect(session.signingModeActive()).toBe(false);
    expect(router.navigate).not.toHaveBeenCalled();
    expect(broadcast).not.toHaveBeenCalled();
  });

  it('uma restauração antiga não substitui a conta de um login mais recente', async () => {
    const auth = TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    const pending = auth.restore();
    const old = requests.expectOne('/api/auth/me');
    const login = auth.login(staff.name, 'teste');
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/login').flush(null);
    await Promise.resolve();
    requests.expectOne('/api/auth/me').flush(staff);
    await login;

    old.flush({ ...staff, id: 'old', clinicId: 'old' });
    expect(await pending).toBe(false);
    expect(session.user()).toEqual(staff);
    expect(session.establishmentId()).toBe('c');
  });

  it('não escolhe um gabinete da lista recebida depois de limpar o contexto', async () => {
    const auth = TestBed.inject(Auth);
    const pending = auth.restore();
    requests
      .expectOne('/api/auth/me')
      .flush({ code: 'EstablishmentSelectionRequired' }, { status: 403, statusText: 'Forbidden' });
    const list = await vi.waitFor(() => requests.expectOne('/api/auth/establishments'));
    auth.clearContext();
    list.flush([{ id: staff.clinicId }]);
    expect(await pending).toBe(false);
    requests.expectNone('/api/auth/me');
    expect(TestBed.inject(Session).selectionRequired()).toBe(false);
  });

  it('não conclui o desbloqueio se outro separador bloquear enquanto o login decorre', async () => {
    const auth = TestBed.inject(Auth);
    const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastLogin');
    saveScreenLockReturn(staff.name, '/agenda', 'c');
    const login = expect(auth.login(staff.name, 'teste')).rejects.toMatchObject({
      error: { code: 'SessionIdentityChanged' },
    });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    const post = requests.expectOne('/api/auth/login');
    emitSessionEvent({ id: 'locked', senderId: 'other-tab', type: 'lock' });
    post.flush(null);
    await login;
    requests.expectNone('/api/auth/me');
    expect(readScreenLockReturn()).not.toBeNull();
    expect(broadcast).not.toHaveBeenCalled();
  });

  it('rejeita uma falha de seleção de um login ultrapassado como mudança de identidade', async () => {
    const auth = TestBed.inject(Auth);
    const login = expect(auth.login(staff.name, 'teste')).rejects.toMatchObject({
      error: { code: 'SessionIdentityChanged' },
    });
    requests.expectOne('/api/auth/csrf').flush({ token: 't' });
    requests.expectOne('/api/auth/login').flush(null);
    await Promise.resolve();
    const me = requests.expectOne('/api/auth/me');
    emitSessionEvent({ id: 'new', senderId: 'other-tab', type: 'login', userId: 'other' });
    me.flush({ code: 'EstablishmentSelectionRequired' }, { status: 403, statusText: 'Forbidden' });
    await login;
    requests.expectNone('/api/auth/establishments');
    expect(TestBed.inject(Session).selectionRequired()).toBe(false);
  });

  it.each([false, true])(
    'ignora /me atrasado no login sem aceitar nem difundir a conta (seleção automática %s)',
    async (fallback) => {
      const auth = TestBed.inject(Auth);
      const session = TestBed.inject(Session);
      const broadcast = vi.spyOn(TestBed.inject(SessionSync), 'broadcastLogin');
      const login = expect(auth.login(staff.name, 'teste')).rejects.toMatchObject({
        error: { code: 'SessionIdentityChanged' },
      });
      requests.expectOne('/api/auth/csrf').flush({ token: 't' });
      requests.expectOne('/api/auth/login').flush(null);
      await Promise.resolve();
      if (fallback) {
        requests
          .expectOne('/api/auth/me')
          .flush(
            { code: 'EstablishmentSelectionRequired' },
            { status: 403, statusText: 'Forbidden' },
          );
        const list = await vi.waitFor(() => requests.expectOne('/api/auth/establishments'));
        list.flush([{ id: staff.clinicId }]);
      }
      const me = await vi.waitFor(() => requests.expectOne('/api/auth/me'));
      emitSessionEvent({ id: 'new', senderId: 'other-tab', type: 'login', userId: 'other' });
      me.flush(staff);
      await login;
      expect(session.user()).toBeNull();
      expect(session.defaultEstablishmentId()).toBeNull();
      expect(session.selectionRequired()).toBe(false);
      expect(broadcast).not.toHaveBeenCalled();
    },
  );

  it('só desbloqueia após validar o acesso do mesmo utilizador ao gabinete local', async () => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.user.set(staff);
    session.selectEstablishment('c');
    session.reauthenticationRequired.set(true);

    emitSessionEvent({
      id: 'reauth-other',
      senderId: 'other-tab',
      type: 'reauthenticated',
      userId: 'outro-utilizador',
    });
    expect(session.reauthenticationRequired()).toBe(true);
    requests.expectNone('/api/auth/me');

    emitSessionEvent({
      id: 'reauth-same',
      senderId: 'other-tab',
      type: 'reauthenticated',
      userId: 'u',
    });
    expect(session.reauthenticationRequired()).toBe(true);
    const me = requests.expectOne('/api/auth/me');
    expect(me.request.headers.get('X-Establishment-Id')).toBe('c');
    me.flush({ ...staff, name: 'atualizado' });
    await Promise.resolve();
    expect(session.user()?.name).toBe('atualizado');
    expect(session.reauthenticationRequired()).toBe(false);
  });

  it.each(['outro gabinete', 'sem acesso', 'erro', 'novo login'])(
    'mantém o bloqueio quando a revalidação entre separadores falha (%s)',
    async (reason) => {
      TestBed.inject(Auth);
      const session = TestBed.inject(Session);
      session.user.set(staff);
      session.reauthenticationRequired.set(true);
      emitSessionEvent({
        id: 'reauth',
        senderId: 'other-tab',
        type: 'reauthenticated',
        userId: 'u',
      });
      const me = requests.expectOne('/api/auth/me');
      expect(me.request.headers.get('X-Establishment-Id')).toBe('c');
      if (reason === 'novo login') {
        emitSessionEvent({ id: 'new', senderId: 'other-tab', type: 'login', userId: 'u' });
        me.flush(staff);
      } else if (reason === 'erro') {
        me.flush({}, { status: 403, statusText: 'Forbidden' });
      } else if (reason === 'sem acesso') {
        me.flush({ ...staff, capabilities: [] });
      } else {
        me.flush({ ...staff, clinicId: 'other' });
      }
      await Promise.resolve();
      expect(session.user()).toBe(staff);
      expect(session.reauthenticationRequired()).toBe(true);
      expect(router.navigate).not.toHaveBeenCalled();
    },
  );

  it('activa o modo assinatura noutro separador e só redireciona fora de páginas públicas', () => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.user.set(staff);
    session.selectEstablishment('c');
    const cleared = vi.fn(() => session.signingModeActive());
    session.onContextCleared(cleared);
    router.url = '/agenda';

    emitSessionEvent({
      id: 'sign-staff',
      senderId: 'other-tab',
      type: 'signing-mode',
      active: true,
    });
    expect(cleared).toHaveReturnedWith(false);
    expect(session.user()).toBeNull();
    expect(session.establishmentId()).toBeNull();
    expect(session.signingModeActive()).toBe(true);
    expect(router.navigate).toHaveBeenCalledWith(['/assinar'], { replaceUrl: true });

    router.navigate.mockClear();
    router.url = '/g/showcase';
    emitSessionEvent({ id: 'exit', senderId: 'other-tab', type: 'signing-mode', active: false });
    expect(session.signingModeActive()).toBe(false);
    emitSessionEvent({
      id: 'sign-public-g',
      senderId: 'other-tab',
      type: 'signing-mode',
      active: true,
    });
    expect(session.signingModeActive()).toBe(true);
    expect(router.navigate).not.toHaveBeenCalled();

    router.url = '/marcar/clinica-x';
    session.signingModeActive.set(false);
    emitSessionEvent({
      id: 'sign-public-m',
      senderId: 'other-tab',
      type: 'signing-mode',
      active: true,
    });
    expect(session.signingModeActive()).toBe(true);
    expect(router.navigate).not.toHaveBeenCalled();
    router.url = '/agenda';
  });

  it('actualiza o estabelecimento predefinido sem mudar o estabelecimento activo', () => {
    TestBed.inject(Auth);
    const session = TestBed.inject(Session);
    session.selectEstablishment('est-active');

    emitSessionEvent({
      id: 'def-1',
      senderId: 'other-tab',
      type: 'default-establishment',
      establishmentId: 'est-default',
    });

    expect(session.defaultEstablishmentId()).toBe('est-default');
    expect(session.establishmentId()).toBe('est-active');
  });
});
