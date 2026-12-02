import { inject } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Session } from './auth';

export interface PosDraft {
  confirmLeaving(): boolean | Promise<boolean>;
  confirmEstablishmentSwitch(change: () => Promise<void>): Promise<boolean>;
}

export const confirmPosDeparture: CanDeactivateFn<PosDraft> = (pos, _route, _current, next) => {
  if (
    !inject(Session).user() ||
    ['/entrar', '/bloqueado', '/assinar', '/estabelecimentos'].some((path) =>
      next.url.startsWith(path),
    )
  ) {
    return true;
  }
  return pos?.confirmLeaving() ?? true;
};
