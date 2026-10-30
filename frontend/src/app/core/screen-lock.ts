import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Auth, Session } from './auth';

const storageKey = 'gabineteflow.screen-lock';
export interface LockedAccount {
  username: string;
  returnUrl: string;
  establishmentId: string;
}

@Injectable({ providedIn: 'root' })
export class ScreenLock {
  private readonly auth = inject(Auth);
  private readonly session = inject(Session);
  private readonly router = inject(Router);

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

  async lock(): Promise<void> {
    const user = this.session.user();
    if (!user) return;
    const account: LockedAccount = {
      username: user.name,
      returnUrl: this.router.url,
      establishmentId: user.clinicId,
    };
    // End server access as well: navigating back or reloading must not reveal the workspace.
    await this.auth.logout();
    sessionStorage.setItem(storageKey, JSON.stringify(account));
    await this.router.navigateByUrl('/bloqueado', { replaceUrl: true });
  }
}
