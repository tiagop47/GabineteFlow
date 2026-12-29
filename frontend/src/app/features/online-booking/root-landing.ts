import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, of } from 'rxjs';
import { Auth, internalReturn, Session, staffSessionGate } from '../../core/auth';
import { readScreenLockReturn } from '../../core/screen-lock-storage';
import { OnlineBookingApi } from './online-booking-api';

export const rootLanding: CanActivateFn = async (route) => {
  const session = inject(Session);
  const auth = inject(Auth);
  const router = inject(Router);
  if (readScreenLockReturn()) return router.createUrlTree(['/bloqueado']);
  const booking = inject(OnlineBookingApi);
  // A returnUrl means a staff deep link (?returnUrl=/agenda): keep the destination through the
  // staff gate so it can attach that destination to the login redirect.
  const returnUrl = route.queryParamMap.get('returnUrl');
  if (returnUrl !== null) {
    const access = await staffSessionGate(auth, router, session, {
      url: internalReturn(returnUrl, '/'),
    });
    if (access !== true) return access;
  } else if (
    !session.reauthenticationRequired() &&
    !(await auth.restore()) &&
    !session.signingModeActive() &&
    !session.selectionRequired()
  ) {
    const stores = await firstValueFrom(booking.stores().pipe(catchError(() => of(null))));
    if (readScreenLockReturn()) return router.createUrlTree(['/bloqueado']);
    if (stores && stores.stores.length > 0) {
      return router.createUrlTree(['/lojas']);
    }
  }
  return router.createUrlTree(['/hoje']);
};
