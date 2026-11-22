import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';

export interface SessionPackTemplate {
  id: string;
  articleId: string;
  articleName: string;
  serviceId: string | null;
  serviceName: string | null;
  sessionCount: number;
  validityDays: number | null;
  active: boolean;
  version: number;
}

export interface SaveSessionPackTemplate {
  articleId: string;
  serviceId: string | null;
  sessionCount: number;
  validityDays: number | null;
}

export interface UpdateSessionPackTemplate {
  serviceId: string | null;
  sessionCount: number;
  validityDays: number | null;
  active: boolean;
  version: number;
}

@Injectable({ providedIn: 'root' })
export class SessionPacksApi {
  private readonly http = inject(HttpClient);

  templates() {
    return this.http.get<SessionPackTemplate[]>('/api/session-packs/templates');
  }

  createTemplate(template: SaveSessionPackTemplate) {
    return this.http.post<SessionPackTemplate>('/api/session-packs/templates', template);
  }

  updateTemplate(id: string, template: UpdateSessionPackTemplate) {
    return this.http.put<SessionPackTemplate>(`/api/session-packs/templates/${id}`, template);
  }
}
