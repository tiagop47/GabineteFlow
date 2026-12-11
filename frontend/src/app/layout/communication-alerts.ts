import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  EMPTY,
  catchError,
  filter,
  fromEvent,
  interval,
  merge,
  of,
  startWith,
  switchMap,
} from 'rxjs';
import { Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { User } from '../core/models';

const REFRESH_MS = 5 * 60 * 1000;

/**
 * Persistent warnings about messages that may not reach patients. A failure to load them shows nothing:
 * this must never get in the way of the rest of the application.
 */
@Component({
  selector: 'gf-communication-alerts',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (warnings().length) {
      <div
        class="my-3 rounded-md border border-danger bg-danger-soft px-4 py-3.25 text-sm leading-normal text-danger"
        role="alert"
      >
        <strong>Comunicações a precisar de atenção</strong>
        <ul class="m-0 mt-1 pl-4">
          @for (warning of warnings(); track warning) {
            <li>{{ warning }}</li>
          }
        </ul>
        <a routerLink="/comunicacoes" [queryParams]="{ tab: 'logs' }">Ver comunicações</a>
      </div>
    }
  `,
})
export class CommunicationAlerts {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly context = computed(() => {
    const user = this.session.user();
    const establishment = this.session.establishmentId();
    return user &&
      (!establishment || establishment === user.clinicId) &&
      !this.session.reauthenticationRequired() &&
      this.session.can('Communications.Manage') &&
      this.session.hasModule('Communications')
      ? user
      : null;
  });
  private readonly health = signal<{ user: User; warnings: string[] } | null>(null);
  protected readonly warnings = computed(() => {
    const health = this.health();
    return health?.user === this.context() ? health.warnings : [];
  });

  constructor() {
    const visibility$ =
      typeof document !== 'undefined' ? fromEvent(document, 'visibilitychange') : EMPTY;
    effect((onCleanup) => {
      const user = this.context();
      this.health.set(null);
      if (!user) return;
      const refresh = untracked(() =>
        merge(interval(REFRESH_MS), visibility$)
          .pipe(
            filter(() => typeof document === 'undefined' || !document.hidden),
            startWith(null),
            switchMap(() => this.api.communicationsHealth().pipe(catchError(() => of(null)))),
          )
          .subscribe((health) => this.health.set({ user, warnings: health?.warnings ?? [] })),
      );
      onCleanup(() => refresh.unsubscribe());
    });
  }
}
