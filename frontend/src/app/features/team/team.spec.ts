import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { NEVER, of, Subject } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { Auth } from '../../core/auth';
import { Session } from '../../core/auth';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';
import { Dialog } from '../../shared/dialog';
import { ClinicApi } from '../../core/clinic-api';
import { provideRouter } from '@angular/router';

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
    delete: vi.fn(),
    resetPassword: vi.fn(),
    agendaProfiles: vi.fn(),
    setPermissions: vi.fn(),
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
    mockTeamApi.agendaProfiles.mockReturnValue(of([]));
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
        provideRouter([]),
        { provide: ClinicApi, useValue: { practitioners: () => of([]) } },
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

    expect(mockTeamApi.list).toHaveBeenCalledWith('', 1, true);
    expect(mockTeamApi.ensureLeaderMember).toHaveBeenCalledOnce();
    expect(mockTeamApi.establishments).toHaveBeenCalled();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Gabinete Principal');
    expect(compiled.textContent).toContain('Gabinete em uso');
  });

  it('distingue conta da equipa de agenda no gabinete selecionado', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const member = {
      id: 'member',
      userId: 'staff-user',
      username: 'sofia',
      name: 'Sofia',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };
    const instance = fixture.componentInstance;
    expect(instance['hasAgenda'](member)).toBe(false);
    const linked = {
      ...member,
      assignments: [
        {
          establishmentId: 'est-1',
          establishmentName: 'Gabinete Principal',
          role: 'Practitioner',
          active: true,
          practitionerId: 'profile',
          version: 1,
        },
      ],
    };
    expect(instance['hasAgenda'](linked)).toBe(true);
    expect(instance['hasAgenda']({ ...linked, active: false })).toBe(false);
    expect(
      instance['hasAgenda']({
        ...linked,
        assignments: [{ ...linked.assignments[0], establishmentId: 'other' }],
      }),
    ).toBe(false);
    instance['select'](member);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'ainda não tem agenda no gabinete em uso',
    );
  });

  it('oferece perfis antigos sem funcionário e entrega o escolhido com as suas consultas', async () => {
    const member = {
      id: 'member',
      userId: 'staff-user',
      username: 'jose',
      name: 'José Tiago',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [
        {
          establishmentId: 'est-1',
          establishmentName: 'Gabinete Principal',
          role: 'Practitioner',
          active: true,
          practitionerId: 'empty',
          version: 3,
        },
      ],
    };
    mockTeamApi.agendaProfiles.mockReturnValue(
      of([
        {
          id: 'empty',
          name: 'José Tiago',
          active: true,
          staffMemberId: 'member',
          staffMemberName: 'José Tiago',
          appointments: 0,
          upcomingAppointments: 0,
        },
        {
          id: 'old',
          name: 'Tiago Peixoto',
          active: true,
          staffMemberId: null,
          staffMemberName: null,
          appointments: 21,
          upcomingAppointments: 2,
        },
        {
          id: 'owned',
          name: 'Sofia',
          active: true,
          staffMemberId: 'sofia',
          staffMemberName: 'Sofia',
          appointments: 4,
          upcomingAppointments: 0,
        },
        {
          id: 'off',
          name: 'Desativado',
          active: false,
          staffMemberId: null,
          staffMemberName: null,
          appointments: 1,
          upcomingAppointments: 0,
        },
      ]),
    );
    mockTeamApi.assign.mockReturnValue(of(member));
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](member);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(mockTeamApi.agendaProfiles).toHaveBeenCalledWith('est-1');
    const options = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll(
        'select[formControlName=practitionerId] option',
      ),
      (o) => o.textContent!.trim(),
    );
    expect(options).toEqual([
      'Manter José Tiago — sem consultas',
      'Usar perfil antigo: Tiago Peixoto — 21 consultas, 2 futuras',
    ]);
    instance['assignmentForm'].controls.practitionerId.setValue('old');
    await instance['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-1', 'Practitioner', 'old');
    expect(instance['notice']()).toContain('Perfil de agenda associado');
    expect(instance['assignmentForm'].controls.practitionerId.value).toBe('');
  });

  it.each(['Reception', 'Admin', 'Practitioner'])(
    'mantém o papel %s ao selecionar e guardar acesso',
    async (role) => {
      const member: TeamMember = {
        id: 'member',
        userId: 'staff-user',
        name: 'Sofia',
        username: 'sofia',
        active: true,
        transferBufferMinutes: 0,
        version: 1,
        assignments: [
          {
            establishmentId: 'est-1',
            establishmentName: 'Gabinete Principal',
            role,
            active: true,
            practitionerId: 'current-profile',
            version: 3,
          },
        ],
      };
      mockTeamApi.assign.mockReturnValue(of(member));
      const fixture = TestBed.createComponent(Team);
      await fixture.whenStable();
      const instance = fixture.componentInstance;
      instance['select'](member);
      fixture.detectChanges();
      const select = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(
        'select[formControlName=role]',
      );
      expect(select?.value).toBe(role);
      await instance['assign']();
      expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-1', role, '');
      expect(instance['assignmentForm'].controls.practitionerId.value).toBe('');
    },
  );

  it('guarda o papel do gabinete destino sem herdar o perfil escolhido noutro gabinete', async () => {
    const member: TeamMember = {
      id: 'member',
      userId: 'staff-user',
      name: 'Sofia',
      username: 'sofia',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [
        {
          establishmentId: 'est-1',
          establishmentName: 'Gabinete Principal',
          role: 'Practitioner',
          active: true,
          practitionerId: 'current-profile',
          version: 3,
        },
        {
          establishmentId: 'est-2',
          establishmentName: 'Gabinete Porto',
          role: 'Reception',
          active: false,
          practitionerId: 'other-current-profile',
          version: 4,
        },
      ],
    };
    mockTeamApi.assign.mockReturnValue(of(member));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](member);
    instance['assignmentForm'].controls.practitionerId.setValue('old-profile');
    instance['assignmentForm'].controls.establishmentId.setValue('est-2');
    await instance['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-2', 'Reception', '');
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

  it('permite remover um funcionário da organização com confirmação', async () => {
    const employee = {
      id: 'emp-1',
      userId: 'usr-employee',
      name: 'Dra. Sofia Mendes',
      username: 'sofia.mendes',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };
    mockTeamApi.delete.mockReturnValue(of(undefined));
    const nativeConfirm = vi.spyOn(window, 'confirm');
    // jsdom has no <dialog>.showModal; the app dialog itself is covered by its own tests.
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});

    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();

    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Remover colaborador da organização');

    // Asks in the app's own dialog; nothing is removed until confirmed, and cancelling removes nothing.
    instance['delete'](employee);
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')?.textContent).toContain('Dra. Sofia Mendes');
    expect(mockTeamApi.delete).not.toHaveBeenCalled();
    instance['removing'].set(null);
    instance['delete'](employee);
    await instance['confirmRemoval']();
    expect(nativeConfirm).not.toHaveBeenCalled();
    expect(mockTeamApi.delete).toHaveBeenCalledWith('emp-1');
    expect(instance['removing']()).toBeNull();
    expect(instance['selected']()).toBeNull();
    expect(instance['notice']()).toContain('removido com sucesso');
  });

  it('não apresenta botão de remoção para a conta do líder da organização', async () => {
    const leader = {
      id: 'lead-1',
      userId: 'usr-1',
      name: 'Líder Geral',
      username: 'admin',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };

    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](leader);
    fixture.detectChanges();

    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).not.toContain('Remover colaborador da organização');
  });

  it('repõe a palavra-passe de um colega e mostra a temporária uma só vez', async () => {
    const employee = {
      id: 'emp-1',
      userId: 'usr-employee',
      name: 'Dra. Sofia Mendes',
      username: 'sofia.mendes',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };
    mockTeamApi.resetPassword.mockReturnValue(of({ temporaryPassword: 'Gf!TEMP-0001a9' }));
    vi.spyOn(Dialog.prototype, 'ngAfterViewInit').mockImplementation(() => {});
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Repor palavra-passe');

    // Nothing is reset until the leader confirms in the app's own dialog.
    instance['resetting'].set(employee);
    fixture.detectChanges();
    expect(mockTeamApi.resetPassword).not.toHaveBeenCalled();
    await instance['confirmReset']();
    fixture.detectChanges();
    expect(mockTeamApi.resetPassword).toHaveBeenCalledWith('emp-1');
    expect(compiled.querySelector('.temporary-password')?.textContent).toContain('Gf!TEMP-0001a9');
    instance['reset'].set(null);
    fixture.detectChanges();
    expect(compiled.textContent).not.toContain('Gf!TEMP-0001a9');
  });

  it('por omissão o funcionário só vê a própria agenda e o líder pode dar a agenda da equipa', async () => {
    const employee = {
      id: 'emp-1',
      userId: 'usr-employee',
      name: 'Marta Lopes',
      username: 'marta.lopes',
      active: true,
      transferBufferMinutes: 0,
      version: 3,
      assignments: [],
      permissions: [],
    };
    mockTeamApi.setPermissions.mockReturnValue(
      of({ ...employee, version: 4, permissions: ['Agenda.Team'] }),
    );
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee]);
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('O que pode ver');
    const boxes = Array.from(compiled.querySelectorAll<HTMLInputElement>('.permissions input'));
    // Own agenda is always included and cannot be removed; the team agenda starts off.
    expect(boxes[0].checked).toBe(true);
    expect(boxes[0].disabled).toBe(true);
    expect(boxes[1].checked).toBe(false);

    boxes[1].checked = true;
    boxes[1].dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(mockTeamApi.setPermissions).toHaveBeenCalledWith(employee, ['Agenda.Team']);
    expect(compiled.textContent).toContain('Permissões de Marta Lopes atualizadas.');
    expect(compiled.querySelectorAll<HTMLInputElement>('.permissions input')[1].checked).toBe(true);
  });

  it('oferece a agenda da equipa só com consultas faturadas no XD e mantém as outras escolhas', async () => {
    const employee = {
      id: 'emp-2',
      userId: 'usr-employee-2',
      name: 'Dr. Tiago Ramos',
      username: 'tiago.ramos',
      active: true,
      transferBufferMinutes: 0,
      version: 5,
      assignments: [],
      permissions: ['Agenda.Team'],
    };
    mockTeamApi.setPermissions.mockReturnValue(
      of({ ...employee, version: 6, permissions: ['Agenda.Team', 'Agenda.TeamBilled'] }),
    );
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.componentInstance['members'].set([employee]);
    fixture.componentInstance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('só consultas faturadas no XD');
    const boxes = Array.from(compiled.querySelectorAll<HTMLInputElement>('.permissions input'));
    expect(boxes[1].checked).toBe(true);
    expect(boxes[2].checked).toBe(false);
    boxes[2].checked = true;
    boxes[2].dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(mockTeamApi.setPermissions).toHaveBeenCalledWith(employee, [
      'Agenda.Team',
      'Agenda.TeamBilled',
    ]);
  });

  it('não mostra permissões na ficha do próprio líder, que tem acesso total', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.componentInstance['select']({
      id: 'lead-1',
      userId: 'usr-1',
      name: 'Líder Geral',
      username: 'lider',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    });
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('O que pode ver');
  });

  it('não oferece repor a palavra-passe da própria conta do líder', async () => {
    const leader = {
      id: 'lead-1',
      userId: 'usr-1',
      name: 'Líder Geral',
      username: 'admin',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.componentInstance['select'](leader);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Repor palavra-passe');
  });

  it('deixa o filtro de inativos ao servidor e mostra o que ele devolver', async () => {
    mockTeamApi.list.mockReturnValue(
      of({
        items: [
          {
            id: 'emp-off',
            userId: 'usr-off',
            name: 'Marta Inativa',
            username: 'marta',
            active: false,
            transferBufferMinutes: 0,
            version: 1,
            assignments: [],
          },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 1,
        totalPages: 1,
      }),
    );
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    // The constructor loads in the background; awaiting the same call keeps the assertion deterministic.
    await instance['load']();
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(mockTeamApi.list).toHaveBeenCalledWith('', 1, true);
    expect(compiled.textContent).toContain('Marta Inativa');
    expect(compiled.textContent).toContain('Inativo');
  });

  it('ao mostrar inativos pede a primeira página sem filtro e usa os totais do servidor', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    mockTeamApi.list.mockReturnValue(
      of({ items: [], page: 1, pageSize: 20, totalCount: 61, totalPages: 4 }),
    );
    const instance = fixture.componentInstance;
    instance['page'].set(3);
    instance['toggleShowInactive']();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(mockTeamApi.list).toHaveBeenLastCalledWith('', 1, false);
    expect(instance['showInactive']()).toBe(true);
    expect(instance['page']()).toBe(1);
    expect(instance['totalPages']()).toBe(4);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Página 1 de 4');
  });

  it('mantém o filtro escolhido ao pesquisar por nome', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['showInactive'].set(true);
    instance['query'].setValue('  ana  ');
    await instance['load'](2);
    expect(mockTeamApi.list).toHaveBeenLastCalledWith('ana', 2, false);
  });
  it('anuncia a carga da equipa com esqueletos sem texto solto', async () => {
    mockTeamApi.list.mockReturnValue(NEVER);
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await Promise.resolve();
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('.sr-only[role="status"]')?.textContent).toContain(
      'A carregar funcionários.',
    );
    expect(compiled.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    expect(compiled.querySelector('gf-empty-state')).toBeNull();
  });

  it('aguarda a associação do líder e permite repetir a associação após falha', async () => {
    const association = new Subject<unknown>();
    mockTeamApi.ensureLeaderMember.mockReturnValueOnce(association);
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('gf-skeleton')).not.toBeNull();
    expect(page.textContent).not.toContain('Ainda não existem funcionários');
    expect(mockTeamApi.list).not.toHaveBeenCalled();

    association.error(new HttpErrorResponse({ status: 503 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('temporariamente indisponível');
    expect(page.textContent).not.toContain('Ainda não existem funcionários');
    expect(page.querySelector('gf-skeleton')).toBeNull();
    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();

    await fixture.whenStable();
    fixture.detectChanges();
    expect(mockTeamApi.ensureLeaderMember).toHaveBeenCalledTimes(2);
    expect(mockTeamApi.list).toHaveBeenCalledOnce();
    expect(page.textContent).toContain('Ainda não existem funcionários');
  });

  it('distingue equipa vazia de pesquisa sem resultados', async () => {
    const fixture = TestBed.createComponent(Team);
    const instance = fixture.componentInstance;
    await instance['load']();
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Ainda não existem funcionários');
    instance['query'].setValue('zé');
    await instance['load']();
    fixture.detectChanges();
    expect(compiled.textContent).toContain('Não encontrámos funcionários com esse nome.');
    expect(compiled.querySelectorAll('gf-skeleton').length).toBe(0);
    expect(compiled.querySelectorAll('.primary').length).toBe(0);
    const primaries = Array.from(
      compiled.querySelectorAll<HTMLButtonElement>('button[gfButton]'),
    ).filter((b) => b.classList.contains('bg-brand-700'));
    expect(primaries.map((b) => b.textContent?.trim())).toEqual(['Criar funcionário']);
  });
});
