import {
  HttpClient,
  HttpContext,
  HttpErrorResponse,
  provideHttpClient,
  withInterceptors,
} from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Observable } from 'rxjs';
import { ClinicApi } from './clinic-api';
import { errorMessage } from './errors';
import { TeamApi } from './team-api';
import {
  DEFAULT_HTTP_READ_TIMEOUT_MS,
  SKIP_HTTP_READ_TIMEOUT,
  httpReadTimeoutInterceptor,
} from './http-timeout';

describe('httpReadTimeoutInterceptor', () => {
  let http: HttpClient;
  let controller: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([httpReadTimeoutInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    controller = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    controller.verify();
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it.each(['GET', 'HEAD'] as const)(
    'interrompe leituras %s após 20 s com HttpErrorResponse 408 tratável',
    (method) => {
      const received: unknown[] = [];
      const call = method === 'GET' ? http.get('/api/today') : http.head('/api/today');
      call.subscribe({ error: (err) => received.push(err) });

      const req = controller.expectOne({ method, url: '/api/today' });
      vi.advanceTimersByTime(DEFAULT_HTTP_READ_TIMEOUT_MS - 1);
      expect(received).toHaveLength(0);
      expect(req.cancelled).toBe(false);

      vi.advanceTimersByTime(1);
      expect(req.cancelled).toBe(true);
      expect(received).toHaveLength(1);
      expect(received[0]).toBeInstanceOf(HttpErrorResponse);
      const err = received[0] as HttpErrorResponse;
      expect(err.status).toBe(408);
      expect(err.error).toEqual({ code: 'RequestTimeout' });
      expect(errorMessage(err)).toContain('demorou demasiado tempo');
    },
  );

  it.each(['POST', 'PUT', 'PATCH', 'DELETE'] as const)(
    'nunca aplica timeout a mutações %s',
    (method) => {
      const failed = vi.fn();
      const succeeded = vi.fn();
      const call =
        method === 'POST'
          ? http.post('/api/appointments', { a: 1 })
          : method === 'PUT'
            ? http.put('/api/patients/p1', { a: 1 })
            : method === 'PATCH'
              ? http.patch('/api/patients/p1', { a: 1 })
              : http.delete('/api/articles/families/f1');
      call.subscribe({ next: succeeded, error: failed });

      const req = controller.expectOne({ method });
      vi.advanceTimersByTime(DEFAULT_HTTP_READ_TIMEOUT_MS * 6);
      expect(failed).not.toHaveBeenCalled();
      expect(req.cancelled).toBe(false);

      req.flush({});
      expect(succeeded).toHaveBeenCalledOnce();
    },
  );

  it('exclui transferências binárias (blob/arraybuffer), progresso e pedidos com opt-out', () => {
    const failed = vi.fn();
    http.get('/api/patients/p1/export', { responseType: 'blob' }).subscribe({ error: failed });
    http.get('/api/reports/file', { responseType: 'arraybuffer' }).subscribe({ error: failed });
    http.get('/api/reports/stream', { reportProgress: true, observe: 'events' }).subscribe({
      error: failed,
    });
    http
      .get('/api/long-read', {
        context: new HttpContext().set(SKIP_HTTP_READ_TIMEOUT, true),
      })
      .subscribe({ error: failed });

    const blobReq = controller.expectOne('/api/patients/p1/export');
    const bufferReq = controller.expectOne('/api/reports/file');
    const progressReq = controller.expectOne('/api/reports/stream');
    const optOutReq = controller.expectOne('/api/long-read');

    vi.advanceTimersByTime(DEFAULT_HTTP_READ_TIMEOUT_MS * 6);
    expect(failed).not.toHaveBeenCalled();
    expect(blobReq.cancelled).toBe(false);
    expect(bufferReq.cancelled).toBe(false);
    expect(progressReq.cancelled).toBe(false);
    expect(optOutReq.cancelled).toBe(false);

    blobReq.flush(new Blob(['{}']));
    bufferReq.flush(new ArrayBuffer(4));
    progressReq.flush({});
    optOutReq.flush({});
  });

  it('propaga outros erros HTTP sem os mascarar como timeout', () => {
    const received: unknown[] = [];
    http.get('/api/today').subscribe({ error: (err) => received.push(err) });
    controller.expectOne('/api/today').flush(
      { code: 'PersistenceUnavailable' },
      {
        status: 503,
        statusText: 'Service Unavailable',
      },
    );
    expect(received).toHaveLength(1);
    expect((received[0] as HttpErrorResponse).status).toBe(503);
  });

  it.each([
    [
      'pesquisa XD',
      () => TestBed.inject(ClinicApi).xdCustomers('Fictício'),
      '/api/integrations/xd/customers',
    ],
    [
      'pré-visualização XD',
      () => TestBed.inject(ClinicApi).xdSyncPreview(),
      '/api/integrations/xd/sync/preview',
    ],
    [
      'conferência XD',
      () => TestBed.inject(ClinicApi).cashReconciliation(),
      '/api/cash-register/reconciliation',
    ],
    [
      'fecho de caixa',
      () => TestBed.inject(ClinicApi).cashClosure('2026-11-25'),
      '/api/reports/blind-close/2026-11-25',
    ],
    [
      'relatório de atividade',
      () => TestBed.inject(ClinicApi).activityReport('2026-11-01', '2026-11-25'),
      '/api/reports/activity',
    ],
    [
      'utilização de equipamentos',
      () => TestBed.inject(ClinicApi).equipmentUtilization(),
      '/api/equipment/utilization',
    ],
    [
      'período da agenda',
      () => TestBed.inject(ClinicApi).teamAgenda('2026-11-25', '2026-11-26'),
      '/api/agenda/team',
    ],
    [
      'perfis de agenda',
      () => TestBed.inject(TeamApi).agendaProfiles('clinic'),
      '/api/team/establishments/clinic/agenda-profiles',
    ],
  ] as const)('aceita uma resposta em %s depois dos 20 s', (_description, read, url) => {
    const result = vi.fn();
    const failed = vi.fn();
    const response: Observable<unknown> = read();
    response.subscribe({ next: result, error: failed });
    const request = controller.expectOne(
      (request) => request.method === 'GET' && request.url === url,
    );
    vi.advanceTimersByTime(DEFAULT_HTTP_READ_TIMEOUT_MS + 1);
    expect(request.cancelled).toBe(false);
    request.flush({});
    expect(result).toHaveBeenCalledOnce();
    expect(failed).not.toHaveBeenCalled();
  });
});
