export interface CalendarAppointmentInput {
  /** Stable request identifier; becomes the event UID. */
  id: string;
  /** Public clinic name. Never patient, contact or clinical data. */
  clinicName?: string | null;
  practitionerName?: string | null;
  startsAt: string;
  endsAt?: string | null;
  timeZone?: string | null;
  /** Link to the patient portal shown in the event description. */
  portalUrl?: string | null;
}

const DEFAULT_DURATION_MS = 30 * 60 * 1000;
const encoder = new TextEncoder();

function stripControlCharacters(value: string): string {
  return value.replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g, '');
}

function escapeIcsText(value: string): string {
  return stripControlCharacters(value.replace(/\r\n?/g, '\n'))
    .replace(/\\/g, '\\\\')
    .replace(/;/g, '\\;')
    .replace(/,/g, '\\,')
    .replace(/\n/g, '\\n');
}

function foldIcsLine(line: string): string {
  // RFC 5545: content lines MUST NOT exceed 75 octets; continuation lines start with a space.
  const segments: string[] = [];
  let current = '';
  let currentBytes = 0;
  for (const char of line) {
    const size = encoder.encode(char).length;
    const limit = segments.length === 0 ? 75 : 74;
    if (currentBytes + size > limit && current.length > 0) {
      segments.push(current);
      current = '';
      currentBytes = 0;
    }
    current += char;
    currentBytes += size;
  }
  segments.push(current);
  return segments.map((segment, index) => (index === 0 ? segment : ` ${segment}`)).join('\r\n');
}

function eventTimes(input: CalendarAppointmentInput): { start: Date; end: Date } | null {
  const startMs = Date.parse(input.startsAt);
  if (Number.isNaN(startMs)) return null;
  const start = new Date(startMs);
  const endMs = Date.parse(input.endsAt ?? '');
  const end =
    !Number.isNaN(endMs) && endMs > startMs
      ? new Date(endMs)
      : new Date(startMs + DEFAULT_DURATION_MS);
  return { start, end };
}

function eventText(input: CalendarAppointmentInput): { summary: string; description: string } {
  const clinic = input.clinicName?.trim() ?? '';
  const practitioner = input.practitionerName?.trim() ?? '';
  const portalUrl = input.portalUrl?.trim() ?? '';
  const description = [
    clinic ? `Gabinete: ${clinic}` : null,
    practitioner ? `Profissional: ${practitioner}` : null,
    portalUrl ? `Área de cliente: ${portalUrl}` : null,
  ]
    .filter((line): line is string => line !== null)
    .join('\n');
  return {
    summary: clinic ? `Marcação — ${clinic}` : 'Marcação',
    description,
  };
}

function toIcsUtc(date: Date): string {
  return `${date.toISOString().slice(0, 19).replace(/[-:]/g, '')}Z`;
}

function sanitizeUid(id: string): string {
  const cleaned = id
    .replace(/[^\w.-]/g, '-')
    .replace(/-+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 64);
  return cleaned || 'marcacao';
}

export function isValidTimeZone(timeZone?: string | null): timeZone is string {
  const trimmed = timeZone?.trim();
  if (!trimmed) return false;
  try {
    new Intl.DateTimeFormat('en-US', { timeZone: trimmed });
    return true;
  } catch {
    return false;
  }
}

export function buildAppointmentIcs(input: CalendarAppointmentInput): string | null {
  const times = eventTimes(input);
  if (!times) return null;
  const { summary, description } = eventText(input);
  const lines = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//GabineteFlow//Portal Cliente//PT',
    'CALSCALE:GREGORIAN',
    'METHOD:PUBLISH',
    'BEGIN:VEVENT',
    `UID:${sanitizeUid(input.id)}@gabineteflow`,
    `DTSTAMP:${toIcsUtc(new Date())}`,
    `DTSTART:${toIcsUtc(times.start)}`,
    `DTEND:${toIcsUtc(times.end)}`,
    `SUMMARY:${escapeIcsText(summary)}`,
    ...(description ? [`DESCRIPTION:${escapeIcsText(description)}`] : []),
    'END:VEVENT',
    'END:VCALENDAR',
  ];
  return `${lines.map(foldIcsLine).join('\r\n')}\r\n`;
}

export function buildGoogleCalendarUrl(input: CalendarAppointmentInput): string | null {
  const times = eventTimes(input);
  if (!times) return null;
  const { summary, description } = eventText(input);
  const params = new URLSearchParams({
    action: 'TEMPLATE',
    text: stripControlCharacters(summary),
    dates: `${toIcsUtc(times.start)}/${toIcsUtc(times.end)}`,
  });
  if (description) params.set('details', stripControlCharacters(description));
  return `https://calendar.google.com/calendar/render?${params.toString()}`;
}

export function calendarEventFilename(id: string): string {
  const safe =
    id
      .replace(/[^\w.-]/g, '-')
      .replace(/-+/g, '-')
      .replace(/^-+|-+$/g, '')
      .slice(0, 60) || 'marcacao';
  return `marcacao-${safe}.ics`;
}

export function downloadIcsFile(filename: string, content: string): void {
  const blob = new Blob([content], { type: 'text/calendar;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = filename;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
