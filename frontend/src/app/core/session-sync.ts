import { DestroyRef, Injectable, inject } from '@angular/core';

const channelName = 'gabineteflow.session';
const storageEventKey = 'gabineteflow.session-event';
const maxRememberedEvents = 32;

export type SessionSyncEvent =
  | { id: string; senderId: string; type: 'lock' }
  | { id: string; senderId: string; type: 'logout' }
  | { id: string; senderId: string; type: 'login'; userId: string }
  | { id: string; senderId: string; type: 'reauthenticated'; userId: string }
  | { id: string; senderId: string; type: 'signing-mode'; active: boolean }
  | { id: string; senderId: string; type: 'default-establishment'; establishmentId: string | null };

type SyncListener = (event: SessionSyncEvent) => void;

function parseUserEvent(
  id: string,
  senderId: string,
  type: 'login' | 'reauthenticated',
  userId: unknown,
): SessionSyncEvent | null {
  return typeof userId === 'string' && userId ? { id, senderId, type, userId } : null;
}

function parseEvent(raw: unknown): SessionSyncEvent | null {
  if (typeof raw !== 'object' || raw === null) return null;
  const record = raw as Record<string, unknown>;
  const id = record['id'];
  const senderId = record['senderId'];
  if (typeof id !== 'string' || typeof senderId !== 'string') return null;

  const type = record['type'];
  if (type === 'lock' || type === 'logout') return { id, senderId, type };
  if (type === 'login' || type === 'reauthenticated') {
    return parseUserEvent(id, senderId, type, record['userId']);
  }
  if (type === 'signing-mode' && typeof record['active'] === 'boolean') {
    return { id, senderId, type, active: record['active'] };
  }
  if (
    type === 'default-establishment' &&
    (typeof record['establishmentId'] === 'string' || record['establishmentId'] === null)
  ) {
    return { id, senderId, type, establishmentId: record['establishmentId'] };
  }
  return null;
}

/**
 * Coordinates lock, logout and account switches across tabs sharing the same session cookie.
 * Uses BroadcastChannel with a localStorage storage-event fallback, carrying only technical IDs.
 */
@Injectable({ providedIn: 'root' })
export class SessionSync {
  private readonly destroyRef = inject(DestroyRef);
  private readonly senderId = crypto.randomUUID();
  private readonly listeners = new Set<SyncListener>();
  private readonly seenEvents: string[] = [];
  private channel: BroadcastChannel | null = null;
  private readonly onStorage = (event: StorageEvent): void => {
    if (event.key !== storageEventKey || !event.newValue) return;
    try {
      const parsed = parseEvent(JSON.parse(event.newValue));
      if (parsed) this.dispatch(parsed);
    } catch {
      /* Ignore malformed storage entries from outside this protocol. */
    }
  };

  constructor() {
    if (typeof BroadcastChannel !== 'undefined') {
      try {
        this.channel = new BroadcastChannel(channelName);
        this.channel.addEventListener('message', this.onMessage);
      } catch {
        this.channel = null;
      }
    }
    if (typeof window !== 'undefined') {
      window.addEventListener('storage', this.onStorage);
    }
    this.destroyRef.onDestroy(() => {
      if (this.channel) {
        this.channel.removeEventListener('message', this.onMessage);
        this.channel.close();
        this.channel = null;
      }
      if (typeof window !== 'undefined') {
        window.removeEventListener('storage', this.onStorage);
      }
      this.listeners.clear();
    });
  }

  onEvent(listener: SyncListener): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  broadcastLock(): void {
    this.publish({ id: crypto.randomUUID(), senderId: this.senderId, type: 'lock' });
  }

  broadcastLogout(): void {
    this.publish({ id: crypto.randomUUID(), senderId: this.senderId, type: 'logout' });
  }

  broadcastLogin(userId: string): void {
    if (!userId) return;
    this.publish({ id: crypto.randomUUID(), senderId: this.senderId, type: 'login', userId });
  }

  broadcastReauthenticated(userId: string): void {
    if (!userId) return;
    this.publish({
      id: crypto.randomUUID(),
      senderId: this.senderId,
      type: 'reauthenticated',
      userId,
    });
  }

  broadcastSigningMode(active: boolean): void {
    this.publish({
      id: crypto.randomUUID(),
      senderId: this.senderId,
      type: 'signing-mode',
      active,
    });
  }

  broadcastDefaultEstablishment(establishmentId: string | null): void {
    this.publish({
      id: crypto.randomUUID(),
      senderId: this.senderId,
      type: 'default-establishment',
      establishmentId,
    });
  }

  private readonly onMessage = (event: MessageEvent): void => {
    const parsed = parseEvent(event.data);
    if (parsed) this.dispatch(parsed);
  };

  private publish(event: SessionSyncEvent): void {
    try {
      this.channel?.postMessage(event);
    } catch {
      /* Fallback storage event below still notifies sibling tabs. */
    }
    try {
      localStorage.setItem(storageEventKey, JSON.stringify(event));
      localStorage.removeItem(storageEventKey);
    } catch {
      /* Storage may be unavailable in restricted contexts. */
    }
  }

  private dispatch(event: SessionSyncEvent): void {
    if (event.senderId === this.senderId) return;
    if (this.seenEvents.includes(event.id)) return;
    this.seenEvents.push(event.id);
    if (this.seenEvents.length > maxRememberedEvents) this.seenEvents.shift();
    for (const listener of this.listeners) {
      listener(event);
    }
  }
}
