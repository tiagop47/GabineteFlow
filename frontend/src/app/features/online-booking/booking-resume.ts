export interface BookingResume {
  readonly serviceId: string;
  readonly practitionerId: string | null;
  readonly visitDate: string;
  readonly selectedStartInstant: string;
}

const MAX_RESUME_LENGTH = 320;
const DATE_RE = /^(\d{4})-(\d{2})-(\d{2})$/;
const INSTANT_RE =
  /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2})(?:\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$/;

function isValidDateParts(year: number, month: number, day: number): boolean {
  if (month < 1 || month > 12 || day < 1) return false;
  // Date.UTC(year, month, 0) is the last day of `month` (1-based).
  return day <= new Date(Date.UTC(year, month, 0)).getUTCDate();
}

function isValidVisitDate(value: unknown): value is string {
  if (typeof value !== 'string') return false;
  const match = DATE_RE.exec(value);
  return !!match && isValidDateParts(Number(match[1]), Number(match[2]), Number(match[3]));
}

function isValidInstant(value: unknown): value is string {
  if (typeof value !== 'string') return false;
  const match = INSTANT_RE.exec(value);
  if (!match) return false;
  const [, year, month, day, hour, minute, second, offset] = match;
  if (!isValidDateParts(Number(year), Number(month), Number(day))) return false;
  if (Number(hour) > 23 || Number(minute) > 59) return false;
  if (second !== undefined && Number(second) > 59) return false;
  if (offset !== 'Z') {
    const offsetHour = Number(offset.slice(1, 3));
    const offsetMinute = Number(offset.slice(4, 6));
    if (offsetHour > 23 || offsetMinute > 59) return false;
  }
  // Date.parse normalizes out-of-range days, so the calendar check above is the real guard.
  return !Number.isNaN(Date.parse(value));
}

function toBase64Url(bytes: Uint8Array): string {
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  const encoded = btoa(binary).replace(/\+/g, '-').replace(/\//g, '_');
  let end = encoded.length;
  while (end > 0 && encoded[end - 1] === '=') end--;
  return encoded.slice(0, end);
}

function fromBase64Url(value: string): Uint8Array | null {
  if (!/^[A-Za-z0-9_-]+$/.test(value)) return null;
  const base64 = value.replace(/-/g, '+').replace(/_/g, '/');
  const padded = base64 + '='.repeat((4 - (base64.length % 4)) % 4);
  try {
    const binary = atob(padded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
  } catch {
    return null;
  }
}

function isId(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 128;
}

export function encodeBookingResume(resume: BookingResume): string | null {
  const payload = {
    s: resume.serviceId,
    p: resume.practitionerId,
    d: resume.visitDate,
    t: resume.selectedStartInstant,
  };
  try {
    const encoded = toBase64Url(new TextEncoder().encode(JSON.stringify(payload)));
    return encoded.length <= MAX_RESUME_LENGTH ? encoded : null;
  } catch {
    return null;
  }
}

export function decodeBookingResume(value: string | null | undefined): BookingResume | null {
  if (!value || value.length > MAX_RESUME_LENGTH) return null;
  const bytes = fromBase64Url(value);
  if (!bytes) return null;
  try {
    const parsed = JSON.parse(new TextDecoder().decode(bytes)) as unknown;
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return null;
    const record = parsed as Record<string, unknown>;
    const keys = Object.keys(record);
    if (keys.length !== 4 || !keys.every((k) => ['s', 'p', 'd', 't'].includes(k))) return null;
    const serviceId = record['s'];
    const practitionerId = record['p'];
    const visitDate = record['d'];
    const selectedStartInstant = record['t'];
    if (!isId(serviceId) || !isValidVisitDate(visitDate)) return null;
    if (practitionerId !== null && !isId(practitionerId)) return null;
    if (!isValidInstant(selectedStartInstant)) return null;
    return {
      serviceId,
      practitionerId: practitionerId as string | null,
      visitDate: visitDate as string,
      selectedStartInstant,
    };
  } catch {
    return null;
  }
}

export function bookingResumeFromSlot(
  serviceId: string,
  practitionerId: string | null,
  visitDate: string,
  selectedStartInstant: string,
): BookingResume {
  return { serviceId, practitionerId, visitDate, selectedStartInstant };
}
