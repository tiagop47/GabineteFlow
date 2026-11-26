import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import {
  ActivatedRouteSnapshot,
  provideRouter,
  Router,
  RouterStateSnapshot,
  UrlTree,
} from '@angular/router';
import { Session } from '../../core/auth';
import { rootLanding } from './root-landing';

describe('Raiz pública (/)', () => {
  let http: HttpTestingController;

  const store = {
    slug: 'loja-lousada',
    name: 'Loja Lousada',
    addressLine: null,
    postalCode: null,
    city: 'Lousada',
    phone: null,
    coverImageUrl: null,
    bookingEnabled: true,
  };

  const run = () =>
    TestBed.runInInjectionContext(() =>
      rootLanding({} as ActivatedRouteSnapshot, { url: '/' } as RouterStateSnapshot),
    );

  const denySession = () =>
    http.expectOne('/api/auth/me').flush({}, { status: 401, statusText: 'Unauthorized' });

  const storesRequest = () => vi.waitFor(() => http.expectOne('/api/public/stores'));

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('envia o visitante sem sessão para /lojas quando há uma loja publicada', async () => {
    const pending = run();
    denySession();
    (await storesRequest()).flush({ stores: [store] });

    const result = await pending;
    expect(result).toBeInstanceOf(UrlTree);
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe('/lojas');
  });

  it('envia o visitante sem sessão para /lojas quando há várias lojas publicadas', async () => {
    const pending = run();
    denySession();
    (await storesRequest()).flush({ stores: [store, { ...store, slug: 'outra' }] });

    const result = await pending;
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe('/lojas');
  });

  it('cai em /entrar quando não há lojas publicadas', async () => {
    const pending = run();
    denySession();
    (await storesRequest()).flush({ stores: [] });
    const second = await vi.waitFor(() => http.expectOne('/api/auth/me'));
    second.flush({}, { status: 401, statusText: 'Unauthorized' });

    const result = await pending;
    const url = TestBed.inject(Router).serializeUrl(result as UrlTree);
    expect(url.startsWith('/entrar')).toBe(true);
    expect(url).toContain('returnUrl');
  });

  it('cai em /entrar quando a leitura das lojas falha', async () => {
    const pending = run();
    denySession();
    (await storesRequest()).flush('erro', { status: 500, statusText: 'Erro' });
    const second = await vi.waitFor(() => http.expectOne('/api/auth/me'));
    second.flush({}, { status: 401, statusText: 'Unauthorized' });

    const result = await pending;
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toContain('/entrar');
  });

  it('preserva o returnUrl da raiz no fluxo da equipa em vez de /lojas', async () => {
    const pending = TestBed.runInInjectionContext(() =>
      rootLanding(
        {} as ActivatedRouteSnapshot,
        { url: '/?returnUrl=%2Fagenda' } as RouterStateSnapshot,
      ),
    );
    denySession();

    const result = await pending;
    const url = TestBed.inject(Router).serializeUrl(result as UrlTree);
    expect(url.startsWith('/entrar')).toBe(true);
    expect(decodeURIComponent(url)).toContain('returnUrl=/agenda');
    http.expectNone('/api/public/stores');
  });

  it('não desvia rotas internas nem URLs erradas para a página pública', async () => {
    const pending = TestBed.runInInjectionContext(() =>
      rootLanding(
        {} as ActivatedRouteSnapshot,
        { url: '/rota-inexistente' } as RouterStateSnapshot,
      ),
    );
    denySession();

    const result = await pending;
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toContain('/entrar');
    http.expectNone('/api/public/stores');
  });

  it('mantém a sessão da equipa sem consultar as lojas públicas', async () => {
    TestBed.inject(Session).user.set({
      id: 'u',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });

    const result = await run();

    expect(result).toBe(true);
    http.expectNone('/api/public/stores');
    http.expectNone('/api/auth/me');
  });
});
