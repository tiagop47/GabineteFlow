import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { AgendaProfile, TeamApi } from '../../core/team-api';
import { Team } from './team';

describe('Sincronização dos perfis ao mudar de gabinete', () => {
  const api = {
    ensureLeaderMember: vi.fn(() => of({})),
    list: vi.fn(() => of({ items: [], page: 1, totalPages: 1 })),
    establishments: vi.fn(() => of([])),
    agendaProfiles: vi.fn(),
  };
  const profile = (id: string): AgendaProfile => ({
    id,
    name: id,
    active: true,
    staffMemberId: null,
    staffMemberName: null,
    appointments: 0,
    upcomingAppointments: 0,
  });
  beforeEach(() => {
    vi.clearAllMocks();
    api.agendaProfiles.mockReturnValue(of([]));
    TestBed.configureTestingModule({
      imports: [Team],
      providers: [
        provideRouter([]),
        { provide: TeamApi, useValue: api },
        { provide: Auth, useValue: { establishments: () => Promise.resolve([]) } },
        { provide: ClinicApi, useValue: { practitioners: () => of([]) } },
      ],
    });
    TestBed.inject(Session).user.set({
      id: 'leader',
      name: 'leader',
      roles: ['Admin'],
      organizationRole: 'Leader',
      organizationId: 'organization',
      clinicId: 'a',
      clinicName: 'Gabinete A',
      timeZone: 'UTC',
      capabilities: ['Team.Manage'],
    });
  });

  it.each(['success', 'error'])(
    'ignora a resposta antiga (%s) depois de carregar os perfis do novo gabinete',
    async (outcome) => {
      const fixture = TestBed.createComponent(Team);
      fixture.detectChanges();
      await fixture.whenStable();
      const component = fixture.componentInstance;
      const old = new Subject<AgendaProfile[]>();
      const current = new Subject<AgendaProfile[]>();
      api.agendaProfiles.mockImplementation((id: string) => (id === 'a' ? old : current));
      component['profiles'].set([profile('old-visible')]);
      const first = component['loadProfiles']('a');
      expect(component['profiles']()).toEqual([]);
      const second = component['loadProfiles']('b');
      current.next([profile('profile-b')]);
      await second;
      if (outcome === 'error') old.error(new Error('Resposta antiga'));
      else old.next([profile('profile-a')]);
      await first;
      expect(component['profiles']().map((item) => item.id)).toEqual(['profile-b']);
    },
  );

  it('limpa perfis e a escolha anterior quando o gabinete é retirado', async () => {
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    await fixture.whenStable();
    const component = fixture.componentInstance;
    component['assignmentForm'].controls.establishmentId.setValue('a');
    fixture.detectChanges();
    await fixture.whenStable();
    component['profiles'].set([profile('profile-a')]);
    component['assignmentForm'].controls.practitionerId.setValue('profile-a');
    component['assignmentForm'].controls.establishmentId.setValue('');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(component['profiles']()).toEqual([]);
    expect(component['assignmentForm'].controls.practitionerId.value).toBe('');
  });
});
