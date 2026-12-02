import { CanDeactivateFn } from '@angular/router';
import { Observable } from 'rxjs';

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
export const onlineBookingLeaveGuard: CanDeactivateFn<UnsavedChangesLeave> = (component) =>
  component.hasUnsavedChanges() ? component.requestLeaveConfirmation() : true;
