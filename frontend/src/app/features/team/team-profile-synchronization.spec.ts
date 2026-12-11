import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { AgendaProfile, TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';

describe('Sincronização dos perfis ao mudar de gabinete', () => {
  let members: TeamMember[] = [];
  const api = {
    ensureLeaderMember: vi.fn(() => of({})),
    list: vi.fn(() => of({ items: members, page: 1, totalPages: 1 })),
    establishments: vi.fn(() =>
      of(
        ['a', 'b', 'new'].map((id) => ({
          id,
          organizationId: 'organization',
          name: `Gabinete ${id}`,
          timeZone: 'UTC',
          active: true,
          createdAt: '2026-12-05T00:00:00Z',
        })),
      ),
    ),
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
  const member = (role: string, active = true): TeamMember => ({
    id: 'member',
    userId: 'staff-user',
    name: 'Sofia',
    username: 'sofia',
    active: true,
    transferBufferMinutes: 0,
    version: 1,
    assignments: [
      {
        establishmentId: 'a',
        establishmentName: 'Gabinete A',
        role,
        active,
        practitionerId: 'current-profile',
        version: 2,
      },
      {
        establishmentId: 'b',
        establishmentName: 'Gabinete B',
        role: 'Admin',
        active: false,
        practitionerId: 'profile-b',
        version: 4,
      },
    ],
  });
  beforeEach(() => {
    vi.clearAllMocks();
    members = [member('Practitioner')];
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

  async function render(people = members) {
    members = people;
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }
  function selectMember(fixture: ComponentFixture<Team>, name = 'Sofia') {
    const page = fixture.nativeElement as HTMLElement;
    const row = Array.from(page.querySelectorAll<HTMLButtonElement>('.member-row')).find((row) =>
      row.textContent?.includes(name),
    );
    if (!row) throw new Error(`Funcionário ausente: ${name}`);
    row.click();
    fixture.detectChanges();
  }
  function field(fixture: ComponentFixture<Team>, name: string) {
    const role = (fixture.nativeElement as HTMLElement).querySelector(
      '.details select[formControlName="role"]',
    );
    const input = role
      ?.closest('form')
      ?.querySelector<HTMLSelectElement>(`[formControlName="${name}"]`);
    if (!input) throw new Error(`Campo ausente: ${name}`);
    return input;
  }
  async function choose(fixture: ComponentFixture<Team>, name: string, value: string) {
    const input = field(fixture, name);
    input.value = value;
    input.dispatchEvent(new Event('change', { bubbles: true }));
    fixture.detectChanges();
    await fixture.whenStable();
  }
  function profileOptions(fixture: ComponentFixture<Team>) {
    return Array.from(field(fixture, 'practitionerId').options).map((option) => option.value);
  }

  it('repõe o papel e limpa a escolha de outro perfil ao trocar de pessoa', async () => {
    api.agendaProfiles.mockReturnValue(of([profile('old-profile')]));
    const fixture = await render([
      member('Practitioner'),
      { ...member('Reception'), id: 'other-member', name: 'Outra pessoa' },
      { ...member('Admin'), id: 'new-member', name: 'Nova pessoa', assignments: [] },
    ]);
    selectMember(fixture);
    await choose(fixture, 'practitionerId', 'old-profile');
    expect(field(fixture, 'practitionerId').value).toBe('old-profile');
    selectMember(fixture, 'Outra pessoa');
    expect(field(fixture, 'establishmentId').value).toBe('a');
    expect(field(fixture, 'role').value).toBe('Reception');
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[formControlName="practitionerId"]'),
    ).toBeNull();
    selectMember(fixture, 'Nova pessoa');
    expect(field(fixture, 'role').value).toBe('Practitioner');
    expect(field(fixture, 'practitionerId').value).toBe('');
  });

  it.each([true, false])(
    'reflete o papel de uma associação ativa=%s ao selecionar a pessoa',
    async (active) => {
      const fixture = await render([member('Reception', active)]);
      selectMember(fixture);
      expect(field(fixture, 'role').value).toBe('Reception');
      expect(
        (fixture.nativeElement as HTMLElement).querySelector('[formControlName="practitionerId"]'),
      ).toBeNull();
      await choose(fixture, 'role', 'Practitioner');
      expect(field(fixture, 'practitionerId').value).toBe('');
    },
  );

  it('sincroniza imediatamente o papel por gabinete, incluindo acesso revogado e associação nova', async () => {
    const fixture = await render([member('Reception')]);
    selectMember(fixture);
    await choose(fixture, 'establishmentId', 'b');
    expect(field(fixture, 'role').value).toBe('Admin');
    await choose(fixture, 'role', 'Practitioner');
    expect(field(fixture, 'practitionerId').value).toBe('');
    await choose(fixture, 'establishmentId', 'new');
    expect(field(fixture, 'role').value).toBe('Practitioner');
    expect(field(fixture, 'practitionerId').value).toBe('');
    await choose(fixture, 'establishmentId', 'a');
    expect(field(fixture, 'role').value).toBe('Reception');
  });

  it.each(['success', 'error'])(
    'ignora a resposta antiga (%s) depois de carregar os perfis do novo gabinete',
    async (outcome) => {
      const old = new Subject<AgendaProfile[]>();
      const current = new Subject<AgendaProfile[]>();
      api.agendaProfiles.mockReturnValue(of([profile('old-visible')]));
      const fixture = await render();
      selectMember(fixture);
      expect(profileOptions(fixture)).toContain('old-visible');
      api.agendaProfiles.mockImplementation((id: string) => (id === 'new' ? old : current));
      await choose(fixture, 'establishmentId', 'new');
      expect(profileOptions(fixture)).not.toContain('old-visible');
      await choose(fixture, 'establishmentId', 'a');
      current.next([profile('profile-current')]);
      await fixture.whenStable();
      if (outcome === 'error') old.error(new Error('Resposta antiga'));
      else old.next([profile('profile-old')]);
      await fixture.whenStable();
      expect(profileOptions(fixture)).toEqual(['', 'profile-current']);
    },
  );

  it('limpa perfis e a escolha anterior quando o gabinete é retirado', async () => {
    api.agendaProfiles.mockReturnValue(of([profile('profile-a')]));
    const fixture = await render();
    selectMember(fixture);
    await choose(fixture, 'practitionerId', 'profile-a');
    expect(field(fixture, 'practitionerId').value).toBe('profile-a');
    await choose(fixture, 'establishmentId', '');
    expect(profileOptions(fixture)).toEqual(['']);
    expect(field(fixture, 'practitionerId').value).toBe('');
  });
});
