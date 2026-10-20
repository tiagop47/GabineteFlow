import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Auth } from '../../core/auth';
import { Establishments } from './establishments';

describe('Escolha de organização e gabinete', () => {
  const auth = {
    clearContext: vi.fn(),
    establishments: vi.fn(),
    selectEstablishment: vi.fn(),
  };
  const router = { navigate: vi.fn() };

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    vi.resetAllMocks();
    auth.selectEstablishment.mockResolvedValue(undefined);
    router.navigate.mockResolvedValue(true);
    TestBed.configureTestingModule({
      imports: [Establishments],
      providers: [
        { provide: Auth, useValue: auth },
        { provide: Router, useValue: router },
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
    await vi.waitFor(() => expect(router.navigate).toHaveBeenCalledWith(['/agenda']));
  });

  it('distingue gabinetes com o mesmo nome pertencentes a organizações diferentes', async () => {
    auth.establishments.mockResolvedValue([
      { id: 'a', organizationId: 'org-a', organizationName: 'Organização A', name: 'Sede' },
      { id: 'b', organizationId: 'org-b', organizationName: 'Organização B', name: 'Sede' },
    ]);
    const fixture = TestBed.createComponent(Establishments);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const buttons = (fixture.nativeElement as HTMLElement).querySelectorAll('li button');
    expect(buttons[0].textContent).toContain('Organização A');
    expect(buttons[1].textContent).toContain('Organização B');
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
