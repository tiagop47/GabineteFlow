import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { PUBLIC_ANONYMOUS } from '../../core/auth';
import type { Status } from '../../core/models';

export interface PublicAppointmentConfirmationView {
  clinicName: string;
  serviceName: string;
  startsAt: string;
  endsAt: string;
  timeZone: string;
  status: Status;
  canConfirm: boolean;
  canRequestReschedule: boolean;
  rescheduleRequested: boolean;
  rescheduleRequestedAt: string | null;
  rescheduleRequestNote: string | null;
}

export interface PublicAppointmentConfirmationActionResponse {
  appointment: PublicAppointmentConfirmationView;
  alreadyApplied: boolean;
}

@Injectable({ providedIn: 'root' })
export class PublicAppointmentConfirmationApi {
  private readonly http = inject(HttpClient);

  private endpoint(token: string): string {
    return `/api/public/appointments/confirm/${encodeURIComponent(token)}`;
  }

  getSummary(token: string) {
    return this.http.get<PublicAppointmentConfirmationView>(this.endpoint(token), {
      context: new HttpContext().set(PUBLIC_ANONYMOUS, true),
    });
  }

  // As in public booking, the API interceptor obtains a fresh antiforgery token for each POST.
  confirm(token: string, idempotencyKey: string) {
    return this.http.post<PublicAppointmentConfirmationActionResponse>(
      `${this.endpoint(token)}/confirm`,
      {},
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }

  requestReschedule(token: string, note: string | null, idempotencyKey: string) {
    return this.http.post<PublicAppointmentConfirmationActionResponse>(
      `${this.endpoint(token)}/request-reschedule`,
      { note },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }
}
