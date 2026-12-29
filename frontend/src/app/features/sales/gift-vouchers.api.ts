import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { PaymentMethod } from '../../core/models';

export type GiftVoucherStatus = 'Active' | 'Redeemed' | 'Expired' | 'Voided';
export type GiftVoucherEntryKind = 'Issue' | 'Redeem' | 'Void';

export interface GiftVoucherEntry {
  id: string;
  kind: GiftVoucherEntryKind;
  delta: number;
  balanceAfter: number;
  reference: string | null;
  actorId: string;
  occurredAtUtc: string;
}

export interface GiftVoucher {
  id: string;
  code: string;
  initialAmount: number;
  remainingAmount: number;
  paymentMethod: PaymentMethod;
  status: GiftVoucherStatus;
  recipientName: string | null;
  buyerName: string | null;
  notes: string | null;
  patientId: string | null;
  issuedAtUtc: string;
  expiresAtUtc: string | null;
  voidedAtUtc: string | null;
  voidReason: string | null;
  version: number;
  entries: GiftVoucherEntry[];
}

export interface IssueGiftVoucher {
  amount: number;
  paymentMethod: PaymentMethod;
  recipientName?: string | null;
  buyerName?: string | null;
  notes?: string | null;
  validityDays?: number | null;
  patientId?: string | null;
}

export interface RedeemGiftVoucher {
  amount: number;
  version: number;
  reference?: string | null;
}

export interface VoidGiftVoucher {
  reason: string;
  version: number;
}

@Injectable({ providedIn: 'root' })
export class GiftVouchersApi {
  private readonly http = inject(HttpClient);

  list(query = '', status = '') {
    return this.http.get<GiftVoucher[]>('/api/gift-vouchers', {
      params: { ...(query ? { query } : {}), ...(status ? { status } : {}) },
    });
  }

  byCode(code: string) {
    return this.http.get<GiftVoucher>(`/api/gift-vouchers/by-code/${encodeURIComponent(code)}`);
  }

  issue(body: IssueGiftVoucher, idempotencyKey: string) {
    return this.http.post<GiftVoucher>('/api/gift-vouchers', body, {
      headers: { 'Idempotency-Key': idempotencyKey },
    });
  }

  redeem(id: string, body: RedeemGiftVoucher, idempotencyKey: string) {
    return this.http.post<GiftVoucher>(
      `/api/gift-vouchers/${encodeURIComponent(id)}/redeem`,
      body,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }

  voidVoucher(id: string, body: VoidGiftVoucher) {
    return this.http.post<GiftVoucher>(
      `/api/gift-vouchers/${encodeURIComponent(id)}/void`,
      body,
    );
  }
}
