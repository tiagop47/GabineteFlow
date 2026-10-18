import { ChangeDetectionStrategy, Component, computed, inject, OnInit, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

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
  status: 'Pending' | 'Processing' | 'Delivered' | 'Failed';
}

export interface CommunicationCampaign {
  id: string;
  title: string;
  segment: string;
  channel: string;
  audienceCount: number;
  sentDate: string | null;
  status: string;
}

export interface CommunicationsSummary {
  clinicName: string;
  totalPatients: number;
  patientsWithPhone: number;
  patientsWithEmail: number;
  confirmedAppointments: number;
  attendanceRate: number | null;
  sendingEnabled: boolean;
  smsSentMonth: number;
  emailsSentMonth: number;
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

type Tab = 'templates' | 'reminders' | 'campaigns' | 'logs';

export const PLACEHOLDERS = [
  { key: 'nome_paciente', label: 'Nome do paciente' },
  { key: 'data_consulta', label: 'Data da consulta' },
  { key: 'hora_consulta', label: 'Hora' },
  { key: 'profissional', label: 'Profissional' },
  { key: 'servico', label: 'Serviço' },
  { key: 'nome_gabinete', label: 'Gabinete' },
] as const;

const STATUS: Record<CommunicationLog['status'], { label: string; tone: 'neutral' | 'success' | 'danger' | 'info' }> = {
  Pending: { label: 'Em fila', tone: 'neutral' },
  Processing: { label: 'A enviar', tone: 'info' },
  Delivered: { label: 'Entregue', tone: 'success' },
  Failed: { label: 'Falhou', tone: 'danger' },
};

@Component({
  selector: 'gf-communications',
  imports: [DatePipe, ReactiveFormsModule, PageHeader, ...UI_PRIMITIVES],
  templateUrl: './communications.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Communications implements OnInit {
  protected readonly session = inject(Session);
  private readonly http = inject(HttpClient);

  protected readonly placeholders = PLACEHOLDERS;
  protected readonly status = STATUS;
  protected readonly tabs: { id: Tab; label: string }[] = [
    { id: 'templates', label: 'Modelos de mensagem' },
    { id: 'reminders', label: 'Lembretes de faltas' },
    { id: 'campaigns', label: 'Campanhas' },
    { id: 'logs', label: 'Histórico de envios' },
  ];
  protected readonly activeTab = signal<Tab>('templates');

  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly saving = signal(false);
  protected readonly summary = signal<CommunicationsSummary | null>(null);
  protected readonly templates = signal<MessageTemplate[]>([]);
  protected readonly logs = signal<CommunicationLog[]>([]);
  protected readonly campaigns = signal<CommunicationCampaign[]>([]);

  /** null = new template. */
  protected readonly editing = signal<MessageTemplate | null>(null);
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    channel: ['sms' as 'sms' | 'email', Validators.required],
    subject: ['', Validators.maxLength(150)],
    body: ['', [Validators.required, Validators.maxLength(5000)]],
    active: [true],
  });
  private readonly body = signal('');
  private readonly channel = signal<'sms' | 'email'>('sms');
  protected readonly isEmail = computed(() => this.channel() === 'email');
  protected readonly smsParts = computed(() => Math.ceil(this.body().length / 160));

  /** Placeholders without a real value stay visible as {{tag}}: nothing is invented. */
  protected readonly preview = computed(() => {
    const context = this.summary()?.previewContext;
    const values: Record<string, string | null | undefined> = {
      nome_paciente: context?.nomePaciente,
      servico: context?.servico,
      profissional: context?.profissional,
      nome_gabinete: context?.nomeGabinete,
    };
    return this.body().replace(/\{\{(\w+)\}\}/g, (tag, key: string) => values[key] ?? tag);
  });

  constructor() {
    this.form.controls.body.valueChanges.subscribe((value) => this.body.set(value));
    this.form.controls.channel.valueChanges.subscribe((value) => this.channel.set(value));
  }

  async ngOnInit(): Promise<void> {
    if (!this.session.hasModule('Communications')) {
      this.loading.set(false);
      return;
    }
    try {
      const [summary, templates, logs, campaigns] = await Promise.all([
        firstValueFrom(this.http.get<CommunicationsSummary>('/api/communications/summary')),
        firstValueFrom(this.http.get<MessageTemplate[]>('/api/communications/templates')),
        firstValueFrom(this.http.get<CommunicationLog[]>('/api/communications/logs')),
        firstValueFrom(this.http.get<CommunicationCampaign[]>('/api/communications/campaigns')),
      ]);
      this.summary.set(summary);
      this.templates.set(templates);
      this.logs.set(logs);
      this.campaigns.set(campaigns);
      if (templates.length) this.edit(templates[0]);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected edit(template: MessageTemplate | null): void {
    this.editing.set(template);
    this.notice.set(null);
    this.form.reset({
      name: template?.name ?? '',
      channel: template?.channel ?? 'sms',
      subject: template?.subject ?? '',
      body: template?.body ?? '',
      active: template?.active ?? true,
    });
  }

  protected insert(key: string): void {
    const control = this.form.controls.body;
    control.setValue(`${control.value}{{${key}}}`);
  }

  protected async save(): Promise<void> {
    if (this.form.invalid) return;
    this.saving.set(true);
    this.error.set(null);
    this.notice.set(null);
    const value = this.form.getRawValue();
    const current = this.editing();
    const request = { ...value, subject: value.channel === 'email' ? value.subject : null, version: current?.version ?? 0 };
    try {
      const saved = await firstValueFrom(
        current
          ? this.http.put<MessageTemplate>(`/api/communications/templates/${current.id}`, request)
          : this.http.post<MessageTemplate>('/api/communications/templates', request),
      );
      this.templates.update((list) => [...list.filter((x) => x.id !== saved.id), saved].sort((a, b) => a.name.localeCompare(b.name, 'pt')));
      this.editing.set(saved);
      this.notice.set('Modelo guardado.');
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
