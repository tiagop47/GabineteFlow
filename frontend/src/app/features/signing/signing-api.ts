import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable, switchMap } from 'rxjs';
import { PUBLIC_ANONYMOUS } from '../../core/auth';

export type DocumentKind = 'RgpdMarketingConsent';
export type SigningRequestStatus = 'Pending' | 'Signed' | 'Cancelled' | 'Expired';
export type DocumentRevocationScope =
  'PromotionalSms' | 'PromotionalEmail' | 'PromotionalAll' | 'Document';

/** Normalized integer point [x, y] in 0..4096. */
export type StrokePoint = readonly [number, number];
export type StrokePolyline = readonly StrokePoint[];

export interface SigningOptionDefinition {
  key: string;
  label: string;
  description?: string | null;
  required?: boolean;
}

export interface SigningSessionState {
  status: SigningRequestStatus;
  csrfToken?: string | null;
  documentKind?: DocumentKind;
  title?: string;
  documentText?: string;
  documentSha256?: string;
  rendererVersion?: number;
  optionsSchema?: SigningOptionDefinition[];
  expiresAtUtc?: string;
  actions?: string[];
  signedDocumentId?: string | null;
  signedAtUtc?: string | null;
  copyPath?: string | null;
}

export interface SigningPreviewResponse {
  renderedText: string;
  renderedSha256: string;
  rendererVersion: number;
}

export interface SignDocumentRequest {
  options: Record<string, boolean>;
  signerName: string;
  strokes: StrokePolyline[];
  expectedRenderedSha256: string;
  rendererVersion: number;
}

export interface SignDocumentResponse {
  signedDocumentId: string;
  documentSha256: string;
  signedAtUtc: string;
  copyPath?: string | null;
}

export interface SignedDocumentCopy {
  id?: string;
  signedDocumentId?: string;
  documentKind?: DocumentKind;
  documentTitle: string;
  documentText: string;
  documentSha256: string;
  options: Record<string, boolean>;
  signerName: string;
  signedAtUtc: string;
  strokes: StrokePolyline[];
  witnessStaffMemberId?: string | null;
  witnessName?: string | null;
  templateRevision?: number | null;
  clinicName?: string | null;
}

export interface UnlockSessionRequest {
  staffMemberId?: string | null;
  pin: string;
}

export interface CreateSigningRequestBody {
  patientId: string;
  templateVersionId?: string | null;
  witnessStaffMemberId: string;
}

export interface CreateSigningRequestResponse {
  requestId: string;
  accessSecret: string;
  expiresAtUtc: string;
}

export interface SigningRequestSummary {
  id: string;
  patientId: string;
  documentKind: DocumentKind;
  status: SigningRequestStatus;
  statusReason?: string | null;
  documentTitle?: string | null;
  createdAtUtc: string;
  expiresAtUtc: string;
  signedAtUtc?: string | null;
  signedDocumentId?: string | null;
  witnessStaffMemberId?: string | null;
  witnessName?: string | null;
}

export interface DocumentTemplateSummary {
  id: string;
  templateKey: string;
  kind: DocumentKind;
  revision: number;
  title: string;
  status: 'Published' | 'Retired';
  publishedAtUtc: string;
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

  preview(
    options: Record<string, boolean | null>,
    csrfToken: string,
  ): Observable<SigningPreviewResponse> {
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

  unlock(body: UnlockSessionRequest, csrfToken?: string | null): Observable<void> {
    if (csrfToken) {
      return this.http.post<void>('/api/signing/session/unlock', body, {
        withCredentials: true,
        context: this.isolatedContext(),
        headers: { 'X-CSRF-TOKEN': csrfToken },
      });
    }
    return this.http
      .get<{ token: string }>('/api/auth/csrf', {
        withCredentials: true,
        context: this.isolatedContext(),
      })
      .pipe(
        switchMap(({ token }) =>
          this.http.post<void>('/api/signing/session/unlock', body, {
            withCredentials: true,
            context: this.isolatedContext(),
            headers: { 'X-CSRF-TOKEN': token },
          }),
        ),
      );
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

  revokeDocument(signedDocumentId: string, scope: DocumentRevocationScope): Observable<void> {
    return this.http.post<void>(
      `/api/documents/${encodeURIComponent(signedDocumentId)}/revocations`,
      { scope },
    );
  }
}
