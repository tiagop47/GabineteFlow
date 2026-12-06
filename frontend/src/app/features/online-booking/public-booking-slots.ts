import { DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import { addDays, dateLabel, timeLabel } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';
import { OnlineBookingApi, PublicSlot } from './online-booking-api';

export type LabeledSlot = { slot: PublicSlot; timeRange: string };
export type SlotPeriod = { name: string; slots: LabeledSlot[] };

const CHIP_WEEKDAYS = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb'];

/** Compact «qui 15» chip label; the calendar date is read at UTC noon. */
export function formatChipDay(day: string): string {
  const weekday = CHIP_WEEKDAYS[new Date(`${day}T12:00:00Z`).getUTCDay()];
  return `${weekday} ${Number(day.slice(8))}`;
}

export function computeDayWindow(windowStart: string, firstDay: string, lastDay: string): string[] {
  if (!windowStart) return [];
  return Array.from({ length: 7 }, (_, i) => addDays(windowStart, i)).filter(
    (d) => d >= firstDay && d <= lastDay,
  );
}

// Latest windowStart that still ends on or before lastDay, so the strip keeps seven chips.
export function computeLastWindowStart(firstDay: string, lastDay: string): string {
  if (!firstDay || !lastDay) return '';
  const tail = addDays(lastDay, -6);
  return tail > firstDay ? tail : firstDay;
}

export function computePagedWindow(
  windowStart: string,
  currentDate: string,
  firstDay: string,
  lastWindowStart: string,
  direction: -1 | 1,
): { windowStart: string; date: string } | null {
  if (!windowStart || !firstDay || !lastWindowStart) return null;
  const next = addDays(windowStart, direction * 7);
  const clamped = next < firstDay ? firstDay : next > lastWindowStart ? lastWindowStart : next;
  if (clamped === windowStart) return null;
  const end = addDays(clamped, 6);
  const date =
    !currentDate || currentDate < clamped ? clamped : currentDate > end ? end : currentDate;
  return { windowStart: clamped, date };
}

export function groupSlotsByPeriod(slots: readonly PublicSlot[], timeZone: string): SlotPeriod[] {
  const periods: SlotPeriod[] = ['Madrugada', 'Manhã', 'Tarde', 'Noite'].map((name) => ({
    name,
    slots: [],
  }));
  for (const slot of slots) {
    const start = timeLabel(slot.startsAt, timeZone);
    const hour = Number(start.split(':')[0]);
    periods[Math.floor(hour / 6)]?.slots.push({
      slot,
      timeRange: `${start}–${timeLabel(slot.endsAt, timeZone)}`,
    });
  }
  return periods.filter((period) => period.slots.length);
}

export function earliestSlot(slots: readonly PublicSlot[]): PublicSlot | null {
  let next: PublicSlot | null = null;
  for (const slot of slots) {
    if (!next || Date.parse(slot.startsAt) < Date.parse(next.startsAt)) next = slot;
  }
  return next;
}

export function findExactSlot(slots: readonly PublicSlot[], target: PublicSlot): PublicSlot | null {
  return (
    slots.find(
      (slot) => slot.startsAt === target.startsAt && slot.practitionerId === target.practitionerId,
    ) ?? null
  );
}

export interface SlotSearchRequest {
  slug: string;
  serviceId: string;
  practitionerId: string | null;
  lastDay: string;
  findNext: boolean;
  resuming: boolean;
  resultsHeight: number | null;
  onSettled: () => void;
}

@Injectable()
export class PublicBookingSlots {
  private readonly api = inject(OnlineBookingApi);
  private readonly destroy = inject(DestroyRef);
  private readonly cancel$ = new Subject<void>();
  private revision = 0;

  readonly date = signal('');
  // The 7-day strip only moves when the selected day leaves the current window,
  // so clicking a visible day does not reshuffle the other buttons.
  readonly windowStart = signal('');
  readonly showOtherDate = signal(false);
  readonly slots = signal<PublicSlot[]>([]);
  readonly loading = signal(false);
  readonly loadingResultsHeight = signal<number | null>(null);
  readonly readAt = signal<string | null>(null);
  readonly chosen = signal<PublicSlot | null>(null);
  readonly error = signal<string | null>(null);
  readonly searchNotice = signal<string | null>(null);
  readonly searchProgress = signal<string | null>(null);

  currentRevision(): number {
    return this.revision;
  }

  reset(): void {
    this.revision++;
    this.cancel$.next();
    this.date.set('');
    this.windowStart.set('');
    this.slots.set([]);
    this.loading.set(false);
    this.loadingResultsHeight.set(null);
    this.readAt.set(null);
    this.chosen.set(null);
    this.error.set(null);
    this.searchNotice.set(null);
    this.searchProgress.set(null);
  }

  async load(request: SlotSearchRequest): Promise<void> {
    const revision = this.beginSearch(request.resuming, request.resultsHeight);
    const days = this.daysToSearch(request.findNext, request.lastDay);
    let lastChecked = '';
    try {
      for (const [index, day] of days.entries()) {
        if (request.findNext) {
          this.searchProgress.set(
            `A procurar horários livres… Dia ${index + 1} de ${days.length}.`,
          );
        }
        const found = await this.fetchDaySlots(
          request.slug,
          request.serviceId,
          day,
          request.practitionerId,
        );
        if (this.isStale(revision)) return;
        lastChecked = day;
        if (found.length || !request.findNext) {
          this.applyFoundSlots(day, found, request.findNext);
          return;
        }
      }
      if (lastChecked) this.applyNoSlotsFound(lastChecked);
    } catch (error) {
      if (!this.isStale(revision)) this.error.set(errorMessage(error));
    } finally {
      if (!this.isStale(revision)) {
        this.searchProgress.set(null);
        this.loading.set(false);
        request.onSettled();
      }
    }
  }

  private beginSearch(resuming: boolean, resultsHeight: number | null): number {
    this.loadingResultsHeight.set(resultsHeight);
    const revision = ++this.revision;
    this.cancel$.next();
    if (!resuming) this.chosen.set(null);
    this.slots.set([]);
    this.readAt.set(null);
    this.error.set(null);
    this.searchNotice.set(null);
    this.searchProgress.set(null);
    this.loading.set(true);
    return revision;
  }

  private daysToSearch(findNext: boolean, lastDay: string): string[] {
    const start = findNext ? addDays(this.date(), 1) : this.date();
    const count = findNext ? 7 : 1;
    return Array.from({ length: count }, (_, i) => addDays(start, i)).filter(
      (day) => day <= lastDay,
    );
  }

  private fetchDaySlots(
    slug: string,
    serviceId: string,
    day: string,
    practitionerId: string | null,
  ): Promise<PublicSlot[]> {
    return firstValueFrom(
      this.api
        .slots(slug, serviceId, day, practitionerId)
        .pipe(takeUntil(this.cancel$), takeUntilDestroyed(this.destroy)),
    );
  }

  private applyFoundSlots(day: string, found: PublicSlot[], findNext: boolean): void {
    this.date.set(day);
    this.slots.set(found);
    this.readAt.set(new Date().toISOString());
    if (findNext) this.searchNotice.set(`Encontrámos horários em ${dateLabel(day)}.`);
  }

  private applyNoSlotsFound(lastChecked: string): void {
    this.date.set(lastChecked);
    this.readAt.set(new Date().toISOString());
    this.searchNotice.set(
      `Sem vagas nos dias pesquisados, até ${dateLabel(lastChecked)}. Pode continuar a procurar.`,
    );
  }

  private isStale(revision: number): boolean {
    return revision !== this.revision || this.destroy.destroyed;
  }
}
