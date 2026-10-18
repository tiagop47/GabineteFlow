import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';

export interface WeeklyWindow {
  dayOfWeek: number;
  startMinute: number;
  endMinute: number;
}

export interface Availability {
  practitionerId: string;
  timeZone: string;
  enforced: boolean;
  windows: WeeklyWindow[];
  closedDates: string[];
  version: number;
}

@Injectable({ providedIn: 'root' })
export class AvailabilityApi {
  private readonly http = inject(HttpClient);
  get(id: string) {
    return this.http.get<Availability>(`/api/practitioners/${id}/availability`);
  }
  update(
    id: string,
    value: Pick<Availability, 'enforced' | 'windows' | 'closedDates' | 'version'>,
  ) {
    return this.http.put<Availability>(`/api/practitioners/${id}/availability`, value);
  }
}
