import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { QualityItem, QualityRetryTarget, QualityState, qualityStateLabel } from './page-quality';

const STATE_TONES: Record<QualityState, 'success' | 'info' | 'warning' | 'danger'> = {
  ok: 'success',
  attention: 'info',
  missing: 'warning',
  error: 'danger',
};

/** Read-only checklist of the public page content, computed from data already loaded by the page. */
@Component({
  selector: 'gf-online-booking-quality-card',
  imports: [RouterLink, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-quality-card.html',
})
export class OnlineBookingQualityCard {
  readonly items = input.required<readonly QualityItem[]>();
  readonly essentialDone = input.required<number>();
  readonly essentialTotal = input.required<number>();
  readonly ready = input.required<boolean>();
  readonly published = input(false);
  readonly previewHref = input<string | null>(null);

  readonly fixRequested = output<QualityItem>();
  readonly retryRequested = output<QualityRetryTarget>();

  protected readonly progressPercent = computed(() =>
    this.essentialTotal() === 0
      ? 0
      : Math.round((this.essentialDone() / this.essentialTotal()) * 100),
  );

  protected stateLabel(item: QualityItem): string {
    return item.applies ? qualityStateLabel(item.state) : 'Não se aplica';
  }

  protected stateTone(item: QualityItem): 'success' | 'info' | 'warning' | 'danger' | 'neutral' {
    return item.applies ? STATE_TONES[item.state] : 'neutral';
  }
}
