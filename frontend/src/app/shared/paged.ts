import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  Signal,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { Pagination } from './pagination';

const COMPACT_SCREEN = '(max-width: 1023px)';

export interface PagedListView<T> {
  readonly items: Signal<readonly T[]>;
  readonly page: Signal<number>;
  readonly total: Signal<number>;
  readonly pageSize: Signal<number>;
  readonly needed: Signal<boolean>;
  go(page: number): void;
}

export interface PagedOptions {
  /** Rows per page on a large screen and on a phone or tablet, where rows become tall cards. */
  wide?: number;
  compact?: number;
  /** When this value changes the list restarts on page 1: another day, search or filter. */
  resetWhen?: () => unknown;
}

/** Whether the screen uses the compact layout. Call from an injection context. */
export function compactScreen(): Signal<boolean> {
  const compact = signal(false);
  const screen = typeof window.matchMedia === 'function' ? window.matchMedia(COMPACT_SCREEN) : null;
  if (screen) {
    compact.set(screen.matches);
    const update = (change: MediaQueryListEvent) => compact.set(change.matches);
    screen.addEventListener('change', update);
    inject(DestroyRef).onDestroy(() => screen.removeEventListener('change', update));
  }
  return compact.asReadonly();
}

/**
 * Pages a list already in the browser, so a long list never becomes a long scroll. The page is clamped:
 * a refresh, a filter or a resize can never leave the screen on a page that no longer exists.
 * Call from an injection context, usually as a component field.
 */
export function paged<T>(source: () => readonly T[], options: PagedOptions = {}): PagedListView<T> {
  const compact = compactScreen();
  const requested = signal(1);
  const pageSize = computed(() => (compact() ? (options.compact ?? 5) : (options.wide ?? 10)));
  const total = computed(() => source().length);
  const page = computed(() => Math.min(requested(), Math.max(1, Math.ceil(total() / pageSize()))));
  const items = computed(() => source().slice((page() - 1) * pageSize(), page() * pageSize()));
  const resetWhen = options.resetWhen;
  if (resetWhen)
    effect(() => {
      resetWhen();
      requested.set(1);
    });
  return {
    items,
    page,
    total,
    pageSize,
    needed: computed(() => total() > pageSize()),
    go: (next) => requested.set(next),
  };
}

/** The page controls of a {@link paged} list; shows nothing while the list fits one page. */
@Component({
  selector: 'gf-list-pages',
  imports: [Pagination],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (list().needed()) {
      <gf-pagination
        [label]="label()"
        [page]="list().page()"
        [totalCount]="list().total()"
        [pageSize]="list().pageSize()"
        (pageChange)="list().go($event)"
      />
    }
  `,
})
export class ListPages {
  readonly list = input.required<PagedListView<unknown>>();
  readonly label = input('Paginação');
}
