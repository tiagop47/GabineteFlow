import { Observable } from 'rxjs';

/**
 * Structural contract implemented by screens that warn before leaving with unsaved changes.
 * Kept in core so layout/shell and routes never depend on feature internals.
 */
export interface UnsavedChangesLeave {
  hasUnsavedChanges(): boolean;
  requestLeaveConfirmation(): Observable<boolean>;
}
