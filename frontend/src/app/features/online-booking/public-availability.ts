import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { dateLabel, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PublicPractitioner, PublicSlot } from './online-booking-api';

/** One aggregate availability response feeds every card; viewing a card never reserves a slot. */
@Component({
  selector: 'gf-public-availability',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      class="flex flex-col gap-3"
      aria-labelledby="availability-title"
      [attr.aria-busy]="loading()"
    >
      <div>
        <h3 id="availability-title" class="m-0 text-lg font-semibold">Disponibilidade da equipa</h3>
        <p class="m-0 text-sm text-muted">{{ dayLabel() }} · {{ timeZone() }}</p>
      </div>
      <div class="grid gap-4 sm:grid-cols-2">
        @for (card of cards(); track card.person.id) {
          <article gfCard class="flex min-w-0 flex-col overflow-hidden">
            @if (card.image; as image) {
              <img
                [src]="image"
                alt=""
                width="480"
                height="320"
                loading="lazy"
                decoding="async"
                referrerpolicy="no-referrer"
                class="aspect-video w-full object-cover"
                (error)="imageFailed(image)"
              />
            } @else {
              <div
                class="flex aspect-video items-center justify-center bg-brand-50 p-4"
                aria-hidden="true"
              >
                <span
                  class="grid size-16 place-items-center rounded-full bg-brand-100 text-xl font-semibold text-brand-800"
                  >{{ initials(card.person.name) }}</span
                >
              </div>
            }
            <div class="flex flex-1 flex-col gap-3 p-4">
              <h4 class="m-0 text-base font-semibold wrap-anywhere">{{ card.person.name }}</h4>
              @if (loading()) {
                <p class="m-0 text-sm text-muted">A procurar vagas…</p>
              } @else if (failed()) {
                <p class="m-0 text-sm text-muted">Disponibilidade por verificar</p>
              } @else if (card.slot; as slot) {
                <div>
                  <p class="m-0 text-sm text-muted">Próxima vaga neste dia</p>
                  <p class="m-0 text-xl font-semibold text-brand-700">
                    {{ time(slot.startsAt) }}–{{ time(slot.endsAt) }}
                  </p>
                </div>
                <button
                  gfButton
                  class="mt-auto w-full"
                  [attr.aria-label]="
                    'Pedir este horário com ' +
                    card.person.name +
                    ', ' +
                    dayLabel() +
                    ', às ' +
                    time(slot.startsAt)
                  "
                  (click)="selected.emit(slot)"
                >
                  Pedir este horário
                </button>
              } @else {
                <p class="m-0 text-sm text-muted">Sem vagas neste dia</p>
              }
            </div>
          </article>
        }
      </div>
    </section>
  `,
})
export class PublicAvailability {
  readonly people = input.required<PublicPractitioner[]>();
  readonly slots = input.required<PublicSlot[]>();
  readonly day = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly loading = input(false);
  readonly failed = input(false);
  readonly selected = output<PublicSlot>();
  private readonly failedImages = signal<ReadonlySet<string>>(new Set());
  protected readonly dayLabel = computed(() => dateLabel(this.day()));
  protected readonly cards = computed(() => {
    const first = new Map<string, PublicSlot>();
    if (!this.loading() && !this.failed()) {
      for (const slot of this.slots()) {
        const previous = first.get(slot.practitionerId);
        if (!previous || Date.parse(slot.startsAt) < Date.parse(previous.startsAt))
          first.set(slot.practitionerId, slot);
      }
    }
    return this.people().map((person) => ({
      person,
      image: this.publicImage(person.imageUrl),
      slot: first.get(person.id),
    }));
  });
  protected time(instant: string): string {
    return timeLabel(instant, this.timeZone());
  }
  protected initials(name: string): string {
    return name
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((part) => Array.from(part)[0] ?? '')
      .join('')
      .toLocaleUpperCase('pt-PT');
  }
  protected imageFailed(url: string): void {
    this.failedImages.update((failed) => new Set([...failed, url]));
  }
  private publicImage(value: string | null | undefined): string | null {
    if (!value) return null;
    try {
      const url = new URL(value, window.location.origin);
      if (
        url.origin !== window.location.origin ||
        !url.pathname.startsWith('/api/public/booking/') ||
        url.username ||
        url.password ||
        this.failedImages().has(url.href)
      )
        return null;
      return url.href;
    } catch {
      return null;
    }
  }
}
