import { DestroyRef, inject, Injectable } from '@angular/core';
import { Router } from '@angular/router';
import { decodeBookingResume, type BookingResume } from './booking-resume';
import { PublicBookingPage } from './online-booking-api';

@Injectable()
export class PublicBookingResume {
  private readonly router = inject(Router);
  private readonly destroy = inject(DestroyRef);
  private pendingResume: BookingResume | null = null;
  private resumeConsumed = false;

  get pending(): BookingResume | null {
    return this.pendingResume;
  }

  capture(value: string | null | undefined): void {
    if (this.resumeConsumed) return;
    const decoded = decodeBookingResume(value);
    if (decoded) this.pendingResume = decoded;
  }

  reset(): void {
    this.pendingResume = null;
    this.resumeConsumed = false;
  }

  clearUrl(onTitleRestored: () => void): void {
    if (this.resumeConsumed) return;
    this.resumeConsumed = true;
    this.pendingResume = null;
    void this.router
      .navigate([], {
        queryParams: { retomar: null },
        queryParamsHandling: 'merge',
        replaceUrl: true,
      })
      .then(() => {
        // Router navigation restores the static title; re-apply the clinic title.
        if (!this.destroy.destroyed) onTitleRestored();
      })
      .catch(() => {
        /* A cancelled navigation keeps the current title. */
      });
  }

  noticeFor(
    resume: BookingResume,
    page: PublicBookingPage,
    firstDay: string,
    lastDay: string,
  ): string | null {
    if (!page.services.some((s) => s.id === resume.serviceId)) {
      return 'O pedido anterior já não está disponível. Escolha novamente o horário.';
    }
    if (resume.practitionerId && !page.practitioners.some((p) => p.id === resume.practitionerId)) {
      return 'O profissional do pedido anterior já não está disponível. Escolha novamente.';
    }
    if (resume.visitDate < firstDay || resume.visitDate > lastDay) {
      return 'O horário anterior já não está disponível. Escolha novamente.';
    }
    return null;
  }
}
