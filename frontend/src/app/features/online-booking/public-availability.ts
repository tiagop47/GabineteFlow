import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { dateLabel, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { PublicPractitioner, PublicSlot } from './online-booking-api';
import { capitalizeLabel, PublicAvatar } from './public-chrome';
import { PublicMedia, PublicMediaStatus } from './public-media';
import { safePublicBookingImageUrl } from './public-presentation';

/** One aggregate availability response feeds every card; viewing a card never reserves a slot. */
@Component({
  selector: 'gf-public-availability',
  imports: [PublicAvatar, PublicMedia, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      class="flex flex-col gap-4"
      [attr.aria-labelledby]="titleId()"
      [attr.aria-busy]="loading()"
    >
      <h3 [id]="titleId()" class="m-0 text-xl font-semibold tracking-tight">
        {{ title() }}
      </h3>
      @if (showNextSlots()) {
        <p class="m-0 text-sm text-muted">{{ dayLabel() }}</p>
      }
      <div class="grid gap-4" [class.sm:grid-cols-2]="cards().length > 1">
        @for (card of cards(); track card.person.id) {
          @let equipment = groupBy() === 'equipment';
          @let status =
            loading()
              ? 'A procurar vagas…'
              : failed()
                ? 'Disponibilidade por verificar'
                : 'Sem vagas neste dia';
          <article
            gfCard
            class="duration-micro flex min-w-0 flex-col overflow-hidden transition-shadow hover:shadow-card-hover"
            [class.rounded-2xl!]="equipment"
            [class.shadow-card]="equipment"
            [class.rounded-xl!]="!equipment"
          >
            @if (equipment) {
              <gf-public-media
                [imageUrl]="card.imageUrl"
                [toneIndex]="$index"
                [statusBadge]="showNextSlots() ? equipmentStatus(!!card.slot, status) : null"
              />
            }
            <div
              class="flex grow flex-col"
              [class]="equipment ? 'gap-5 p-5 sm:p-6' : 'gap-4 p-4 sm:p-5'"
            >
              <div class="flex items-center gap-3">
                @if (!equipment) {
                  <gf-public-avatar
                    [name]="card.person.name"
                    [imageUrl]="card.person.imageUrl"
                    size="sm"
                  />
                }
                <h4
                  class="m-0 min-w-0 font-semibold wrap-anywhere"
                  [class]="equipment ? 'text-xl leading-snug tracking-tight' : 'text-base'"
                >
                  {{ card.person.name }}
                </h4>
              </div>
              @if (showNextSlots()) {
                @if (card.slot; as slot) {
                  @let practitionerName =
                    slot.practitionerName || (equipment ? '' : card.person.name);
                  <div
                    [class.border-t]="equipment"
                    [class.border-line/60]="equipment"
                    [class.pt-4]="equipment"
                  >
                    <p class="m-0 text-sm text-muted">Próxima vaga neste dia</p>
                    <p class="m-0 text-xl font-semibold text-brand-700 tabular-nums">
                      {{ time(slot.startsAt) }}–{{ time(slot.endsAt) }}
                    </p>
                    @if (equipment && slot.practitionerName) {
                      <p class="m-0 text-sm wrap-anywhere text-muted">
                        {{ slot.practitionerName }}
                      </p>
                    }
                  </div>
                  <button
                    gfButton
                    class="mt-auto min-h-11 w-full rounded-full!"
                    [attr.aria-label]="
                      (practitionerName
                        ? 'Pedir este horário com ' + practitionerName
                        : 'Pedir este horário') +
                      (equipment ? ' · ' + card.person.name : '') +
                      ', ' +
                      dayLabel() +
                      ', às ' +
                      time(slot.startsAt)
                    "
                    (click)="selected.emit(slot)"
                  >
                    Pedir este horário
                  </button>
                } @else if (!equipment) {
                  <p class="m-0 text-sm text-muted">{{ status }}</p>
                }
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
  readonly showNextSlots = input(true);
  readonly loading = input(false);
  readonly failed = input(false);
  readonly groupBy = input<'practitioner' | 'equipment'>('practitioner');
  readonly selected = output<PublicSlot>();
  protected readonly titleId = computed(() =>
    this.groupBy() === 'equipment' ? 'equipment-availability-title' : 'availability-title',
  );
  protected readonly title = computed(() => {
    if (this.groupBy() === 'equipment') return 'Disponibilidade dos equipamentos';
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
      imageUrl: safePublicBookingImageUrl(person.imageUrl, window.location.origin),
      slot: first.get(person.id),
    }));
  });
  protected equipmentStatus(available: boolean, status: string): PublicMediaStatus {
    return available
      ? { label: 'Com vagas', pillClass: 'bg-success-soft text-success', dotClass: 'bg-success' }
      : { label: status, pillClass: 'bg-subtle text-ink', dotClass: 'bg-muted' };
  }

  protected time(instant: string): string {
    return timeLabel(instant, this.timeZone());
  }
}
