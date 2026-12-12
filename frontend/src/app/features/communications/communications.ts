import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  OnInit,
  signal,
  viewChild,
  WritableSignal,
} from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import {
  AbstractControl,
  FormBuilder,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { distinctUntilChanged, firstValueFrom, map } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { CommunicationsHealth } from '../../core/models';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { errorMessage } from '../../core/errors';
import { ListPages, paged } from '../../shared/paged';
import { Dialog } from '../../shared/dialog';
import { UnsavedLeaveDialog } from '../../shared/unsaved-leave-dialog';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { estimateSms } from './sms-segments';
import { SmsBalance, SmsBalanceView } from './sms-balance';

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

type Tab = 'templates' | 'automatic' | 'logs';

export const AUTOMATIC_EVENTS = [
  { key: 'confirmationTemplateId', label: 'Confirmação ao marcar' },
  { key: 'reminderTemplateId', label: 'Lembrete antes da marcação' },
  { key: 'rescheduleTemplateId', label: 'Aviso de alteração' },
  { key: 'cancellationTemplateId', label: 'Aviso de cancelamento' },
] as const;

export const PLACEHOLDERS = [
  { key: 'nome_paciente', label: 'Nome do cliente' },
  { key: 'data_consulta', label: 'Data da marcação' },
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

/** Quiet hours are a pair with different bounds; the backend rejects a lone hour or equal times. */
function quietHoursError(control: AbstractControl): ValidationErrors | null {
  const parent = control.parent as FormGroup | null;
  if (!parent) return null;
  const isStart = parent.get('quietHoursStart') === control;
  const sibling = parent.get(isStart ? 'quietHoursEnd' : 'quietHoursStart')?.value as string | null;
  const mine = control.value as string | null;
  if (!!mine !== !!sibling) return { quietHoursPair: true };
  if (mine && mine === sibling) return { quietHoursEqual: true };
  return null;
}

/** Integer check for number inputs, which accept decimals that the API contract rejects. */
function integerError(control: AbstractControl): ValidationErrors | null {
  const value: unknown = control.value;
  if (value === null || value === undefined || value === '') return null;
  return typeof value === 'number' && Number.isInteger(value) ? null : { integer: true };
}

/** Rules.Text on the API trims and rejects blank text; mirror it before the request. */
function nonBlank(control: AbstractControl): ValidationErrors | null {
  const value: unknown = control.value;
  return typeof value === 'string' && value.trim().length === 0 ? { required: true } : null;
}

@Component({
  selector: 'gf-communications',
  imports: [
    DecimalPipe,
    ReactiveFormsModule,
    ListPages,
    PageHeader,
    Dialog,
    SmsBalance,
    UnsavedLeaveDialog,
    ...UI_PRIMITIVES,
  ],
  templateUrl: './communications.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Communications implements OnInit {
  protected readonly session = inject(Session);
  private readonly http = inject(HttpClient);
  protected readonly departure = new DraftDeparture();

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
  private readonly requestedTab = inject(ActivatedRoute, { optional: true })?.queryParamMap.pipe(
    map((params): Tab => (params.get('tab') === 'logs' ? 'logs' : 'templates')),
    distinctUntilChanged(),
    takeUntilDestroyed(),
  );

  protected readonly summaryRead = signal<ReadState>({ status: 'idle' });
  protected readonly templatesRead = signal<ReadState>({ status: 'idle' });
  protected readonly settingsRead = signal<ReadState>({ status: 'idle' });
  protected readonly logsRead = signal<ReadState>({ status: 'idle' });
  /** Resources with a request in flight; the panel keeps its content instead of collapsing. */
  protected readonly pendingReads = signal<ReadonlySet<string>>(new Set());
  private readonly injector = inject(Injector);
  private readonly summaryHeading = viewChild<ElementRef<HTMLElement>>('summaryHeading');
  private readonly templatesHeading = viewChild<ElementRef<HTMLElement>>('templatesHeading');
  private readonly settingsHeading = viewChild<ElementRef<HTMLElement>>('settingsHeading');
  private readonly logsPanel = viewChild<ElementRef<HTMLElement>>('logsPanel');
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly saving = signal(false);
  protected readonly templateLocked = computed(
    () => this.saving() || this.pendingReads().has('templates'),
  );
  protected readonly settingsLocked = computed(
    () =>
      this.saving() || this.pendingReads().has('settings') || this.pendingReads().has('templates'),
  );
  protected readonly summary = signal<CommunicationsSummary | null>(null);
  protected readonly smsChannelReady = computed(
    () =>
      this.summary()?.channels?.some((channel) => channel.channel === 'sms' && channel.ready) ??
      false,
  );
  protected readonly templates = signal<MessageTemplate[]>([]);
  private readonly destroyRef = inject(DestroyRef);
  private readonly clinicApi = inject(ClinicApi);
  protected readonly recentFailures = signal<CommunicationsHealth['recentFailures']>([]);
  protected readonly logs = signal<CommunicationLog[]>([]);
  protected readonly logPages = paged(() => this.logs());
  protected readonly settings = signal<CommunicationSettings | null>(null);
  protected readonly events = AUTOMATIC_EVENTS;
  protected readonly settingsForm = inject(FormBuilder).nonNullable.group({
    smsEnabled: [false],
    emailEnabled: [false],
    birthdaySmsEnabled: [true],
    smsSender: [
      '',
      [
        Validators.pattern(/^(?:[A-Za-z0-9]{1,11}|[0-9]{1,16})$/),
        // The API rejects SMS without a sender; surface it before the request, not after.
        (control: AbstractControl): ValidationErrors | null =>
          (control.parent as FormGroup | null)?.get('smsEnabled')?.value === true &&
          !(control.value as string)?.trim()
            ? { required: true }
            : null,
      ],
    ],
    confirmationTemplateId: [''],
    reminderTemplateId: [''],
    reminderHoursBefore: [
      24,
      [Validators.required, Validators.min(1), Validators.max(72), integerError],
    ],
    rescheduleTemplateId: [''],
    cancellationTemplateId: [''],
    quietHoursStart: ['', [quietHoursError]],
    quietHoursEnd: ['', [quietHoursError]],
  });
  protected readonly settingsNotice = signal<string | null>(null);
  protected readonly settingsError = signal<string | null>(null);
  protected readonly templateStale = signal(false);
  protected readonly settingsStale = signal(false);
  /** Set after a submit attempt so invalid fields explain themselves before the user types. */
  protected readonly templateAttempted = signal(false);
  protected readonly settingsAttempted = signal(false);
  /** Consequences listed in the confirmation shown before disabling mandatory automatic sends. */
  protected readonly disableWarning = signal<string[] | null>(null);
  private pendingDisableAction: 'template' | 'settings' | null = null;
  private readonly bodyField = viewChild<ElementRef<HTMLTextAreaElement>>('bodyField');
  private readonly templateForm = viewChild<ElementRef<HTMLFormElement>>('templateForm');
  private readonly settingsFormEl = viewChild<ElementRef<HTMLFormElement>>('settingsFormEl');

  /** null = new template. */
  protected readonly editing = signal<MessageTemplate | null>(null);
  /** Template chosen while another one is being typed; nothing is lost before confirmation. */
  protected readonly pendingEdit = signal<{ template: MessageTemplate | null } | null>(null);
  // Declared before the form: the body length rule depends on the channel.
  private createRequestId: string | undefined;
  private readonly body = signal('');
  private readonly channel = signal<'sms' | 'email'>('sms');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(100), nonBlank]],
    channel: ['sms' as 'sms' | 'email', Validators.required],
    subject: [
      '',
      [
        Validators.maxLength(150),
        // The API requires a non-blank subject for email templates only.
        (control: AbstractControl) =>
          this.channel() === 'email' && !(control.value as string)?.trim()
            ? { required: true }
            : null,
      ],
    ],
    body: [
      '',
      [
        Validators.required,
        nonBlank,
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
      // The 1000/5000 limit and the required subject change with the channel:
      // an SMS body/subject already typed is re-checked.
      this.form.controls.body.updateValueAndValidity();
      this.form.controls.subject.updateValueAndValidity();
    });
    // Cross-field rules (sender required by SMS, quiet-hours pair) revalidate the sibling
    // without re-emitting its valueChanges, which would loop back into this subscription.
    const settingsControls = this.settingsForm.controls as Record<string, AbstractControl>;
    for (const [source, target] of [
      ['smsEnabled', 'smsSender'],
      ['quietHoursStart', 'quietHoursEnd'],
      ['quietHoursEnd', 'quietHoursStart'],
    ] as const) {
      settingsControls[source].valueChanges
        .pipe(takeUntilDestroyed())
        .subscribe(() => this.refreshSettingsControl(settingsControls[target]));
    }
  }

  private refreshSettingsControl(control: AbstractControl): void {
    control.updateValueAndValidity({ emitEvent: false });
    this.settingsForm.updateValueAndValidity({ emitEvent: false });
  }

  ngOnInit(): void {
    if (!this.session.hasModule('Communications')) return;
    this.requestedTab?.subscribe((tab) => this.selectTab(tab));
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
    return this.read<CommunicationLog[]>('logs', this.logsRead, (logs) => {
      this.logs.set(logs);
      this.clinicApi
        .communicationsHealth()
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe({
          next: (health) => this.recentFailures.set(health.recentFailures ?? []),
          error: () => this.recentFailures.set([]),
        });
    });
  }

  /** In-flight reads, so a waiting save can await a load already started by ngOnInit. */
  private readonly inflightReads = new Map<string, Promise<void>>();

  private read<T>(
    resource: 'summary' | 'templates' | 'settings' | 'logs',
    state: WritableSignal<ReadState>,
    apply: (value: T) => void,
  ): Promise<void> {
    const running = this.inflightReads.get(resource);
    if (running) return running;
    if (state().status === 'loading' || this.pendingReads().has(resource)) return Promise.resolve();
    const pending = this.performRead(resource, state, apply);
    this.inflightReads.set(resource, pending);
    return pending;
  }

  private async performRead<T>(
    resource: 'summary' | 'templates' | 'settings' | 'logs',
    state: WritableSignal<ReadState>,
    apply: (value: T) => void,
  ): Promise<void> {
    // Only the first load swaps the panel for skeletons; a retry or refresh keeps the
    // current content (and its focused button) until the answer arrives.
    const recovering = state().status === 'error';
    this.pendingReads.update((set) => new Set(set).add(resource));
    if (state().status === 'idle') state.set({ status: 'loading' });
    try {
      apply(await firstValueFrom(this.http.get<T>(`/api/communications/${resource}`)));
      state.set({ status: 'ready' });
      if (recovering) this.focusRecovered(resource);
    } catch (error) {
      state.set({ status: 'error', message: errorMessage(error) });
    } finally {
      this.pendingReads.update((set) => {
        const next = new Set(set);
        next.delete(resource);
        return next;
      });
      this.inflightReads.delete(resource);
    }
  }

  /** After a retry succeeds the alert disappears; move focus to the recovered panel. */
  private focusRecovered(resource: 'summary' | 'templates' | 'settings' | 'logs'): void {
    // The templates heading only exists on its own tab; on «Envios automáticos»
    // the recovered panel is the settings form.
    const target =
      resource === 'templates' && this.activeTab() === 'automatic'
        ? this.settingsHeading
        : {
            summary: this.summaryHeading,
            templates: this.templatesHeading,
            settings: this.settingsHeading,
            logs: this.logsPanel,
          }[resource];
    afterNextRender(() => target()?.nativeElement.focus(), { injector: this.injector });
  }

  protected edit(template: MessageTemplate | null): void {
    this.createRequestId = undefined;
    this.editing.set(template);
    this.notice.set(null);
    // A save error belongs to the previous draft: it must not follow «Cancelar»
    // or a switch to another template (its retry would save the new one).
    this.error.set(null);
    this.templateStale.set(false);
    this.templateAttempted.set(false);
    this.form.reset({
      name: template?.name ?? '',
      channel: template?.channel ?? 'sms',
      subject: template?.subject ?? '',
      body: template?.body ?? '',
      active: template?.active ?? true,
    });
  }

  hasUnsavedChanges(): boolean {
    return this.form.dirty || this.settingsForm.dirty;
  }

  requestLeaveConfirmation() {
    return this.departure.request();
  }

  /** Switching templates or starting a new one must not silently drop unsaved typing. */
  protected choose(template: MessageTemplate | null): void {
    // A save in flight owns the form until its answer arrives.
    if (this.templateLocked()) return;
    if (this.form.dirty) this.pendingEdit.set({ template });
    else this.edit(template);
  }

  protected cancelPendingEdit(): void {
    this.pendingEdit.set(null);
  }

  protected confirmPendingEdit(): void {
    const pending = this.pendingEdit();
    if (!pending || this.templateLocked()) return;
    this.pendingEdit.set(null);
    this.edit(pending.template);
  }

  protected insert(key: string): void {
    if (this.templateLocked()) return;
    const control = this.form.controls.body;
    const area = this.bodyField()?.nativeElement;
    const tag = `{{${key}}}`;
    const start = area?.selectionStart ?? control.value.length;
    const end = area?.selectionEnd ?? start;
    control.setValue(control.value.slice(0, start) + tag + control.value.slice(end));
    // A programmatic insert is still user work: it must enable «Cancelar» and the
    // discard confirmation when switching templates.
    control.markAsDirty();
    control.markAsTouched();
    const caret = start + tag.length;
    area?.focus();
    area?.setSelectionRange(caret, caret);
  }

  /** Field errors appear once the field is dirty or a submit was attempted. */
  protected fieldInvalid(control: AbstractControl, attempted: boolean): boolean {
    return control.invalid && (control.dirty || control.touched || attempted);
  }

  /** On small screens the submit button sits far below the first invalid field:
   *  bring it into view and focus it so a tap does not look ignored. */
  private focusFirstInvalid(root: HTMLElement | undefined): void {
    afterNextRender(
      () => {
        const target = root?.querySelector<HTMLElement>('[aria-invalid="true"]');
        target?.scrollIntoView?.({ block: 'center' });
        target?.focus();
      },
      { injector: this.injector },
    );
  }

  protected save(): Promise<void> {
    if (this.templateLocked() || this.templatesRead().status !== 'ready') return Promise.resolve();
    this.templateAttempted.set(true);
    if (this.form.invalid || this.smsUnsupported()) {
      this.focusFirstInvalid(this.templateForm()?.nativeElement);
      return Promise.resolve();
    }
    const current = this.editing();
    if (!current?.active) return this.persistTemplate();
    const deactivating = !this.form.controls.active.value;
    const channelChanged = current.channel !== this.form.controls.channel.value;
    if (!deactivating && !channelChanged) return this.persistTemplate();
    // Fast path: definitions already loaded, the warning can be built synchronously.
    if (this.settingsRead().status === 'ready' && this.settings()) {
      const warnings = this.templateDeliveryWarnings(current, deactivating, channelChanged);
      if (warnings.length === 0) return this.persistTemplate();
      this.pendingDisableAction = 'template';
      this.disableWarning.set(warnings);
      return Promise.resolve();
    }
    return this.guardTemplateDelivery(current, deactivating, channelChanged);
  }

  /** Deactivating or re-channeling an active template wired to automatic sends needs the
   *  saved definitions: without them the warning cannot be trusted, so the save waits. */
  private async guardTemplateDelivery(
    current: MessageTemplate,
    deactivating: boolean,
    channelChanged: boolean,
  ): Promise<void> {
    // Waiting for the settings is part of the save: lock the form and show
    // progress so a second click cannot queue another PUT or swap the template.
    this.saving.set(true);
    this.form.disable({ emitEvent: false });
    this.error.set(null);
    this.templateStale.set(false);
    let persist = false;
    try {
      if (!(await this.ensureSettingsReady())) {
        this.error.set(
          'Não foi possível confirmar os envios automáticos que usam este modelo. Tente novamente antes de alterar a entrega.',
        );
        return;
      }
      // The form stayed locked during the wait; revalidate the target defensively.
      if (this.editing()?.id !== current.id) return;
      const warnings = this.templateDeliveryWarnings(current, deactivating, channelChanged);
      if (warnings.length === 0) persist = true;
      else {
        this.pendingDisableAction = 'template';
        this.disableWarning.set(warnings);
      }
    } finally {
      this.saving.set(false);
      this.form.enable({ emitEvent: false });
    }
    if (persist) await this.persistTemplate();
  }

  /** Loads the saved settings when still pending or failed; the caller decides what to do
   *  when they cannot be confirmed. A dirty settings form keeps its draft. */
  private async ensureSettingsReady(): Promise<boolean> {
    if (this.settingsRead().status === 'ready' && this.settings()) return true;
    await this.read<CommunicationSettings>('settings', this.settingsRead, (settings) => {
      if (this.settingsForm.dirty) this.settings.set(settings);
      else this.applySettings(settings);
    });
    return this.settingsRead().status === 'ready' && this.settings() !== null;
  }

  /** Consequences of deactivating or changing the channel of a template used by automatic events. */
  private templateDeliveryWarnings(
    current: MessageTemplate,
    deactivating: boolean,
    channelChanged: boolean,
  ): string[] {
    const saved = this.settings();
    if (!saved) return [];
    const nextChannel = this.form.controls.channel.value;
    const channelOn = (channel: 'sms' | 'email') =>
      channel === 'sms' ? saved.smsEnabled : saved.emailEnabled;
    const channelName = (channel: 'sms' | 'email') => (channel === 'sms' ? 'SMS' : 'Email');
    const warnings: string[] = [];
    for (const event of AUTOMATIC_EVENTS) {
      if (saved[event.key] !== current.id) continue;
      if (deactivating) {
        warnings.push(
          `Este modelo é usado em «${event.label}». Desativá-lo pode interromper esse envio automático.`,
        );
      }
      if (channelChanged) {
        const before = channelOn(current.channel) ? channelName(current.channel) : null;
        const after = channelOn(nextChannel) ? channelName(nextChannel) : null;
        if (before === null || before === after) continue;
        warnings.push(
          after === null
            ? `«${event.label}» usa este modelo por ${before ?? channelName(current.channel)}; com ${channelName(nextChannel)} desligado nas definições, esse envio deixa de sair.`
            : `«${event.label}» passa de ${before ?? 'sem canal ativo'} para ${after}: o canal anterior deixa de ser usado por este modelo.`,
        );
      }
    }
    return warnings;
  }

  private async persistTemplate(): Promise<void> {
    if (this.templateLocked()) return;
    this.saving.set(true);
    // The form stays locked until the answer arrives: a late response must not
    // overwrite text typed or a template chosen after «Guardar».
    this.form.disable({ emitEvent: false });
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
      this.form.enable({ emitEvent: false });
    }
  }

  protected async reloadTemplates(): Promise<void> {
    if (this.templateLocked()) return;
    // A refresh triggered by the stale-save alert removes that alert; move focus to the panel.
    const stale = this.templateStale();
    this.form.disable({ emitEvent: false });
    try {
      await this.read<MessageTemplate[]>('templates', this.templatesRead, (templates) => {
        this.templates.set(templates);
        const currentId = this.editing()?.id;
        const refreshed = templates.find((template) => template.id === currentId);
        this.edit(refreshed ?? templates[0] ?? null);
      });
    } finally {
      this.form.enable({ emitEvent: false });
    }
    if (stale && this.templatesRead().status === 'ready') this.focusRecovered('templates');
  }

  /** Known types in Portuguese; anything unexpected keeps a neutral label instead of a stored identifier. */
  protected typeLabel(type: string | null): string {
    return type ? (TYPES[type] ?? 'Outro') : '—';
  }

  private clinicDateTime: { zone: string; format: Intl.DateTimeFormat } | null = null;

  /** Short date and time in the clinic zone; DatePipe only accepts fixed offsets, not IANA zones. */
  protected clinicDateTimeLabel(instant: string | null | undefined): string {
    if (!instant) return '—';
    const zone = this.session.timeZone();
    if (this.clinicDateTime?.zone !== zone) {
      this.clinicDateTime = {
        zone,
        format: new Intl.DateTimeFormat('pt-PT', {
          timeZone: zone,
          day: '2-digit',
          month: '2-digit',
          year: 'numeric',
          hour: '2-digit',
          minute: '2-digit',
          hour12: false,
        }),
      };
    }
    return this.clinicDateTime.format.format(new Date(instant));
  }

  /** Templates offered for an event: active ones whose channel is switched on in the form. */
  protected eventTemplates(): MessageTemplate[] {
    const value = this.settingsForm.getRawValue();
    return this.templates().filter(
      (t) => t.active && (t.channel === 'sms' ? value.smsEnabled : value.emailEnabled),
    );
  }

  protected saveSettings(): Promise<void> {
    if (
      this.settingsLocked() ||
      this.settingsRead().status !== 'ready' ||
      this.templatesRead().status !== 'ready' ||
      !this.settings()
    ) {
      return Promise.resolve();
    }
    this.settingsAttempted.set(true);
    if (this.settingsForm.invalid) {
      this.focusFirstInvalid(this.settingsFormEl()?.nativeElement);
      return Promise.resolve();
    }
    const warnings = this.settingsDisableWarnings(this.settingsForm.getRawValue());
    if (warnings.length > 0) {
      this.pendingDisableAction = 'settings';
      this.disableWarning.set(warnings);
      return Promise.resolve();
    }
    return this.persistSettings();
  }

  /** Turning off birthday SMS, a channel or an event template silences mandatory sends. */
  private settingsDisableWarnings(v: {
    birthdaySmsEnabled: boolean;
    smsEnabled: boolean;
    emailEnabled: boolean;
    [key: string]: string | number | boolean;
  }): string[] {
    const saved = this.settings();
    if (!saved) return [];
    return [...this.channelDisableWarnings(saved, v), ...this.eventDisableWarnings(saved, v)];
  }

  private channelDisableWarnings(
    saved: { birthdaySmsEnabled?: boolean; smsEnabled: boolean; emailEnabled: boolean },
    next: { birthdaySmsEnabled: boolean; smsEnabled: boolean; emailEnabled: boolean },
  ): string[] {
    const warnings: string[] = [];
    if (saved.birthdaySmsEnabled !== false && !next.birthdaySmsEnabled) {
      warnings.push('Os SMS de aniversário deixam de ser enviados às 12:00 do dia do aniversário.');
    }
    if (saved.smsEnabled && !next.smsEnabled) {
      warnings.push(
        'Os SMS automáticos — confirmação, lembrete de 24 horas e avisos de alteração e cancelamento — deixam de ser enviados.',
      );
      // The birthday dispatcher also requires the SMS channel; it is not a template.
      if (next.birthdaySmsEnabled && saved.birthdaySmsEnabled !== false) {
        warnings.push(
          'Os SMS de aniversário também deixam de ser enviados: o canal SMS fica desligado.',
        );
      }
    }
    if (saved.emailEnabled && !next.emailEnabled) {
      warnings.push(
        'Os emails automáticos — confirmação, lembrete e avisos — deixam de ser enviados.',
      );
    }
    return warnings;
  }

  private eventDisableWarnings(
    saved: CommunicationSettings,
    next: { smsEnabled: boolean; emailEnabled: boolean; [key: string]: string | number | boolean },
  ): string[] {
    const warnings: string[] = [];
    for (const event of AUTOMATIC_EVENTS) {
      if (saved[event.key] && !next[event.key]) {
        warnings.push(`«${event.label}» fica sem modelo e deixa de ser enviado.`);
        continue;
      }
      const before = this.effectiveChannel(saved[event.key], saved);
      const after = this.effectiveChannel(next[event.key], next);
      if (before && after !== before && saved[event.key] !== next[event.key]) {
        warnings.push(
          after
            ? `«${event.label}» passa de ${before} para ${after}. Quem só tiver contacto por ${before} deixa de receber este aviso.`
            : `«${event.label}» deixa de ser enviado por ${before}.`,
        );
      }
    }
    return warnings;
  }

  private effectiveChannel(
    templateId: unknown,
    flags: { smsEnabled: boolean; emailEnabled: boolean },
  ): 'SMS' | 'Email' | null {
    const template = this.templates().find((item) => item.id === templateId && item.active);
    if (template?.channel === 'sms' && flags.smsEnabled) return 'SMS';
    if (template?.channel === 'email' && flags.emailEnabled) return 'Email';
    return null;
  }

  protected cancelDisableWarning(): void {
    this.disableWarning.set(null);
    this.pendingDisableAction = null;
  }

  protected confirmDisableWarning(): void {
    const action = this.pendingDisableAction;
    this.cancelDisableWarning();
    if (action === 'template') void this.persistTemplate();
    else if (action === 'settings') void this.persistSettings();
  }

  /** «Cancelar» restores the last loaded/saved values without leaving the form. */
  protected resetTemplate(): void {
    if (this.templateLocked()) return;
    this.edit(this.editing());
  }

  protected resetSettings(): void {
    if (this.settingsLocked()) return;
    // A save error belongs to the draft being discarded, like in edit().
    this.settingsError.set(null);
    this.settingsStale.set(false);
    const saved = this.settings();
    if (saved) this.applySettings(saved);
  }

  private async persistSettings(): Promise<void> {
    if (this.settingsLocked()) return;
    const current = this.settings();
    if (!current) return;
    this.saving.set(true);
    // Lock the form until the answer arrives so a late response cannot drop edits.
    const formEnabled = this.settingsForm.enabled;
    if (formEnabled) this.settingsForm.disable({ emitEvent: false });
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
      if (formEnabled) this.settingsForm.enable({ emitEvent: false });
    }
  }

  protected async reloadSettings(): Promise<void> {
    if (this.saving() || this.pendingReads().has('settings')) return;
    const stale = this.settingsStale();
    const formEnabled = this.settingsForm.enabled;
    this.settingsForm.disable({ emitEvent: false });
    try {
      await this.read<CommunicationSettings>('settings', this.settingsRead, (settings) => {
        this.applySettings(settings);
        this.settingsError.set(null);
        this.settingsStale.set(false);
      });
    } finally {
      if (formEnabled && this.session.isAdmin()) this.settingsForm.enable({ emitEvent: false });
    }
    if (stale && this.settingsRead().status === 'ready') this.focusRecovered('settings');
  }

  private applySettings(settings: CommunicationSettings): void {
    this.settings.set(settings);
    this.settingsAttempted.set(false);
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
