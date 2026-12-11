import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { longReadContext } from './http-timeout';
import { PagedResult } from './models';

export type EstablishmentRole = 'Practitioner' | 'Reception' | 'Admin';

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
  /** Server-computed: active member who can hold a tablet signing exit PIN (leader or Admin/Reception). */
  canHoldSigningPin?: boolean;
  email?: string | null;
  emailConfirmed?: boolean;
  /** Grants beyond the employee's own agenda, valid in every workspace of the organization. */
  permissions?: string[];
}
/** What the leader can grant on top of the employee's own agenda (StaffPermissions on the server). */
export const STAFF_PERMISSIONS = [
  {
    code: 'Agenda.Team',
    label: 'Ver a agenda de toda a equipa',
    hint: 'Vê as marcações dos colegas e pode registar a chegada dos seus clientes. Sem esta opção vê apenas a própria agenda.',
  },
  {
    code: 'Agenda.TeamBilled',
    label: 'Ver a agenda da equipa — só marcações faturadas no XD',
    hint: 'Vê toda a própria agenda e, dos colegas, apenas as marcações de clientes ligados ao XD com fatura (FT, FR ou FS) não anulada nesse dia. Se também tiver «Ver a agenda de toda a equipa», vê tudo.',
  },
] as const;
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
  /** `activeOnly` filters on the server, so pages and totals count only the staff the list shows. */
  list(query: string, page: number, activeOnly = true) {
    return this.http.get<PagedResult<TeamMember>>('/api/team/members', {
      params: activeOnly
        ? { query, page, pageSize: 20, active: true }
        : { query, page, pageSize: 20 },
    });
  }
  create(value: {
    name: string;
    username: string;
    password: string;
    transferBufferMinutes: number;
    establishmentId?: string;
    email?: string | null;
    role?: EstablishmentRole;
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
  setPermissions(member: TeamMember, permissions: string[]) {
    return this.http.put<TeamMember>(`/api/team/members/${member.id}/permissions`, {
      permissions,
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
  /** Sets or replaces the tablet signing exit PIN (4–8 ASCII digits). */
  setPin(staffMemberId: string, pin: string) {
    return this.http.put<void>(`/api/team/members/${staffMemberId}/pin`, { pin });
  }
  /** Removes the tablet signing exit PIN (idempotent when none exists). */
  removePin(staffMemberId: string) {
    return this.http.delete<void>(`/api/team/members/${staffMemberId}/pin`);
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
    createNewProfile = false,
  ) {
    const existing = member.assignments.find((a) => a.establishmentId === establishmentId);
    return this.http.put<TeamMember>(
      `/api/team/members/${member.id}/assignments/${establishmentId}`,
      {
        role,
        version: existing?.version ?? 0,
        practitionerId:
          role === 'Practitioner' && !createNewProfile
            ? practitionerId || (existing?.practitionerId ?? null)
            : null,
        createNewProfile,
      },
    );
  }
  agendaProfiles(establishmentId: string) {
    return this.http.get<AgendaProfile[]>(
      `/api/team/establishments/${establishmentId}/agenda-profiles`,
      { context: longReadContext() },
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
