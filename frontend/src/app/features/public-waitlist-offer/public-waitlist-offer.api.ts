import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { PUBLIC_ANONYMOUS } from '../../core/auth';

export type WaitlistOfferStatus = 'Pending' | 'Claimed' | 'Declined' | 'Expired' | 'Cancelled';

export interface PublicWaitlistOfferView {
  clinicName: string;
  serviceName: string;
  practitionerName: string;
  startsAt: string;
  endsAt: string;
  timeZone: string;
  status: WaitlistOfferStatus;
  expiresAt: string;
  slotAvailable: boolean;
  canClaim: boolean;
  canDecline: boolean;
  waitlistEntryRemoved: boolean;
}

export interface PublicWaitlistOfferActionResponse {
  offer: PublicWaitlistOfferView;
  alreadyApplied: boolean;
}

@Injectable({ providedIn: 'root' })
export class PublicWaitlistOfferApi {
  private readonly http = inject(HttpClient);

  private endpoint(token: string): string {
    return `/api/public/waitlist-offers/${encodeURIComponent(token)}`;
  }

  getSummary(token: string) {
    return this.http.get<PublicWaitlistOfferView>(this.endpoint(token), {
      context: new HttpContext().set(PUBLIC_ANONYMOUS, true),
    });
  }

  // Leave the interceptor enabled on writes so it obtains a fresh antiforgery token.
  claim(token: string, idempotencyKey: string) {
    return this.http.post<PublicWaitlistOfferActionResponse>(
      `${this.endpoint(token)}/claim`,
      {},
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }

  decline(token: string, removeFromWaitlist: boolean, idempotencyKey: string) {
    return this.http.post<PublicWaitlistOfferActionResponse>(
      `${this.endpoint(token)}/decline`,
      { removeFromWaitlist },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }
}
