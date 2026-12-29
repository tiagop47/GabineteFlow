import { DestroyRef, inject } from '@angular/core';
import { Session } from './auth';

/** Handle for one in-flight operation started with `ClinicOperation.begin()`. */
export interface OperationTicket {
  /** True while the operation is still the latest one inside the same clinic context. */
  current(): boolean;
  /** True while the operation still owns the busy flag: latest sequence, not destroyed. */
  ownsBusy(): boolean;
}

/** Per-feature guard against stale async completions across context switches and superseded calls. */
export interface ClinicOperation {
  begin(): OperationTicket;
  invalidate(): void;
}

/**
 * Creates an independent operation tracker bound to the current injection context.
 * Must be called in an injection context (field initializer or constructor).
 */
export function injectClinicOperation(): ClinicOperation {
  const session = inject(Session);
  const destroyRef = inject(DestroyRef);
  let seq = 0;
  return {
    begin(): OperationTicket {
      const epoch = session.contextEpoch();
      const mySeq = ++seq;
      return {
        current: () =>
          !destroyRef.destroyed && session.contextEpoch() === epoch && mySeq === seq,
        ownsBusy: () => !destroyRef.destroyed && mySeq === seq,
      };
    },
    invalidate(): void {
      seq += 1;
    },
  };
}
