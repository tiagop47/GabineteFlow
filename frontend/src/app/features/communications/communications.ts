import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { Icon } from '../../shared/icon';

export interface MessageTemplate {
  id: string;
  name: string;
  category: 'reminder' | 'marketing' | 'birthday' | 'followup';
  channel: 'sms' | 'email';
  subject?: string;
  body: string;
}

export interface AutomationRule {
  id: string;
  title: string;
  description: string;
  channel: 'sms' | 'email';
  timing: string;
  enabled: boolean;
}

export interface CampaignItem {
  id: string;
  title: string;
  segment: string;
  channel: 'sms' | 'email' | 'both';
  audienceCount: number;
  sentDate: string;
  status: 'sent' | 'scheduled' | 'draft';
  conversionRate?: string;
}

export interface MessageLog {
  id: string;
  sentAt: string;
  recipientName: string;
  recipientContact: string;
  channel: 'sms' | 'email';
  type: string;
  preview: string;
  status: 'delivered' | 'confirmed' | 'pending' | 'failed';
}

export interface CommunicationsSummary {
  clinicId: string;
  clinicName: string;
  totalPatients: number;
  patientsWithPhone: number;
  patientsWithEmail: number;
  totalAppointments: number;
  completedAppointments: number;
  noShowAppointments: number;
  confirmedAppointments: number;
  scheduledAppointments: number;
  attendanceRate: number | null;
  smsSentMonth: number;
  emailsSentMonth: number;
  smsCreditsAvailable: number;
  smsCreditsTotal: number;
  previewContext: {
    nomePaciente: string;
    emailPaciente: string;
    telefonePaciente: string;
    servico: string;
    profissional: string;
    nomeGabinete: string;
  };
}

