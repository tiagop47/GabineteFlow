import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { dateLabel, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PublicPractitioner, PublicSlot } from './online-booking-api';
import { capitalizeLabel, PublicAvatar } from './public-chrome';

/** One aggregate availability response feeds every card; viewing a card never reserves a slot. */
@Component({
  selector: 'gf-public-availability',
  imports: [PublicAvatar, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      class="flex flex-col gap-3"
      [attr.aria-labelledby]="titleId()"
      [attr.aria-busy]="loading()"
    >
      <h3 [id]="titleId()" class="m-0 text-lg font-semibold">
        {{ title() }}
      </h3>
      @if (showNextSlots()) {
        <p class="m-0 text-sm text-muted">{{ dayLabel() }}</p>
      }
      <div class="grid gap-4" [class.sm:grid-cols-2]="cards().length > 1">
        @for (card of cards(); track card.person.id) {
          <article gfCard class="flex min-w-0 flex-col gap-4 p-4">
            <div class="flex items-center gap-4">
              <gf-public-avatar [name]="card.person.name" [imageUrl]="card.person.imageUrl" />
              <h4 class="m-0 min-w-0 text-base font-semibold wrap-anywhere">
                {{ card.person.name }}
              </h4>
            </div>
            @if (showNextSlots()) {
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
            }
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
  readonly showNextSlots = input(true);
  readonly loading = input(false);
  readonly failed = input(false);
  readonly groupBy = input<'practitioner' | 'equipment'>('practitioner');
  readonly selected = output<PublicSlot>();
  protected readonly titleId = computed(() =>
    this.groupBy() === 'equipment' ? 'equipment-availability-title' : 'availability-title',
  );
  protected readonly title = computed(() => {
    if (this.groupBy() === 'equipment') return 'Disponibilidade das máquinas';
    return this.showNextSlots() ? 'Disponibilidade da equipa' : 'Profissional selecionado';
  });
  protected readonly dayLabel = computed(() => capitalizeLabel(dateLabel(this.day())));
  protected readonly cards = computed(() => {
    const first = new Map<string, PublicSlot>();
    if (this.showNextSlots() && !this.loading() && !this.failed()) {
      for (const slot of this.slots()) {
        const key =
          this.groupBy() === 'equipment'
            ? (slot.equipmentId ?? slot.practitionerId)
            : slot.practitionerId;
        const previous = first.get(key);
        if (!previous || Date.parse(slot.startsAt) < Date.parse(previous.startsAt))
          first.set(key, slot);
      }
    }
    return this.people().map((person) => ({
      person,
      slot: first.get(person.id),
    }));
  });
  protected time(instant: string): string {
    return timeLabel(instant, this.timeZone());
  }
}
