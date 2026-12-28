import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { map } from 'rxjs';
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
  preIntakeEnabled?: boolean;
  version: number;
}

export interface PublicPractitioner {
  id: string;
  name: string;
  imageUrl?: string | null;
}

export interface OnlineBookingPhotoState {
  pngBase64: string | null;
  published: boolean;
  version: number;
}

export interface OnlineBookingPhoto extends OnlineBookingPhotoState {
  practitionerId: string;
}

interface OnlineBookingEquipmentPhoto extends OnlineBookingPhotoState {
  equipmentId: string;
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
  services: { id: string; name: string; durationMinutes: number; equipmentId?: string | null }[];
  practitioners: PublicPractitioner[];
  equipment?: PublicPractitioner[] | null;
  privacyNotice?: string | null;
}

export interface PublicSlot {
  practitionerId: string;
  practitionerName: string;
  startsAt: string;
  endsAt: string;
  equipmentId?: string | null;
}

export interface ReadinessPractitioner {
  id: string;
  name: string;
  imageUrl?: string | null;
  hasPublishedPhoto?: boolean;
}

export interface OnlineBookingReadiness {
  bookablePractitioners: ReadinessPractitioner[];
  unavailablePractitioners: ReadinessPractitioner[];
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

export type ProposalStatus = 'None' | 'Proposed' | 'Accepted' | 'Declined' | 'Expired';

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
  proposalStatus?: ProposalStatus | null;
  proposalVersion?: number | null;
  proposedStartsAt?: string | null;
  proposedEndsAt?: string | null;
  proposalExpiresAt?: string | null;
  canProposeInPortal?: boolean;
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
  showPrices?: boolean;
  pagePublished?: boolean | null;
  hasCoverPhoto?: boolean;
  version: number;
}

export interface SavePublicProfile extends Omit<PublicProfile, 'pagePublished' | 'hasCoverPhoto'> {
  pagePublished?: boolean;
}

export type OnlineBookingNewsStatus = 'Draft' | 'Published' | 'Withdrawn';

export interface OnlineBookingNewsItem {
  id: string;
  title: string;
  body: string;
  status: OnlineBookingNewsStatus;
  publishedAt: string | null;
  version: number;
}

export interface CreateOnlineBookingNews {
  title: string;
  body: string;
}

export interface UpdateOnlineBookingNews {
  title: string;
  body: string;
  version: number;
}

export interface PublicHomeNewsItem {
  id: string;
  title: string;
  body: string;
  publishedAt: string;
}

export type PortalRequestStatus =
  'Pending' | 'Proposed' | 'Accepted' | 'Cancelled' | 'Completed' | 'NoShow' | 'Expired';

export interface PortalRequestItem {
  id: string;
  startsAt: string;
  endsAt?: string | null;
  serviceId?: string | null;
  serviceName: string;
  practitionerId?: string | null;
  practitionerName: string;
  status: PortalRequestStatus;
  proposalStatus?: ProposalStatus | null;
  proposalVersion?: number | null;
  proposedStartsAt?: string | null;
  proposedEndsAt?: string | null;
  proposalExpiresAt?: string | null;
  preIntakeStatus?: 'None' | 'Submitted' | 'Revoked';
}

export interface PortalRequests {
  timeZone: string;
  items: PortalRequestItem[];
  hasMore: boolean;
  preIntakeEnabled?: boolean;
}

export interface PortalSessionPack {
  id: string;
  packName: string;
  serviceId: string | null;
  serviceName: string | null;
  totalSessions: number;
  remainingSessions: number;
  expiresAt: string | null;
  expiringSoon: boolean;
}

export interface PatientPortalEquipmentServiceItem {
  id: string;
  name: string;
  durationMinutes: number;
}

export interface PatientPortalEquipmentItem {
  id: string;
  name: string;
  publicDescription?: string | null;
  inMaintenance: boolean;
  imageUrl: string | null;
  utilizationPercent: number | null;
  demandLevel: 'low' | 'moderate' | 'high' | 'unavailable';
  periodLabel: string;
  services: PatientPortalEquipmentServiceItem[];
}

export interface PatientPortalEquipmentResponse {
  items: PatientPortalEquipmentItem[];
  generatedAt: string;
}

