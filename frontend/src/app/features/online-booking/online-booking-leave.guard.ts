import { inject } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Observable } from 'rxjs';
import { Session } from '../../core/auth';

/**
 * Structural contract implemented by OnlineBookingSettingsPage. Kept free of the
 * component import so app.routes.ts does not pull the whole feature into the
 * initial bundle.
 */
export interface UnsavedChangesLeave {
  hasUnsavedChanges(): boolean;
  requestLeaveConfirmation(): Observable<boolean>;
}

/** Leaving /marcacao-online with unsaved edits asks for confirmation first. */
export const onlineBookingLeaveGuard: CanDeactivateFn<UnsavedChangesLeave> = (
  component,
  _route,
  _current,
  next,
) => {
  // Lock, logout and session loss must never wait on a prompt (same rule as the POS guard).
  if (
    !inject(Session).user() ||
    ['/entrar', '/bloqueado', '/assinar', '/estabelecimentos'].some((path) =>
      next.url.startsWith(path),
    )
  ) {
    return true;
  }
  return component.hasUnsavedChanges() ? component.requestLeaveConfirmation() : true;
};
