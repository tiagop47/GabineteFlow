import { DestroyRef, Injectable, inject } from '@angular/core';

const channelName = 'gabineteflow.session';
const storageEventKey = 'gabineteflow.session-event';
const maxRememberedEvents = 32;

export type SessionSyncEvent =
  | { id: string; senderId: string; type: 'lock' }
  | { id: string; senderId: string; type: 'logout' }
  | { id: string; senderId: string; type: 'login'; userId: string };

type SyncListener = (event: SessionSyncEvent) => void;

function parseEvent(raw: unknown): SessionSyncEvent | null {
  if (typeof raw !== 'object' || raw === null) return null;
  const record = raw as Record<string, unknown>;
  if (typeof record['id'] !== 'string' || typeof record['senderId'] !== 'string') return null;
  if (record['type'] === 'lock' || record['type'] === 'logout') {
    return { id: record['id'], senderId: record['senderId'], type: record['type'] };
  }
  if (record['type'] === 'login' && typeof record['userId'] === 'string' && record['userId']) {
    return {
      id: record['id'],
      senderId: record['senderId'],
      type: 'login',
      userId: record['userId'],
    };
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
