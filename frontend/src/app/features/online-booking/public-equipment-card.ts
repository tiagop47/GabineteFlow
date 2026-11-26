import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  PublicEquipmentAvailability,
  PublicHomeEquipment,
  PublicHomeService,
} from './online-booking-api';

import { PublicMedia, PublicMediaStatus } from './public-media';
import { safePublicBookingImageUrl } from './public-presentation';

interface EquipmentEstimateView {
  kind: 'available' | 'full' | 'maintenance';
  label: string;
  time: string | null;
  serviceId: string | null;
}

/** Public equipment card (Material 3): full-bleed media, status overlay, neutral illustration fallback. */
@Component({
  selector: 'gf-public-equipment-card',
  imports: [PublicMedia, RouterLink, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex min-w-0' },
  templateUrl: './public-equipment-card.html',
})
export class PublicEquipmentCard {
  readonly equipment = input.required<PublicHomeEquipment>();
  readonly slug = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly bookingAvailable = input.required<boolean>();
  readonly services = input<readonly PublicHomeService[]>([]);
  readonly availability = input<PublicEquipmentAvailability | null>(null);
  readonly toneIndex = input(0);

  readonly servicesJump = output<MouseEvent>();

  protected readonly imageUrl = computed(() =>
    safePublicBookingImageUrl(this.equipment().imageUrl, window.location.origin),
  );

  protected readonly isUnavailable = computed(() =>
    Boolean(this.equipment().inMaintenance || this.availability()?.inMaintenance),
  );

  protected readonly estimate = computed<EquipmentEstimateView | null>(() => {
    const item = this.availability();
    if (!item) return null;
    if (item.inMaintenance) {
      return this.equipment().inMaintenance
        ? null
        : { kind: 'maintenance', label: 'Em manutenção', time: null, serviceId: null };
    }
    if (!item.nextFreeStartsAtUtc) {
      return { kind: 'full', label: 'Sem vagas hoje', time: null, serviceId: null };
    }
    const time = timeLabel(item.nextFreeStartsAtUtc, this.timeZone());
    return {
      kind: 'available',
      label: `Próxima vaga estimada: ${time}`,
      time,
      serviceId: item.serviceId,
    };
  });

  protected readonly statusBadge = computed<PublicMediaStatus | null>(() => {
    if (this.equipment().inMaintenance) {
      return {
        label: 'Temporariamente indisponível',
        pillClass: 'bg-warning-soft text-warning',
        dotClass: 'bg-warning',
      };
    }
    const est = this.estimate();
    if (!est) return null;
    if (est.kind === 'maintenance') {
      return {
        label: 'Em manutenção',
        pillClass: 'bg-warning-soft text-warning',
        dotClass: 'bg-warning',
      };
    }
    if (est.kind === 'full') {
      return {
        label: 'Sem vagas hoje',
        pillClass: 'bg-subtle text-ink',
        dotClass: 'bg-muted',
      };
    }
    return {
      label: `Livre às ${est.time}`,
      pillClass: 'bg-success-soft text-success',
      dotClass: 'bg-success',
    };
  });

  protected readonly hasInteractiveAction = computed(() => {
    return (
      this.bookingAvailable() &&
      !this.isUnavailable() &&
      (Boolean(this.estimate()?.serviceId) || this.services().length > 0)
    );
  });

  protected readonly showFooter = computed(() => Boolean(this.estimate()));
}
