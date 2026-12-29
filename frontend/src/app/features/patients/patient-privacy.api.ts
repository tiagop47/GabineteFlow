import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { CommunicationPreferences } from './patient-privacy-conflict';

export interface AnonymizePatientRequest {
  confirmName: string;
  version: number;
}

@Injectable({ providedIn: 'root' })
export class PatientPrivacyApi {
  private readonly http = inject(HttpClient);

  communicationPreferences(patientId: string): Observable<CommunicationPreferences> {
    return this.http.get<CommunicationPreferences>(
      `/api/patients/${encodeURIComponent(patientId)}/communication-preferences`,
    );
  }

  saveCommunicationPreferences(
    patientId: string,
    preferences: CommunicationPreferences,
  ): Observable<CommunicationPreferences> {
    return this.http.put<CommunicationPreferences>(
      `/api/patients/${encodeURIComponent(patientId)}/communication-preferences`,
      {
        transactionalSmsAllowed: preferences.transactionalSmsAllowed,
        transactionalEmailAllowed: preferences.transactionalEmailAllowed,
        promotionalSmsConsent: preferences.promotionalSmsConsent,
        promotionalEmailConsent: preferences.promotionalEmailConsent,
        birthdaySmsAllowed: preferences.birthdaySmsAllowed,
        version: preferences.version,
      },
    );
  }

  exportPatientData(patientId: string): Observable<Blob> {
    return this.http.get(`/api/patients/${encodeURIComponent(patientId)}/export`, {
      responseType: 'blob',
    });
  }

  anonymizePatient(patientId: string, request: AnonymizePatientRequest): Observable<unknown> {
    return this.http.post(`/api/patients/${encodeURIComponent(patientId)}/anonymize`, request);
  }
}
