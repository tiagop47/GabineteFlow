import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { User } from '../core/models';
import { CommunicationAlerts } from './communication-alerts';

describe('Communication alerts', () => {
  const api = { communicationsHealth: vi.fn() };
  const operator: User = {
    id: 'alice',
    name: 'Ana Teste',
    roles: [],
    clinicId: 'clinic-a',
    clinicName: 'Gabinete A',
    timeZone: 'Europe/Lisbon',
    capabilities: ['Communications.Manage'],
    activeModules: ['Communications'],
  };

  function start(user: User | null = operator) {
    TestBed.configureTestingModule({
      imports: [CommunicationAlerts],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    const session = TestBed.inject(Session);
    session.establishmentId.set(user?.clinicId ?? null);
    session.user.set(user);
    const fixture = TestBed.createComponent(CommunicationAlerts);
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => {
    vi.resetAllMocks();
  });

  it('mostra o aviso e abre diretamente o histórico de envios', () => {
    api.communicationsHealth.mockReturnValue(
      of({ warnings: ['Saldo de SMS baixo: restam 3 créditos.'] }),
    );
    const fixture = start();
    expect(fixture.nativeElement.textContent).toContain('Saldo de SMS baixo');
    expect(fixture.nativeElement.querySelector('a')?.getAttribute('href')).toBe(
      '/comunicacoes?tab=logs',
    );
  });

  it('stays out of the way when all is well or the status cannot be read', () => {
    api.communicationsHealth.mockReturnValue(of({ warnings: [] }));
    expect(start().nativeElement.querySelector('[role="alert"]')).toBeNull();

    TestBed.resetTestingModule();
    api.communicationsHealth.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500 })),
    );
    expect(start().nativeElement.querySelector('[role="alert"]')).toBeNull();
  });

  it('never asks when the person cannot manage communications', () => {
    start({ ...operator, capabilities: [] });
    expect(api.communicationsHealth).not.toHaveBeenCalled();
  });

  it('renova o aviso ao mudar de gabinete, bloquear, desbloquear e iniciar outra sessão', () => {
    const previous = new Subject<{ warnings: string[] }>();
    api.communicationsHealth
      .mockReturnValueOnce(previous)
      .mockReturnValueOnce(of({ warnings: ['Aviso do gabinete B'] }))
      .mockReturnValueOnce(of({ warnings: ['Aviso após desbloquear'] }))
      .mockReturnValueOnce(of({ warnings: ['Aviso da nova sessão'] }));
    const fixture = start();
    const root = fixture.nativeElement as HTMLElement;
    const text = () => root.querySelector('[role="alert"]')?.textContent;
    const session = TestBed.inject(Session);
    previous.next({ warnings: ['Aviso do gabinete A'] });
    fixture.detectChanges();
    expect(text()).toContain('Aviso do gabinete A');

    const second = { ...operator, clinicId: 'clinic-b' };
    session.establishmentId.set(second.clinicId);
    session.user.set(second);
    fixture.detectChanges();
    previous.next({ warnings: ['Resposta tardia do gabinete A'] });
    fixture.detectChanges();
    expect(text()).toContain('Aviso do gabinete B');

    session.user.set(null);
    session.establishmentId.set(null);
    fixture.detectChanges();
    expect(text()).toBeUndefined();
    session.establishmentId.set(second.clinicId);
    session.user.set(second);
    fixture.detectChanges();
    expect(text()).toContain('Aviso após desbloquear');

    session.user.set(null);
    session.establishmentId.set(null);
    fixture.detectChanges();
    expect(text()).toBeUndefined();
    session.establishmentId.set(second.clinicId);
    session.user.set({ ...second, id: 'other-user' });
    fixture.detectChanges();
    expect(text()).toContain('Aviso da nova sessão');
  });
});
