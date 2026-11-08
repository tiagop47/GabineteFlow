import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, Router } from '@angular/router';
import { Auth } from '../../core/auth';
import { Establishments } from './establishments';

describe('Escolha de gabinete', () => {
  const auth = {
    clearContext: vi.fn(),
    establishments: vi.fn(),
    selectEstablishment: vi.fn(),
  };
  const router = { navigate: vi.fn(), navigateByUrl: vi.fn() };
  const route = { snapshot: { queryParamMap: convertToParamMap({}) } };

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    vi.resetAllMocks();
    auth.selectEstablishment.mockResolvedValue(undefined);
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
});
