import { Temporal } from '@js-temporal/polyfill';

const dateTimeOptions = {
  time: { hour: '2-digit', minute: '2-digit' },
  longDate: { weekday: 'long', day: 'numeric', month: 'long' },
} as const satisfies Record<string, Intl.DateTimeFormatOptions>;
const dateTimeFormatters = new Map<string, Intl.DateTimeFormat>();

function dateTimeFormatter(
  locale: string,
  timeZone: string,
  optionsKey: keyof typeof dateTimeOptions,
): Intl.DateTimeFormat {
  const key = JSON.stringify([locale, timeZone, optionsKey]);
  let formatter = dateTimeFormatters.get(key);
  if (!formatter) {
    formatter = new Intl.DateTimeFormat(locale, { ...dateTimeOptions[optionsKey], timeZone });
    dateTimeFormatters.set(key, formatter);
  }
  return formatter;
}

export function today(zone: string): string {
  return Temporal.Now.zonedDateTimeISO(zone).toPlainDate().toString();
}
export function addDays(date: string, days: number): string {
  return Temporal.PlainDate.from(date).add({ days }).toString();
}
export function weekStart(date: string): string {
  const d = Temporal.PlainDate.from(date);
  return d.subtract({ days: d.dayOfWeek - 1 }).toString();
}
export function dayRange(date: string, days: number, zone: string): { from: string; to: string } {
  const d = Temporal.PlainDate.from(date);
  return {
    from: d.toZonedDateTime(zone).toInstant().toString(),
    to: d.add({ days }).toZonedDateTime(zone).toInstant().toString(),
  };
}
export function toInstant(local: string, zone: string): string {
  return Temporal.PlainDateTime.from(local)
    .toZonedDateTime(zone, { disambiguation: 'reject' })
    .toInstant()
    .toString();
}
export function localInput(instant: string, zone: string): string {
  return Temporal.Instant.from(instant)
    .toZonedDateTimeISO(zone)
    .toPlainDateTime()
    .toString({ smallestUnit: 'minute' });
}
export function localDate(instant: string, zone: string): string {
  return Temporal.Instant.from(instant).toZonedDateTimeISO(zone).toPlainDate().toString();
}
export function timeLabel(instant: string, zone: string): string {
  return dateTimeFormatter('pt-PT', zone, 'time').format(new Date(instant));
}
export function instantDateLabel(instant: string, zone: string): string {
  return dateTimeFormatter('pt-PT', zone, 'longDate').format(new Date(instant));
}
export function dateLabel(date: string, short = false): string {
  return Temporal.PlainDate.from(date).toLocaleString(
    'pt-PT',
    short
      ? { weekday: 'short', day: 'numeric', month: 'short' }
      : { weekday: 'long', day: 'numeric', month: 'long' },
  );
}
/** A calendar date as people write it in Portugal: 25/12/2026. */
export function numericDateLabel(date: string): string {
  return Temporal.PlainDate.from(date).toLocaleString('pt-PT', {
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
  });
}

const TIME_ZONE_LABELS = new Map([
  ['Europe/Lisbon', 'Hora de Lisboa'],
  ['Atlantic/Azores', 'Hora dos Açores'],
  ['Atlantic/Madeira', 'Hora da Madeira'],
]);

/** Plain-language name of the clinic time zone; unknown zones keep their IANA id. */
export function timeZoneLabel(zone: string): string {
  return TIME_ZONE_LABELS.get(zone) ?? zone;
}

export function euros(value: number): string {
  return new Intl.NumberFormat('pt-PT', {
    style: 'currency',
    currency: 'EUR',
  }).format(value);
}
