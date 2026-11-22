import { computed, DestroyRef, effect, inject, signal } from '@angular/core';
import { FormControl } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { debounceTime, distinctUntilChanged, Observable } from 'rxjs';
import { errorMessage } from './errors';
import { PagedResult } from './models';

export class PagedList<T> {
  readonly query = new FormControl('', { nonNullable: true });
  private readonly request = signal({ query: '', page: 1 });
  private readonly refresh = signal(0);
  private readonly result = signal<PagedResult<T>>({
    items: [],
    page: 1,
    pageSize: 10,
    totalCount: 0,
    totalPages: 1,
  });
  readonly items = computed(() => this.result().items);
  readonly page = computed(() => this.result().page);
  readonly totalCount = computed(() => this.result().totalCount);
  readonly totalPages = computed(() => this.result().totalPages);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly pageSize = 10;

  constructor(load: (query: string, page: number, pageSize: number) => Observable<PagedResult<T>>) {
    this.query.valueChanges
      .pipe(debounceTime(250), distinctUntilChanged(), takeUntilDestroyed(inject(DestroyRef)))
      .subscribe((query) => this.request.set({ query, page: 1 }));
    effect((onCleanup) => {
      const request = this.request();
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      const subscription = load(request.query, request.page, this.pageSize).subscribe({
        next: (result) => {
          this.result.set(result);
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.loading.set(false);
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });
  }

  move(page: number): void {
    if (this.loading() || page < 1 || page > this.result().totalPages) return;
    this.request.update((value) => ({ ...value, page }));
  }

  reload(resetPage = false): void {
    if (resetPage) this.request.update((value) => ({ ...value, page: 1 }));
    this.refresh.update((value) => value + 1);
  }
}
