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

function snapshot(value: unknown): SaleAttempt {
  if (!record(value) || !nonempty(value['key']) || value['key'].length > 64)
    throw new Error('Tentativa de venda inválida.');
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
    key: value['key'],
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
    const stored = sessionStorage.getItem(this.storageKey(userId, clinicId));
    return stored === null ? null : snapshot(JSON.parse(stored));
  }

  save(userId: string, clinicId: string, attempt: SaleAttempt): void {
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
    if (!nonempty(userId) || !nonempty(clinicId))
      throw new Error('Contexto de recuperação de venda inválido.');
    return `gabineteflow.sale-recovery.v1:${encodeURIComponent(userId)}:${encodeURIComponent(clinicId)}`;
  }
}
