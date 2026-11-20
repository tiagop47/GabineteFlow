import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { Session } from './core/auth';
import { Reauthentication } from './layout/reauthentication';
@Component({
  selector: 'gf-root',
  imports: [RouterOutlet, Reauthentication],
  template:
    '<router-outlet /> @if (session.reauthenticationRequired()) { <gf-reauthentication /> }',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  protected readonly session = inject(Session);
}
