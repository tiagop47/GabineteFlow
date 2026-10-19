import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { TeamApi, TeamMember } from '../../core/team-api';
import { TeamAgendaSetup } from './team-agenda-setup';

describe('Ligação da equipa à agenda e horários', () => {
  const api = { practitioners: vi.fn() };
  const team = { assign: vi.fn() };
  const session = {
    user: signal({
      id: 'leader',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      organizationRole: 'Leader',
    }),
  };
  const leader: TeamMember = {
    id: 'staff',
    userId: 'leader',
    name: 'Maria',
    username: 'maria',
    active: true,
    version: 1,
    transferBufferMinutes: 0,
    assignments: [],
  };
  beforeEach(() => {
    vi.resetAllMocks();
    api.practitioners.mockReturnValue(of([{ id: 'profile', name: 'Maria', active: true }]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        { provide: TeamApi, useValue: team },
        { provide: Session, useValue: session },
      ],
    });
  });
  function create(member: TeamMember) {
    const fixture = TestBed.createComponent(TeamAgendaSetup);
    fixture.componentRef.setInput('member', member);
    fixture.detectChanges();
    return fixture;
  }
  it('não inventa agenda para o líder e só a ativa por ação explícita', async () => {
    const fixture = create(leader);
    expect(api.practitioners).not.toHaveBeenCalled();
    expect(team.assign).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Ativar a minha agenda');
    team.assign.mockReturnValue(of(leader));
    await fixture.componentInstance['activateLeader']();
    expect(team.assign).toHaveBeenCalledWith(leader, 'clinic', 'Practitioner');
  });
  it('usa o perfil efetivamente associado ao gabinete e limpa-o ao selecionar outra pessoa', () => {
    const assigned = {
      ...leader,
      assignments: [
        {
          establishmentId: 'clinic',
          establishmentName: 'Gabinete',
          role: 'Practitioner',
          active: true,
          practitionerId: 'profile',
          version: 1,
        },
      ],
    };
    const fixture = create(assigned);
    expect(fixture.nativeElement.textContent).toContain('Agenda de Maria');
    expect(fixture.nativeElement.querySelector('a').getAttribute('href')).toBe('/agenda');
    fixture.componentRef.setInput('member', { ...leader, userId: 'other' });
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Agenda de Maria');
    expect(fixture.nativeElement.textContent).not.toContain('Ativar a minha agenda');
  });
  it('não apresenta um perfil inativo nem atribuições de outros gabinetes', () => {
    api.practitioners.mockReturnValue(of([{ id: 'profile', name: 'Antigo', active: false }]));
    const fixture = create({
      ...leader,
      userId: 'other',
      assignments: [
        {
          establishmentId: 'clinic',
          establishmentName: 'Gabinete',
          role: 'Practitioner',
          active: true,
          practitionerId: 'profile',
          version: 1,
        },
      ],
    });
    expect(fixture.nativeElement.querySelector('a')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('não está ativo');
  });
});
