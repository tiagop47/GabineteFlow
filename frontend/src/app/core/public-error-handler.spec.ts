import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { InternalCrashState, PublicCrashState, PublicErrorHandler } from './public-error-handler';

describe('PublicErrorHandler', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [PublicErrorHandler],
    });
    TestBed.inject(PublicCrashState).reset();
  });

  afterEach(() => {
    history.replaceState(null, '', '/');
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  it('ativa o estado de falha interna fora das rotas públicas e regista apenas IDs técnicos', () => {
    history.replaceState(null, '', '/agenda');
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const handler = TestBed.inject(PublicErrorHandler);
    const internal = TestBed.inject(InternalCrashState);
    const publicCrash = TestBed.inject(PublicCrashState);

    const cause = new Error('SMTP auth secret=SuperSecretPass123 nif=299999990');
    const err = new Error(
      'Falha ao abrir ficha de paciente.ficticio@example.invalid (+351910000001)',
      { cause },
    );

    handler.handleError(err);

    expect(internal.crashed()).toBe(true);
    expect(internal.reference()).toBeTruthy();
    expect(publicCrash.crashed()).toBe(false);
    expect(consoleError).toHaveBeenCalledOnce();
    const serialized = JSON.stringify(consoleError.mock.calls[0]);
    expect(serialized).toContain(internal.reference()!);
    expect(serialized).not.toContain('paciente.ficticio@example.invalid');
    expect(serialized).not.toContain('910000001');
    expect(serialized).not.toContain('299999990');
    expect(serialized).not.toContain('SuperSecretPass123');
    expect(serialized).not.toContain('Falha ao abrir');
  });

  it('mantém a referência existente quando outro erro chega com a falha já detetada', () => {
    history.replaceState(null, '', '/agenda');
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const handler = TestBed.inject(PublicErrorHandler);
    const internal = TestBed.inject(InternalCrashState);

    handler.handleError(new Error('primeiro'));
    const reference = internal.reference();
    handler.handleError(new Error('segundo'));

    expect(internal.crashed()).toBe(true);
    expect(internal.reference()).toBe(reference);
  });

  it('não expõe uma forma de limpar a falha interna sem sair da página', () => {
    expect(TestBed.inject(InternalCrashState)).not.toHaveProperty('reset');
  });

  it('reutiliza X-Correlation-Id válido de HttpErrorResponse sem registar corpo HTTP', () => {
    history.replaceState(null, '', '/pacientes');
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const handler = TestBed.inject(PublicErrorHandler);
    const internal = TestBed.inject(InternalCrashState);
    const traceId = '0HM0000000001:00000009';

    handler.handleError(
      new HttpErrorResponse({
        status: 500,
        headers: new HttpHeaders({ 'X-Correlation-Id': traceId }),
        error: { detail: 'Dados clinicos confidenciais de Maria Ficticia' },
      }),
    );

    expect(internal.crashed()).toBe(true);
    expect(internal.reference()).toBe(traceId);
    const serialized = JSON.stringify(consoleError.mock.calls[0]);
    expect(serialized).toContain(traceId);
    expect(serialized).toContain('500');
    expect(serialized).not.toContain('confidenciais');
    expect(serialized).not.toContain('Maria Ficticia');
  });

  it.each(['/marcar/gabinete', '/g/gabinete'])(
    'mantém o isolamento nas rotas públicas %s sem ativar o estado interno',
    (path) => {
      history.replaceState(null, '', path);
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const handler = TestBed.inject(PublicErrorHandler);

      handler.handleError(new Error('detalhe.sensivel@example.invalid'));

      expect(TestBed.inject(PublicCrashState).crashed()).toBe(true);
      expect(TestBed.inject(InternalCrashState).crashed()).toBe(false);
      expect(consoleError).toHaveBeenCalledWith('Public page error');
    },
  );
});
