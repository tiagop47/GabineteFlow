import { Injectable } from '@angular/core';
import {
  CASH_MOVEMENT_TYPE_LABELS,
  CashMovementType,
  CreateCashMovement,
  PAYMENT_METHOD_LABELS,
  PaymentMethod,
} from '../../core/models';

export interface CashMovementAttempt {
  key: string;
  body: CreateCashMovement;
}

function nonempty(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function snapshot(value: unknown): CashMovementAttempt {
  if (!record(value) || !nonempty(value['key']) || value['key'].length > 64) {
    throw new Error('Tentativa de movimento de caixa inválida.');
  }
  const body = value['body'];
  if (
    !record(body) ||
    typeof body['type'] !== 'string' ||
    !Object.hasOwn(CASH_MOVEMENT_TYPE_LABELS, body['type']) ||
    typeof body['method'] !== 'string' ||
    !Object.hasOwn(PAYMENT_METHOD_LABELS, body['method']) ||
    typeof body['amount'] !== 'number' ||
    !Number.isFinite(body['amount']) ||
    body['amount'] <= 0 ||
    !nonempty(body['description']) ||
    body['description'].length > 200
  ) {
    throw new Error('Tentativa de movimento de caixa inválida.');
  }
  return {
    key: value['key'],
    body: {
      type: body['type'] as CashMovementType,
      amount: body['amount'],
      method: body['method'] as PaymentMethod,
      description: body['description'],
    },
  };
}

/**
 * Persists an in-flight or uncertain manual cash movement in sessionStorage so a retry after a
 * lost response reuses the exact same Idempotency-Key and body instead of posting twice.
 */
@Injectable({ providedIn: 'root' })
export class CashMovementRecoveryStore {
  read(userId: string, clinicId: string): CashMovementAttempt | null {
    const stored = sessionStorage.getItem(this.storageKey(userId, clinicId));
    return stored === null ? null : snapshot(JSON.parse(stored));
  }

  save(userId: string, clinicId: string, attempt: CashMovementAttempt): void {
    const key = this.storageKey(userId, clinicId);
    sessionStorage.setItem(key, JSON.stringify(snapshot(attempt)));
  }

  clear(userId: string, clinicId: string, key: string): void {
    const attempt = this.read(userId, clinicId);
    if (attempt?.key === key) sessionStorage.removeItem(this.storageKey(userId, clinicId));
  }

  /** Explicit abandonment of an uncertain attempt; never called automatically. */
  discard(userId: string, clinicId: string): void {
    sessionStorage.removeItem(this.storageKey(userId, clinicId));
  }

  private storageKey(userId: string, clinicId: string): string {
    if (!nonempty(userId) || !nonempty(clinicId)) {
      throw new Error('Contexto de recuperação de movimento inválido.');
    }
    return `gabineteflow.cash-movement-recovery.v1:${encodeURIComponent(userId)}:${encodeURIComponent(clinicId)}`;
  }
}
