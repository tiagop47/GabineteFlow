import { effect, inject, Injectable, signal, untracked } from '@angular/core';
import { Session } from './auth';

/**
 * Central clinic-scoped invalidation coordinator for live operational views
 * (Today, Agenda, Equipment Board, Online Requests) so mutations in one view
 * trigger refreshes across sibling views and never get dropped during background polls.
 */
@Injectable({ providedIn: 'root' })
export class OperationalSync {
  private readonly session = inject(Session);

  readonly appointmentsRevision = signal(0);
  readonly equipmentRevision = signal(0);
  readonly onlineRequestsRevision = signal(0);
  readonly sessionPacksRevision = signal(0);
  private lastContextKey: string | null = null;

  constructor() {
    effect(() => {
      const epoch =
        typeof this.session.contextEpoch === 'function' ? this.session.contextEpoch() : 0;
      const establishment =
        typeof this.session.establishmentId === 'function'
          ? (this.session.establishmentId() ?? '')
          : '';
      const key = `${epoch}:${establishment}`;
      untracked(() => {
        if (this.lastContextKey !== null && this.lastContextKey !== key) {
          this.reset();
        }
        this.lastContextKey = key;
      });
    });
  }

  reset(): void {
    this.appointmentsRevision.set(0);
    this.equipmentRevision.set(0);
    this.onlineRequestsRevision.set(0);
    this.sessionPacksRevision.set(0);
  }

  notifyAppointmentsChanged(): void {
    this.appointmentsRevision.update((v) => v + 1);
    this.equipmentRevision.update((v) => v + 1);
  }

  notifyEquipmentChanged(): void {
    this.equipmentRevision.update((v) => v + 1);
  }

  notifyOnlineRequestsChanged(): void {
    this.onlineRequestsRevision.update((v) => v + 1);
  }

  notifySessionPacksChanged(): void {
    this.sessionPacksRevision.update((v) => v + 1);
  }
}
