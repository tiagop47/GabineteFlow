import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { NEVER, of, Subject, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { Auth } from '../../core/auth';
import { Session } from '../../core/auth';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';
import { TeamEstablishmentsPanel } from './team-establishments-panel';
import { TeamMemberPanel } from './team-member-panel';
import { ToastService } from '../../shared/ui/toast';
import { ClinicApi } from '../../core/clinic-api';
import { provideRouter, ActivatedRoute } from '@angular/router';

describe('Equipa e Gabinetes da organização', () => {
  const originalShowModal = Object.getOwnPropertyDescriptor(
    HTMLDialogElement.prototype,
    'showModal',
  );
  const originalClose = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');

  beforeAll(() => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.setAttribute('open', '');
      },
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.removeAttribute('open');
      },
    });
  });

  afterAll(() => {
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    if (originalClose) Object.defineProperty(HTMLDialogElement.prototype, 'close', originalClose);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  });

  let toast: ToastService;
  const memberPanel = (fixture: ComponentFixture<Team>): TeamMemberPanel => {
    const debug = fixture.debugElement.query(By.directive(TeamMemberPanel));
    if (!debug) {
      fixture.detectChanges();
      return fixture.debugElement.query(By.directive(TeamMemberPanel))
        .componentInstance as TeamMemberPanel;
    }
    return debug.componentInstance as TeamMemberPanel;
  };
  const establishmentsPanel = (fixture: ComponentFixture<Team>): TeamEstablishmentsPanel => {
    const debug = fixture.debugElement.query(By.directive(TeamEstablishmentsPanel));
    if (!debug) {
      fixture.detectChanges();
      return fixture.debugElement.query(By.directive(TeamEstablishmentsPanel))
        .componentInstance as TeamEstablishmentsPanel;
    }
    return debug.componentInstance as TeamEstablishmentsPanel;
  };
  const toastMessages = () =>
    toast
      .toasts()
      .map((t) => t.message)
      .join('\n');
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
    setPin: vi.fn(),
    removePin: vi.fn(),
    agendaProfiles: vi.fn(),
    setPermissions: vi.fn(),
  };

  const mockAuth = {
    establishments: vi.fn(),
    selectEstablishment: vi.fn(),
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
    contextEpoch: signal(0),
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
    toast = TestBed.inject(ToastService);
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

  it('oferece perfis antigos sem funcionário e entrega o escolhido com as suas marcações', async () => {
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
          name: 'DEMO - Ana Silva',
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
      'Manter DEMO - Ana Silva — sem marcações',
      'Criar perfil novo com o nome da pessoa',
      'Usar perfil antigo: Tiago Peixoto — 21 marcações, 2 futuras',
    ]);
    const panel = memberPanel(fixture);
    panel['assignmentForm'].controls.practitionerId.setValue('old');
    await panel['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-1', 'Practitioner', 'old', false);
    expect(toastMessages()).toContain('Perfil de agenda associado');
    expect(panel['assignmentForm'].controls.practitionerId.value).toBe('');
  });

  it('atualiza o seletor e retira o aviso ao guardar a pessoa com o mesmo nome', async () => {
    const member: TeamMember = {
      id: 'member',
      userId: 'staff-user',
      username: 'tiago',
      name: 'Tiago Peixoto',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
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
    const staleProfile = {
      id: 'profile',
      name: 'DEMO - Ana Silva',
      active: true,
      staffMemberId: member.id,
      staffMemberName: member.name,
      appointments: 0,
      upcomingAppointments: 0,
    };
    mockTeamApi.agendaProfiles.mockReturnValue(of([staleProfile]));
    mockTeamApi.update.mockReturnValue(of({ ...member, version: 2 }));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](member);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const profiles = page.querySelector<HTMLSelectElement>('[formControlName=practitionerId]')!;
    const warning = 'O perfil tem um nome antigo';
    expect(page.textContent).toContain(warning);
    expect(profiles.selectedOptions[0]?.textContent).toContain(staleProfile.name);

    mockTeamApi.agendaProfiles.mockReturnValue(of([{ ...staleProfile, name: member.name }]));
    const panel = memberPanel(fixture);
    await panel['save']();
    fixture.detectChanges();
    expect(page.textContent).not.toContain(warning);
    expect(profiles.selectedOptions[0]?.textContent).toContain(member.name);

    mockTeamApi.assign.mockReturnValue(of({ ...member, version: 2 }));
    const create = Array.from(profiles.options).find((option) =>
      option.textContent?.includes('Criar perfil novo com o nome da pessoa'),
    )!;
    panel['assignmentForm'].controls.practitionerId.setValue(create.value);
    await panel['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(
      expect.objectContaining({ id: member.id }),
      'est-1',
      'Practitioner',
      null,
      true,
    );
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
        '.details select[formControlName=role]',
      );
      expect(select?.value).toBe(role);
      const panel = memberPanel(fixture);
      await panel['assign']();
      expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-1', role, '', false);
      expect(panel['assignmentForm'].controls.practitionerId.value).toBe('');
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
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['assignmentForm'].controls.practitionerId.setValue('old-profile');
    panel['assignmentForm'].controls.establishmentId.setValue('est-2');
    await panel['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(member, 'est-2', 'Reception', '', false);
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

    const estPanel = establishmentsPanel(fixture);
    estPanel['establishmentForm'].controls.name.setValue('Gabinete Porto');
    estPanel['establishmentForm'].controls.timeZone.setValue('Europe/Lisbon');

    await estPanel['createEstablishment']();
    fixture.detectChanges();

    expect(mockTeamApi.createEstablishment).toHaveBeenCalledWith({
      name: 'Gabinete Porto',
      timeZone: 'Europe/Lisbon',
    });
    expect(mockTeamApi.establishments).toHaveBeenCalledTimes(2);
    expect(toastMessages()).toContain('Gabinete "Gabinete Porto" criado com sucesso');
  });

  it('não submete criação de gabinete se o nome estiver vazio', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();

    const estPanel = establishmentsPanel(fixture);
    estPanel['establishmentForm'].controls.name.setValue('');

    await estPanel['createEstablishment']();
    expect(mockTeamApi.createEstablishment).not.toHaveBeenCalled();
    expect(estPanel['establishmentForm'].invalid).toBe(true);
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
      role: 'Practitioner',
      transferBufferMinutes: 0,
    });
    expect(instance['createForm'].controls.password.value).toBe('');
    expect(mockTeamApi.assign).not.toHaveBeenCalled();
  });

  it('mostra os fusos em português e mantém UTC apenas ao editar um gabinete com UTC', async () => {
    mockTeamApi.establishments.mockReturnValue(
      of([
        {
          id: 'est-1',
          organizationId: 'org-1',
          name: 'Sede',
          timeZone: 'Europe/Lisbon',
          active: true,
        },
        {
          id: 'est-2',
          organizationId: 'org-1',
          name: 'Gabinete UTC',
          timeZone: 'UTC',
          active: true,
        },
      ]),
    );
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.establishment-chip')?.textContent).toContain(
      'Portugal Continental',
    );
    expect(root.textContent).not.toContain('Europe/Lisbon');
    Array.from(root.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Novo gabinete'))!
      .click();
    fixture.detectChanges();
    const creation = root.querySelector<HTMLSelectElement>(
      '#new-establishment-form select[formcontrolname="timeZone"]',
    )!;
    expect(Array.from(creation.options, (option) => option.textContent?.trim())).toEqual([
      'Portugal Continental',
      'Madeira',
      'Açores',
    ]);

    const edit = (index: number) => {
      root.querySelectorAll<HTMLButtonElement>('.establishment-chip button')[index].click();
      fixture.detectChanges();
      return root.querySelector<HTMLSelectElement>(
        '.establishment-edit select[formcontrolname="timeZone"]',
      )!;
    };
    expect(edit(0).querySelector('option[value="UTC"]')).toBeNull();
    expect(edit(1).selectedOptions[0]?.textContent?.trim()).toBe('UTC');
  });

  it('confirma o gabinete guardado mesmo quando a atualização da sessão falha', async () => {
    const renamed = {
      id: 'est-1',
      organizationId: 'org-1',
      name: 'Gabinete renovado',
      timeZone: 'Europe/Lisbon',
      active: true,
    };
    mockTeamApi.updateEstablishment.mockReturnValue(of(renamed));
    mockAuth.selectEstablishment.mockRejectedValue(new HttpErrorResponse({ status: 503 }));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('.establishment-chip button')!.click();
    fixture.detectChanges();
    const form = root.querySelector<HTMLFormElement>('.establishment-edit')!;
    const name = form.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    name.value = renamed.name;
    name.dispatchEvent(new Event('input'));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(root.querySelector('.establishment-chip')?.textContent).toContain(renamed.name);
    expect(root.querySelector('.establishment-edit')).toBeNull();
    expect(toast.toasts()).toEqual([
      expect.objectContaining({ tone: 'success', message: 'Gabinete atualizado.' }),
      expect.objectContaining({
        tone: 'warning',
        message: expect.stringContaining('Não foi possível atualizar a sessão.'),
      }),
    ]);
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
    const estPanel = establishmentsPanel(fixture);
    estPanel['editEstablishment'](suspended);
    estPanel['establishmentEditForm'].controls.active.setValue(true);
    await estPanel['saveEstablishment']();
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

    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();

    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Remover colaborador da organização');

    // Asks in the app's own dialog; nothing is removed until confirmed, and cancelling removes nothing.
    const panel = memberPanel(fixture);
    panel['delete'](employee);
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')?.textContent).toContain('Dra. Sofia Mendes');
    expect(mockTeamApi.delete).not.toHaveBeenCalled();
    panel['removing'].set(null);
    panel['delete'](employee);
    await panel['confirmRemoval']();
    expect(nativeConfirm).not.toHaveBeenCalled();
    expect(mockTeamApi.delete).toHaveBeenCalledWith('emp-1');
    expect(panel['removing']()).toBeNull();
    expect(instance['selected']()).toBeNull();
    expect(toastMessages()).toContain('removido com sucesso');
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
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Repor palavra-passe');

    // Nothing is reset until the leader confirms in the app's own dialog.
    const panel = memberPanel(fixture);
    panel['resetting'].set(employee);
    fixture.detectChanges();
    expect(mockTeamApi.resetPassword).not.toHaveBeenCalled();
    await panel['confirmReset']();
    fixture.detectChanges();
    expect(mockTeamApi.resetPassword).toHaveBeenCalledWith('emp-1');
    expect(compiled.querySelector('.temporary-password')?.textContent).toContain('Gf!TEMP-0001a9');
    panel['reset'].set(null);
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
    expect(toastMessages()).toContain('Permissões de Marta Lopes atualizadas.');
    expect(compiled.querySelectorAll<HTMLInputElement>('.permissions input')[1].checked).toBe(true);
  });

  it('repõe a caixa e mantém a edição do funcionário quando guardar a permissão falha', async () => {
    const employee: TeamMember = {
      id: 'emp-1',
      userId: 'usr-employee',
      name: 'Funcionária fictícia',
      username: 'funcionaria',
      active: true,
      transferBufferMinutes: 0,
      version: 3,
      assignments: [],
      permissions: [],
    };
    mockTeamApi.list.mockReturnValue(
      of({ items: [employee], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 }),
    );
    mockTeamApi.setPermissions.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500 })),
    );
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const memberButton = await vi.waitFor(() => {
      fixture.detectChanges();
      const button = root.querySelector<HTMLButtonElement>('.member-row');
      expect(button?.textContent).toContain(employee.name);
      return button!;
    });
    memberButton.click();
    fixture.detectChanges();
    const name = root.querySelector<HTMLInputElement>('input[formcontrolname="name"]')!;
    name.value = 'Rascunho fictício';
    name.dispatchEvent(new Event('input'));
    const box = root.querySelectorAll<HTMLInputElement>('.permissions input')[1];
    box.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(box.checked).toBe(false);
    expect(name.value).toBe('Rascunho fictício');
    expect(root.querySelector('details.advanced gf-alert [role="alert"]')?.textContent).toContain(
      'Não foi possível guardar a permissão',
    );
  });

  it('oferece a agenda da equipa só com marcações faturadas no XD e mantém as outras escolhas', async () => {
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
    expect(compiled.textContent).toContain('só marcações faturadas no XD');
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
    fixture.detectChanges();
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

  it('mantém o diálogo de remoção aberto com erro inline quando a API falha', async () => {
    mockTeamApi.delete.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['delete'](employee);
    fixture.detectChanges();

    await panel['confirmRemoval']();
    fixture.detectChanges();

    expect(panel['removing']()).not.toBeNull();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('gf-dialog');
    expect(dialog?.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível concluir a ação',
    );
    expect(toastMessages()).not.toContain('removido com sucesso');
  });

  it('mantém o diálogo de reposição de palavra-passe aberto com erro inline quando a API falha', async () => {
    mockTeamApi.resetPassword.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['resetting'].set(employee);
    fixture.detectChanges();

    await panel['confirmReset']();
    fixture.detectChanges();

    expect(panel['resetting']()).not.toBeNull();
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('gf-dialog');
    expect(dialog?.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível concluir a ação',
    );
  });

  it('não mostra a palavra-passe temporária quando a reposição resolve após a mudança de contexto', async () => {
    const pending = new Subject<{ temporaryPassword: string }>();
    mockTeamApi.resetPassword.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['resetting'].set(employee);
    fixture.detectChanges();

    const resetting = panel['confirmReset']();
    mockSession.contextEpoch.update((epoch) => epoch + 1);
    pending.next({ temporaryPassword: 'Gf!TEMP-9999z' });
    pending.complete();
    await resetting;
    fixture.detectChanges();

    expect(panel['reset']()).toBeNull();
    expect(panel['resetting']()).toBeNull();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Gf!TEMP-9999z');
  });

  it('não recarrega a lista nem mostra toast quando a revogação resolve após a mudança de contexto', async () => {
    const assignment = {
      establishmentId: 'est-1',
      establishmentName: 'Gabinete Principal',
      role: 'Practitioner',
      active: true,
      practitionerId: 'profile-1',
      version: 1,
    };
    const member: TeamMember = { ...employee, assignments: [assignment] };
    const pending = new Subject<unknown>();
    mockTeamApi.revoke.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([member]);
    instance['select'](member);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['revoking'].set({ member, assignment });
    fixture.detectChanges();

    const listCalls = mockTeamApi.list.mock.calls.length;
    const revoking = panel['confirmRevoke']();
    mockSession.contextEpoch.update((epoch) => epoch + 1);
    pending.next(undefined);
    pending.complete();
    await revoking;
    fixture.detectChanges();

    expect(mockTeamApi.list.mock.calls.length).toBe(listCalls);
    expect(toastMessages()).not.toContain('Acesso revogado');
    expect(panel['revoking']()).toBeNull();
    expect(panel['working']()).toBe(false);
  });

  it('pede confirmação em diálogo antes de desativar a conta de um funcionário', async () => {
    mockTeamApi.update.mockReturnValue(of({ ...employee, active: false }));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['editForm'].controls.active.setValue(false);

    await panel['save']();
    expect(mockTeamApi.update).not.toHaveBeenCalled();
    expect(panel['deactivating']()).not.toBeNull();
    fixture.detectChanges();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('gf-dialog')?.textContent,
    ).toContain('Desativar conta');

    await panel['confirmDeactivation']();
    expect(mockTeamApi.update).toHaveBeenCalledWith(employee, {
      name: employee.name,
      active: false,
      transferBufferMinutes: 0,
    });
    expect(panel['deactivating']()).toBeNull();
  });

  it('guarda a ficha sem confirmação quando a conta se mantém ativa', async () => {
    mockTeamApi.update.mockReturnValue(of(employee));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    await panel['save']();
    expect(mockTeamApi.update).toHaveBeenCalledOnce();
    expect(panel['deactivating']()).toBeNull();
  });

  it('pede confirmação antes de suspender um gabinete ativo', async () => {
    const establishment = {
      id: 'est-9',
      organizationId: 'org-1',
      name: 'Gabinete Sul',
      timeZone: 'Europe/Lisbon',
      active: true,
      createdAt: '',
    };
    mockTeamApi.updateEstablishment.mockReturnValue(of({ ...establishment, active: false }));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const estPanel = establishmentsPanel(fixture);
    estPanel['editEstablishment'](establishment);
    estPanel['establishmentEditForm'].controls.active.setValue(false);

    await estPanel['saveEstablishment']();
    expect(mockTeamApi.updateEstablishment).not.toHaveBeenCalled();
    expect(estPanel['suspending']()).not.toBeNull();
    fixture.detectChanges();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('gf-dialog')?.textContent,
    ).toContain('Suspender gabinete');

    await estPanel['confirmSuspension']();
    expect(mockTeamApi.updateEstablishment).toHaveBeenCalledWith(establishment, {
      name: establishment.name,
      timeZone: establishment.timeZone,
      active: false,
    });
    expect(estPanel['suspending']()).toBeNull();
  });

  it('nunca deixa um gabinete suspenso escolhido nos formulários de conta e atribuição', async () => {
    const south = {
      id: 'est-9',
      organizationId: 'org-1',
      name: 'Gabinete Sul',
      timeZone: 'Europe/Lisbon',
      active: true,
      createdAt: '',
    };
    const north = { ...south, id: 'est-1', name: 'Gabinete Principal' };
    mockTeamApi.establishments.mockReturnValue(of([north, south]));
    mockTeamApi.updateEstablishment.mockReturnValue(of({ ...south, active: false }));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const instance = fixture.componentInstance;
    const panel = memberPanel(fixture);
    const estPanel = establishmentsPanel(fixture);
    instance['createForm'].controls.establishmentId.setValue('est-9');
    panel['assignmentForm'].controls.establishmentId.setValue('est-9');

    estPanel['editEstablishment'](south);
    estPanel['establishmentEditForm'].controls.active.setValue(false);
    await estPanel['saveEstablishment']();
    await estPanel['confirmSuspension']();

    expect(instance['createForm'].controls.establishmentId.value).toBe('est-1');
    expect(panel['assignmentForm'].controls.establishmentId.value).toBe('est-1');
  });

  it('mostra carga e erro dos gabinetes sem anunciar uma lista vazia', async () => {
    const pending = new Subject<TeamMember[]>();
    mockTeamApi.establishments.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    const list = (fixture.nativeElement as HTMLElement).querySelector('.establishments-list')!;
    expect(list.querySelector('[role="status"]')?.textContent).toContain('A carregar os gabinetes');
    expect(list.querySelector('gf-skeleton')).not.toBeNull();
    expect(list.textContent).not.toContain('Todos os gabinetes (0)');
    expect(list.textContent).not.toContain('Nenhum gabinete registado');

    pending.error(new Error('Rede indisponível'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(list.querySelector('gf-skeleton')).toBeNull();
    expect(list.textContent).not.toContain('Nenhum gabinete registado');
    expect(list.textContent).not.toContain('Todos os gabinetes (0)');
  });

  it('mostra erro com nova tentativa quando a carga de gabinetes falha', async () => {
    mockTeamApi.establishments.mockReturnValueOnce(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const panel = compiled.querySelector('.establishments-panel')!;
    expect(panel.textContent).toContain('Não foi possível concluir a ação');
    const retry = Array.from(panel.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeTruthy();
    retry.click();
    await fixture.whenStable();
    expect(mockTeamApi.establishments).toHaveBeenCalledTimes(2);
    fixture.detectChanges();
    expect(panel.textContent).not.toContain('Não foi possível concluir a ação');
    expect(panel.textContent).toContain('Gabinete Principal');
  });

  it('rejeita palavra-passe inicial fraca antes de chamar a API', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['createForm'].patchValue({
      name: 'Ana',
      username: 'ana',
      password: 'sem maiuscula nem 3 numeros 123',
    });
    await instance['create']();
    expect(mockTeamApi.create).not.toHaveBeenCalled();
    expect(instance['createForm'].controls.password.invalid).toBe(true);
  });

  it('move o foco para o detalhe ao selecionar um funcionário', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const heading = (fixture.nativeElement as HTMLElement).querySelector('.details h2');
    expect(heading).not.toBeNull();
    expect(document.activeElement).toBe(heading);
  });

  it('oferece ação no estado vazio de funcionários', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    const instance = fixture.componentInstance;
    await instance['load']();
    fixture.detectChanges();
    const empty = (fixture.nativeElement as HTMLElement).querySelector('gf-empty-state');
    expect(empty?.textContent).toContain('Ainda não existem funcionários');
    const action = empty?.querySelector('button');
    expect(action?.textContent).toContain('Criar funcionário');
    action?.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const panel = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('section.panel'),
    ).find((p) => p.querySelector('h2')?.textContent?.includes('Novo funcionário'))!;
    expect(document.activeElement).toBe(panel.querySelector('input'));
  });

  it('mantém o formulário de criação fechado até ser pedido e preserva o rascunho', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const panel = page.querySelector<HTMLElement>('#create-employee-panel')!;
    expect(panel.hidden).toBe(true);

    const open = () =>
      Array.from(page.querySelectorAll('gf-page-header button'))
        .find((b) => b.textContent?.includes('Novo funcionário'))!
        .dispatchEvent(new MouseEvent('click'));
    open();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(panel.hidden).toBe(false);

    const name = panel.querySelector<HTMLInputElement>('input')!;
    name.value = 'Rascunho';
    name.dispatchEvent(new Event('input'));
    const hide = Array.from(panel.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Ocultar formulário'),
    )!;
    expect(hide.getAttribute('aria-expanded')).toBe('true');
    hide.click();
    fixture.detectChanges();
    expect(panel.hidden).toBe(true);

    open();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(panel.querySelector<HTMLInputElement>('input')!.value).toBe('Rascunho');
  });

  it('pesquisa por nome enquanto se escreve, sem botão Pesquisar', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(
      Array.from(page.querySelectorAll('button')).some(
        (b) => b.textContent?.trim() === 'Pesquisar',
      ),
    ).toBe(false);

    const search = page.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'Rui';
    search.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 350));
    expect(mockTeamApi.list).toHaveBeenLastCalledWith('Rui', 1, true);
  });

  it('resume os papéis do funcionário a partir das atribuições', () => {
    const fixture = TestBed.createComponent(Team);
    const instance = fixture.componentInstance;
    expect(
      instance['memberRoles']({
        ...employee,
        assignments: [
          {
            establishmentId: 'e1',
            establishmentName: 'A',
            role: 'Practitioner',
            active: true,
            practitionerId: null,
            version: 1,
          },
          {
            establishmentId: 'e2',
            establishmentName: 'B',
            role: 'Reception',
            active: true,
            practitionerId: null,
            version: 1,
          },
          {
            establishmentId: 'e3',
            establishmentName: 'C',
            role: 'Practitioner',
            active: false,
            practitionerId: null,
            version: 1,
          },
        ],
      }),
    ).toBe('Funcionário · Receção');
    expect(instance['memberRoles']({ ...employee, assignments: [] })).toBe('');
    const revoked = {
      establishmentId: 'e1',
      establishmentName: 'A',
      role: 'Reception',
      active: false,
      practitionerId: null,
      version: 1,
    };
    expect(instance['memberRoles']({ ...employee, assignments: [revoked] })).toBe('');
  });

  it('mostra o estado ocupado no botão de confirmação durante a remoção', async () => {
    const pending = new Subject<unknown>();
    mockTeamApi.delete.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['delete'](employee);
    fixture.detectChanges();
    const confirm = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('gf-dialog button'),
    ).find((b) => b.textContent?.includes('Remover funcionário')) as HTMLButtonElement;

    const removal = panel['confirmRemoval']();
    fixture.detectChanges();
    expect(confirm.textContent).toContain('A remover…');
    expect(confirm.disabled).toBe(true);

    pending.next(undefined);
    await removal;
  });

  it('bloqueia a seleção de outro funcionário enquanto a gravação está em curso', async () => {
    const pending = new Subject<TeamMember>();
    mockTeamApi.update.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    const other: TeamMember = { ...employee, id: 'emp-2', userId: 'usr-2', name: 'Dr. Rui Alves' };
    instance['members'].set([employee, other]);
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);

    const saving = panel['save']();
    fixture.detectChanges();
    expect(panel['working']()).toBe(true);
    const rows = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('.member-row'),
    );
    expect(rows.length).toBe(2);
    expect(rows.every((row) => row.disabled)).toBe(true);

    instance['select'](other);
    fixture.detectChanges();
    expect(instance['selected']()?.id).toBe('emp-1');

    pending.next({ ...employee, version: 2 });
    pending.complete();
    await saving;
    fixture.detectChanges();
    expect(instance['selected']()?.id).toBe('emp-1');
    expect(toastMessages()).toContain('Funcionário atualizado.');
  });

  it('ignora a resposta tardia de gravação depois de selecionar outro funcionário', async () => {
    const pending = new Subject<TeamMember>();
    mockTeamApi.update.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    const other: TeamMember = { ...employee, id: 'emp-2', userId: 'usr-2', name: 'Dr. Rui Alves' };
    instance['members'].set([employee, other]);
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);

    const saving = panel['save']();
    // A selection change that bypasses the row lock must not be overwritten by the late reply.
    instance['selected'].set(other);
    fixture.detectChanges();
    expect(panel['member']()?.id).toBe('emp-2');

    pending.next({ ...employee, name: 'Nome Tardio', version: 2 });
    pending.complete();
    await saving;
    fixture.detectChanges();

    expect(instance['selected']()?.id).toBe('emp-2');
    expect(instance['selected']()?.name).toBe('Dr. Rui Alves');
    expect(panel['editForm'].controls.name.value).toBe('Dr. Rui Alves');
    expect(toastMessages()).not.toContain('Funcionário atualizado.');
    expect(panel['working']()).toBe(false);
  });

  it('ignora a resposta tardia de atribuição depois de mudar o contexto', async () => {
    const pending = new Subject<TeamMember>();
    mockTeamApi.assign.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee]);
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['assignmentForm'].controls.establishmentId.setValue('est-1');

    const assigning = panel['assign']();
    expect(mockTeamApi.assign).toHaveBeenCalledWith(employee, 'est-1', 'Practitioner', '', false);
    mockSession.contextEpoch.update((epoch) => epoch + 1);
    pending.next({ ...employee, version: 2 });
    pending.complete();
    await assigning;
    fixture.detectChanges();

    expect(instance['selected']()).toBe(employee);
    expect(toastMessages()).not.toContain('Acesso ao estabelecimento guardado.');
    expect(toastMessages()).not.toContain('Perfil de agenda associado');
    expect(panel['working']()).toBe(false);
  });

  describe('em modo funcionários', () => {
    beforeEach(() => {
      // The shared beforeEach already instantiated the module; rebuild it with the route data.
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [Team],
        providers: [
          provideRouter([]),
          { provide: ActivatedRoute, useValue: { snapshot: { data: { mode: 'employees' } } } },
          { provide: ClinicApi, useValue: { practitioners: () => of([]) } },
          { provide: TeamApi, useValue: mockTeamApi },
          { provide: Auth, useValue: mockAuth },
          { provide: Session, useValue: mockSession },
        ],
      });
    });

    it('mostra a falha de gabinetes junto ao formulário e ignora respostas fora de ordem', async () => {
      const fresh = {
        id: 'est-1',
        organizationId: 'org-1',
        name: 'Gabinete Principal',
        timeZone: 'Europe/Lisbon',
        active: true,
        createdAt: '',
      };
      const stale = { ...fresh, id: 'est-0', name: 'Gabinete Antigo' };
      const stale$ = new Subject<(typeof fresh)[]>();
      mockTeamApi.establishments
        .mockReturnValueOnce(throwError(() => new Error('falhou')))
        .mockReturnValueOnce(stale$)
        .mockReturnValueOnce(of([fresh]));

      const fixture = TestBed.createComponent(Team);
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      const instance = fixture.componentInstance;
      const compiled = fixture.nativeElement as HTMLElement;
      // The establishments panel is hidden in this mode: the error must live next to the selects.
      expect(compiled.querySelector('.establishments-panel')).toBeNull();
      const panel = Array.from(compiled.querySelectorAll('section.panel')).find((p) =>
        p.querySelector('h2')?.textContent?.includes('Novo funcionário'),
      )!;
      expect(panel.textContent).toContain('Não foi possível concluir a ação');
      const retryButton = () =>
        Array.from(panel.querySelectorAll('button')).find((b) =>
          b.textContent?.includes('Tentar novamente'),
        ) as HTMLButtonElement;
      expect(retryButton()).toBeTruthy();

      // Two fast taps while the request is pending fire a single GET.
      retryButton().click();
      retryButton().click();
      fixture.detectChanges();
      expect(mockTeamApi.establishments).toHaveBeenCalledTimes(2);
      expect(
        Array.from(panel.querySelectorAll('button'))
          .find((b) => b.textContent?.includes('A carregar'))
          ?.hasAttribute('disabled'),
      ).toBe(true);

      // A newer load (e.g. the reload after creating a gabinete) supersedes the pending one.
      await instance['loadEstablishments']();
      fixture.detectChanges();

      // The older response arrives last and must be discarded.
      stale$.next([stale]);
      stale$.complete();
      await new Promise((resolve) => setTimeout(resolve, 0));
      fixture.detectChanges();
      expect(mockTeamApi.establishments).toHaveBeenCalledTimes(3);
      expect(instance['establishments']().map((e) => e.id)).toEqual(['est-1']);
      expect(panel.textContent).toContain('Gabinete Principal');
      expect(panel.textContent).not.toContain('Gabinete Antigo');
      expect(panel.textContent).not.toContain('Não foi possível concluir a ação');
    });
  });

  it('não mostra o erro de reposição de um funcionário no diálogo de outro', async () => {
    const other = { ...employee, id: 'emp-2', userId: 'usr-2', name: 'Dr. Rui Alves' };
    mockTeamApi.resetPassword.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee, other]);
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const resetButton = () =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('.danger-zone button')).find((b) =>
        b.textContent?.includes('Repor palavra-passe'),
      )!;
    const dialogButton = (label: string) =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes(label),
      )!;

    resetButton().click();
    fixture.detectChanges();
    dialogButton('Repor palavra-passe').click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog [role="alert"]')).not.toBeNull();

    dialogButton('Cancelar').click();
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')).toBeNull();

    instance['select'](other);
    fixture.detectChanges();
    resetButton().click();
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')?.textContent).toContain('Dr. Rui Alves');
    expect(compiled.querySelector('gf-dialog [role="alert"]')).toBeNull();
  });

  it('não mostra o erro de remoção de um funcionário no diálogo de outro', async () => {
    const other = { ...employee, id: 'emp-2', userId: 'usr-2', name: 'Dr. Rui Alves' };
    mockTeamApi.delete.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee, other]);
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const removeButton = () =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('.danger-zone button')).find((b) =>
        b.textContent?.includes('Remover funcionário'),
      )!;
    const dialogButton = (label: string) =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes(label),
      )!;

    removeButton().click();
    fixture.detectChanges();
    dialogButton('Remover funcionário').click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog [role="alert"]')).not.toBeNull();

    dialogButton('Cancelar').click();
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')).toBeNull();

    instance['select'](other);
    fixture.detectChanges();
    removeButton().click();
    fixture.detectChanges();
    expect(compiled.querySelector('gf-dialog')?.textContent).toContain('Dr. Rui Alves');
    expect(compiled.querySelector('gf-dialog [role="alert"]')).toBeNull();
  });

  it('mantém o diálogo de desativação aberto com erro inline e fecha após nova tentativa', async () => {
    mockTeamApi.update.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee]);
    instance['select'](employee);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const activeBox = compiled.querySelector<HTMLInputElement>(
      'form.edit-grid input[type="checkbox"]',
    )!;
    activeBox.click();
    fixture.detectChanges();
    const saveButton = Array.from(compiled.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Guardar funcionário'),
    )!;
    const panel = memberPanel(fixture);
    saveButton.click();
    fixture.detectChanges();
    expect(panel['deactivating']()).not.toBeNull();

    const confirm = () =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes('Desativar conta'),
      )!;
    confirm().click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(panel['deactivating']()).not.toBeNull();
    expect(compiled.querySelector('gf-dialog [role="alert"]')?.textContent).toContain(
      'Não foi possível concluir a ação',
    );
    expect(instance['busy']()).toBe(false);

    const pendingUpdate = new Subject<TeamMember>();
    mockTeamApi.update.mockReturnValue(pendingUpdate);
    confirm().click();
    fixture.detectChanges();
    // A new attempt clears the previous inline error and shows the busy state.
    expect(panel['deactivationError']()).toBe('');
    expect(compiled.querySelector('gf-dialog [role="alert"]')).toBeNull();
    const busyConfirm = Array.from(
      compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button'),
    ).find((b) => /desativar/i.test(b.textContent ?? ''))!;
    expect(busyConfirm.textContent).toContain('A desativar…');
    expect(busyConfirm.disabled).toBe(true);

    pendingUpdate.next({ ...employee, active: false });
    pendingUpdate.complete();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(panel['deactivating']()).toBeNull();
    expect(compiled.querySelector('gf-dialog')).toBeNull();
  });

  it('mantém o diálogo de suspensão aberto com erro inline e fecha após nova tentativa', async () => {
    const establishment = {
      id: 'est-9',
      organizationId: 'org-1',
      name: 'Gabinete Sul',
      timeZone: 'Europe/Lisbon',
      active: true,
      createdAt: '',
    };
    mockTeamApi.establishments.mockReturnValue(of([establishment]));
    mockTeamApi.updateEstablishment.mockReturnValue(throwError(() => new Error('falhou')));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const estPanel = establishmentsPanel(fixture);
    estPanel['editEstablishment'](establishment);
    fixture.detectChanges();
    estPanel['establishmentEditForm'].controls.active.setValue(false);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const saveButton = Array.from(compiled.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Guardar gabinete'),
    )!;
    saveButton.click();
    fixture.detectChanges();
    expect(estPanel['suspending']()).not.toBeNull();

    const confirm = () =>
      Array.from(compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find((b) =>
        b.textContent?.includes('Suspender gabinete'),
      )!;
    confirm().click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(estPanel['suspending']()).not.toBeNull();
    expect(compiled.querySelector('gf-dialog [role="alert"]')?.textContent).toContain(
      'Não foi possível concluir a ação',
    );

    const pendingUpdate = new Subject();
    mockTeamApi.updateEstablishment.mockReturnValue(pendingUpdate);
    confirm().click();
    fixture.detectChanges();
    // A new attempt clears the previous inline error and shows the busy state.
    expect(estPanel['suspensionError']()).toBe('');
    expect(compiled.querySelector('gf-dialog [role="alert"]')).toBeNull();
    const busyConfirm = Array.from(
      compiled.querySelectorAll<HTMLButtonElement>('gf-dialog button'),
    ).find((b) => /suspender/i.test(b.textContent ?? ''))!;
    expect(busyConfirm.textContent).toContain('A suspender…');
    expect(busyConfirm.disabled).toBe(true);

    pendingUpdate.next({ ...establishment, active: false });
    pendingUpdate.complete();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(estPanel['suspending']()).toBeNull();
    expect(compiled.querySelector('gf-dialog')).toBeNull();
  });

  it('recarrega o membro após 412 e preserva o rascunho em edição', async () => {
    const fresh = { ...employee, version: 2 };
    mockTeamApi.list.mockReturnValue(
      of({ items: [fresh], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 }),
    );
    mockTeamApi.update.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['members'].set([employee]);
    instance['select'](employee);
    fixture.detectChanges();
    const panel = memberPanel(fixture);
    panel['editForm'].controls.name.setValue('Nome em rascunho');
    panel['editForm'].controls.active.setValue(false);
    await panel['save']();
    await panel['confirmDeactivation']();
    fixture.detectChanges();

    expect(mockTeamApi.list).toHaveBeenCalled();
    expect(instance['selected']()?.version).toBe(2);
    expect(panel['deactivating']()?.version).toBe(2);
    expect(panel['editForm'].controls.name.value).toBe('Nome em rascunho');
    expect(panel['deactivating']()).not.toBeNull();
  });

  it('aceita palavras-passe com maiúsculas e dígitos unicode como o servidor', () => {
    const fixture = TestBed.createComponent(Team);
    const password = fixture.componentInstance['createForm'].controls.password;
    // char.IsUpper/char.IsDigit aceitam Á e dígitos arábico-índicos; o formulário não pode ser mais estrito.
    password.setValue('Ábcdefghijklm123');
    expect(password.errors?.['weak']).toBeUndefined();
    password.setValue('Aaaaaaaaaaaaaaa١٢٣');
    expect(password.errors?.['weak']).toBeUndefined();
    // Empty is reported by Validators.required, not by the complexity rule.
    password.setValue('');
    expect(password.errors?.['weak']).toBeUndefined();
    expect(password.errors?.['required']).toBeTruthy();
    password.setValue('abcdefghijklmnop');
    expect(password.errors?.['weak']).toBe(true);
    password.setValue(`A${'a'.repeat(510)}111`);
    expect(password.errors?.['maxlength']).toBeTruthy();
  });

  it('associa o erro de palavra-passe ao campo para leitores de ecrã', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    const input = compiled.querySelector<HTMLInputElement>('input[formControlName="password"]')!;
    const password = fixture.componentInstance['createForm'].controls.password;

    password.setValue('palavra fraca');
    password.markAsTouched();
    fixture.detectChanges();
    expect(compiled.querySelector('#create-password-error')).not.toBeNull();
    expect(input.getAttribute('aria-invalid')).toBe('true');
    expect(input.getAttribute('aria-describedby')).toBe('create-password-error');

    password.setValue('A' + 'a'.repeat(14) + '123');
    fixture.detectChanges();
    expect(input.hasAttribute('aria-invalid')).toBe(false);
    expect(input.hasAttribute('aria-describedby')).toBe(false);
  });

  it('move o foco para o formulário ao editar um gabinete', async () => {
    const establishment = {
      id: 'est-9',
      organizationId: 'org-1',
      name: 'Gabinete Sul',
      timeZone: 'Europe/Lisbon',
      active: true,
      createdAt: '',
    };
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const estPanel = establishmentsPanel(fixture);
    estPanel['editEstablishment'](establishment);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const form = (fixture.nativeElement as HTMLElement).querySelector(
      '.establishments-panel form.establishment-edit',
    );
    expect(form).not.toBeNull();
    expect(document.activeElement).toBe(form?.querySelector('input'));
  });

  it('mostra a secção de PIN do tablet na ficha do funcionário apenas para quem gere a equipa', async () => {
    const member: TeamMember = {
      id: 'member-pin-1',
      userId: 'usr-pin-1',
      username: 'rita',
      name: 'Rita Mendes',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
      canHoldSigningPin: true,
    };
    mockTeamApi.list.mockReturnValue(
      of({ items: [member], page: 1, pageSize: 20, totalCount: 1, totalPages: 1 }),
    );
    mockTeamApi.setPin.mockReturnValue(of(undefined));

    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.componentInstance['select'](member);
    fixture.detectChanges();

    const host = fixture.nativeElement as HTMLElement;
    expect(host.textContent).toContain('PIN do tablet de assinatura');

    const setButton = Array.from(host.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Definir / alterar PIN'),
    )!;
    setButton.click();
    fixture.detectChanges();

    const [pinInput, confirmInput] = Array.from(
      host.querySelectorAll<HTMLInputElement>('dialog input'),
    );
    pinInput.value = '9876';
    pinInput.dispatchEvent(new Event('input'));
    confirmInput.value = '9876';
    confirmInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    host.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(mockTeamApi.setPin).toHaveBeenCalledWith('member-pin-1', '9876');
    expect(host.textContent).toContain('PIN de Rita Mendes guardado.');

    // Without Team.Manage capability, the section is not shown.
    const previousUser = mockSession.user();
    mockSession.user.set({ ...previousUser, capabilities: [] });
    fixture.detectChanges();
    expect(host.textContent).not.toContain('PIN do tablet de assinatura');
    mockSession.user.set(previousUser);
  });

  it('coloca o botão Novo funcionário no cabeçalho, abre o formulário e foca o primeiro campo', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const header = page.querySelector('gf-page-header')!;
    const button = Array.from(header.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Novo funcionário'),
    );
    expect(button).toBeTruthy();

    button!.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    const body = page.querySelector<HTMLElement>('#create-employee-body')!;
    expect(body.hidden).toBe(false);
    expect(document.activeElement).toBe(body.querySelector('input[formControlName="name"]'));
  });

  it('permite mostrar e ocultar a palavra-passe inicial ao criar funcionário', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const input = page.querySelector<HTMLInputElement>('input[formControlName="password"]')!;
    const wrapper = input.closest('gf-password-field');
    const toggle = wrapper?.querySelector<HTMLButtonElement>(
      'button[aria-label="Mostrar palavra-passe"]',
    );

    expect(wrapper).not.toBeNull();
    expect(toggle).not.toBeNull();
    expect(input.type).toBe('password');

    toggle!.click();
    fixture.detectChanges();
    expect(input.type).toBe('text');
  });

  it('associa erros por campo e foca o primeiro campo inválido ao criar funcionário', async () => {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['showCreateForm'].set(true);
    instance['createForm'].patchValue({
      name: 'Ana Silva',
      username: 'ana.silva',
      email: 'email-invalido',
      password: 'InitialPassword123!',
      transferBufferMinutes: 200,
    });
    fixture.detectChanges();

    await instance['create']();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const email = page.querySelector<HTMLInputElement>('input[formControlName="email"]')!;
    const buffer = page.querySelector<HTMLInputElement>(
      'input[formControlName="transferBufferMinutes"]',
    )!;

    expect(mockTeamApi.create).not.toHaveBeenCalled();
    expect(email.getAttribute('aria-invalid')).toBe('true');
    expect(email.getAttribute('aria-describedby')).toContain('create-email-error');
    expect(page.querySelector('#create-email-error')?.textContent).toContain('email');
    expect(buffer.getAttribute('aria-invalid')).toBe('true');
    expect(buffer.getAttribute('aria-describedby')).toBe('create-transfer-buffer-error');
    expect(page.querySelector('#create-transfer-buffer-error')?.textContent).toContain('0 e 180');
    expect(page.querySelector('#create-employee-body')?.textContent).not.toContain(
      'Preencha os campos obrigatórios.',
    );
    expect(document.activeElement).toBe(email);
  });

  it('mantém a recusa do servidor junto ao formulário de criação, move o foco para o alerta e limpa o erro ao editar ou reabrir', async () => {
    const pending = new Subject<TeamMember>();
    mockTeamApi.create.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['showCreateForm'].set(true);
    instance['createForm'].patchValue({
      name: 'Ana Silva',
      username: 'ana.silva',
      password: 'InitialPassword123!',
    });
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    const panel = page.querySelector('#create-employee-panel')!;
    const submit = panel.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    submit.focus();
    submit.click();
    fixture.detectChanges();
    expect(submit.disabled).toBe(true);

    pending.error(
      new HttpErrorResponse({
        status: 409,
        error: {
          code: 'DomainRule',
          title: 'Já existe uma conta com este nome de acesso.',
        },
      }),
    );
    await fixture.whenStable();
    fixture.detectChanges();

    const alert = panel.querySelector<HTMLElement>('#create-employee-body gf-alert[tone="danger"]');
    expect(submit.disabled).toBe(false);
    expect(alert?.textContent).toContain('Já existe uma conta com este nome de acesso.');
    expect(toastMessages()).not.toContain('Já existe uma conta com este nome de acesso.');
    expect(document.activeElement).toBe(alert);

    // Editing any field clears the stale server error.
    const usernameInput = panel.querySelector<HTMLInputElement>(
      'input[formControlName="username"]',
    )!;
    usernameInput.value = 'ana.silva.2';
    usernameInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(instance['createError']()).toBe('');
    expect(panel.querySelector('#create-employee-body gf-alert[tone="danger"]')).toBeNull();

    // Reopening the create panel via focusCreatePanel() or toggleCreateForm() also clears stale errors.
    instance['createError'].set('Erro anterior');
    fixture.detectChanges();
    expect(panel.querySelector('#create-employee-body gf-alert[tone="danger"]')).not.toBeNull();
    instance['focusCreatePanel']();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(instance['createError']()).toBe('');
    expect(panel.querySelector('#create-employee-body gf-alert[tone="danger"]')).toBeNull();

    // Collapsing and expanding again via header toggle clears stale errors too.
    instance['toggleCreateForm']();
    instance['createError'].set('Erro antigo');
    fixture.detectChanges();
    instance['toggleCreateForm']();
    fixture.detectChanges();
    expect(instance['createError']()).toBe('');
    expect(panel.querySelector('#create-employee-body gf-alert[tone="danger"]')).toBeNull();
  });

  it('bloqueia os campos durante a gravação e limpa o formulário quando conclui', async () => {
    const pending = new Subject<TeamMember>();
    mockTeamApi.create.mockReturnValue(pending);
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    const instance = fixture.componentInstance;
    instance['showCreateForm'].set(true);
    instance['createForm'].patchValue({
      name: 'Ana Silva',
      username: 'ana.silva',
      email: 'ana@exemplo.pt',
      password: 'InitialPassword123!',
      transferBufferMinutes: 15,
    });
    fixture.detectChanges();

    const creation = instance['create']();
    fixture.detectChanges();

    const fieldset = (fixture.nativeElement as HTMLElement).querySelector<HTMLFieldSetElement>(
      '#create-employee-body fieldset',
    )!;
    expect(fieldset).not.toBeNull();
    expect(fieldset.disabled).toBe(true);

    pending.next({ ...employee, id: 'emp-new', name: 'Ana Silva', username: 'ana.silva' });
    pending.complete();
    await creation;
    fixture.detectChanges();

    expect(fieldset.disabled).toBe(false);
    expect(instance['createForm'].controls.name.value).toBe('');
    expect(instance['createForm'].controls.username.value).toBe('');
    expect(instance['createForm'].controls.email.value).toBe('');
    expect(instance['createForm'].controls.password.value).toBe('');
    expect(instance['createForm'].controls.transferBufferMinutes.value).toBe(0);
  });

  it('permite escolher o papel Receção na criação e repõe Funcionário após criar', async () => {
    const receptionist: TeamMember = {
      id: 'rec-1',
      userId: 'user-rec',
      name: 'Rita Receção',
      username: 'rita.rececao',
      active: true,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [
        {
          establishmentId: 'est-1',
          establishmentName: 'Gabinete Principal',
          role: 'Reception',
          active: true,
          practitionerId: null,
          version: 1,
        },
      ],
    };
    mockTeamApi.create.mockReturnValue(of(receptionist));
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const instance = fixture.componentInstance;
    instance['showCreateForm'].set(true);
    fixture.detectChanges();

    const roleSelect = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(
      '#create-role',
    )!;
    expect(roleSelect).not.toBeNull();
    expect(Array.from(roleSelect.options, (opt) => opt.value)).toEqual([
      'Practitioner',
      'Reception',
      'Admin',
    ]);

    instance['createForm'].patchValue({
      name: 'Rita Receção',
      username: 'rita.rececao',
      password: 'InitialPassword123!',
      role: 'Reception',
    });
    fixture.detectChanges();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('#create-role-help')?.textContent,
    ).toContain('Não cria perfil de agenda automaticamente');

    await instance['create']();
    fixture.detectChanges();

    expect(mockTeamApi.create).toHaveBeenCalledWith({
      name: 'Rita Receção',
      username: 'rita.rececao',
      email: '',
      password: 'InitialPassword123!',
      establishmentId: 'est-1',
      role: 'Reception',
      transferBufferMinutes: 0,
    });
    expect(toastMessages()).toContain('Conta de receção criada');
    expect(instance['createForm'].controls.role.value).toBe('Practitioner');
  });

  it('seleciona o primeiro gabinete ativo na criação quando o gabinete atual está suspenso', async () => {
    mockTeamApi.establishments.mockReturnValue(
      of([
        {
          id: 'est-1',
          organizationId: 'org-1',
          name: 'Gabinete Suspenso',
          timeZone: 'Europe/Lisbon',
          active: false,
          version: 1,
        },
        {
          id: 'est-2',
          organizationId: 'org-1',
          name: 'Gabinete Ativo',
          timeZone: 'Europe/Lisbon',
          active: true,
          version: 1,
        },
        {
          id: 'est-other',
          organizationId: 'org-2',
          name: 'Outra Organização',
          timeZone: 'Europe/Lisbon',
          active: true,
          version: 1,
        },
      ]),
    );
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const select = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(
      '#create-establishment',
    )!;
    expect([...select.options].map((option) => option.value)).toEqual(['est-2']);
    expect(select.value).toBe('est-2');
  });
});
