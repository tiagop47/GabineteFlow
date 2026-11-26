import { Temporal } from '@js-temporal/polyfill';
import { timeLabel } from '../../core/clinic-time';

const PT_SHORT_WEEKDAYS = [
  'segunda',
  'terça',
  'quarta',
  'quinta',
  'sexta',
  'sábado',
  'domingo',
] as const;

interface PublicAddress {
  addressLine?: string | null;
  postalCode?: string | null;
  city?: string | null;
}

export function formatPublicAddress(address: PublicAddress | null | undefined): string {
  return [
    address?.addressLine?.trim(),
    [address?.postalCode?.trim(), address?.city?.trim()].filter(Boolean).join(' '),
  ]
    .filter(Boolean)
    .join(', ');
}

export function sanitizeTelHref(phone: string | null | undefined): string | null {
  const cleaned = phone?.replace(/[^\d+]/g, '') ?? '';
  return /^\+?\d+$/.test(cleaned) ? `tel:${cleaned}` : null;
}

/** Formats a future slot relative to now in the clinic's time zone:
 * "hoje às 15:30", "amanhã às 09:00", "sexta às 10:30". */
export function formatPublicSlotRelative(
  instantUtc: string,
  timeZone: string,
  nowMs = Date.now(),
): string {
  const time = timeLabel(instantUtc, timeZone);
  const slotDate = Temporal.Instant.from(instantUtc).toZonedDateTimeISO(timeZone).toPlainDate();
  const todayDate = Temporal.Instant.fromEpochMilliseconds(nowMs)
    .toZonedDateTimeISO(timeZone)
    .toPlainDate();

  if (slotDate.equals(todayDate)) {
    return `hoje às ${time}`;
  }
  if (slotDate.equals(todayDate.add({ days: 1 }))) {
    return `amanhã às ${time}`;
  }
  const weekday = PT_SHORT_WEEKDAYS[slotDate.dayOfWeek - 1] ?? '';
  return `${weekday} às ${time}`;
}

/** Formats an equipment card availability badge in PT-PT:
 * "Livre agora" (within 15 min), "Livre às 15:30", "Livre amanhã às 09:00", "Livre sexta às 10:30". */
export function formatEquipmentFreeLabel(
  instantUtc: string,
  timeZone: string,
  nowMs = Date.now(),
): string {
  const slotMs = Date.parse(instantUtc);
  const diffMs = slotMs - nowMs;
  if (Number.isFinite(diffMs) && diffMs >= 0 && diffMs <= 15 * 60_000) {
    return 'Livre agora';
  }
  const time = timeLabel(instantUtc, timeZone);
  const slotDate = Temporal.Instant.from(instantUtc).toZonedDateTimeISO(timeZone).toPlainDate();
  const todayDate = Temporal.Instant.fromEpochMilliseconds(nowMs)
    .toZonedDateTimeISO(timeZone)
    .toPlainDate();

  if (slotDate.equals(todayDate)) {
    return `Livre às ${time}`;
  }
  if (slotDate.equals(todayDate.add({ days: 1 }))) {
    return `Livre amanhã às ${time}`;
  }
  const weekday = PT_SHORT_WEEKDAYS[slotDate.dayOfWeek - 1] ?? '';
  return `Livre ${weekday} às ${time}`;
}

export function safePublicBookingImageUrl(
  value: string | null | undefined,
  origin: string,
): string | null {
  if (!value) return null;
  try {
    const url = new URL(value, origin);
    if (
      url.origin !== origin ||
      (url.protocol !== 'https:' && url.protocol !== 'http:') ||
      url.username ||
      url.password ||
      !url.pathname.startsWith('/api/public/booking/')
    ) {
      return null;
    }
    return url.pathname + url.search + url.hash;
  } catch {
    return null;
  }
}
