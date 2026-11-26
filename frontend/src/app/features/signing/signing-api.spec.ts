import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { apiInterceptor, PUBLIC_ANONYMOUS, Session } from '../../core/auth';
import { SigningApi } from './signing-api';

describe('SigningApi', () => {
  let api: SigningApi;
  let http: HttpTestingController;
  let session: Session;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    api = TestBed.inject(SigningApi);
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);

    // Even when a staff session is present in memory, isolated /api/signing/session/* calls must
    // NEVER attach X-Establishment-Id or call staff CSRF via apiInterceptor.
    session.selectEstablishment('clinic-123');
    session.user.set({
      id: 'user-1',
      name: 'Receção',
      roles: ['Reception'],
      clinicId: 'clinic-123',
      clinicName: 'Clínica Sol',
      timeZone: 'Europe/Lisbon',
    });
  });

  afterEach(() => {
    http.verify();
  });

  it('sends /api/signing/session GET without staff headers and with credentials', () => {
    api.getSession().subscribe();

    const req = http.expectOne('/api/signing/session');
    expect(req.request.method).toBe('GET');
    expect(req.request.withCredentials).toBe(true);
    expect(req.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(req.request.headers.has('X-Establishment-Id')).toBe(false);
    req.flush({ status: 'Pending', csrfToken: 'signing-csrf-1' });
  });

  it('sends /api/signing/session/preview and /sign with explicit session CSRF token and no staff headers', () => {
    api.preview({ promotionalSms: true, promotionalEmail: false }, 'signing-csrf-42').subscribe();
    const previewReq = http.expectOne('/api/signing/session/preview');
    expect(previewReq.request.method).toBe('POST');
    expect(previewReq.request.withCredentials).toBe(true);
    expect(previewReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(previewReq.request.headers.get('X-CSRF-TOKEN')).toBe('signing-csrf-42');
    expect(previewReq.request.headers.has('X-Establishment-Id')).toBe(false);
    previewReq.flush({ renderedText: 'Texto', renderedSha256: 'abc', rendererVersion: 1 });

    api
      .sign(
        {
          options: { promotionalSms: true, promotionalEmail: false },
          signerName: 'Maria Silva',
          strokes: [
            [
              [10, 20],
              [30, 40],
            ],
          ],
          expectedRenderedSha256: 'abc',
          rendererVersion: 1,
        },
        'signing-csrf-42',
      )
      .subscribe();
    const signReq = http.expectOne('/api/signing/session/sign');
    expect(signReq.request.method).toBe('POST');
    expect(signReq.request.withCredentials).toBe(true);
    expect(signReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(signReq.request.headers.get('X-CSRF-TOKEN')).toBe('signing-csrf-42');
    expect(signReq.request.headers.has('X-Establishment-Id')).toBe(false);
    signReq.flush({
      signedDocumentId: 'doc-1',
      documentSha256: 'abc',
      signedAtUtc: '2026-11-25T10:00:00Z',
    });
  });

  it('opens signing session using anonymous CSRF without staff headers', () => {
    api.openSession('req-1', 'secret-once').subscribe();

    const csrfReq = http.expectOne('/api/auth/csrf');
    expect(csrfReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(csrfReq.request.headers.has('X-Establishment-Id')).toBe(false);
    csrfReq.flush({ token: 'anon-csrf' });

    const openReq = http.expectOne('/api/signing/session/open');
    expect(openReq.request.method).toBe('POST');
    expect(openReq.request.withCredentials).toBe(true);
    expect(openReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(openReq.request.headers.get('X-CSRF-TOKEN')).toBe('anon-csrf');
    expect(openReq.request.headers.has('X-Establishment-Id')).toBe(false);
    expect(openReq.request.body).toEqual({ requestId: 'req-1', secret: 'secret-once' });
    openReq.flush(null);
  });

  it('fetches CSRF from /api/signing/session/csrf when unlocking without an existing session token', () => {
    api.unlock({ staffMemberId: null, pin: '123456' }).subscribe();

    const csrfReq = http.expectOne('/api/signing/session/csrf');
    expect(csrfReq.request.withCredentials).toBe(true);
    expect(csrfReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(csrfReq.request.headers.has('X-Establishment-Id')).toBe(false);
    csrfReq.flush({ token: 'session-csrf-unlock' });

    const unlockReq = http.expectOne('/api/signing/session/unlock');
    expect(unlockReq.request.method).toBe('POST');
    expect(unlockReq.request.withCredentials).toBe(true);
    expect(unlockReq.request.context.get(PUBLIC_ANONYMOUS)).toBe(true);
    expect(unlockReq.request.headers.get('X-CSRF-TOKEN')).toBe('session-csrf-unlock');
    expect(unlockReq.request.headers.has('X-Establishment-Id')).toBe(false);
    expect(unlockReq.request.body).toEqual({ staffMemberId: null, pin: '123456' });
    unlockReq.flush(null);
  });
});
