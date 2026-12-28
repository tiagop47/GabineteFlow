const storageKey = 'gabineteflow.screen-lock';

export interface LockedAccount {
  username: string;
  returnUrl: string;
  establishmentId: string;
  /** Shown on the lock screen, e.g. when a failed logout left the server session open. */
  notice?: string;
}

export function readScreenLockReturn(): LockedAccount | null {
  try {
    const raw = sessionStorage.getItem(storageKey);
    if (!raw) return null;
    const stored: unknown = JSON.parse(raw);
    if (typeof stored !== 'object' || stored === null) return null;
    const candidate = stored as Record<string, unknown>;
    if (
      typeof candidate['username'] !== 'string' ||
      typeof candidate['returnUrl'] !== 'string' ||
      typeof candidate['establishmentId'] !== 'string'
    ) {
      return null;
    }
    const notice = typeof candidate['notice'] === 'string' ? candidate['notice'] : undefined;
    return {
      username: candidate['username'],
      returnUrl: candidate['returnUrl'],
      establishmentId: candidate['establishmentId'],
      ...(notice ? { notice } : {}),
    };
  } catch {
    return null;
  }
}

export function saveScreenLockReturn(
  username: string,
  returnUrl: string,
  establishmentId: string,
  notice?: string,
): void {
  const account: LockedAccount = {
    username,
    returnUrl,
    establishmentId,
    ...(notice ? { notice } : {}),
  };
  try {
    sessionStorage.setItem(storageKey, JSON.stringify(account));
  } catch {
    /* Locking still hides the workspace when browser storage is unavailable or full. */
  }
}

export function clearScreenLockReturn(): void {
  try {
    sessionStorage.removeItem(storageKey);
  } catch {
    /* Ignore storage errors. */
  }
}
