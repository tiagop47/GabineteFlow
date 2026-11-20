import { DestroyRef, inject, Injectable } from '@angular/core';

const channelName = 'gabineteflow.patient-portal-session';
const storageEventKey = 'gabineteflow.patient-portal-session-event';
const maxRememberedEvents = 32;

export type PatientPortalSyncEvent =
  | { id: string; senderId: string; type: 'logout' }
  | { id: string; senderId: string; type: 'changed'; slug?: string };

type SyncListener = (event: PatientPortalSyncEvent) => void;

function parseEvent(raw: unknown): PatientPortalSyncEvent | null {
  if (typeof raw !== 'object' || raw === null) return null;
  const record = raw as Record<string, unknown>;
  if (typeof record['id'] !== 'string' || typeof record['senderId'] !== 'string') return null;
  if (record['type'] === 'logout') {
    return { id: record['id'], senderId: record['senderId'], type: 'logout' };
  }
  if (record['type'] === 'changed') {
    const slug = typeof record['slug'] === 'string' && record['slug'] ? record['slug'] : undefined;
    return { id: record['id'], senderId: record['senderId'], type: 'changed', slug };
  }
  return null;
}

/**
 * Coordinates patient-portal logout and session changes across tabs sharing the portal cookie.
 * Completely separate from operational staff SessionSync; carries only technical IDs and slugs.
 */
@Injectable({ providedIn: 'root' })
export class PatientPortalSessionSync {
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

  broadcastLogout(): void {
    this.publish({ id: crypto.randomUUID(), senderId: this.senderId, type: 'logout' });
  }

  broadcastSessionChanged(slug?: string): void {
    this.publish({
      id: crypto.randomUUID(),
      senderId: this.senderId,
      type: 'changed',
      ...(slug ? { slug } : {}),
    });
  }

  private readonly onMessage = (event: MessageEvent): void => {
    const parsed = parseEvent(event.data);
    if (parsed) this.dispatch(parsed);
  };

  private publish(event: PatientPortalSyncEvent): void {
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

  private dispatch(event: PatientPortalSyncEvent): void {
    if (event.senderId === this.senderId) return;
    if (this.seenEvents.includes(event.id)) return;
    this.seenEvents.push(event.id);
    if (this.seenEvents.length > maxRememberedEvents) this.seenEvents.shift();
    for (const listener of this.listeners) {
      listener(event);
    }
  }
}
