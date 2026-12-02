import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { errorDetails, errorMessage, errorReference } from './errors';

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

  it('apresenta mensagem clara quando o dispositivo está em modo assinatura (423)', () => {
    expect(
      errorMessage(
        new HttpErrorResponse({
          status: 423,
          error: { code: 'SigningModeActive' },
        }),
      ),
    ).toContain('modo assinatura');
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

  it('apresenta mensagens de regra de negócio (DomainRule) em PT-PT para 4xx', () => {
    const traceId = '0HM0000000001:00000002';
    const message = errorMessage(
      new HttpErrorResponse({
        status: 409,
        error: {
          code: 'DomainRule',
          title: 'O cliente tem marcações futuras. Cancele-as antes de anonimizar.',
          traceId,
        },
      }),
    );
    expect(message).toBe(
      'O cliente tem marcações futuras. Cancele-as antes de anonimizar. Referência ' +
        traceId +
        '.',
    );
  });

  it('ignora DomainRule em respostas 5xx', () => {
    expect(
      errorMessage(
        new HttpErrorResponse({
          status: 500,
          error: { code: 'DomainRule', title: 'Raw infrastructure text' },
        }),
      ),
    ).toBe('O serviço está temporariamente indisponível. Tente novamente.');
  });

  it('traduz StaffProfileRequired, política completa de InvalidPasswordChange e 428', () => {
    expect(
      errorMessage(new HttpErrorResponse({ status: 403, error: { code: 'StaffProfileRequired' } })),
    ).toBe('A conta não está associada a um profissional ativo neste gabinete.');
    expect(
      errorMessage(
        new HttpErrorResponse({ status: 400, error: { code: 'InvalidPasswordChange' } }),
      ),
    ).toContain('mínimo 15 caracteres, com uma maiúscula e 3 números');
    expect(errorMessage(new HttpErrorResponse({ status: 428, error: {} }))).toBe(
      'Atualize os dados antes de confirmar esta operação.',
    );
  });

  it('traduz timeout HTTP 408 e código RequestTimeout em PT-PT', () => {
    expect(
      errorMessage(new HttpErrorResponse({ status: 408, error: { code: 'RequestTimeout' } })),
    ).toBe('O pedido demorou demasiado tempo a responder. Verifique a ligação e tente novamente.');
    expect(errorMessage(new HttpErrorResponse({ status: 408, error: {} }))).toBe(
      'O pedido demorou demasiado tempo a responder. Verifique a ligação e tente novamente.',
    );
  });

  it('permite omitir a referência inline por opt-in e extraí-la via errorReference e errorDetails', () => {
    const correlationId = '0HM0000000001:00000009';
    const traceId = '0HM0000000001:00000001';
    const fromHeader = new HttpErrorResponse({
      status: 500,
      headers: new HttpHeaders({ 'X-Correlation-Id': correlationId }),
      error: { traceId },
    });
    expect(errorMessage(fromHeader)).toBe(
      'O serviço está temporariamente indisponível. Tente novamente. Referência ' +
        correlationId +
        '.',
    );
    expect(errorMessage(fromHeader, { reference: false })).toBe(
      'O serviço está temporariamente indisponível. Tente novamente.',
    );
    expect(errorReference(fromHeader)).toBe(correlationId);
    expect(errorDetails(fromHeader)).toEqual({
      message: 'O serviço está temporariamente indisponível. Tente novamente.',
      reference: correlationId,
    });

    const fromTrace = new HttpErrorResponse({
      status: 400,
      error: { traceId },
    });
    expect(errorMessage(fromTrace)).toBe(
      'Verifique os dados do pedido e tente novamente. Referência ' + traceId + '.',
    );
    expect(errorMessage(fromTrace, { reference: false })).toBe(
      'Verifique os dados do pedido e tente novamente.',
    );
    expect(errorReference(fromTrace)).toBe(traceId);

    const invalidRef = new HttpErrorResponse({
      status: 500,
      error: { traceId: 'patient@example.invalid' },
    });
    expect(errorMessage(invalidRef)).toBe(
      'O serviço está temporariamente indisponível. Tente novamente.',
    );
    expect(errorReference(invalidRef)).toBeNull();
    expect(errorReference(new Error('local'))).toBeNull();
  });
});
