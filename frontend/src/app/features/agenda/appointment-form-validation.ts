import { afterNextRender, Injector } from '@angular/core';
import { FormControl } from '@angular/forms';
import { toInstant } from '../../core/clinic-time';
import { errorMessage } from '../../core/errors';

export function resolveAppointmentStart(
  start: FormControl<string>,
  timeZone: string,
): string | null {
  try {
    return toInstant(start.value, timeZone);
  } catch (error) {
    if (!(error instanceof RangeError)) throw error;
    start.setErrors({ localTime: errorMessage(error) });
    return null;
  }
}

export function focusFirstInvalidField(
  form: HTMLFormElement | undefined,
  injector: Injector,
): void {
  afterNextRender(
    () => form?.querySelector<HTMLElement>('[aria-invalid="true"]:not(:disabled)')?.focus(),
    { injector },
  );
}
