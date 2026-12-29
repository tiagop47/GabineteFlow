import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { LockedAccount, ScreenLock } from '../../core/screen-lock';
import { ScreenLockPage } from './screen-lock';

describe('Desbloquear o ecrã', () => {
  const account: LockedAccount = {
    username: 'operador',
    returnUrl: '/pacientes',
    establishmentId: 'clinic',
  };
  const auth = { login: vi.fn(), selectEstablishment: vi.fn(), endServerSession: vi.fn() };
  const lock = { read: () => account, clear: vi.fn() };
  const router = { navigateByUrl: vi.fn() };
  beforeEach(() => {
    vi.clearAllMocks();
    router.navigateByUrl.mockResolvedValue(true);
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
  it('mantém o bloqueio e a palavra-passe quando a autenticação falha', async () => {
    auth.login.mockRejectedValue({ status: 401 });
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(lock.clear).not.toHaveBeenCalled();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('input').value).toBe('Example123');
    expect(fixture.nativeElement.querySelector('[role=alert]')).not.toBeNull();
  });
  it('liberta o bloqueio e pede a escolha de gabinete quando a sessão a exige', async () => {
    TestBed.inject(Session).selectionRequired.set(true);
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/estabelecimentos');
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
  });
  it('seleciona o gabinete do bloqueio antes de regressar ao ecrã anterior', async () => {
    vi.spyOn(lock, 'read').mockReturnValue({ ...account, establishmentId: 'clinic-b' });
    const session = TestBed.inject(Session);
    session.user.update((user) => user && { ...user, clinicId: 'clinic-a' });
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(auth.selectEstablishment).toHaveBeenCalledWith('clinic-b');
    expect(auth.selectEstablishment.mock.invocationCallOrder[0]).toBeLessThan(
      router.navigateByUrl.mock.invocationCallOrder[0],
    );
    expect(router.navigateByUrl).toHaveBeenCalledWith('/pacientes', { replaceUrl: true });
    expect(lock.clear).toHaveBeenCalledOnce();
  });
  it('encaminha para a escolha de gabinetes quando o gabinete guardado foi revogado', async () => {
    const session = TestBed.inject(Session);
    session.user.update((user) => user && { ...user, clinicId: 'outro-gabinete' });
    auth.selectEstablishment.mockRejectedValue({ status: 403 });
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(auth.selectEstablishment).toHaveBeenCalledWith('clinic');
    expect(router.navigateByUrl).toHaveBeenCalledWith('/estabelecimentos');
  });
  it('recupera com o ecrã inicial quando a navegação de regresso é cancelada', async () => {
    router.navigateByUrl.mockImplementation((url: string) => Promise.resolve(url !== '/pacientes'));
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/pacientes', { replaceUrl: true });
    expect(router.navigateByUrl).toHaveBeenCalledWith('/hoje', { replaceUrl: true });
    expect(fixture.nativeElement.querySelector('[role=alert]')).toBeNull();
  });
  it('oferece recarregar quando a navegação rejeita em vez de devolver falso', async () => {
    router.navigateByUrl.mockRejectedValue(new Error('chunk em falta'));
    const fixture = mount();
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/hoje', { replaceUrl: true });
    const alert = (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>('[role=alert]');
    expect(alert?.textContent).toContain('Recarregue a página');
    expect(alert?.querySelector('button')?.textContent).toContain('Recarregar página');
  });
  it('mostra recuperação explícita quando nem a navegação de recurso funciona', async () => {
    router.navigateByUrl.mockResolvedValue(false);
    const fixture = mount();
    const reload = vi
      .spyOn(fixture.componentInstance as unknown as { reloadPage(): void }, 'reloadPage')
      .mockImplementation(() => {});
    await fixture.componentInstance.unlock();
    fixture.detectChanges();
    const alert = (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>('[role=alert]');
    expect(alert?.textContent).toContain('Recarregue a página');
    const recovery = Array.from(alert!.querySelectorAll<HTMLButtonElement>('button')).find(
      (button) => button.textContent?.includes('Recarregar página'),
    ) as HTMLButtonElement;
    expect(recovery).toBeDefined();
    recovery.click();
    expect(reload).toHaveBeenCalledOnce();
  });
  it('avisa no bloqueio que a sessão no servidor pode continuar aberta após uma saída falhada', () => {
    const notice = 'Não foi possível terminar a sessão no servidor.';
    vi.spyOn(lock, 'read').mockReturnValueOnce({ ...account, notice });
    const fixture = mount();
    const alert = fixture.nativeElement.querySelector('gf-alert') as HTMLElement | null;
    expect(alert?.textContent).toContain(notice);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).toBeNull();
  });
  it('permite trocar de conta sem repetir a saída num bloqueio normal', async () => {
    vi.spyOn(lock, 'read').mockReturnValueOnce(account);
    await mount().componentInstance.switchAccount();
    expect(auth.endServerSession).not.toHaveBeenCalled();
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/entrar', { replaceUrl: true });
  });
  it('mantém o bloqueio se a saída voltar a falhar e permite repetir a troca de conta', async () => {
    vi.spyOn(lock, 'read').mockReturnValueOnce({ ...account, notice: 'Saída falhada' });
    auth.endServerSession
      .mockRejectedValueOnce(new HttpErrorResponse({ status: 503 }))
      .mockResolvedValueOnce(undefined);
    const fixture = mount();
    await fixture.componentInstance.switchAccount();
    fixture.detectChanges();
    expect(lock.clear).not.toHaveBeenCalled();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('[role=alert]')?.textContent).toContain(
      'Não foi possível terminar a sessão',
    );

    const retry = fixture.componentInstance.switchAccount();
    expect(lock.clear).not.toHaveBeenCalled();
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    await retry;
    expect(auth.endServerSession).toHaveBeenCalledTimes(2);
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/entrar', { replaceUrl: true });
  });
  it('aceita 401 como sessão já encerrada e bloqueia tentativas simultâneas', async () => {
    vi.spyOn(lock, 'read').mockReturnValueOnce({ ...account, notice: 'Saída falhada' });
    auth.endServerSession.mockRejectedValueOnce(new HttpErrorResponse({ status: 401 }));
    const page = mount().componentInstance;
    await Promise.all([page.switchAccount(), page.switchAccount(), page.unlock()]);
    expect(auth.login).not.toHaveBeenCalled();
    expect(auth.endServerSession).toHaveBeenCalledOnce();
    expect(lock.clear).toHaveBeenCalledOnce();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/entrar', { replaceUrl: true });
  });
  it('foca o campo da palavra-passe ao abrir o bloqueio', async () => {
    const fixture = mount();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('input'));
  });
});
