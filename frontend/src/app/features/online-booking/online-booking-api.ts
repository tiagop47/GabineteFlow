import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { PUBLIC_ANONYMOUS } from '../../core/auth';
import { Appointment } from '../../core/models';

export interface OnlineBookingSettings {
  enabled: boolean;
  slug: string;
  minNoticeHours: number;
  maxDaysAhead: number;
  serviceIds: string[];
  intro: string | null;
  privacyNotice?: string | null;
  version: number;
}

export interface PublicPractitioner {
  id: string;
  name: string;
  imageUrl?: string | null;
}

export interface OnlineBookingPhoto {
  practitionerId: string;
  pngBase64: string | null;
  published: boolean;
  version: number;
}

export interface SaveOnlineBookingPhoto {
  pngBase64: string | null;
  published: boolean;
  remove: boolean;
  version: number;
}

export interface PublicBookingPage {
  clinicName: string;
  timeZone: string;
  intro: string | null;
  minNoticeHours: number;
  maxDaysAhead: number;
  services: { id: string; name: string; durationMinutes: number }[];
  practitioners: PublicPractitioner[];
  privacyNotice?: string | null;
}

export interface PublicSlot {
  practitionerId: string;
  practitionerName: string;
  startsAt: string;
  endsAt: string;
}

export interface OnlineBookingReadiness {
  bookablePractitioners: { id: string; name: string }[];
  unavailablePractitioners: { id: string; name: string }[];
}

export interface OnlineBookingRequest {
  serviceId: string;
  practitionerId: string | null;
  startsAt: string;
  name: string;
  phone: string;
  email: string | null;
  consent: boolean;
  website: string;
}

export interface PendingOnlineRequest {
  id: string;
  version: number;
  startsAt: string;
  endsAt: string;
  patientId: string;
  patientName: string;
  patientPhone: string | null;
  patientEmail: string | null;
  serviceName: string;
  practitionerName: string;
  possibleDuplicates?: PossibleDuplicate[] | null;
}

export interface PossibleDuplicate {
  id: string;
  name: string;
  phone: string | null;
  email: string | null;
}

export interface OnlineBookingReceipt {
  reference: string;
  startsAt: string;
  endsAt: string;
  serviceName: string;
  practitionerName: string;
}

export interface PublicProfile {
  tagline: string | null;
  about: string | null;
  addressLine: string | null;
  postalCode: string | null;
  city: string | null;
  phone: string | null;
  email: string | null;
  openingHours: string | null;
  highlights: string[];
  showServices: boolean;
  showTeam: boolean;
  showEquipment: boolean;
  showContacts: boolean;
  version: number;
}

export interface PublicHomeContacts {
  addressLine: string | null;
  postalCode: string | null;
  city: string | null;
  phone: string | null;
  email: string | null;
  openingHours: string | null;
}

export interface PublicHomeService {
  id: string;
  name: string;
  durationMinutes: number;
  description: string | null;
  category: string | null;
}

export interface PublicHomeEquipment {
  id: string;
  name: string;
  description: string | null;
}

export interface PublicHomePage {
  clinicName: string;
  slug: string;
  timeZone: string;
  tagline: string | null;
  about: string | null;
  intro: string | null;
  contacts: PublicHomeContacts | null;
  highlights: string[];
  services: PublicHomeService[];
  team: PublicPractitioner[];
  equipment: PublicHomeEquipment[];
  bookingAvailable: boolean;
}

@Injectable({ providedIn: 'root' })
export class OnlineBookingApi {
  private readonly http = inject(HttpClient);

  photo(practitionerId: string) {
    return this.http.get<OnlineBookingPhoto>(
      `/api/online-booking/practitioners/${encodeURIComponent(practitionerId)}/photo`,
    );
  }
  savePhoto(practitionerId: string, body: SaveOnlineBookingPhoto) {
    return this.http.put<OnlineBookingPhoto>(
      `/api/online-booking/practitioners/${encodeURIComponent(practitionerId)}/photo`,
      body,
    );
  }

  // Public page (anonymous) ---------------------------------------------------------------------------
  private anonymousContext(): HttpContext {
    return new HttpContext().set(PUBLIC_ANONYMOUS, true);
  }
  home(slug: string) {
    return this.http.get<PublicHomePage>(`/api/public/booking/${encodeURIComponent(slug)}/home`, {
      context: this.anonymousContext(),
    });
  }
  privacy(slug: string) {
    return this.http.get<{ privacyNotice: string | null }>(
      `/api/public/booking/${encodeURIComponent(slug)}/privacy`,
      { context: this.anonymousContext() },
    );
  }
  page(slug: string) {
    return this.http.get<PublicBookingPage>(`/api/public/booking/${encodeURIComponent(slug)}`, {
      context: this.anonymousContext(),
    });
  }
  slots(slug: string, serviceId: string, date: string, practitionerId: string | null) {
    const params: Record<string, string> = { serviceId, date };
    if (practitionerId) params['practitionerId'] = practitionerId;
    return this.http.get<PublicSlot[]>(`/api/public/booking/${encodeURIComponent(slug)}/slots`, {
      params,
      context: this.anonymousContext(),
    });
  }
  request(slug: string, body: OnlineBookingRequest, key: string) {
    return this.http.post<OnlineBookingReceipt>(
      `/api/public/booking/${encodeURIComponent(slug)}/requests`,
      body,
      {
        headers: { 'Idempotency-Key': key },
      },
    );
  }

  // Clinic side ---------------------------------------------------------------------------------------
  settings() {
    return this.http.get<OnlineBookingSettings | null>('/api/online-booking/settings');
  }
  readiness() {
    return this.http.get<OnlineBookingReadiness>('/api/online-booking/readiness');
  }
  saveSettings(value: OnlineBookingSettings) {
    return this.http.put<OnlineBookingSettings>('/api/online-booking/settings', value);
  }
  profile() {
    return this.http.get<PublicProfile>('/api/online-booking/profile');
  }
  saveProfile(value: PublicProfile) {
    return this.http.put<PublicProfile>('/api/online-booking/profile', value);
  }
  pending() {
    return this.http.get<PendingOnlineRequest[]>('/api/online-booking/requests');
  }
  approve(appointment: Pick<Appointment, 'id' | 'version'>, existingPatientId?: string) {
    return this.http.post<Appointment>(
      `/api/online-booking/requests/${appointment.id}/approve`,
      existingPatientId ? { existingPatientId } : null,
      {
        headers: { 'If-Match': `"${appointment.version}"` },
      },
    );
  }
  decline(appointment: Pick<Appointment, 'id' | 'version'>) {
    return this.http.post<Appointment>(`/api/appointments/${appointment.id}/cancel`, null, {
      headers: { 'If-Match': `"${appointment.version}"` },
    });
  }
}
