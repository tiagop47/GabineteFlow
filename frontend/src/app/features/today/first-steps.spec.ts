import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { User } from '../../core/models';
import { FirstSteps } from './first-steps';

describe('FirstSteps', () => {
  const api = { services: vi.fn(), practitioners: vi.fn() };
  const leader: User = {
    id: 'leader',
    name: 'Ana',
    roles: ['Admin'],
    organizationRole: 'Leader',
    capabilities: ['Team.Manage'],
    clinicId: 'clinic',
    clinicName: 'Loja',
    timeZone: 'Europe/Lisbon',
  };

  beforeEach(() => {
    api.services.mockReset().mockReturnValue(of([]));
    api.practitioners.mockReset().mockReturnValue(of([]));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set(leader);
  });

  function render() {
    const fixture = TestBed.createComponent(FirstSteps);
    fixture.detectChanges();
    return { fixture, page: fixture.nativeElement as HTMLElement };
  }
  const links = (page: HTMLElement) =>
    Array.from(page.querySelectorAll('a')).map((link) => link.getAttribute('href'));

  it('indica o que falta com ligação direta e sem tornar os horários obrigatórios', () => {
    const { page } = render();
    expect(page.textContent).toContain('0 de 2 concluídos');
    expect(links(page)).toEqual(['/configuracao?tab=servicos', '/funcionarios']);
    expect(page.textContent).toContain('Os horários são opcionais');
  });

  it('só conta registos ativos e desaparece quando está tudo pronto', () => {
    api.services.mockReturnValue(of([{ id: 's', active: true }]));
    api.practitioners.mockReturnValue(of([{ id: 'p', active: false }]));
    const { page } = render();
    expect(page.textContent).toContain('1 de 2 concluídos');
    expect(links(page)).toEqual(['/funcionarios']);

    api.practitioners.mockReturnValue(of([{ id: 'p', active: true }]));
    expect(render().page.textContent?.trim()).toBe('');
  });

  it('não lê nem mostra nada a quem não pode configurar', () => {
    TestBed.inject(Session).user.set({
      ...leader,
      roles: ['Reception'],
      organizationRole: undefined,
      capabilities: [],
    });
    expect(render().page.textContent?.trim()).toBe('');
    expect(api.services).not.toHaveBeenCalled();
  });

  it('não afirma que falta algo quando a leitura falha', () => {
    api.practitioners.mockReturnValue(throwError(() => new Error('503')));
    expect(render().page.textContent?.trim()).toBe('');
  });

  it('ignora a resposta do gabinete anterior', () => {
    const previous = new Subject<unknown[]>();
    api.services.mockReturnValueOnce(previous).mockReturnValue(of([{ id: 's', active: true }]));
    api.practitioners.mockReturnValue(of([{ id: 'p', active: true }]));
    const { fixture, page } = render();

    TestBed.inject(Session).establishmentId.set('other');
    fixture.detectChanges();
    previous.next([]);
    previous.complete();
    fixture.detectChanges();
    expect(page.textContent?.trim()).toBe('');
  });
});