@Component({
  selector: 'gf-communications',
  imports: [CommonModule, ReactiveFormsModule, Icon],
  templateUrl: './communications.html',
  styleUrls: ['./communications.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Communications implements OnInit {
  protected readonly session = inject(Session);
  private readonly fb = inject(FormBuilder);
  private readonly http = inject(HttpClient);

  protected readonly summary = signal<CommunicationsSummary | null>(null);
  protected readonly activeTab = signal<'templates' | 'reminders' | 'campaigns' | 'logs'>('templates');
  protected readonly feedbackMessage = signal<string | null>(null);

  // Real sample data resolved from database
  protected readonly sampleData = {
    nome_paciente: 'Paciente',
    data_consulta: 'Amanhã',
    hora_consulta: '10:00',
    profissional: 'Profissional',
    servico: 'Consulta',
    nome_gabinete: 'Gabinete',
    link_confirmar: 'https://gf.link/c/consulta',
  };

  // Template Editor State
  protected readonly templates = signal<MessageTemplate[]>([
    {
      id: 'reminder-24h',
      name: 'Lembrete de Consulta (24h com Confirmação)',
      category: 'reminder',
      channel: 'sms',
      body: 'Olá {{nome_paciente}}, lembramos a sua consulta de {{servico}} amanhã às {{hora_consulta}} com {{profissional}} no {{nome_gabinete}}. Confirme a sua presença aqui: {{link_confirmar}}',
    },
    {
      id: 'birthday-promo',
      name: 'Felicitações de Aniversário com Oferta',
      category: 'birthday',
      channel: 'sms',
      body: 'Parabéns pelo seu aniversário, {{nome_paciente}}! A equipa do {{nome_gabinete}} deseja-lhe um dia feliz.',
    },
    {
      id: 'reactivation-3m',
      name: 'Reativação de Paciente Inativo (3 meses)',
      category: 'marketing',
      channel: 'sms',
      body: 'Olá {{nome_paciente}}, faz tempo que não cuidamos de si! Agende a sua sessão no {{nome_gabinete}} através do link: {{link_confirmar}}',
    },
    {
      id: 'followup-review',
      name: 'Agradecimento & Avaliação Pós-Consulta',
      category: 'followup',
      channel: 'sms',
      body: 'Obrigado pela sua visita hoje, {{nome_paciente}}! Como correu a sua consulta de {{servico}}? Deixe-nos a sua opinião: {{link_confirmar}}',
    },
    {
      id: 'email-instructions',
      name: 'Preparação Pré-Tratamento por Email',
      category: 'reminder',
      channel: 'email',
      subject: 'Preparação para a sua consulta de {{servico}} - {{nome_gabinete}}',
      body: 'Estimado(a) {{nome_paciente}},\n\nConfirmamos a sua consulta de {{servico}} para o dia {{data_consulta}} às {{hora_consulta}} com {{profissional}}.\n\nPor favor, chegue com 10 minutos de antecedência.\n\nLocal: {{nome_gabinete}}.\nConfirmar ou reagendar: {{link_confirmar}}\n\nAtenciosamente,\nA equipa {{nome_gabinete}}',
    },
  ]);

  protected readonly selectedTemplateId = signal<string>('reminder-24h');
  protected readonly currentChannel = signal<'sms' | 'email'>('sms');
  protected readonly currentSubject = signal<string>('Lembrete de Consulta');
  protected readonly currentBody = signal<string>(
    'Olá {{nome_paciente}}, lembramos a sua consulta de {{servico}} amanhã às {{hora_consulta}} com {{profissional}} no {{nome_gabinete}}. Confirme a sua presença aqui: {{link_confirmar}}'
  );

  // Live preview text with placeholders resolved
  protected readonly resolvedPreviewText = computed(() => {
    let text = this.currentBody();
    for (const [key, val] of Object.entries(this.sampleData)) {
      text = text.replaceAll(`{{${key}}}`, val);
    }
    return text;
  });

  // SMS character & credit calculator
  protected readonly charCount = computed(() => this.currentBody().length);
  protected readonly smsCredits = computed(() => {
    const len = this.currentBody().length;
    if (len === 0) return 0;
    return Math.ceil(len / 160);
  });

  // Automation Rules State
  protected readonly automations = signal<AutomationRule[]>([
    {
      id: 'rule-sms-24h',
      title: 'SMS de Confirmação 24h Antes',
      description: 'Envia SMS automático com link interativo de confirmação na véspera da consulta.',
      channel: 'sms',
      timing: '24 horas antes',
      enabled: false,
    },
    {
      id: 'rule-email-48h',
      title: 'Email de Preparação e Localização 48h Antes',
      description: 'Instruções da consulta, mapa e recomendações prévias enviadas por email.',
      channel: 'email',
      timing: '48 horas antes',
      enabled: false,
    },
    {
      id: 'rule-sms-post',
      title: 'SMS de Agradecimento Pós-Consulta',
      description: 'Agradecimento e link direto para avaliação do consultório.',
      channel: 'sms',
      timing: '2 horas após',
      enabled: false,
    },
  ]);

  // Real Campaigns State: starts empty
  protected readonly campaigns = signal<CampaignItem[]>([]);

  // Real Dispatches Log State: starts empty
  protected readonly logs = signal<MessageLog[]>([]);

  // Modal State for New Campaign
  protected readonly showNewCampaignModal = signal(false);
  protected readonly newCampaignForm = this.fb.nonNullable.group({
    title: ['', [Validators.required]],
    segment: ['all-active', [Validators.required]],
    channel: ['sms', [Validators.required]],
    message: [
      'Olá {{nome_paciente}}, temos novidades no {{nome_gabinete}}.',
      [Validators.required],
    ],
    sendImmediately: [true],
  });

  async ngOnInit(): Promise<void> {
    await this.loadRealData();
  }

  private async loadRealData(): Promise<void> {
    try {
      const data = await firstValueFrom(this.http.get<CommunicationsSummary>('/api/communications/summary'));
      this.summary.set(data);
      if (data.previewContext) {
        this.sampleData.nome_paciente = data.previewContext.nomePaciente;
        this.sampleData.nome_gabinete = data.previewContext.nomeGabinete;
        this.sampleData.servico = data.previewContext.servico;
        this.sampleData.profissional = data.previewContext.profissional;
      }
    } catch (err) {
      console.warn('Comunicações: a aguardar dados do backend.', err);
    }
  }

  // Action methods
  selectTemplate(tpl: MessageTemplate): void {
    this.selectedTemplateId.set(tpl.id);
    this.currentChannel.set(tpl.channel);
    this.currentSubject.set(tpl.subject ?? 'Notificação de Consulta');
    this.currentBody.set(tpl.body);
  }

  insertPlaceholder(tag: string): void {
    const text = this.currentBody();
    this.currentBody.set(text + ` {{${tag}}}`);
  }

  onBodyInput(event: Event): void {
    const target = event.target as HTMLTextAreaElement;
    this.currentBody.set(target.value);
  }

  onSubjectInput(event: Event): void {
    const target = event.target as HTMLInputElement;
    this.currentSubject.set(target.value);
  }

  toggleRule(ruleId: string): void {
    void ruleId;
    this.showFeedback('Automações bloqueadas. Nenhuma regra foi ativada.');
  }

  saveTemplate(): void {
    const id = this.selectedTemplateId();
    this.templates.update((list) =>
      list.map((t) =>
        t.id === id
          ? {
              ...t,
              channel: this.currentChannel(),
              subject: this.currentSubject(),
              body: this.currentBody(),
            }
          : t
      )
    );
    this.showFeedback('Modelo atualizado apenas nesta página.');
  }

  simulateSend(): void {
    this.showFeedback('Envios de teste bloqueados. Nenhuma mensagem foi enviada ou agendada.');
  }

  submitNewCampaign(): void {
    this.showFeedback('Campanhas bloqueadas. Nenhuma campanha foi criada ou agendada.');
  }

  private showFeedback(msg: string): void {
    this.feedbackMessage.set(msg);
    setTimeout(() => this.feedbackMessage.set(null), 4000);
  }
}
