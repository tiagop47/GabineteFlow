import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, of } from 'rxjs';
import { Auth, Session, staffSessionGate } from '../../core/auth';
import { OnlineBookingApi } from './online-booking-api';

/** Root route (/): anonymous visitors land on the public store chooser when the installation
 * publishes at least one store. Sessions, restricted states and every other staff route keep the
 * destinations picked by the shared staff gate, the single source of the staff auth flow. */
export const rootLanding: CanActivateFn = async (route, state) => {
  const session = inject(Session);
  const auth = inject(Auth);
  const router = inject(Router);
  const booking = inject(OnlineBookingApi);
  // This guard also guards every child of the shell: only the bare root may divert to the
  // public page, so mistyped URLs and internal routes keep their own login redirect.
  if (
    state.url.split('?')[0] === '/' &&
    !session.reauthenticationRequired() &&
    !(await auth.restore()) &&
    !session.signingModeActive() &&
    !session.selectionRequired()
  ) {
    const stores = await firstValueFrom(booking.stores().pipe(catchError(() => of(null))));
    if (stores && stores.stores.length > 0) {
      return router.createUrlTree(['/lojas']);
    }
  }
  return staffSessionGate(auth, router, session, state);
};
