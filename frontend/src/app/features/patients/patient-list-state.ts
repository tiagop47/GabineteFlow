import { computed, effect, inject, Injectable, linkedSignal, untracked } from '@angular/core';
import { Session } from '../../core/auth';

@Injectable({ providedIn: 'root' })
export class PatientListState {
  private readonly session = inject(Session);

  readonly context = computed(() => ({
    user: this.session.user(),
    establishmentId: this.session.establishmentId(),
  }));

  readonly request = linkedSignal({
    source: this.context,
    computation: () => ({ query: '', page: 1 }),
  });

  constructor() {
    effect(() => {
      this.context();
      // Reset the cached search even while the list is unmounted.
      untracked(this.request);
    });
  }
}
