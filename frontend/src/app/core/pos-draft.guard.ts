import { computed, inject, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { Observable, ReplaySubject, finalize } from 'rxjs';
import { Session } from './auth';

export interface PosDraft {
  confirmLeaving(): boolean | Promise<boolean>;
  confirmEstablishmentSwitch(change: () => Promise<void>): Promise<boolean>;
}

export const confirmPosDeparture: CanDeactivateFn<PosDraft> = (pos, _route, _current, next) => {
  return departureExempt(next.url) ? true : (pos?.confirmLeaving() ?? true);
};

function departureExempt(url: string): boolean {
  return (
    !inject(Session).user() ||
    ['/entrar', '/bloqueado', '/assinar', '/estabelecimentos'].some((path) => url.startsWith(path))
  );
}

interface DraftPage {
  hasUnsavedChanges(): boolean;
  requestLeaveConfirmation(): Observable<boolean>;
}

export const confirmDraftDeparture: CanDeactivateFn<DraftPage> = (page, route, current, next) =>
  departureExempt(next.url) ? true : confirmFormDeparture(page, route, current, next);

export const confirmFormDeparture: CanDeactivateFn<DraftPage> = (page, _route, current, next) => {
  if (current.url.split(/[?#]/, 1)[0] === next.url.split(/[?#]/, 1)[0]) return true;
  return page.hasUnsavedChanges() ? page.requestLeaveConfirmation() : true;
};

export class DraftDeparture {
  private readonly decision = signal<ReplaySubject<boolean> | null>(null);
  readonly pending = computed(() => this.decision() !== null);

  request(onTeardown?: () => void): Observable<boolean> {
    const decision = this.decision() ?? new ReplaySubject<boolean>(1);
    this.decision.set(decision);
    return decision.asObservable().pipe(
      finalize(() => {
        if (this.decision() === decision) this.decision.set(null);
        onTeardown?.();
      }),
    );
  }

  answer(leave: boolean): void {
    const decision = this.decision();
    this.decision.set(null);
    decision?.next(leave);
    decision?.complete();
  }
}
