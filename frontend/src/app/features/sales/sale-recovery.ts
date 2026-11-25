import { Injectable } from '@angular/core';
import { CreateSale, PAYMENT_METHOD_LABELS, PaymentMethod } from '../../core/models';

export interface SaleAttempt {
  key: string;
  body: CreateSale;
}

function nonempty(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function recoveryKey(value: unknown): string | null {
  return record(value) && nonempty(value['key']) && value['key'].length <= 64 ? value['key'] : null;
}

function snapshot(value: unknown): SaleAttempt {
  const key = recoveryKey(value);
  if (!key || !record(value)) throw new Error('Tentativa de venda inválida.');
  const body = value['body'];
  if (
    !record(body) ||
    typeof body['method'] !== 'string' ||
    !Object.hasOwn(PAYMENT_METHOD_LABELS, body['method']) ||
    (body['patientId'] !== null && !nonempty(body['patientId'])) ||
    !Array.isArray(body['items']) ||
    body['items'].length < 1 ||
    body['items'].length > 100
  )
    throw new Error('Tentativa de venda inválida.');

  const items = body['items'].map((item: unknown) => {
    if (
      !record(item) ||
      !nonempty(item['articleId']) ||
      typeof item['quantity'] !== 'number' ||
      !Number.isInteger(item['quantity']) ||
      item['quantity'] < 1 ||
      item['quantity'] > 999
    )
      throw new Error('Tentativa de venda inválida.');
    return { articleId: item['articleId'], quantity: item['quantity'] };
  });
  return {
    key,
    body: {
      method: body['method'] as PaymentMethod,
      patientId: body['patientId'],
      items,
    },
  };
}

@Injectable({ providedIn: 'root' })
export class SaleRecoveryStore {
  read(userId: string, clinicId: string): SaleAttempt | null {
    const stored = this.raw(userId, clinicId);
    const reference = this.reference(userId, clinicId);
    if (stored === undefined && !reference) return null;
    const attempt = snapshot(stored);
    if (reference && reference !== attempt.key) throw new Error('Referência de venda incoerente.');
    return attempt;
  }

  readKey(userId: string, clinicId: string): string | null {
    const reference = this.reference(userId, clinicId);
    let embedded: string | null;
    try {
      embedded = recoveryKey(this.raw(userId, clinicId));
    } catch (error) {
      if (!(error instanceof SyntaxError)) throw error;
      embedded = null;
    }
    if (reference && embedded && reference !== embedded) return null;
    return embedded ?? reference;
  }

  save(userId: string, clinicId: string, attempt: SaleAttempt): void {
    const key = this.storageKey(userId, clinicId);
    const value = snapshot(attempt);
    // Keep a separate reference to verify the sale if the body becomes unreadable.
    const referenceKey = this.referenceStorageKey(userId, clinicId);
    const previous = sessionStorage.getItem(referenceKey);
    sessionStorage.setItem(referenceKey, value.key);
    try {
      sessionStorage.setItem(key, JSON.stringify(value));
    } catch (error) {
      if (previous === null) sessionStorage.removeItem(referenceKey);
      else sessionStorage.setItem(referenceKey, previous);
      throw error;
    }
  }

  clear(userId: string, clinicId: string, key: string): void {
    if (this.read(userId, clinicId)?.key === key) this.remove(userId, clinicId);
  }

  /** A sale found by key can resolve a marker whose body cannot be read. */
  clearVerified(userId: string, clinicId: string, key: string): void {
    if (this.readKey(userId, clinicId) === key) this.remove(userId, clinicId);
  }

  private remove(userId: string, clinicId: string): void {
    sessionStorage.removeItem(this.storageKey(userId, clinicId));
    sessionStorage.removeItem(this.referenceStorageKey(userId, clinicId));
  }

  private raw(userId: string, clinicId: string): unknown {
    const stored = sessionStorage.getItem(this.storageKey(userId, clinicId));
    return stored === null ? undefined : JSON.parse(stored);
  }

  private reference(userId: string, clinicId: string): string | null {
    return recoveryKey({ key: sessionStorage.getItem(this.referenceStorageKey(userId, clinicId)) });
  }

  private referenceStorageKey(userId: string, clinicId: string): string {
    return this.storageKey(userId, clinicId) + ':reference';
  }

  private storageKey(userId: string, clinicId: string): string {
    if (!nonempty(userId) || !nonempty(clinicId))
      throw new Error('Contexto de recuperação de venda inválido.');
    return `gabineteflow.sale-recovery.v1:${encodeURIComponent(userId)}:${encodeURIComponent(clinicId)}`;
  }
}