export type PortalPreIntakeStatus = 'Submitted' | 'Revoked' | 'Purged' | 'Anonymized';

export interface PortalPreIntakeView {
  appointmentId: string;
  status: PortalPreIntakeStatus;
  mainReason: string | null;
  allergiesOrContraindications: string | null;
  currentMedicationOrConditions: string | null;
  additionalNotes: string | null;
  consentAcceptedAtUtc: string | null;
  consentVersion: string | null;
  consentRevokedAtUtc: string | null;
  updatedAtUtc: string;
  version: number;
  canEdit: boolean;
  canRevoke: boolean;
}

export interface SavePortalPreIntakeRequest {
  mainReason: string;
  allergiesOrContraindications: string | null;
  currentMedicationOrConditions: string | null;
  additionalNotes: string | null;
  consentAccepted: boolean;
  version: number;
}

export interface RevokePortalPreIntakeRequest {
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
  equipmentId?: string | null;
  price?: number | null;
}

export interface PublicHomeEquipment {
  id: string;
  name: string;
  description: string | null;
  imageUrl?: string | null;
  inMaintenance?: boolean;
}

/** Estimated next free start today per published machine; online requests still need confirmation. */
export interface PublicEquipmentAvailability {
  equipmentId: string;
  name: string;
  imageUrl: string | null;
  inMaintenance: boolean;
  nextFreeStartsAtUtc: string | null;
  serviceId: string | null;
}

export interface PublicHomePage {
  clinicName: string;
  slug: string;
  coverImageUrl?: string | null;
  timeZone: string;
  tagline: string | null;
  about: string | null;
  intro: string | null;
  contacts: PublicHomeContacts | null;
  highlights: string[];
  services: PublicHomeService[];
  team: PublicPractitioner[];
  equipment: PublicHomeEquipment[];
  news?: PublicHomeNewsItem[];
  bookingAvailable: boolean;
  bookingPaused?: boolean;
  hasOtherStores?: boolean;
}

export interface PublicCompanyHomePage {
  companyName: string;
  zones: PublicHomePage[];
}

export interface PublicStoreItem {
  slug: string;
  name: string;
  addressLine: string | null;
  postalCode: string | null;
  city: string | null;
  phone: string | null;
  coverImageUrl?: string | null;
  bookingEnabled: boolean;
}

export interface PublicStoreList {
  stores: PublicStoreItem[];
}

export interface OnlineBookingCoverPhotoView {
  pngBase64: string | null;
  version: number;
}

@Injectable({ providedIn: 'root' })
export class OnlineBookingApi {
  private readonly http = inject(HttpClient);

