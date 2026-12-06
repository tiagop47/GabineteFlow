import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable, switchMap } from 'rxjs';
import { PUBLIC_ANONYMOUS } from '../../core/auth';

export type DocumentKind = 'RgpdMarketingConsent';
export type SigningRequestStatus = 'Pending' | 'Signed' | 'Cancelled' | 'Expired';
export type DocumentRevocationScope = 'PromotionalSms' | 'PromotionalEmail' | 'PromotionalAll';

/** Normalized integer point [x, y] in 0..4096. */
export type StrokePoint = readonly [number, number];
export type StrokePolyline = readonly StrokePoint[];

/** Template option as published by the backend (`DocumentTemplateOption`). */
export interface SigningOptionDefinition {
  key: string;
  label: string;
  /** Frontend-only helper text; the backend sends only key and label. */
  description?: string | null;
}

/** Both channels are mandatory in every preview/sign body (the backend rejects null or extra keys). */
export interface SigningChoices {
  promotionalSms: boolean;
  promotionalEmail: boolean;
}

/** `GET /api/signing/session` (`SigningSessionView`). Already signed: no rendered text. */
export interface SigningSessionState {
  status: SigningRequestStatus;
  csrfToken: string;
  kind: DocumentKind;
  title: string;
  clinicName: string;
  options: SigningOptionDefinition[];
  renderedText: string | null;
  renderedSha256: string | null;
  rendererVersion: number;
  expiresAtUtc: string;
  signedDocumentId: string | null;
  signedAtUtc: string | null;
  hasDistinctIssuer?: boolean;
}

export interface SigningPreviewResponse {
  renderedText: string;
  renderedSha256: string;
  rendererVersion: number;
}

export interface SignDocumentRequest {
  options: SigningChoices;
  signerName: string;
  strokes: StrokePolyline[];
  expectedRenderedSha256: string;
  rendererVersion: number;
}

export interface SignDocumentResponse {
  signedDocumentId: string;
  documentSha256: string;
  signedAtUtc: string;
}

/** Exact copy, format v1 (`SignedDocumentCopy`); the printable/PDF version is rendered from it. */
export interface SignedDocumentCopy {
  formatVersion: number;
  signedDocumentId: string;
  signingRequestId: string;
  kind: DocumentKind;
  templateKey: string;
  templateRevision: number;
  rendererVersion: number;
  title: string;
  documentText: string;
  documentSha256: string;
  options: SigningChoices;
  signerName: string;
  strokeFormatVersion: number;
  strokes: StrokePolyline[];
  signedAtUtc: string;
  witnessStaffMemberId: string;
  clinicId: string;
  clinicName: string;
}

export interface UnlockSessionRequest {
  pin: string;
  actor?: 'issuer' | null;
}

export interface CreateSigningRequestBody {
  patientId: string;
  templateVersionId?: string | null;
  witnessStaffMemberId?: string | null;
}

export interface CreateSigningRequestResponse {
  requestId: string;
  accessSecret: string;
  expiresAtUtc: string;
}

/** `SigningRequestView`: status only, never text, strokes or signer name. */
export interface SigningRequestSummary {
  id: string;
  patientId: string;
  kind: DocumentKind;
  status: SigningRequestStatus;
  statusReason: string | null;
  templateRevision: number;
  title: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  witnessStaffMemberId: string;
  signedDocumentId: string | null;
  /** Signed, cancelled or expired instant. */
  closedAtUtc: string | null;
}

export interface DocumentTemplateSummary {
  id: string;
  templateKey: string;
  kind: DocumentKind;
  revision: number;
  title: string;
  bodyText: string;
  options: SigningOptionDefinition[];
  status: 'Published' | 'Retired';
  publishedAtUtc: string;
}

export interface DocumentRevocationView {
  id: string;
  signedDocumentId: string;
  scope: DocumentRevocationScope;
  revokedAtUtc: string;
  revokedByUserId: string;
}

/**
 * Dedicated HTTP client for signing.
 * Isolated /api/signing/session/* calls bypass the staff apiInterceptor via PUBLIC_ANONYMOUS,
 * use withCredentials for the dedicated SigningSession cookie, and send X-CSRF-TOKEN explicitly.
 * Staff /api/documents/* calls go through the standard staff pipeline.
 */
@Injectable({ providedIn: 'root' })
export class SigningApi {
  private readonly http = inject(HttpClient);

  private isolatedContext(): HttpContext {
    return new HttpContext().set(PUBLIC_ANONYMOUS, true);
  }

  // Isolated tablet session endpoints (/api/signing/session/*) ----------------------------------------

  openSession(requestId: string, secret: string): Observable<void> {
    return this.http
      .get<{ token: string }>('/api/auth/csrf', {
        withCredentials: true,
        context: this.isolatedContext(),
      })
      .pipe(
        switchMap(({ token }) =>
          this.http.post<void>(
            '/api/signing/session/open',
            { requestId, secret },
            {
              withCredentials: true,
              context: this.isolatedContext(),
              headers: { 'X-CSRF-TOKEN': token },
            },
          ),
        ),
      );
  }

