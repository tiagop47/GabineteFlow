import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { UiButton } from './ui/primitives';
import { countLabel } from '../core/format';

@Component({
  selector: 'gf-pagination',
  imports: [UiButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav
      class="pagination flex items-center justify-end text-xs text-muted compact:justify-between"
      [attr.aria-label]="label()"
    >
      <span role="status"
        >{{ countLabel(totalCount(), 'registo', 'registos') }}
        @if (paged()) {
          · Página {{ page() }} de {{ pages() }}
        }
      </span>
      @if (paged()) {
        <button
          gfButton
          [disabled]="disabled() || page() <= 1"
          (click)="pageChange.emit(page() - 1)"
        >
          Anterior
        </button>
        <button
          gfButton
          [disabled]="disabled() || page() >= pages()"
          (click)="pageChange.emit(page() + 1)"
        >
          Seguinte
        </button>
      }
    </nav>
  `,
  styles:
    '.pagination{margin:12px 0 18px;flex-wrap:wrap;gap:8px}.pagination>span{margin-right:auto}@media (max-width:640px){.pagination>span{flex-basis:100%}.pagination>button{flex:1}}',
})
export class Pagination {
  protected readonly countLabel = countLabel;
  readonly page = input.required<number>();
  readonly totalCount = input.required<number>();
  readonly pageSize = input(10);
  readonly disabled = input(false);
  readonly label = input('Paginação');
  readonly pageChange = output<number>();
  protected readonly pages = computed(() =>
    Math.max(1, Math.ceil(this.totalCount() / this.pageSize())),
  );
  // A page past the end (records removed meanwhile) keeps the way back.
  protected readonly paged = computed(() => this.pages() > 1 || this.page() > 1);
}
