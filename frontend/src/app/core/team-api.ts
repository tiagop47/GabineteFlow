import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { PagedResult } from './models';

export interface TeamAssignment {
  establishmentId: string;
  establishmentName: string;
  role: string;
  active: boolean;
  practitionerId: string | null;
  version: number;
}
export interface TeamMember {
  id: string;
  userId: string;
  name: string;
  username: string | null;
  active: boolean;
  transferBufferMinutes: number;
  version: number;
  assignments: TeamAssignment[];
  email?: string | null;
  emailConfirmed?: boolean;
}
/** Agenda profile of a workspace: whose it is in the team and how many appointments it holds. */
export interface AgendaProfile {
  id: string;
  name: string;
  active: boolean;
  staffMemberId: string | null;
  staffMemberName: string | null;
  appointments: number;
  upcomingAppointments: number;
}
export interface CreatedEstablishment {
  id: string;
  organizationId: string;
  name: string;
  timeZone: string;
  active: boolean;
  createdAt: string;
}
@Injectable({ providedIn: 'root' })
export class TeamApi {
  private readonly http = inject(HttpClient);
  ensureLeaderMember() {
    return this.http.post<TeamMember>('/api/team/members/self', {});
  }
  list(query: string, page: number) {
    return this.http.get<PagedResult<TeamMember>>('/api/team/members', {
      params: { query, page, pageSize: 20 },
    });
  }
  create(value: {
    name: string;
    username: string;
    password: string;
    transferBufferMinutes: number;
    establishmentId?: string;
    email?: string | null;
  }) {
    return this.http.post<TeamMember>('/api/team/members', value);
  }
  update(
    member: TeamMember,
    value: { name: string; active: boolean; transferBufferMinutes: number },
  ) {
    return this.http.put<TeamMember>(`/api/team/members/${member.id}`, {
      ...value,
      version: member.version,
    });
  }
  /** The temporary password comes back once; the colleague must replace it at the next sign-in. */
  resetPassword(id: string) {
    return this.http.post<{ temporaryPassword: string }>(
      `/api/team/members/${id}/reset-password`,
      {},
    );
  }
  delete(id: string) {
    return this.http.delete<void>(`/api/team/members/${id}`);
  }
  /** practitionerId: an existing agenda profile of the workspace to give to this person (keeps its history). */
  assign(
    member: TeamMember,
    establishmentId: string,
    role: string,
    practitionerId?: string | null,
  ) {
    const existing = member.assignments.find((a) => a.establishmentId === establishmentId);
    return this.http.put<TeamMember>(
      `/api/team/members/${member.id}/assignments/${establishmentId}`,
      {
        role,
        version: existing?.version ?? 0,
        practitionerId:
          role === 'Practitioner' ? practitionerId || (existing?.practitionerId ?? null) : null,
      },
    );
  }
  agendaProfiles(establishmentId: string) {
    return this.http.get<AgendaProfile[]>(
      `/api/team/establishments/${establishmentId}/agenda-profiles`,
    );
  }
  revoke(member: TeamMember, assignment: TeamAssignment) {
    return this.http.delete<void>(
      `/api/team/members/${member.id}/assignments/${assignment.establishmentId}`,
      {
        params: { version: assignment.version },
      },
    );
  }
  createEstablishment(value: { name: string; timeZone?: string }) {
    return this.http.post<CreatedEstablishment>('/api/organization/establishments', value);
  }
  establishments() {
    return this.http.get<CreatedEstablishment[]>('/api/organization/establishments');
  }
  updateEstablishment(
    establishment: CreatedEstablishment,
    value: { name: string; timeZone: string; active: boolean },
  ) {
    return this.http.put<CreatedEstablishment>(
      `/api/organization/establishments/${establishment.id}`,
      {
        ...value,
        previousName: establishment.name,
        previousTimeZone: establishment.timeZone,
        previousActive: establishment.active,
      },
    );
  }
}