  getSession(): Observable<SigningSessionState> {
    return this.http.get<SigningSessionState>('/api/signing/session', {
      withCredentials: true,
      context: this.isolatedContext(),
    });
  }

  /** Exit options of the PIN dialog; answers even when the request already expired or was cancelled. */
  getExitOptions(): Observable<{ hasDistinctIssuer: boolean }> {
    return this.http.get<{ hasDistinctIssuer: boolean }>('/api/signing/session/exit-options', {
      withCredentials: true,
      context: this.isolatedContext(),
    });
  }

  getSessionCsrf(): Observable<{ token: string }> {
    return this.http.get<{ token: string }>('/api/signing/session/csrf', {
      withCredentials: true,
      context: this.isolatedContext(),
    });
  }

  preview(options: SigningChoices, csrfToken: string): Observable<SigningPreviewResponse> {
    return this.http.post<SigningPreviewResponse>(
      '/api/signing/session/preview',
      { options },
      {
        withCredentials: true,
        context: this.isolatedContext(),
        headers: { 'X-CSRF-TOKEN': csrfToken },
      },
    );
  }

  sign(body: SignDocumentRequest, csrfToken: string): Observable<SignDocumentResponse> {
    return this.http.post<SignDocumentResponse>('/api/signing/session/sign', body, {
      withCredentials: true,
      context: this.isolatedContext(),
      headers: { 'X-CSRF-TOKEN': csrfToken },
    });
  }

  getSessionCopy(): Observable<SignedDocumentCopy> {
    return this.http.get<SignedDocumentCopy>('/api/signing/session/copy', {
      withCredentials: true,
      context: this.isolatedContext(),
    });
  }

  /**
   * PIN exit. Without the session token (expired/closed request), the token comes from the session's own
   * csrf route: a /api/auth/csrf token is bound to the team identity and the server refuses it here.
   */
  unlock(body: UnlockSessionRequest, csrfToken?: string | null): Observable<void> {
    const post = (token: string) =>
      this.http.post<void>('/api/signing/session/unlock', body, {
        withCredentials: true,
        context: this.isolatedContext(),
        headers: { 'X-CSRF-TOKEN': token },
      });
    if (csrfToken) return post(csrfToken);
    return this.http
      .get<{ token: string }>('/api/signing/session/csrf', {
        withCredentials: true,
        context: this.isolatedContext(),
      })
      .pipe(switchMap(({ token }) => post(token)));
  }

  /** Ends signing mode without a PIN by also logging out the team session on this browser. */
  abandon(csrfToken?: string | null): Observable<void> {
    const post = (token: string) =>
      this.http.post<void>(
        '/api/signing/session/abandon',
        {},
        {
          withCredentials: true,
          context: this.isolatedContext(),
          headers: { 'X-CSRF-TOKEN': token },
        },
      );
    if (csrfToken) return post(csrfToken);
    return this.http
      .get<{ token: string }>('/api/signing/session/csrf', {
        withCredentials: true,
        context: this.isolatedContext(),
      })
      .pipe(switchMap(({ token }) => post(token)));
  }

  // Staff endpoints (/api/documents/*) ----------------------------------------------------------------

  listTemplates(
    kind: DocumentKind = 'RgpdMarketingConsent',
  ): Observable<DocumentTemplateSummary[]> {
    return this.http.get<DocumentTemplateSummary[]>('/api/documents/templates', {
      params: { kind },
    });
  }

  createSigningRequest(body: CreateSigningRequestBody): Observable<CreateSigningRequestResponse> {
    return this.http.post<CreateSigningRequestResponse>('/api/documents/signing-requests', body);
  }

  listSigningRequests(patientId: string): Observable<SigningRequestSummary[]> {
    return this.http.get<SigningRequestSummary[]>('/api/documents/signing-requests', {
      params: { patientId },
    });
  }

  cancelSigningRequest(requestId: string): Observable<void> {
    return this.http.post<void>(
      `/api/documents/signing-requests/${encodeURIComponent(requestId)}/cancel`,
      {},
    );
  }

  getSignedDocumentCopy(signedDocumentId: string): Observable<SignedDocumentCopy> {
    return this.http.get<SignedDocumentCopy>(
      `/api/documents/${encodeURIComponent(signedDocumentId)}/copy`,
    );
  }

  revokeDocument(
    signedDocumentId: string,
    scope: DocumentRevocationScope,
  ): Observable<DocumentRevocationView> {
    return this.http.post<DocumentRevocationView>(
      `/api/documents/${encodeURIComponent(signedDocumentId)}/revocations`,
      { scope },
    );
  }
}
