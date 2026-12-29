import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import type { Observable } from 'rxjs';
import type { SmsBalanceView } from './sms-balance';

/** Stored in the database (MessageTemplates); the page never holds templates of its own. */
export interface MessageTemplate {
  id: string;
  name: string;
  channel: 'sms' | 'email';
  subject: string | null;
  body: string;
  active: boolean;
  version: number;
  updatedAt: string;
}

export interface CommunicationLog {
  id: string;
  sentAt: string;
  recipientName: string;
  recipientContact: string;
  channel: string;
  type: string | null;
  status: 'Pending' | 'Processing' | 'Delivered' | 'Failed' | 'Accepted' | 'Unknown' | 'Cancelled';
}

export interface CommunicationsSummary extends SmsBalanceView {
  clinicName: string;
  totalPatients: number;
  patientsWithPhone: number;
  patientsWithEmail: number;
  confirmedAppointments: number;
  attendanceRate: number | null;
  sendingEnabled: boolean;
  /** Communications:Delivery:Mode of the platform. */
  mode: 'Off' | 'Sandbox' | 'Live' | string;
  /** Per channel: ready to send, or the settings still missing (names only, never values). */
  channels?: { channel: 'sms' | 'email'; ready: boolean; missing: string[] }[] | null;
  smsSentMonth: number;
  emailsSentMonth: number;
  /** The credits figure is the provider's own balance (uSendit), not the platform wallet. */
  smsCreditsFromProvider?: boolean;
  /** Real records of this clinic; null when there is none (never sample values). */
  previewContext: {
    nomePaciente: string | null;
    emailPaciente: string | null;
    telefonePaciente: string | null;
    servico: string | null;
    profissional: string | null;
    nomeGabinete: string;
  };
}

/** Automatic sends of this clinic (GET/PUT /api/communications/settings); all off until saved. */
export interface CommunicationSettings {
  saved: boolean;
  smsEnabled: boolean;
  emailEnabled: boolean;
  birthdaySmsEnabled?: boolean;
  birthdayCheckedAt?: string | null;
  birthdayLastResult?: string | null;
  smsSender: string | null;
  confirmationTemplateId: string | null;
  reminderTemplateId: string | null;
  reminderHoursBefore: number;
  rescheduleTemplateId: string | null;
  cancellationTemplateId: string | null;
  quietHoursStart: string | null;
  quietHoursEnd: string | null;
  version: number;
}

/** Body accepted by POST/PUT /api/communications/templates. */
export interface TemplatePayload {
  name: string;
  channel: 'sms' | 'email';
  subject: string | null;
  body: string;
  active: boolean;
  version: number;
}

/** Body accepted by PUT /api/communications/settings; blank optional fields travel as null. */
export interface SettingsPayload {
  smsEnabled: boolean;
  emailEnabled: boolean;
  birthdaySmsEnabled: boolean;
  smsSender: string | null;
  confirmationTemplateId: string | null;
  reminderTemplateId: string | null;
  reminderHoursBefore: number;
  rescheduleTemplateId: string | null;
  cancellationTemplateId: string | null;
  quietHoursStart: string | null;
  quietHoursEnd: string | null;
  version: number;
}

@Injectable({ providedIn: 'root' })
export class CommunicationsApi {
  private readonly http = inject(HttpClient);

  summary(): Observable<CommunicationsSummary> {
    return this.http.get<CommunicationsSummary>('/api/communications/summary');
  }

  templates(): Observable<MessageTemplate[]> {
    return this.http.get<MessageTemplate[]>('/api/communications/templates');
  }

  settings(): Observable<CommunicationSettings> {
    return this.http.get<CommunicationSettings>('/api/communications/settings');
  }

  logs(): Observable<CommunicationLog[]> {
    return this.http.get<CommunicationLog[]>('/api/communications/logs');
  }

  createTemplate(payload: TemplatePayload, idempotencyKey: string): Observable<MessageTemplate> {
    return this.http.post<MessageTemplate>('/api/communications/templates', payload, {
      headers: { 'Idempotency-Key': idempotencyKey },
    });
  }

  updateTemplate(id: string, payload: TemplatePayload): Observable<MessageTemplate> {
    return this.http.put<MessageTemplate>(`/api/communications/templates/${id}`, payload);
  }

  saveSettings(payload: SettingsPayload): Observable<CommunicationSettings> {
    return this.http.put<CommunicationSettings>('/api/communications/settings', payload);
  }
}
