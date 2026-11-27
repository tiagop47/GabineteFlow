import { DOCUMENT } from '@angular/common';
import { HttpInterceptorFn } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { defer, finalize } from 'rxjs';
import { isPublicPageRoute } from './public-route';

@Injectable({ providedIn: 'root' })
export class ReloadProtection {
  private operations = 0;
  private readonly blockers = new Set<() => boolean>();

  register(blocked: () => boolean, destroy: DestroyRef): void {
    this.blockers.add(blocked);
    destroy.onDestroy(() => this.blockers.delete(blocked));
  }

  begin(): void {
    this.operations++;
  }

  end(): void {
    this.operations--;
  }

  blocked(): boolean {
    return this.operations > 0 || [...this.blockers].some((blocked) => blocked());
  }
}

export const updateProtectionInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.method === 'GET' || request.method === 'HEAD') return next(request);
  const protection = inject(ReloadProtection);
  return defer(() => {
    protection.begin();
    return next(request).pipe(finalize(() => protection.end()));
  });
};

@Injectable({ providedIn: 'root' })
export class AppUpdate {
  private readonly document = inject(DOCUMENT);
  private readonly destroy = inject(DestroyRef);
  private readonly protection = inject(ReloadProtection);
  private readonly revision = this.document.querySelector<HTMLMetaElement>(
    'meta[name="gf-revision"]',
  )?.content;
  private checking = false;
  readonly available = signal(false);
  readonly saveFirst = signal(false);

  constructor() {
    const target = this.document.defaultView;
    if (!target || !this.revision || this.revision === 'development') return;
    const check = () => void this.check();
    const visible = () => {
      if (!this.document.hidden) check();
    };
    target.addEventListener('focus', check);
    this.document.addEventListener('visibilitychange', visible);
    const timer = target.setInterval(visible, 5 * 60_000);
    this.destroy.onDestroy(() => {
      target.removeEventListener('focus', check);
      this.document.removeEventListener('visibilitychange', visible);
      target.clearInterval(timer);
    });
    check();
  }

  async check(): Promise<void> {
    if (
      this.checking ||
      !this.revision ||
      this.revision === 'development' ||
      this.document.hidden ||
      isPublicPageRoute(this.document.location.pathname)
    )
      return;
    this.checking = true;
    try {
      const response = await fetch('/health/live', {
        cache: 'no-store',
        signal: AbortSignal.timeout(15_000),
      });
      if (!response.ok) return;
      const body: unknown = await response.json();
      if (
        typeof body === 'object' &&
        body !== null &&
        'revision' in body &&
        typeof body.revision === 'string' &&
        body.revision.trim() &&
        body.revision !== 'development'
      )
        this.available.set(body.revision !== this.revision);
    } catch {
      // Offline or failed probe: retain the last confirmed availability.
    } finally {
      this.checking = false;
    }
  }

  update(): void {
    // Reactive/template forms also protect drafts outside the cash workflows.
    if (this.protection.blocked() || this.document.querySelector('form.ng-dirty')) {
      this.saveFirst.set(true);
      return;
    }
    this.document.defaultView?.location.reload();
  }
}
