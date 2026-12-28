import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { AppointmentDetails } from '../../core/models';

export type AppointmentAction = 'confirm' | 'complete' | 'cancel' | 'no-show';

export const APPOINTMENT_ACTION_ANNOUNCEMENTS: Record<AppointmentAction, string> = {
  confirm: 'Presença confirmada.',
  complete: 'Marcação concluída.',
  cancel: 'Marcação cancelada.',
  'no-show': 'Falta registada.',
};

export const APPOINTMENT_ATTENDANCE_ANNOUNCEMENTS = {
  Expected: 'Chegada anulada.',
  Arrived: 'Chegada registada.',
  InService: 'Atendimento iniciado.',
} as const;

export interface PatientSessionPackView {
  id: string;
  name: string;
  serviceId: string | null;
  serviceName?: string | null;
  grantedSessions: number;
  consumedSessions: number;
  remainingSessions: number;
  status: 'Active' | 'Exhausted' | 'Expired' | 'Voided';
  purchasedAtUtc: string;
  expiresAtUtc: string | null;
  lowBalance: boolean;
  version: number;
}

export interface SettleWithPackResponse {
  appointmentId: string;
  packId: string;
  packName: string;
  remainingSessions: number;
  grantedSessions: number;
  consumedSessions: number;
}

/**
 * A rejected first write can be replaced. A refusal on replay cannot, by itself,
 * resolve an earlier attempt with an uncertain outcome.
 */
export function isDefinitivePaymentRejection(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    error.status >= 400 &&
    error.status < 500 &&
    ![408, 412, 429].includes(error.status)
  );
}

export function isEligibleForWhatsAppConfirmation(
  appointment: AppointmentDetails['appointment'],
): boolean {
  if (appointment.pendingApproval) return false;
  if (['Cancelled', 'Completed', 'NoShow'].includes(appointment.status)) return false;
  if (appointment.attendance === 'Arrived' || appointment.attendance === 'InService') return false;
  const now = Date.now();
  return (
    Date.parse(appointment.endsAt ?? appointment.startsAt) > now &&
    Date.parse(appointment.startsAt) > now
  );
}

/** Dedicated data-access service for appointment session-pack queries/settlement, keeping HttpClient out of AppointmentDetail. */
@Injectable({ providedIn: 'root' })
export class AppointmentPacksApi {
  private readonly http = inject(HttpClient);

  listPatientPacks(patientId: string): Observable<PatientSessionPackView[]> {
    return this.http.get<PatientSessionPackView[]>(`/api/session-packs/patients/${patientId}`);
  }

  settleAppointmentWithPack(
    appointmentId: string,
    packId: string,
    idempotencyKey: string,
  ): Observable<SettleWithPackResponse> {
    return this.http.post<SettleWithPackResponse>(
      `/api/appointments/${appointmentId}/settle-pack`,
      { packId },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }
}
