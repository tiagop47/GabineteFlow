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

describe('Erros HTTP', () => {
  it('traduz a validação e mostra apenas uma referência com o formato esperado', () => {
    const traceId = '0HM0000000001:00000001';
    const message = errorMessage(
      new HttpErrorResponse({
        status: 400,
        error: {
          title: 'Could not convert to GabineteFlow.Request',
          detail: 'patient@example.invalid',
          errors: { phone: ['+351912345678'] },
          traceId,
        },
      }),
    );
    expect(message).toBe(
      'Verifique os dados do pedido e tente novamente. Referência ' + traceId + '.',
    );
  });

  it.each([
    ['XdUnavailable', 'O XD está temporariamente indisponível.'],
    ['XdNotConfigured', 'A ligação XD ainda não está configurada.'],
    ['PersistenceUnavailable', 'O sistema está momentaneamente ocupado.'],
  ])('apresenta a causa conhecida de um 503 (%s)', (code, message) => {
    expect(
      errorMessage(
        new HttpErrorResponse({
          status: 503,
          error: { code, title: 'raw detail', traceId: 'patient@example.invalid' },
        }),
      ),
    ).toContain(message);
  });

  it('ignora referências com dados arbitrários e códigos desconhecidos', () => {
    expect(
      errorMessage(
        new HttpErrorResponse({
          status: 404,
          error: {
            code: '__proto__',
            traceId: 'patient@example.invalid',
            title: 'Internal type name',
          },
        }),
      ),
    ).toBe('O registo pedido não está disponível.');
  });
});
