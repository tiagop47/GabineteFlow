import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { Status, STATUS_LABELS } from '../core/models';
@Component({
  selector: 'gf-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '<span class="badge" [attr.data-status]="status()">{{ labels[status()] }}</span>',
})
export class StatusBadge {
  readonly status = input.required<Status>();
  protected readonly labels = STATUS_LABELS;
}
