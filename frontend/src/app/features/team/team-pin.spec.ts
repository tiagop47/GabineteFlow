import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';

describe('PIN do tablet na ficha do funcionário', () => {
  it('só permite remover o PIN de um funcionário inativo', async () => {
    const member: TeamMember = {
      id: 'inactive-member',
      userId: 'inactive-user',
      username: 'marta',
      name: 'Marta Inativa',
      active: false,
      transferBufferMinutes: 0,
      version: 1,
      assignments: [],
    };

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
          },
        },
        {
          provide: TeamApi,
          useValue: {
            list: (_query: string, _page: number, activeOnly: boolean) => {
              const items = activeOnly ? [] : [member];
              return of({ items, page: 1, totalPages: 1, totalCount: items.length });
            },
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
    const host: HTMLElement = fixture.nativeElement;
    host.querySelector<HTMLInputElement>('.team-filter-bar input')!.click();
    await fixture.whenStable();
    fixture.detectChanges();
    host.querySelector<HTMLButtonElement>('.member-row')!.click();
    fixture.detectChanges();

    const buttons = Array.from(
      host.querySelectorAll<HTMLButtonElement>('gf-staff-pin-section button'),
    );
    const enabledActions = buttons.filter((button) => !button.disabled);
    expect(enabledActions.map((button) => button.textContent?.trim())).toEqual(['Remover PIN']);
  });
});
