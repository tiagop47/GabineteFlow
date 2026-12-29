import {
  computed,
  DestroyRef,
  effect,
  inject,
  Signal,
  signal,
  untracked,
  WritableSignal,
} from '@angular/core';
import { FormControl } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { debounceTime, filter, map, Observable } from 'rxjs';
import { errorMessage } from './errors';
import { PagedResult } from './models';

interface PagedListState {
  context: Signal<unknown>;
  request: WritableSignal<{ query: string; page: number }>;
}

const emptyResult: PagedResult<never> = {
  items: [],
  page: 1,
  pageSize: 10,
  totalCount: 0,
  totalPages: 1,
};

export class PagedList<T> {
  readonly query: FormControl<string>;
  private readonly request;
  private readonly refresh = signal(0);
  private readonly result = signal<PagedResult<T>>(emptyResult);
  readonly items = computed(() => this.result().items);
  readonly page = computed(() => this.result().page);
  readonly totalCount = computed(() => this.result().totalCount);
  readonly totalPages = computed(() => this.result().totalPages);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly pageSize = 10;

  constructor(
    load: (query: string, page: number, pageSize: number) => Observable<PagedResult<T>>,
    state?: PagedListState,
  ) {
    this.request = state?.request ?? signal({ query: '', page: 1 });
    this.query = new FormControl(this.request().query, { nonNullable: true });
    this.query.valueChanges
      .pipe(
        map((query) => ({ query, context: state?.context() })),
        debounceTime(250),
        filter((edit) => edit.context === state?.context()),
        takeUntilDestroyed(inject(DestroyRef)),
      )
      .subscribe(({ query }) => {
        if (query !== this.request().query) this.request.set({ query, page: 1 });
      });
    let context = state?.context();
    effect((onCleanup) => {
      const { query, page } = this.request();
      const activeContext = state?.context();
      if (activeContext !== context) {
        context = activeContext;
        untracked(() => this.query.setValue(query));
        this.result.set(emptyResult);
      }
      this.refresh();
      this.loading.set(true);
      this.error.set('');
      let emitted = false;
      const subscription = load(query, page, this.pageSize).subscribe({
        next: (result) => {
          emitted = true;
          this.result.set(result);
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.loading.set(false);
        },
        complete: () => {
          if (!emitted) this.loading.set(false);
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