  coverPhoto() {
    return this.http.get<OnlineBookingCoverPhotoView>('/api/online-booking/cover-photo');
  }
  saveCoverPhoto(pngBase64: string, version: number) {
    return this.http.put<OnlineBookingCoverPhotoView>('/api/online-booking/cover-photo', {
      pngBase64,
      version,
    });
  }
  deleteCoverPhoto(version: number) {
    return this.http.delete<OnlineBookingCoverPhotoView>('/api/online-booking/cover-photo', {
      headers: { 'If-Match': `"${version}"` },
    });
  }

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
  equipmentPhoto(equipmentId: string) {
    return this.http.get<OnlineBookingEquipmentPhoto>(
      `/api/online-booking/equipment/${encodeURIComponent(equipmentId)}/photo`,
    );
  }
  saveEquipmentPhoto(equipmentId: string, body: SaveOnlineBookingPhoto) {
    return this.http.put<OnlineBookingEquipmentPhoto>(
      `/api/online-booking/equipment/${encodeURIComponent(equipmentId)}/photo`,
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
  equipmentAvailability(slug: string) {
    return this.http.get<PublicEquipmentAvailability[]>(
      `/api/public/booking/${encodeURIComponent(slug)}/equipment-availability`,
      { context: this.anonymousContext() },
    );
  }

  companyHome() {
    return this.http.get<PublicCompanyHomePage>('/api/public/home', {
      context: this.anonymousContext(),
    });
  }

  stores() {
    return this.http.get<PublicStoreList>('/api/public/stores', {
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
    // Public POSTs rely on apiInterceptor to fetch an antiforgery token before submission.
    return this.http.post<OnlineBookingReceipt>(
      `/api/public/booking/${encodeURIComponent(slug)}/requests`,
      body,
      {
        headers: { 'Idempotency-Key': key },
      },
    );
  }
  portalRequests(slug: string, page = 1) {
    return this.http.get<PortalRequests>(
      `/api/patient-portal/session/${encodeURIComponent(slug)}/requests`,
      {
        params: { page },
        context: this.anonymousContext(),
      },
    );
  }

  portalPacks(slug: string) {
    return this.http.get<PortalSessionPack[]>(
      `/api/public/patient-portal/${encodeURIComponent(slug)}/packs`,
      { withCredentials: true, context: this.anonymousContext() },
    );
  }

  portalEquipment(slug: string) {
    return this.http.get<PatientPortalEquipmentResponse>(
      `/api/public/patient-portal/${encodeURIComponent(slug)}/equipment`,
      { withCredentials: true, context: this.anonymousContext() },
    );
  }

  portalPreIntake(slug: string, appointmentId: string) {
    return this.http
      .get<PortalPreIntakeView>(
        `/api/patient-portal/session/${encodeURIComponent(slug)}/requests/${encodeURIComponent(appointmentId)}/pre-intake`,
        {
          context: this.anonymousContext(),
          observe: 'response',
        },
      )
      .pipe(map((response) => (response.status === 204 || !response.body ? null : response.body)));
  }

  savePortalPreIntake(
    slug: string,
    appointmentId: string,
    body: SavePortalPreIntakeRequest,
    csrfToken: string,
  ) {
    return this.http.put<PortalPreIntakeView>(
      `/api/patient-portal/session/${encodeURIComponent(slug)}/requests/${encodeURIComponent(appointmentId)}/pre-intake`,
      body,
      {
        headers: { 'X-CSRF-TOKEN': csrfToken },
        context: this.anonymousContext(),
      },
    );
  }

  revokePortalPreIntake(slug: string, appointmentId: string, version: number, csrfToken: string) {
    return this.http.post<PortalPreIntakeView>(
      `/api/patient-portal/session/${encodeURIComponent(slug)}/requests/${encodeURIComponent(appointmentId)}/pre-intake/revoke`,
      { version },
      {
        headers: { 'X-CSRF-TOKEN': csrfToken },
        context: this.anonymousContext(),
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
  saveProfile(value: SavePublicProfile) {
    return this.http.put<PublicProfile>('/api/online-booking/profile', value);
  }
  news() {
    return this.http.get<OnlineBookingNewsItem[]>('/api/online-booking/news');
  }
  createNews(body: CreateOnlineBookingNews) {
    return this.http.post<OnlineBookingNewsItem>('/api/online-booking/news', body);
  }
  updateNews(id: string, body: UpdateOnlineBookingNews) {
    return this.http.put<OnlineBookingNewsItem>(
      `/api/online-booking/news/${encodeURIComponent(id)}`,
      body,
    );
  }
  publishNews(id: string, version: number) {
    return this.http.post<OnlineBookingNewsItem>(
      `/api/online-booking/news/${encodeURIComponent(id)}/publish`,
      { version },
    );
  }
  withdrawNews(id: string, version: number) {
    return this.http.post<OnlineBookingNewsItem>(
      `/api/online-booking/news/${encodeURIComponent(id)}/withdraw`,
      { version },
    );
  }
  pending() {
    return this.http.get<PendingOnlineRequest[]>('/api/online-booking/requests');
  }
  proposalSlots(requestId: string, date: string) {
    return this.http.get<PublicSlot[]>(
      `/api/online-booking/requests/${encodeURIComponent(requestId)}/proposal-slots`,
      { params: { date } },
    );
  }
  propose(appointment: Pick<Appointment, 'id' | 'version'>, startsAt: string) {
    return this.http.post<PendingOnlineRequest>(
      `/api/online-booking/requests/${encodeURIComponent(appointment.id)}/propose`,
      { startsAt },
      {
        headers: { 'If-Match': `"${appointment.version}"` },
      },
    );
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
