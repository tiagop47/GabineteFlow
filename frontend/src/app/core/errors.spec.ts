import { HttpErrorResponse } from '@angular/common/http';
import { errorMessage } from './errors';

describe('Motivos de restrição da subscrição', () => {
  it.each([
    ['SubscriptionExpired', 'prazo da subscrição'],
    ['SubscriptionSuspended', 'subscrição da organização foi suspensa'],
    ['SubscriptionCancelled', 'subscrição da organização foi cancelada'],
    ['SubscriptionNotStarted', 'ainda não começou'],
    ['SubscriptionMissing', 'não tem uma subscrição'],
  ])('apresenta o motivo concreto para %s', (reason, expected) => {
    const message = errorMessage(
      new HttpErrorResponse({ status: 403, error: { code: 'SubscriptionRestricted', reason } }),
    );
    expect(message).toContain(expected);
    expect(message).not.toContain('gabinete está suspenso');
  });
  it('resposta antiga sem motivo não presume suspensão', () => {
    const message = errorMessage(
      new HttpErrorResponse({ status: 403, error: { code: 'SubscriptionRestricted' } }),
    );
    expect(message).not.toContain('suspens');
    expect(message).toContain('subscrição');
  });
});
