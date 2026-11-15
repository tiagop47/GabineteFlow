import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Auth, Session } from './auth';
import { ScreenLock } from './screen-lock';

describe('Bloqueio do ecrã', () => {
  const auth = { clearContext: vi.fn(), endServerSession: vi.fn() };
  const router = { url: '/agenda?dia=2030-01-07', navigateByUrl: vi.fn() };
  beforeEach(() => {
    sessionStorage.clear();
    auth.clearContext.mockReset();
    auth.endServerSession.mockReset().mockResolvedValue(undefined);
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

  it('esconde o gabinete e abre o bloqueio sem esperar pela resposta do servidor', async () => {
    // A slow or unreachable server must never keep the workspace on screen.
    auth.endServerSession.mockImplementation(() => new Promise(() => undefined));
    const lock = TestBed.inject(ScreenLock);
    await expect(lock.lock()).resolves.toBeUndefined();
    expect(auth.clearContext).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    expect(lock.read()).toEqual({
      username: 'operador',
      returnUrl: router.url,
      establishmentId: 'clinic',
    });
    expect(auth.clearContext.mock.invocationCallOrder[0]).toBeLessThan(
      router.navigateByUrl.mock.invocationCallOrder[0],
    );
  });

  it('mantém o bloqueio quando o servidor não confirma o fim da sessão', async () => {
    auth.endServerSession.mockRejectedValue(new Error('Sem ligação'));
    const lock = TestBed.inject(ScreenLock);
    await expect(lock.lock()).resolves.toBeUndefined();
    expect(auth.clearContext).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    expect(lock.read()).not.toBeNull();
  });
});
