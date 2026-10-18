import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Status, STATUS_LABELS } from '../core/models';
import { UiBadge } from './ui/primitives';
@Component({
  selector: 'gf-status',
  imports: [UiBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template:
    '<gf-badge [tone]="tone()" [attr.data-status]="status()">{{ labels[status()] }}</gf-badge>',
})
export class StatusBadge {
  readonly status = input.required<Status>();
  protected readonly labels = STATUS_LABELS;
  protected readonly tone = computed(
    () =>
      (
        ({
          Scheduled: 'warning',
          Confirmed: 'info',
          Completed: 'success',
          Cancelled: 'neutral',
          NoShow: 'danger',
        }) as const
      )[this.status()],
  );
}
