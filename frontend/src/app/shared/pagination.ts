import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

@Component({
  selector: 'gf-pagination',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="pagination" [attr.aria-label]="label()">
      <span role="status">{{ totalCount() }} registos · Página {{ page() }} de {{ pages() }}</span>
      <button
        type="button"
        class="secondary"
        [disabled]="disabled() || page() <= 1"
        (click)="pageChange.emit(page() - 1)"
      >
        Anterior
      </button>
      <button
        type="button"
        class="secondary"
        [disabled]="disabled() || page() >= pages()"
        (click)="pageChange.emit(page() + 1)"
      >
        Seguinte
      </button>
    </nav>
  `,
  styles:
    '.pagination{margin:12px 0 18px;flex-wrap:wrap;gap:8px}.pagination>span{margin-right:auto}@media (max-width:640px){.pagination>span{flex-basis:100%}.pagination>button{flex:1}}',
})
export class Pagination {
  readonly page = input.required<number>();
  readonly totalCount = input.required<number>();
  readonly pageSize = input(10);
  readonly disabled = input(false);
  readonly label = input('Paginação');
  readonly pageChange = output<number>();
  protected readonly pages = computed(() =>
    Math.max(1, Math.ceil(this.totalCount() / this.pageSize())),
  );
}
