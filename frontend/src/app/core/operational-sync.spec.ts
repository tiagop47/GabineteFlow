import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { Session } from './auth';
import { OperationalSync } from './operational-sync';

describe('OperationalSync', () => {
  it('propagates appointment changes to equipment revision and resets on context change', () => {
    TestBed.configureTestingModule({});
    const session = TestBed.inject(Session);
    const sync = TestBed.inject(OperationalSync);
    TestBed.flushEffects();

    expect(sync.appointmentsRevision()).toBe(0);
    expect(sync.equipmentRevision()).toBe(0);

    sync.notifyAppointmentsChanged();
    expect(sync.appointmentsRevision()).toBe(1);
    expect(sync.equipmentRevision()).toBe(1);

    sync.notifyOnlineRequestsChanged();
    sync.notifySessionPacksChanged();
    expect(sync.onlineRequestsRevision()).toBe(1);
    expect(sync.sessionPacksRevision()).toBe(1);

    session.selectEstablishment('clinic-2');
    TestBed.flushEffects();

    expect(sync.appointmentsRevision()).toBe(0);
    expect(sync.equipmentRevision()).toBe(0);
    expect(sync.onlineRequestsRevision()).toBe(0);
    expect(sync.sessionPacksRevision()).toBe(0);
  });
});
