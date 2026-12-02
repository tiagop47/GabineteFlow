import { ChangeDetectionStrategy, Component, computed, input, linkedSignal } from '@angular/core';

export interface PublicMediaStatus {
  label: string;
  pillClass: string;
  dotClass: string;
}

@Component({
  selector: 'gf-public-media',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  templateUrl: './public-media.html',
})
export class PublicMedia {
  readonly imageUrl = input<string | null>();
  readonly imageKey = input<string>();
  readonly toneIndex = input(0);
  readonly statusBadge = input<PublicMediaStatus | null>(null);
  /** Side layout keeps the media pane at full height beside the card content on lg screens. */
  readonly side = input(false);

  protected readonly imageFailed = linkedSignal({
    source: () => [this.imageKey(), this.imageUrl()],
    computation: () => false,
  });

  protected readonly image = computed(() => (this.imageFailed() ? null : this.imageUrl()));

  protected readonly toneClass = computed(() => `public-tone-${Math.abs(this.toneIndex()) % 5}`);

  protected readonly illustrationVariant = computed(() => Math.abs(this.toneIndex()) % 4);
}
