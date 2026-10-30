import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { ScreenLock } from '../../core/screen-lock';
import { ScreenLockPage } from './screen-lock';

describe('Desbloquear o ecrã', () => {
  const account = { username: 'operador', returnUrl: '/pacientes', establishmentId: 'clinic' };
  const auth = { login: vi.fn(), selectEstablishment: vi.fn() };
  const lock = { read: () => account, clear: vi.fn() };
  const router = { navigateByUrl: vi.fn() };
  beforeEach(() => {
    vi.clearAllMocks();
    TestBed.configureTestingModule({
      imports: [ScreenLockPage],
      providers: [
        { provide: Auth, useValue: auth },
        { provide: ScreenLock, useValue: lock },
        { provide: Router, useValue: router },
      ],
    });
    auth.login.mockResolvedValue(undefined);
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'operador',
      roles: ['Reception'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'UTC',
    });
  });
  function mount() {
    const fixture = TestBed.createComponent(ScreenLockPage);
    fixture.detectChanges();
    const input = fixture.nativeElement.querySelector('input');
    input.value = 'Example123';
    input.dispatchEvent(new Event('input'));
    return fixture;
  }
  it('pede autenticação e regressa ao ecrã anterior quando a palavra-passe é aceite', async () => {
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(auth.login).toHaveBeenCalledWith('operador', 'Example123');
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/pacientes', { replaceUrl: true });
    expect(fixture.nativeElement.querySelector('input').value).toBe('');
  });
  it('mantém o bloqueio e limpa a palavra-passe quando a autenticação falha', async () => {
    auth.login.mockRejectedValue({ status: 401 });
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(lock.clear).not.toHaveBeenCalled();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('input').value).toBe('');
    expect(fixture.nativeElement.querySelector('[role=alert]')).not.toBeNull();
  });
});
