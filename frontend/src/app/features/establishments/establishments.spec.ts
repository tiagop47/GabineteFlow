import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, Router } from '@angular/router';
import { Auth, Session } from '../../core/auth';
import { readScreenLockReturn, saveScreenLockReturn } from '../../core/screen-lock-storage';
import { Establishments } from './establishments';

describe('Escolha de gabinete', () => {
  const auth = {
    clearContext: vi.fn(),
    establishments: vi.fn(),
    selectEstablishment: vi.fn(),
    logout: vi.fn(),
  };
  const router = { navigate: vi.fn(), navigateByUrl: vi.fn() };
  const route = { snapshot: { queryParamMap: convertToParamMap({}) } };

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    vi.resetAllMocks();
    auth.selectEstablishment.mockResolvedValue(undefined);
    auth.logout.mockResolvedValue(undefined);
    router.navigate.mockResolvedValue(true);
    router.navigateByUrl.mockResolvedValue(true);
    route.snapshot.queryParamMap = convertToParamMap({});
    TestBed.configureTestingModule({
      imports: [Establishments],
      providers: [
        { provide: Auth, useValue: auth },
        { provide: Router, useValue: router },
        { provide: ActivatedRoute, useValue: route },
      ],
    });
  });

  it('volta ao bloqueio sem consultar nem selecionar gabinetes após uma saída falhada', () => {
    saveScreenLockReturn('operador', '/agenda', 'a', 'Sem ligação');
    TestBed.createComponent(Establishments);
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    expect(auth.establishments).not.toHaveBeenCalled();
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
    expect(readScreenLockReturn()?.notice).toBe('Sem ligação');
  });

  it('não abre automaticamente o gabinete se o ecrã bloquear durante a leitura', async () => {
    auth.establishments.mockResolvedValue([{ id: 'a', name: 'Sede' }]);
    const fixture = TestBed.createComponent(Establishments);
    saveScreenLockReturn('operador', '/agenda', 'a');
    await fixture.whenStable();
    expect(auth.establishments).toHaveBeenCalledOnce();
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
  });

  it('não grava nem abre o gabinete se o ecrã bloquear durante a seleção', async () => {
    const setDefault = vi.spyOn(TestBed.inject(Session), 'setDefaultEstablishment');
    auth.establishments.mockResolvedValue([{ id: 'a', name: 'Sede' }]);
    auth.selectEstablishment.mockImplementationOnce(async () => {
      saveScreenLockReturn('operador', '/agenda', 'a');
    });
    const fixture = TestBed.createComponent(Establishments);
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalledOnce());
    expect(router.navigateByUrl).toHaveBeenCalledWith('/bloqueado', { replaceUrl: true });
    expect(auth.selectEstablishment).toHaveBeenCalledWith('a');
    expect(setDefault).not.toHaveBeenCalled();
  });

  it('valida automaticamente o único gabinete autorizado antes de abrir a agenda', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(auth.clearContext).toHaveBeenCalledOnce();
    expect(auth.selectEstablishment).toHaveBeenCalledWith('a');
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalledWith('/hoje'));
  });

  it('abre O meu gabinete quando a conta não tem acesso à agenda, sem aviso de recusa', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
    ]);
    TestBed.inject(Session).user.set({ capabilities: ['Finance.Read'] } as never);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalledWith('/meu-gabinete'));
    expect(router.navigateByUrl).not.toHaveBeenCalledWith('/hoje');
  });

  it('regressa ao ecrã que exigiu a seleção em vez de sempre abrir o Hoje', async () => {
    route.snapshot.queryParamMap = convertToParamMap({ returnUrl: '/agenda' });
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalledWith('/agenda'));
  });

  it('ignora um destino externo e segue para o Hoje', async () => {
    route.snapshot.queryParamMap = convertToParamMap({ returnUrl: 'https://exemplo.pt/fora' });
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalledWith('/hoje'));
  });

  it('permite escolher entre os gabinetes da empresa', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-a', organizationName: 'Organização A', name: 'Filial' },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const buttons = (fixture.nativeElement as HTMLElement).querySelectorAll('li button');
    expect(buttons[0].textContent).toContain('Sede');
    expect(buttons[1].textContent).toContain('Filial');
    expect(auth.selectEstablishment).not.toHaveBeenCalled();
    (buttons[1] as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(auth.selectEstablishment).toHaveBeenCalledWith('b');
  });

  it('mantém o utilizador fora da agenda se a autorização do gabinete falhar', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
    ]);
    auth.selectEstablishment.mockRejectedValue(new Error('Acesso revogado'));
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect((fixture.nativeElement as HTMLElement).querySelector('[role="alert"]')).not.toBeNull();
    });
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('durante a leitura anuncia a carga com marcadores e sem estado vazio', () => {
    auth.establishments.mockReturnValue(new Promise(() => undefined));
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[role="status"]')?.textContent).toContain('A carregar gabinetes.');
    expect(el.querySelector('[data-testid="establishments-loading"] gf-skeleton')).not.toBeNull();
    expect(el.querySelector('gf-empty-state')).toBeNull();
    expect(el.textContent).not.toContain('GABINETEFLOW');
  });

  it('distingue a falha de leitura do estado vazio e permite tentar novamente', async () => {
    auth.establishments.mockRejectedValueOnce(new Error('Sem ligação'));
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[role="alert"]')).not.toBeNull();
    expect(el.querySelector('gf-empty-state')).toBeNull();

    auth.establishments.mockResolvedValueOnce([]);
    Array.from(el.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Tentar novamente'))!
      .click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(auth.establishments).toHaveBeenCalledTimes(2);
    expect(el.querySelector('[role="alert"]')).toBeNull();
    expect(el.querySelector('gf-empty-state')?.textContent).toContain('Sem gabinetes ativos');
  });

  it('apresenta ecrã de conta suspensa com email de contacto quando todos os gabinetes estão suspensos', async () => {
    auth.establishments.mockResolvedValue([
      {
        id: 'a',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Sede',
        operational: false,
      },
      {
        id: 'b',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Porto',
        operational: false,
      },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Conta suspensa');
    expect(el.textContent).toContain('suporte@gabineteflow.pt');
    expect(el.querySelector('ul')).toBeNull();
  });

  it('mostra erro e nova tentativa no ecrã suspenso quando terminar sessão falha', async () => {
    auth.establishments.mockResolvedValue([
      {
        id: 'a',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Sede',
        operational: false,
      },
      {
        id: 'b',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Porto',
        operational: false,
      },
    ]);
    auth.logout.mockRejectedValueOnce(new Error('Sem ligação'));
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    const logoutButton = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Terminar sessão'),
    )!;
    logoutButton.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(el.querySelector('[role="alert"]')).not.toBeNull();
    const retry = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeTruthy();

    retry.click();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigate).toHaveBeenCalledWith(['/entrar']));
    expect(auth.logout).toHaveBeenCalledTimes(2);
  });

  it('mostra «A abrir…» no gabinete escolhido enquanto a seleção está pendente', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-a', organizationName: 'Organização A', name: 'Filial' },
    ]);
    let release!: () => void;
    auth.selectEstablishment.mockReturnValue(
      new Promise<void>((resolve) => {
        release = resolve;
      }),
    );
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const items = Array.from(el.querySelectorAll('li'));
    (items[1].querySelector('button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(items[1].textContent).toContain('A abrir…');
    expect(items[0].textContent).not.toContain('A abrir…');

    release();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigateByUrl).toHaveBeenCalled());
  });

  it('o retry do ecrã normal repete o logout que falhou, não a leitura de gabinetes', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-a', organizationName: 'Organização A', name: 'Filial' },
    ]);
    auth.logout.mockRejectedValueOnce(new Error('Sem ligação'));
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    const logoutButton = Array.from(el.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Terminar sessão'),
    )!;
    logoutButton.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(el.querySelector('[role="alert"]')).not.toBeNull();

    Array.from(el.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Tentar novamente'))!
      .click();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigate).toHaveBeenCalledWith(['/entrar']));
    expect(auth.logout).toHaveBeenCalledTimes(2);
    expect(auth.establishments).toHaveBeenCalledTimes(1);
  });

  it('anuncia «A terminar sessão» durante o logout em vez de «A abrir o gabinete»', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-a', organizationName: 'Organização A', name: 'Filial' },
    ]);
    let release!: () => void;
    auth.logout.mockReturnValue(
      new Promise<void>((resolve) => {
        release = resolve;
      }),
    );
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    Array.from(el.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Terminar sessão'))!
      .click();
    fixture.detectChanges();

    expect(el.querySelector('[role="status"]')?.textContent).toContain('A terminar sessão.');
    expect(el.querySelector('[role="status"]')?.textContent).not.toContain('A abrir o gabinete.');

    release();
    await fixture.whenStable();
  });

  it('no ecrã suspenso a única ação de sessão mostra estado ocupado e repete o logout', async () => {
    auth.establishments.mockResolvedValue([
      {
        id: 'a',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Sede',
        operational: false,
      },
      {
        id: 'b',
        organizationId: 'org-a',
        organizationName: 'Organização A',
        name: 'Porto',
        operational: false,
      },
    ]);
    let release!: () => void;
    auth.logout.mockReturnValue(
      new Promise<void>((resolve) => {
        release = resolve;
      }),
    );
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    const sessionButtons = () =>
      Array.from(el.querySelectorAll('button')).filter((b) =>
        /sessão|Tentar novamente/i.test(b.textContent ?? ''),
      );
    expect(sessionButtons()).toHaveLength(1);
    sessionButtons()[0].click();
    fixture.detectChanges();

    expect(sessionButtons()).toHaveLength(1);
    expect(sessionButtons()[0].textContent).toContain('A terminar sessão…');
    expect((sessionButtons()[0] as HTMLButtonElement).disabled).toBe(true);

    release();
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigate).toHaveBeenCalledWith(['/entrar']));
  });

  it('ignora um segundo logout enquanto o primeiro está pendente', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-a', organizationName: 'Organização A', name: 'Filial' },
    ]);
    let release!: () => void;
    auth.logout.mockReturnValue(
      new Promise<void>((resolve) => {
        release = resolve;
      }),
    );
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const instance = fixture.componentInstance;

    const first = instance['logout']();
    const second = instance['logout']();
    expect(auth.logout).toHaveBeenCalledTimes(1);

    release();
    await first;
    await second;
    await fixture.whenStable();
    await vi.waitFor(() => expect(router.navigate).toHaveBeenCalledWith(['/entrar']));
    expect(auth.logout).toHaveBeenCalledTimes(1);
  });
});
