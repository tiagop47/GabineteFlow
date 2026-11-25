import { afterNextRender, Injector } from '@angular/core';

export function focusFirstInvalidAfterRender(host: HTMLElement, injector: Injector): void {
  afterNextRender(
    {
      write: () => {
        host
          .querySelector<HTMLElement>('dialog[open] [formcontrolname][aria-invalid="true"]:enabled')
          ?.focus();
      },
    },
    { injector },
  );
}
