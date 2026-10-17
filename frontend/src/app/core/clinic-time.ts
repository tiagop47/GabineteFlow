import { Temporal } from '@js-temporal/polyfill';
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
  return new Intl.DateTimeFormat('pt-PT', {
    hour: '2-digit',
    minute: '2-digit',
    timeZone: zone,
  }).format(new Date(instant));
}
export function dateLabel(date: string, short = false): string {
  return Temporal.PlainDate.from(date).toLocaleString(
    'pt-PT',
    short
      ? { weekday: 'short', day: 'numeric', month: 'short' }
      : { weekday: 'long', day: 'numeric', month: 'long' },
  );
}
export function euros(value: number): string {
  return new Intl.NumberFormat('pt-PT', {
    style: 'currency',
    currency: 'EUR',
  }).format(value);
}
