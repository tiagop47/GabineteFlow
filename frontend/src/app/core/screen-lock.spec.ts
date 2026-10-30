import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Auth, Session } from './auth';
import { ScreenLock } from './screen-lock';

describe('Bloqueio do ecrã', () => {
  const auth = { logout: vi.fn() };
  const router = { url: '/agenda?dia=2030-01-07', navigateByUrl: vi.fn() };
  beforeEach(() => {
    sessionStorage.clear();
    auth.logout.mockReset().mockResolvedValue(undefined);
    router.navigateByUrl.mockReset().mockResolvedValue(true);
    TestBed.configureTestingModule({
      providers: [
        { provide: Auth, useValue: auth },
        { provide: Router, useValue: router },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'operador',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
  });
  afterEach(() => sessionStorage.clear());

  it('termina o acesso no servidor antes de abrir o bloqueio e guarda só o contexto de regresso', async () => {
    const lock = TestBed.inject(ScreenLock);
    await lock.lock();
    expect(auth.logout).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    expect(lock.read()).toEqual({
      username: 'operador',
      returnUrl: router.url,
      establishmentId: 'clinic',
    });
    expect(auth.logout.mock.invocationCallOrder[0]).toBeLessThan(
      router.navigateByUrl.mock.invocationCallOrder[0],
    );
  });

  it('não apresenta um falso bloqueio se não conseguir terminar o acesso no servidor', async () => {
    auth.logout.mockRejectedValue(new Error('Sem ligação'));
    const lock = TestBed.inject(ScreenLock);
    await expect(lock.lock()).rejects.toThrow('Sem ligação');
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(lock.read()).toBeNull();
  });
});
