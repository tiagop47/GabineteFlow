import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, inject, Injectable, signal } from '@angular/core';
import { errorMessage } from '../../core/errors';
import { OnlineBookingReceipt, PublicSlot } from './online-booking-api';
import { BookingSubmissionRecoveryState } from './booking-submission-recovery';
import { BookingContactForm, buildBookingRequestBody } from './public-booking-contact';
import { clearBookingDraft, setUnresolvedBookingSubmission } from './public-booking-draft';
import {
  BookingSessionTransientError,
  BookingSubmissionUnknownError,
  PublicBookingSession,
} from './public-booking-session';

export interface BookingSubmissionRequest {
  slug: string;
  form: BookingContactForm;
  serviceId: string;
  slot: PublicSlot;
  step: number;
  loggingOut: boolean;
  effects: BookingSubmissionEffects;
}

/** UI effects that stay with the component: error focus, session resets and slot reloads. */
export interface BookingSubmissionEffects {
  showError(message: string): void;
  sessionExpired(): void;
  sessionChanged(): void;
  slotConflict(message: string): Promise<void>;
}

@Injectable()
export class PublicBookingSubmission {
  private readonly session = inject(PublicBookingSession);
  private readonly destroy = inject(DestroyRef);

  readonly sending = signal(false);
  readonly recovery = signal<BookingSubmissionRecoveryState | null>(null);
  readonly receipt = signal<OnlineBookingReceipt | null>(null);
  readonly error = signal<string | null>(null);

  async submit(request: BookingSubmissionRequest): Promise<void> {
    if (!this.canSubmit(request)) return;
    const { slug, form, serviceId, slot, effects } = request;
    const body = buildBookingRequestBody(form, serviceId, slot);
    const requestKey = this.session.prepareRequestKey(body);
    const verifiedEmail = this.session.contact()?.email ?? null;
    this.sending.set(true);
    this.error.set(null);
    this.session.authGateError.set(null);
    try {
      const receipt = await this.session.submitRequest(slug, body, requestKey, verifiedEmail);
      if (this.destroy.destroyed || !this.session.isCurrentRequest(requestKey)) return;
      this.applySuccess(slug, receipt, form);
    } catch (error) {
      if (this.destroy.destroyed || !this.session.isCurrentRequest(requestKey)) return;
      await this.handleError(slug, error, effects);
    } finally {
      if (!this.destroy.destroyed && this.session.isCurrentRequest(requestKey)) {
        this.sending.set(false);
      }
    }
  }

  private canSubmit(request: BookingSubmissionRequest): boolean {
    return (
      !request.form.invalid &&
      !this.sending() &&
      !request.loggingOut &&
      request.step === 3 &&
      (!this.recovery() || this.recovery() === 'retry') &&
      !this.receipt()
    );
  }

  private applySuccess(
    slug: string,
    receipt: OnlineBookingReceipt,
    form: BookingContactForm,
  ): void {
    setUnresolvedBookingSubmission(slug, false);
    this.recovery.set(null);
    this.receipt.set(receipt);
    form.markAsPristine();
    clearBookingDraft(slug);
  }

  private async handleError(
    slug: string,
    error: unknown,
    effects: BookingSubmissionEffects,
  ): Promise<void> {
    if (this.recovery() === 'retry') {
      this.handleVerificationError(error, effects);
      return;
    }
    if (error instanceof BookingSubmissionUnknownError) {
      this.recovery.set('retry');
      return;
    }
    setUnresolvedBookingSubmission(slug, false);
    if (error instanceof HttpErrorResponse && error.status === 401) {
      effects.sessionExpired();
      effects.showError(
        'A sessão terminou. Entre novamente para concluir o pedido sem perder o horário escolhido.',
      );
      return;
    }
    if (error instanceof HttpErrorResponse && error.status === 409) {
      await effects.slotConflict(errorMessage(error));
      return;
    }
    if (error instanceof BookingSessionTransientError) {
      effects.showError(
        'Não foi possível confirmar a sua sessão neste momento. O pedido não foi enviado; tente novamente.',
      );
      return;
    }
    effects.showError(errorMessage(error));
  }

  private handleVerificationError(error: unknown, effects: BookingSubmissionEffects): void {
    if (error instanceof HttpErrorResponse) {
      switch (error.status) {
        case 401:
          effects.sessionChanged();
          return;
        case 409:
          this.error.set(errorMessage(error));
          this.recovery.set('conflict');
          return;
        case 429:
          this.error.set('Aguarde antes de tentar novamente ou consulte os seus pedidos.');
          return;
      }
    }
    this.error.set('Ainda não foi possível verificar o pedido.');
  }
}
