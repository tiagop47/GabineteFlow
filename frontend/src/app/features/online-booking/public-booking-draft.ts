import { PublicBookingPage, PublicSlot } from './online-booking-api';

// Only the booking selection is persisted: contact data must never survive in storage.
export interface BookingDraft {
  step: number;
  serviceId: string | null;
  practitionerId: string | null;
  date: string;
  chosen: PublicSlot | null;
}

export type ValidatedBookingDraft =
  | { kind: 'step0'; practitionerId: string | null }
  | { kind: 'invalid' }
  | {
      kind: 'valid';
      serviceId: string;
      practitionerId: string | null;
      date: string;
      chosen: PublicSlot | null;
      step: number;
    };

const BOOKING_DRAFT_PREFIX = 'gabineteflow.booking-draft.';
const BOOKING_SUBMISSION_PREFIX = 'gabineteflow.booking-submission.';

function bookingSubmissionKey(slug: string): string {
  return BOOKING_SUBMISSION_PREFIX + slug.trim().toLowerCase();
}

export function hasUnresolvedBookingSubmission(slug: string): boolean {
  try {
    return sessionStorage.getItem(bookingSubmissionKey(slug)) === 'pending';
  } catch {
    return false;
  }
}

export function setUnresolvedBookingSubmission(slug: string, pending: boolean): void {
  try {
    const key = bookingSubmissionKey(slug);
    if (pending) sessionStorage.setItem(key, 'pending');
    else sessionStorage.removeItem(key);
  } catch {
    /* Storage may be unavailable in restricted contexts. */
  }
}

export function bookingDraftKey(slug: string): string {
  return `${BOOKING_DRAFT_PREFIX}${slug}`;
}

/** Drops every clinic's draft; the portal logout broadcast carries no slug. */
export function clearAllBookingDrafts(): void {
  try {
    const keys: string[] = [];
    for (let index = 0; index < sessionStorage.length; index++) {
      const key = sessionStorage.key(index);
      if (key?.startsWith(BOOKING_DRAFT_PREFIX)) keys.push(key);
    }
    for (const key of keys) sessionStorage.removeItem(key);
  } catch {
    /* Storage may be unavailable in restricted contexts. */
  }
}

export function isCalendarDate(value: string): boolean {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return false;
  const year = Number(match[1]);
  const month = Number(match[2]);
  const day = Number(match[3]);
  const date = new Date(Date.UTC(year, month - 1, day));
  return (
    date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day
  );
}

function isDraftSlot(value: unknown): value is PublicSlot {
  if (typeof value !== 'object' || value === null) return false;
  const slot = value as Record<string, unknown>;
  return (
    typeof slot['practitionerId'] === 'string' &&
    typeof slot['practitionerName'] === 'string' &&
    typeof slot['startsAt'] === 'string' &&
    typeof slot['endsAt'] === 'string'
  );
}

export function readBookingDraft(slug: string): BookingDraft | null {
  try {
    const raw = sessionStorage.getItem(bookingDraftKey(slug));
    if (!raw) return null;
    const parsed = JSON.parse(raw) as Partial<BookingDraft> | null;
    if (!parsed || typeof parsed !== 'object') return null;
    return {
      step:
        typeof parsed.step === 'number' && Number.isFinite(parsed.step)
          ? Math.min(Math.max(Math.trunc(parsed.step), 0), 3)
          : 0,
      serviceId: typeof parsed.serviceId === 'string' ? parsed.serviceId : null,
      practitionerId: typeof parsed.practitionerId === 'string' ? parsed.practitionerId : null,
      date: typeof parsed.date === 'string' ? parsed.date : '',
      chosen: isDraftSlot(parsed.chosen) ? parsed.chosen : null,
    };
  } catch {
    return null;
  }
}

export function writeBookingDraft(slug: string, draft: BookingDraft): void {
  try {
    sessionStorage.setItem(bookingDraftKey(slug), JSON.stringify(draft));
  } catch {
    /* Storage may be unavailable in restricted contexts. */
  }
}

export function clearBookingDraft(slug: string): void {
  try {
    sessionStorage.removeItem(bookingDraftKey(slug));
  } catch {
    /* Storage may be unavailable in restricted contexts. */
  }
}

export function validateDraftAgainstPage(
  draft: BookingDraft,
  page: PublicBookingPage,
  firstDay: string,
  lastDay: string,
): ValidatedBookingDraft {
  const practitionerId =
    draft.practitionerId && page.practitioners.some((p) => p.id === draft.practitionerId)
      ? draft.practitionerId
      : null;
  if (!draft.serviceId) {
    return { kind: 'step0', practitionerId };
  }
  const service = page.services.find((s) => s.id === draft.serviceId);
  const validDate = isCalendarDate(draft.date) && draft.date >= firstDay && draft.date <= lastDay;
  if (!service || !validDate) {
    return { kind: 'invalid' };
  }
  return {
    kind: 'valid',
    serviceId: service.id,
    practitionerId,
    date: draft.date,
    chosen: draft.chosen,
    step: draft.step,
  };
}
