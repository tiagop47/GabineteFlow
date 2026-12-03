import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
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
        <a routerLink="/comunicacoes">Ver comunicações</a>
      </div>
    }
  `,
})
export class CommunicationAlerts implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(Session);
  private readonly destroyed = inject(DestroyRef);
  protected readonly warnings = signal<string[]>([]);

  ngOnInit(): void {
    if (!this.session.can('Communications.Manage') || !this.session.hasModule('Communications'))
      return;
    const visibility$ =
      typeof document !== 'undefined'
        ? fromEvent(document, 'visibilitychange').pipe(filter(() => !document.hidden))
        : EMPTY;
    merge(interval(REFRESH_MS), visibility$)
      .pipe(
        startWith(-1),
        switchMap((tick) => {
          if (
            typeof tick === 'number' &&
            tick >= 0 &&
            typeof document !== 'undefined' &&
            document.hidden
          )
            return EMPTY;
          return this.api.communicationsHealth().pipe(catchError(() => of(null)));
        }),
        takeUntilDestroyed(this.destroyed),
      )
      .subscribe((health) => this.warnings.set(health?.warnings ?? []));
  }
}
