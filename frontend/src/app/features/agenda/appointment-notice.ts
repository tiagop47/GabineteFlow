import { whatsappContactUrl } from '../../core/contact-links';
import { AppointmentNotice } from '../../core/models';

const NOTICE_REASONS: Readonly<Record<string, string>> = {
  no_template: 'modelo automático não configurado',
  opted_out: 'o cliente recusou avisos automáticos',
  no_phone: 'o cliente não tem telemóvel válido',
  no_email: 'o cliente não tem email configurado',
  sms_disabled: 'o envio de SMS não está ativo',
  email_disabled: 'o envio de email não está ativo',
  not_licensed: 'módulo de comunicações não ativo',
  past_appointment: 'a marcação já passou',
  no_schedule_change: 'a data, hora e profissional mantiveram-se',
  pending_approval: 'pedido online ainda não aceite',
};

export interface NoticeContactLinks {
  phone: string | null;
  telHref: string | null;
  whatsappHref: string | null;
  email: string | null;
  mailtoHref: string | null;
}

export function formatAppointmentNotice(notice: AppointmentNotice): string {
  if (notice.status === 'scheduled') {
    return notice.channel === 'email' ? 'Aviso por email agendado.' : 'Aviso por SMS agendado.';
  }
  const reason =
    (notice.reason && NOTICE_REASONS[notice.reason]) || 'envio automático indisponível';
  return `Sem aviso automático: ${reason}. Contacte o cliente.`;
}

export function resolveNoticeContactLinks(
  contact: { phone?: string | null; email?: string | null } | null | undefined,
  fallbackPhone?: string | null,
): NoticeContactLinks {
  const phone = contact?.phone?.trim() || fallbackPhone?.trim() || null;
  const email = contact?.email?.trim() || null;
  return {
    phone,
    telHref: phone ? `tel:${phone}` : null,
    whatsappHref: whatsappContactUrl(phone),
    email,
    mailtoHref: email ? `mailto:${email}` : null,
  };
}
