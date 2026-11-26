import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { isValidNationalPhone } from '../../core/phone';

export interface WhatsAppConfirmationInput {
  phone?: string | null;
  patientName?: string | null;
  startsAt?: string | null;
  timeZone?: string | null;
  clinicName?: string | null;
  kind: 'pending-request' | 'proposal' | 'appointment';
}

const PHONE_ALLOWED = /^[+\d\s().-]*$/;
const E164 = /^[1-9]\d{7,14}$/;

export function normalizeWhatsAppPhone(
  raw: string | null | undefined,
  countryCode = '351',
): string | null {
  if (raw == null) return null;
  const text = String(raw).trim();
  if (!text || !PHONE_ALLOWED.test(text)) return null;

  const plusCount = (text.match(/\+/g) ?? []).length;
  if (plusCount > 1 || (plusCount === 1 && !text.startsWith('+'))) return null;

  let digits: string;
  let international = false;
  if (text.startsWith('+')) {
    international = true;
    digits = text.slice(1).replace(/[\s().-]/g, '');
  } else if (text.startsWith('00')) {
    international = true;
    digits = text.slice(2).replace(/[\s().-]/g, '');
  } else {
    digits = text.replace(/[\s().-]/g, '');
  }

  if (international) return E164.test(digits) ? digits : null;
  if (digits.length !== 9 || !isValidNationalPhone(`+${countryCode}`, digits)) return null;
  return `${countryCode}${digits}`;
}

function sanitizeText(value: unknown): string {
  return String(value ?? '')
    .replace(/[\u0000-\u001F\u007F-\u009F\u202A-\u202E\u2066-\u2069]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

const TITLES = new Set([
  'dr',
  'dra',
  'doutor',
  'doutora',
  'sr',
  'sra',
  'prof',
  'profa',
  'eng',
  'enga',
  'enf',
  'enfa',
  'exmo',
  'exma',
  'd',
  "d'",
]);

function titleKey(token: string): string {
  return token.toLocaleLowerCase('pt-PT').replace(/[.ªº]/g, '');
}

function extractFirstName(raw: unknown): string {
  const tokens = sanitizeText(raw).split(/\s+/).filter(Boolean);
  while (tokens.length > 0 && TITLES.has(titleKey(tokens[0]))) tokens.shift();
  return tokens[0] ?? '';
}

export function buildWhatsAppConfirmationUrl(input: WhatsAppConfirmationInput): string | null {
  const digits = normalizeWhatsAppPhone(input.phone);
  if (!digits) return null;

  const timeZone = sanitizeText(input.timeZone) || 'Europe/Lisbon';
  const startsAt = sanitizeText(input.startsAt);
  if (!startsAt) return null;

  let dateText: string;
  let timeText: string;
  try {
    dateText = dateLabel(localDate(startsAt, timeZone));
    timeText = timeLabel(startsAt, timeZone);
  } catch {
    return null;
  }

  const firstName = extractFirstName(input.patientName);
  const greeting = firstName ? `Olá ${firstName},` : 'Olá,';
  const clinic = sanitizeText(input.clinicName);
  const where = clinic ? `em ${clinic}` : 'no nosso gabinete';

  let message: string;
  if (input.kind === 'appointment') {
    message = `${greeting} confirmamos a sua marcação para ${dateText} às ${timeText} ${where}. Até breve!`;
  } else if (input.kind === 'proposal') {
    message = `${greeting} propusemos um novo horário para a sua marcação para ${dateText} às ${timeText} ${where}. Pode confirmar na sua Área de Cliente?`;
  } else {
    message = `${greeting} recebemos o seu pedido de marcação para ${dateText} às ${timeText} ${where}. Pode confirmar se mantém a disponibilidade?`;
  }

  return `https://wa.me/${digits}?text=${encodeURIComponent(message)}`;
}
