import { Temporal } from '@js-temporal/polyfill';
import { toInstant } from '../../core/clinic-time';

export type SeriesCadence = 'weekly' | 'biweekly' | 'daily';
export interface SeriesSlotDraft {
  date: string;
  time: string;
}

const CADENCE_DAYS: Record<SeriesCadence, number> = { daily: 1, weekly: 7, biweekly: 14 };

/** Wall-clock drafts for a pack series: each entry keeps the same local time on its own date. */
export function generateSeriesDrafts(
  startDate: string,
  startTime: string,
  count: number,
  cadence: SeriesCadence,
): SeriesSlotDraft[] {
  const start = Temporal.PlainDate.from(startDate);
  const step = CADENCE_DAYS[cadence];
  const total = Number.isFinite(count) ? Math.max(0, Math.floor(count)) : 0;
  return Array.from({ length: total }, (_, i) => ({
    date: start.add({ days: i * step }).toString(),
    time: startTime,
  }));
}

/**
 * Draft as an ISO instant in the clinic zone. The wall-clock time is preserved across DST
 * transitions (e.g. Europe/Lisbon keeps 10:00 on both sides of the change); returns null when
 * the draft is not a valid local date-time or the wall-clock time does not exist or is
 * ambiguous (DST gap/overlap, rejected via `disambiguation: 'reject'`).
 */
export function draftToIsoInstant(draft: SeriesSlotDraft, timeZone: string): string | null {
  try {
    return toInstant(`${draft.date}T${draft.time}`, timeZone);
  } catch {
    return null;
  }
}
