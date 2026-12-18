import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../../shared/icon';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  PublicEquipmentAvailability,
  PublicHomeEquipment,
  PublicHomeService,
} from './online-booking-api';
import { PublicMedia, PublicMediaStatus } from './public-media';
import {
  formatEquipmentFreeLabel,
  safePublicBookingImageUrl,
  sanitizeTelHref,
} from './public-presentation';
import { countLabel } from '../../core/format';

/** Public equipment card (Material 3): full-bleed media, 7-day status badge, clickable card to booking. */
@Component({
  selector: 'gf-public-equipment-card',
  imports: [Icon, PublicMedia, RouterLink, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-w-0' },
  templateUrl: './public-equipment-card.html',
})
export class PublicEquipmentCard {
  protected readonly countLabel = countLabel;
  readonly equipment = input.required<PublicHomeEquipment>();
  readonly slug = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly bookingAvailable = input.required<boolean>();
  readonly services = input<readonly PublicHomeService[]>([]);
  readonly servicesHidden = input(false);
  readonly availability = input<PublicEquipmentAvailability | null>(null);
  readonly phone = input<string | null>(null);
  readonly toneIndex = input(0);
  /** Single-card layouts place media beside the content on large screens. */
  readonly horizontal = input(false);

  readonly servicesJump = output<MouseEvent>();

  protected readonly imageUrl = computed(() =>
    safePublicBookingImageUrl(this.equipment().imageUrl, window.location.origin),
  );

  protected readonly isUnavailable = computed(() =>
    Boolean(this.equipment().inMaintenance || this.availability()?.inMaintenance),
  );

  protected readonly primaryServiceId = computed(
    () => this.availability()?.serviceId ?? this.services()[0]?.id ?? null,
  );

  protected readonly canBookOnline = computed(
    () => this.bookingAvailable() && !this.isUnavailable() && Boolean(this.primaryServiceId()),
  );

  protected readonly isInStoreOnly = computed(
    () =>
      !this.isUnavailable() &&
      (!this.bookingAvailable() || (!this.primaryServiceId() && !this.servicesHidden())),
  );

  protected readonly telHref = computed(() => sanitizeTelHref(this.phone()));

  protected readonly statusBadge = computed<PublicMediaStatus | null>(() => {
    if (this.isUnavailable()) {
      return {
        label: 'Indisponível',
        pillClass: 'bg-warning-soft text-warning',
        dotClass: 'bg-warning',
      };
    }
    if (this.isInStoreOnly()) {
      return {
        label: 'Marcação na loja',
        pillClass: 'bg-subtle text-ink',
        dotClass: 'bg-muted',
      };
    }
    const item = this.availability();
    if (!item) return null;
    if (!item.nextFreeStartsAtUtc) {
      return {
        label: 'Sem vagas esta semana',
        pillClass: 'bg-subtle text-ink',
        dotClass: 'bg-muted',
      };
    }
    return {
      label: formatEquipmentFreeLabel(item.nextFreeStartsAtUtc, this.timeZone()),
      pillClass: 'bg-success-soft text-success',
      dotClass: 'bg-success',
    };
  });

  protected readonly showFooter = computed(
    () => this.canBookOnline() || (this.isInStoreOnly() && Boolean(this.phone()?.trim())),
  );
}
