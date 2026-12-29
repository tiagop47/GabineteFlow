import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Auth, Session } from './auth';
import {
  LockedAccount,
  clearScreenLockReturn,
  readScreenLockReturn,
  saveScreenLockReturn,
} from './screen-lock-storage';
import { SessionSync } from './session-sync';

export type { LockedAccount };

@Injectable({ providedIn: 'root' })
export class ScreenLock {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly sessionSync = inject(SessionSync);

  read(): LockedAccount | null {
    return readScreenLockReturn();
  }

  clear(): void {
    clearScreenLockReturn();
  }

  async lock(notice?: string): Promise<void> {
    const user = this.session.user();
    if (!user) return;
    // Hide the workspace even when the server cannot be reached or storage throws: persist the return
    // context best-effort, drop the in-memory session and open the lock before waiting for network I/O.
    saveScreenLockReturn(
      user.name,
      this.router.url,
      this.session.establishmentId() ?? user.clinicId,
      notice,
    );
    this.auth.clearContext();
    this.sessionSync.broadcastLock();
    // Ending the server session is best effort; a failure keeps the lock and never restores the session.
    void this.auth.endServerSession().catch(() => undefined);
    await this.router.navigateByUrl('/bloqueado', { replaceUrl: true });
  }
}
