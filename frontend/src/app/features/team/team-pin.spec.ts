import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';

const member = (overrides: Partial<TeamMember>): TeamMember => ({
  id: 'member-id',
  userId: 'member-user',
  username: 'membro',
  name: 'Membro Fictício',
  active: true,
  transferBufferMinutes: 0,
  version: 1,
  assignments: [],
  ...overrides,
});

const mount = async (items: TeamMember[]): Promise<HTMLElement> => {
  TestBed.configureTestingModule({
    imports: [Team],
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { data: { mode: 'employees' } } } },
      { provide: Auth, useValue: {} },
      { provide: ClinicApi, useValue: { practitioners: () => of([]) } },
      {
        provide: Session,
        useValue: {
          user: signal({
            id: 'leader-user',
            organizationRole: 'Leader',
            capabilities: ['Team.Manage'],
            clinicId: 'est-1',
          }),
          contextEpoch: signal(0),
        },
      },
      {
        provide: TeamApi,
        useValue: {
          list: () => of({ items, page: 1, totalPages: 1, totalCount: items.length }),
          establishments: () => of([]),
          ensureLeaderMember: () => of({}),
          agendaProfiles: () => of([]),
        },
      },
    ],
  });

  const fixture = TestBed.createComponent(Team);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  fixture.componentInstance['select'](items[0]);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
};

const enabledPinActions = (host: HTMLElement) =>
  Array.from(host.querySelectorAll<HTMLButtonElement>('gf-staff-pin-section button'))
    .filter((button) => !button.disabled)
    .map((button) => button.textContent?.trim());

describe('PIN do tablet na ficha do funcionário', () => {
  it('só permite remover o PIN de um funcionário inativo', async () => {
    const host = await mount([
      member({
        id: 'inactive-member',
        userId: 'inactive-user',
        username: 'marta',
        name: 'Marta Inativa',
        active: false,
      }),
    ]);

    expect(enabledPinActions(host)).toEqual(['Remover PIN']);
  });

  it('desativa a definição de PIN quando o servidor marca o membro como não elegível', async () => {
    const host = await mount([
      member({
        id: 'practitioner-member',
        userId: 'practitioner-user',
        name: 'Prac Fictício',
        canHoldSigningPin: false,
        assignments: [
          {
            establishmentId: 'est-1',
            establishmentName: 'Gabinete',
            role: 'Practitioner',
            active: true,
            practitionerId: null,
            version: 1,
          },
        ],
      }),
    ]);

    expect(enabledPinActions(host)).toEqual(['Remover PIN']);
  });

  it('permite definir o PIN quando o servidor marca o membro como elegível', async () => {
    const host = await mount([member({ canHoldSigningPin: true })]);

    expect(enabledPinActions(host)).toEqual(['Definir / alterar PIN', 'Remover PIN']);
  });
});
