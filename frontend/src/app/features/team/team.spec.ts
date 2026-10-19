import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { Auth } from '../../core/auth';
import { Session } from '../../core/auth';
import { TeamApi } from '../../core/team-api';
import { Team } from './team';

describe('Equipa e Gabinetes da organização', () => {
  const mockTeamApi = {
    list: vi.fn(),
    ensureLeaderMember: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    assign: vi.fn(),
    revoke: vi.fn(),
    createEstablishment: vi.fn(),
    establishments: vi.fn(),
    updateEstablishment: vi.fn(),
  };

  const mockAuth = {
    establishments: vi.fn(),
  };

  const mockSession = {
    user: signal({
      id: 'usr-1',
      name: 'Líder Geral',
      roles: ['Admin'],
      clinicId: 'est-1',
      clinicName: 'Gabinete Principal',
      organizationId: 'org-1',
      organizationRole: 'Leader',
      capabilities: ['Team.Manage'],
    }),
  };

  beforeEach(() => {
    vi.resetAllMocks();
    mockTeamApi.ensureLeaderMember.mockReturnValue(of({}));
    mockTeamApi.list.mockReturnValue(
      of({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 1 }),
    );
    mockTeamApi.establishments.mockReturnValue(
      of([
        {
          id: 'est-1',
          organizationId: 'org-1',
          name: 'Gabinete Principal',
          timeZone: 'Europe/Lisbon',
          active: true,
        },
      ]),
    );

    TestBed.configureTestingModule({
      imports: [Team],
      providers: [
        { provide: TeamApi, useValue: mockTeamApi },
        { provide: Auth, useValue: mockAuth },
        { provide: Session, useValue: mockSession },
      ],
    });
  });

  it('carrega os gabinetes da organização e membros ao iniciar', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(mockTeamApi.list).toHaveBeenCalledWith('', 1);
    expect(mockTeamApi.ensureLeaderMember).toHaveBeenCalledOnce();
    expect(mockTeamApi.establishments).toHaveBeenCalled();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Gabinete Principal');
    expect(compiled.textContent).toContain('Gabinete em uso');
  });

  it('permite criar um novo gabinete para a organização', async () => {
    mockTeamApi.createEstablishment.mockReturnValue(
      of({
        id: 'est-2',
        organizationId: 'org-1',
        name: 'Gabinete Porto',
        timeZone: 'Europe/Lisbon',
        active: true,
        createdAt: new Date().toISOString(),
      }),
    );
    mockTeamApi.establishments
      .mockReturnValueOnce(
        of([
          {
            id: 'est-1',
            organizationId: 'org-1',
            name: 'Gabinete Principal',
            timeZone: 'Europe/Lisbon',
            active: true,
          },
        ]),
      )
      .mockReturnValueOnce(
        of([
          {
            id: 'est-1',
            organizationId: 'org-1',
            name: 'Gabinete Principal',
            timeZone: 'Europe/Lisbon',
            active: true,
          },
          {
            id: 'est-2',
            organizationId: 'org-1',
            name: 'Gabinete Porto',
            timeZone: 'Europe/Lisbon',
            active: true,
          },
        ]),
      );

    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();

    const instance = fixture.componentInstance;
    instance['establishmentForm'].controls.name.setValue('Gabinete Porto');
    instance['establishmentForm'].controls.timeZone.setValue('Europe/Lisbon');

    await instance['createEstablishment']();
    fixture.detectChanges();

    expect(mockTeamApi.createEstablishment).toHaveBeenCalledWith({
      name: 'Gabinete Porto',
      timeZone: 'Europe/Lisbon',
    });
    expect(mockTeamApi.establishments).toHaveBeenCalledTimes(2);
    expect(instance['notice']()).toContain('Gabinete "Gabinete Porto" criado com sucesso');
  });

  it('não submete criação de gabinete se o nome estiver vazio', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();

    const instance = fixture.componentInstance;
    instance['establishmentForm'].controls.name.setValue('');

    await instance['createEstablishment']();
    expect(mockTeamApi.createEstablishment).not.toHaveBeenCalled();
    expect(instance['establishmentForm'].invalid).toBe(true);
  });

  it('cria conta com palavra-passe e gabinete inicial no mesmo pedido', async () => {
    const member = {
      id: 'member',
      name: 'Ana',
      username: 'ana',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };
    mockTeamApi.create.mockReturnValue(of(member));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['createForm'].patchValue({
      name: 'Ana',
      username: 'ana',
      password: 'InitialPassword123!',
    });
    await instance['create']();
    expect(mockTeamApi.create).toHaveBeenCalledWith({
      name: 'Ana',
      username: 'ana',
      email: '',
      password: 'InitialPassword123!',
      establishmentId: 'est-1',
      transferBufferMinutes: 0,
    });
    expect(instance['createForm'].controls.password.value).toBe('');
    expect(mockTeamApi.assign).not.toHaveBeenCalled();
  });

  it('mostra gabinete suspenso e permite reativação', async () => {
    const suspended = {
      id: 'est-2',
      organizationId: 'org-1',
      name: 'Gabinete Porto',
      timeZone: 'Europe/Lisbon',
      active: false,
      createdAt: '',
    };
    mockTeamApi.establishments.mockReturnValue(of([suspended]));
    mockTeamApi.updateEstablishment.mockReturnValue(of({ ...suspended, active: true }));
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Suspenso');
    const instance = fixture.componentInstance;
    instance['editEstablishment'](suspended);
    instance['establishmentEditForm'].controls.active.setValue(true);
    await instance['saveEstablishment']();
    expect(mockTeamApi.updateEstablishment).toHaveBeenCalledWith(suspended, {
      name: suspended.name,
      timeZone: suspended.timeZone,
      active: true,
    });
    expect(instance['establishments']()[0].active).toBe(true);
  });
});
