import type {
  CommunicationSettings,
  MessageTemplate,
} from './communications.api';

export const AUTOMATIC_EVENTS = [
  { key: 'confirmationTemplateId', label: 'Confirmação ao marcar' },
  { key: 'reminderTemplateId', label: 'Lembrete antes da marcação' },
  { key: 'rescheduleTemplateId', label: 'Aviso de alteração' },
  { key: 'cancellationTemplateId', label: 'Aviso de cancelamento' },
] as const;

/** Shape of the settings form draft (FormGroup.getRawValue on the non-nullable group). */
export interface SettingsDraft {
  birthdaySmsEnabled: boolean;
  smsEnabled: boolean;
  emailEnabled: boolean;
  [key: string]: string | number | boolean;
}

/** Consequences of deactivating or changing the channel of a template used by automatic events. */
export function templateDeliveryWarnings(
  saved: CommunicationSettings | null,
  current: MessageTemplate,
  deactivating: boolean,
  channelChanged: boolean,
  nextChannel: 'sms' | 'email',
): string[] {
  if (!saved) return [];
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

/** Turning off birthday SMS, a channel or an event template silences mandatory sends. */
export function settingsDisableWarnings(
  saved: CommunicationSettings | null,
  next: SettingsDraft,
  templates: MessageTemplate[],
): string[] {
  if (!saved) return [];
  return [...channelDisableWarnings(saved, next), ...eventDisableWarnings(saved, next, templates)];
}

function channelDisableWarnings(
  saved: CommunicationSettings,
  next: SettingsDraft,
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

function eventDisableWarnings(
  saved: CommunicationSettings,
  next: SettingsDraft,
  templates: MessageTemplate[],
): string[] {
  const warnings: string[] = [];
  for (const event of AUTOMATIC_EVENTS) {
    const before = effectiveChannel(saved[event.key], saved, templates);
    const after = effectiveChannel(next[event.key], next, templates);
    if (saved[event.key] && !next[event.key]) {
      warnings.push(`«${event.label}» fica sem modelo e deixa de ser enviado.`);
      continue;
    }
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

function effectiveChannel(
  templateId: unknown,
  flags: { smsEnabled: boolean; emailEnabled: boolean },
  templates: MessageTemplate[],
): 'SMS' | 'Email' | null {
  const template = templates.find((item) => item.id === templateId && item.active);
  if (template?.channel === 'sms' && flags.smsEnabled) return 'SMS';
  if (template?.channel === 'email' && flags.emailEnabled) return 'Email';
  return null;
}
