import { ErrorHandler, Injectable, inject, signal } from '@angular/core';
import { isPublicPageRoute } from './public-route';

@Injectable({ providedIn: 'root' })
export class PublicCrashState {
  readonly crashed = signal(false);

  markCrashed(): void {
    this.crashed.set(true);
  }

  reset(): void {
    this.crashed.set(false);
  }
}

@Injectable()
export class PublicErrorHandler implements ErrorHandler {
  private readonly crash = inject(PublicCrashState);

  handleError(error: unknown): void {
    const path = typeof window !== 'undefined' ? window.location.pathname : '';
    if (isPublicPageRoute(path)) {
      this.crash.markCrashed();
      // Never expose stack traces or technical text on public pages.
      console.error('Public page error');
      return;
    }
    console.error(error);
  }
}
