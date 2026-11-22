import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnInit,
  signal,
  WritableSignal,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { AbstractControl, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { Session } from '../../core/auth';
import { errorMessage } from '../../core/errors';
import { ListPages, paged } from '../../shared/paged';
import { Dialog } from '../../shared/dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { estimateSms } from './sms-segments';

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

export interface CommunicationsSummary {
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
  /** Internal SMS credits assigned by the platform; null while the organization has none. */
  smsCreditsAvailable: number | null;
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

type Tab = 'templates' | 'automatic' | 'logs';

export const AUTOMATIC_EVENTS = [
  { key: 'confirmationTemplateId', label: 'Confirmação ao marcar' },
  { key: 'reminderTemplateId', label: 'Lembrete antes da consulta' },
  { key: 'rescheduleTemplateId', label: 'Aviso de alteração' },
  { key: 'cancellationTemplateId', label: 'Aviso de cancelamento' },
] as const;

export const PLACEHOLDERS = [
  { key: 'nome_paciente', label: 'Nome do paciente' },
  { key: 'data_consulta', label: 'Data da consulta' },
  { key: 'hora_consulta', label: 'Hora' },
  { key: 'profissional', label: 'Profissional' },
  { key: 'servico', label: 'Serviço' },
  { key: 'nome_gabinete', label: 'Gabinete' },
] as const;

const STATUS: Record<
  CommunicationLog['status'],
  { label: string; tone: 'neutral' | 'success' | 'danger' | 'info' }
> = {
  Pending: { label: 'Em fila', tone: 'neutral' },
  Processing: { label: 'A enviar', tone: 'info' },
  Delivered: { label: 'Entregue', tone: 'success' },
  Failed: { label: 'Não enviado', tone: 'danger' },
  Accepted: { label: 'Aceite pelo fornecedor', tone: 'info' },
  Unknown: { label: 'Por confirmar', tone: 'neutral' },
  Cancelled: { label: 'Retirado', tone: 'neutral' },
};

/** Internal message types of the outbox, shown in Portuguese instead of the stored identifier. */
const TYPES: Record<string, string> = {
  'appointment.confirmation': 'Confirmação',
  'appointment.reminder': 'Lembrete',
  'appointment.reschedule': 'Alteração',
  'appointment.cancellation': 'Cancelamento',
  birthday: 'Aniversário',
  general: 'Geral',
};

type ReadState = { status: 'idle' | 'loading' | 'ready' } | { status: 'error'; message: string };

@Component({
  selector: 'gf-communications',
  imports: [DatePipe, ReactiveFormsModule, ListPages, PageHeader, Dialog, ...UI_PRIMITIVES],
  templateUrl: './communications.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Communications implements OnInit {
  protected readonly session = inject(Session);
  private readonly http = inject(HttpClient);

  protected readonly placeholders = PLACEHOLDERS;
  protected readonly modeLabels: Record<string, string> = {
    Off: 'Desligado',
    Sandbox: 'Teste (sandbox)',
    Live: 'Produção',
  };
  protected readonly status = STATUS;
  protected readonly tabs: { id: Tab; label: string }[] = [
    { id: 'templates', label: 'Modelos de mensagem' },
    { id: 'automatic', label: 'Envios automáticos' },
    { id: 'logs', label: 'Histórico de envios' },
  ];
  protected readonly activeTab = signal<Tab>('templates');

  protected readonly summaryRead = signal<ReadState>({ status: 'idle' });
  protected readonly templatesRead = signal<ReadState>({ status: 'idle' });
  protected readonly settingsRead = signal<ReadState>({ status: 'idle' });
  protected readonly logsRead = signal<ReadState>({ status: 'idle' });
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly saving = signal(false);
  protected readonly summary = signal<CommunicationsSummary | null>(null);
  protected readonly templates = signal<MessageTemplate[]>([]);
  protected readonly logs = signal<CommunicationLog[]>([]);
  protected readonly logPages = paged(() => this.logs());
  protected readonly settings = signal<CommunicationSettings | null>(null);
  protected readonly events = AUTOMATIC_EVENTS;
  protected readonly settingsForm = inject(FormBuilder).nonNullable.group({
    smsEnabled: [false],
    emailEnabled: [false],
    birthdaySmsEnabled: [true],
    smsSender: ['', Validators.pattern(/^(?:[A-Za-z0-9]{1,11}|[0-9]{1,16})$/)],
    confirmationTemplateId: [''],
    reminderTemplateId: [''],
    reminderHoursBefore: [24, [Validators.required, Validators.min(1), Validators.max(72)]],
    rescheduleTemplateId: [''],
    cancellationTemplateId: [''],
    quietHoursStart: [''],
    quietHoursEnd: [''],
  });
  protected readonly settingsNotice = signal<string | null>(null);
  protected readonly settingsError = signal<string | null>(null);
  protected readonly templateStale = signal(false);
  protected readonly settingsStale = signal(false);

  /** null = new template. */
  protected readonly editing = signal<MessageTemplate | null>(null);
  /** Template chosen while another one is being typed; nothing is lost before confirmation. */
  protected readonly pendingEdit = signal<{ template: MessageTemplate | null } | null>(null);
  // Declared before the form: the body length rule depends on the channel.
  private createRequestId: string | undefined;
  private readonly body = signal('');
  private readonly channel = signal<'sms' | 'email'>('sms');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    channel: ['sms' as 'sms' | 'email', Validators.required],
    subject: ['', Validators.maxLength(150)],
    body: [
      '',
      [
        Validators.required,
        (control: AbstractControl) => {
          // The server stores 1000 characters for SMS and 5000 for email.
          const max = this.channel() === 'email' ? 5000 : 1000;
          return (control.value?.length ?? 0) <= max
            ? null
            : { maxlength: { requiredLength: max, actualLength: control.value.length } };
        },
      ],
    ],
    active: [true],
  });
  protected readonly isEmail = computed(() => this.channel() === 'email');
  protected readonly sms = computed(() => estimateSms(this.body()));
  /** Emoji and other characters UCS-2 cannot carry: the server refuses them, so saving is blocked here. */
  protected readonly smsUnsupported = computed(() => !this.isEmail() && this.sms().unsupported);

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
    this.form.controls.body.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe((value) => this.body.set(value));
    this.form.controls.channel.valueChanges.pipe(takeUntilDestroyed()).subscribe((value) => {
      this.channel.set(value);
      // The 1000/5000 limit changes with the channel: an SMS body already typed is re-checked.
      this.form.controls.body.updateValueAndValidity();
    });
  }

  ngOnInit(): void {
    if (!this.session.hasModule('Communications')) return;
    void this.loadSummary();
    void this.reloadTemplates();
    void this.reloadSettings();
  }

  protected selectTab(tab: Tab): void {
    this.activeTab.set(tab);
    if (tab === 'logs' && this.logsRead().status === 'idle') void this.loadLogs();
  }

  protected loadSummary(): Promise<void> {
    return this.read<CommunicationsSummary>('summary', this.summaryRead, (summary) =>
      this.summary.set(summary),
    );
  }

  protected loadLogs(): Promise<void> {
    return this.read<CommunicationLog[]>('logs', this.logsRead, (logs) => this.logs.set(logs));
  }

  private async read<T>(
    resource: 'summary' | 'templates' | 'settings' | 'logs',
    state: WritableSignal<ReadState>,
    apply: (value: T) => void,
  ): Promise<void> {
    if (state().status === 'loading') return;
    state.set({ status: 'loading' });
    try {
      apply(await firstValueFrom(this.http.get<T>(`/api/communications/${resource}`)));
      state.set({ status: 'ready' });
    } catch (error) {
      state.set({ status: 'error', message: errorMessage(error) });
    }
  }

  protected edit(template: MessageTemplate | null): void {
    this.createRequestId = undefined;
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

  /** Switching templates or starting a new one must not silently drop unsaved typing. */
  protected choose(template: MessageTemplate | null): void {
    if (this.form.dirty) this.pendingEdit.set({ template });
    else this.edit(template);
  }

  protected cancelPendingEdit(): void {
    this.pendingEdit.set(null);
  }

  protected confirmPendingEdit(): void {
    const pending = this.pendingEdit();
    if (!pending) return;
    this.pendingEdit.set(null);
    this.edit(pending.template);
  }

  protected insert(key: string): void {
    const control = this.form.controls.body;
    control.setValue(`${control.value}{{${key}}}`);
  }

  protected async save(): Promise<void> {
    if (
      this.saving() ||
      this.templatesRead().status !== 'ready' ||
      this.form.invalid ||
      this.smsUnsupported()
    ) {
      return;
    }
    this.saving.set(true);
    this.error.set(null);
    this.templateStale.set(false);
    this.notice.set(null);
    const value = this.form.getRawValue();
    const current = this.editing();
    const request = {
      ...value,
      subject: value.channel === 'email' ? value.subject : null,
      version: current?.version ?? 0,
    };
    try {
      const saved = await firstValueFrom(
        current
          ? this.http.put<MessageTemplate>(`/api/communications/templates/${current.id}`, request)
          : this.http.post<MessageTemplate>('/api/communications/templates', request, {
              headers: { 'Idempotency-Key': (this.createRequestId ??= crypto.randomUUID()) },
            }),
      );
      this.templates.update((list) =>
        [...list.filter((x) => x.id !== saved.id), saved].sort((a, b) =>
          a.name.localeCompare(b.name, 'pt'),
        ),
      );
      this.edit(saved);
      this.notice.set('Modelo guardado.');
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.templateStale.set(true);
      }
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }

  protected async reloadTemplates(): Promise<void> {
    if (this.saving()) return;
    this.error.set(null);
    this.templateStale.set(false);
    await this.read<MessageTemplate[]>('templates', this.templatesRead, (templates) => {
      this.templates.set(templates);
      const currentId = this.editing()?.id;
      const refreshed = templates.find((template) => template.id === currentId);
      this.edit(refreshed ?? templates[0] ?? null);
    });
  }

  /** Known types in Portuguese; anything unexpected keeps a neutral label instead of a stored identifier. */
  protected typeLabel(type: string | null): string {
    return type ? (TYPES[type] ?? 'Outro') : '—';
  }

  /** Templates offered for an event: active ones whose channel is switched on in the form. */
  protected eventTemplates(): MessageTemplate[] {
    const value = this.settingsForm.getRawValue();
    return this.templates().filter(
      (t) => t.active && (t.channel === 'sms' ? value.smsEnabled : value.emailEnabled),
    );
  }

  protected async saveSettings(): Promise<void> {
    const current = this.settings();
    if (
      this.saving() ||
      this.settingsRead().status !== 'ready' ||
      this.templatesRead().status !== 'ready' ||
      this.settingsForm.invalid ||
      !current
    ) {
      return;
    }
    this.saving.set(true);
    this.settingsError.set(null);
    this.settingsStale.set(false);
    this.settingsNotice.set(null);
    const v = this.settingsForm.getRawValue();
    const optional = (x: string) => (x.trim() ? x.trim() : null);
    try {
      const saved = await firstValueFrom(
        this.http.put<CommunicationSettings>('/api/communications/settings', {
          smsEnabled: v.smsEnabled,
          emailEnabled: v.emailEnabled,
          birthdaySmsEnabled: v.birthdaySmsEnabled,
          smsSender: optional(v.smsSender),
          confirmationTemplateId: optional(v.confirmationTemplateId),
          reminderTemplateId: optional(v.reminderTemplateId),
          reminderHoursBefore: v.reminderHoursBefore,
          rescheduleTemplateId: optional(v.rescheduleTemplateId),
          cancellationTemplateId: optional(v.cancellationTemplateId),
          quietHoursStart: optional(v.quietHoursStart),
          quietHoursEnd: optional(v.quietHoursEnd),
          version: current.version,
        }),
      );
      this.applySettings(saved);
      this.settingsNotice.set('Definições guardadas.');
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.settingsStale.set(true);
      }
      this.settingsError.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }

  protected async reloadSettings(): Promise<void> {
    if (this.saving()) return;
    this.settingsError.set(null);
    this.settingsStale.set(false);
    await this.read<CommunicationSettings>('settings', this.settingsRead, (settings) =>
      this.applySettings(settings),
    );
  }

  private applySettings(settings: CommunicationSettings): void {
    this.settings.set(settings);
    this.settingsForm.reset({
      smsEnabled: settings.smsEnabled,
      emailEnabled: settings.emailEnabled,
      birthdaySmsEnabled: settings.birthdaySmsEnabled ?? true,
      smsSender: settings.smsSender ?? '',
      confirmationTemplateId: settings.confirmationTemplateId ?? '',
      reminderTemplateId: settings.reminderTemplateId ?? '',
      reminderHoursBefore: settings.reminderHoursBefore,
      rescheduleTemplateId: settings.rescheduleTemplateId ?? '',
      cancellationTemplateId: settings.cancellationTemplateId ?? '',
      quietHoursStart: settings.quietHoursStart?.slice(0, 5) ?? '',
      quietHoursEnd: settings.quietHoursEnd?.slice(0, 5) ?? '',
    });
    if (!this.session.isAdmin()) this.settingsForm.disable();
  }
}
