import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { routes } from '../../app.routes';
import { Auth, Session } from '../../core/auth';
import { saveScreenLockReturn } from '../../core/screen-lock-storage';
import { OnlineBookingApi } from './online-booking-api';

describe('Raiz pública (/)', () => {
  let router: Router;
  let session: Session;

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
  const stores = vi.fn<OnlineBookingApi['stores']>();

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    stores.mockReset().mockReturnValue(of({ stores: [store] }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        { provide: Auth, useValue: { restore: async () => session.user() !== null } },
        { provide: OnlineBookingApi, useValue: { stores } },
      ],
    });
    session = TestBed.inject(Session);
    router = TestBed.inject(Router);
  });

  it('envia o visitante sem sessão para /lojas quando há uma loja publicada', async () => {
    await router.navigateByUrl('/');

    expect(router.url).toBe('/lojas');
    expect(stores).toHaveBeenCalledOnce();
  });

  it('respeita o bloqueio antes de restaurar a sessão ou consultar as lojas', async () => {
    const restore = vi.spyOn(TestBed.inject(Auth), 'restore');
    saveScreenLockReturn('operador', '/agenda', 'a', 'Saída falhada');

    await router.navigateByUrl('/');

    expect(router.url).toBe('/bloqueado');
    expect(restore).not.toHaveBeenCalled();
    expect(stores).not.toHaveBeenCalled();
  });

  it('mantém o bloqueio recebido enquanto aguarda as lojas', async () => {
    stores.mockImplementationOnce(() => {
      saveScreenLockReturn('operador', '/agenda', 'a');
      return of({ stores: [store] });
    });

    await router.navigateByUrl('/');

    expect(router.url).toBe('/bloqueado');
  });

  it('envia o visitante sem sessão para /lojas quando há várias lojas publicadas', async () => {
    stores.mockReturnValue(of({ stores: [store, { ...store, slug: 'outra' }] }));

    await router.navigateByUrl('/');

    expect(router.url).toBe('/lojas');
  });

  it('envia o visitante para o login da equipa quando não há lojas publicadas', async () => {
    stores.mockReturnValue(of({ stores: [] }));

    await router.navigateByUrl('/');

    expect(router.url).toBe('/entrar?returnUrl=%2Fhoje');
    expect(stores).toHaveBeenCalledOnce();
  });

  it('envia o visitante para o login da equipa quando a leitura das lojas falha', async () => {
    stores.mockReturnValue(throwError(() => new Error('Erro')));

    await router.navigateByUrl('/');

    expect(router.url).toBe('/entrar?returnUrl=%2Fhoje');
    expect(stores).toHaveBeenCalledOnce();
  });

  it.each([
    ['/agenda', '/entrar?returnUrl=%2Fagenda'],
    ['/?returnUrl=/agenda', '/entrar?returnUrl=%2Fagenda'],
  ])('encaminha %s para %s sem consultar as lojas', async (url, destination) => {
    await router.navigateByUrl(url);

    expect(router.url).toBe(destination);
    expect(stores).not.toHaveBeenCalled();
  });

  it('encaminha um caminho inexistente pela raiz pública em vez do login da equipa', async () => {
    await router.navigateByUrl('/rota-inexistente');

    expect(router.url).toBe('/lojas');
    expect(stores).toHaveBeenCalledOnce();
  });

  it('mantém a sessão da equipa em /hoje sem consultar as lojas públicas', async () => {
    session.user.set({
      id: 'u',
      name: 'Ana',
      roles: ['Admin'],
      clinicId: 'c',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
    });

    await router.navigateByUrl('/');

    expect(router.url).toBe('/hoje');
    expect(stores).not.toHaveBeenCalled();
  });
});
