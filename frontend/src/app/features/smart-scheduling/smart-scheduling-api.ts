import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Appointment, PagedResult } from '../../core/models';

export interface WaitlistEntry {
  id: string;
  patientId: string;
  patientName: string;
  patientPhone: string | null;
  serviceId: string;
  serviceName: string;
  preferredPractitionerId: string | null;
  earliestStart: string;
  latestEnd: string;
  requestedAt: string;
  status: 'Waiting' | 'Booked' | 'Cancelled';
  version: number;
  appointmentId: string | null;
}
export interface Vacancy {
  id: string;
  serviceName: string;
  practitionerName: string;
  startsAt: string;
  endsAt: string;
}
export interface Suggestion {
  entryId: string;
  version: number;
  patientName: string;
  patientPhone: string | null;
  startsAt: string;
  endsAt: string;
  serviceId: string;
  practitionerId: string;
  equipmentId: string | null;
}
@Injectable({ providedIn: 'root' })
export class SmartSchedulingApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/smart-scheduling';
  list(page: number) {
    return this.http.get<PagedResult<WaitlistEntry>>(`${this.base}/waitlist`, { params: { page } });
  }
  add(value: {
    patientId: string;
    serviceId: string;
    preferredPractitionerId: string | null;
    earliestStart: string;
    latestEnd: string;
  }) {
    return this.http.post<{ id: string; version: number }>(`${this.base}/waitlist`, value);
  }
  cancel(entry: WaitlistEntry) {
    return this.http.post<void>(`${this.base}/waitlist/${entry.id}/cancel`, {
      version: entry.version,
    });
  }
  vacancies() {
    return this.http.get<Vacancy[]>(`${this.base}/vacancies`);
  }
  suggestions(id: string) {
    return this.http.get<Suggestion[]>(`${this.base}/vacancies/${id}/suggestions`);
  }
  approve(suggestion: Suggestion, vacancyId: string) {
    return this.http.post<Appointment>(`${this.base}/waitlist/${suggestion.entryId}/approve`, {
      vacancyId,
      version: suggestion.version,
      startsAt: suggestion.startsAt,
      endsAt: suggestion.endsAt,
      serviceId: suggestion.serviceId,
      practitionerId: suggestion.practitionerId,
      equipmentId: suggestion.equipmentId,
    });
  }
}
