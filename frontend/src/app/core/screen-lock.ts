import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Auth, Session } from './auth';
import { SessionSync } from './session-sync';

const storageKey = 'gabineteflow.screen-lock';
export interface LockedAccount {
  username: string;
  returnUrl: string;
  establishmentId: string;
  /** Shown on the lock screen, e.g. when a failed logout left the server session open. */
  notice?: string;
}

@Injectable({ providedIn: 'root' })
export class ScreenLock {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly sessionSync = inject(SessionSync);

  read(): LockedAccount | null {
    try {
      const stored = JSON.parse(sessionStorage.getItem(storageKey) ?? 'null');
      return typeof stored?.username === 'string' &&
        typeof stored?.returnUrl === 'string' &&
        typeof stored?.establishmentId === 'string'
        ? stored
        : null;
    } catch {
      return null;
    }
  }

  clear(): void {
    sessionStorage.removeItem(storageKey);
  }

  async lock(notice?: string): Promise<void> {
    const user = this.session.user();
    if (!user) return;
    const account: LockedAccount = {
      username: user.name,
      returnUrl: this.router.url,
      establishmentId: user.clinicId,
      ...(notice ? { notice } : {}),
    };
    // Hide the workspace even when the server cannot be reached: persist the return context, drop the
    // in-memory session and open the lock before waiting for any network response.
    sessionStorage.setItem(storageKey, JSON.stringify(account));
    this.auth.clearContext();
    this.sessionSync.broadcastLock();
    // Ending the server session is best effort; a failure keeps the lock and never restores the session.
    void this.auth.endServerSession().catch(() => undefined);
    await this.router.navigateByUrl('/bloqueado', { replaceUrl: true });
  }
}
